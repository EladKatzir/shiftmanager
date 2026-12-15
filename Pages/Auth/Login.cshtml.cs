using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Security.Claims;
using Microsoft.Extensions.Logging;

namespace ShiftManager.Pages.Auth;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — anonymous auth flow before tenant context established;
// scoped by explicit email parameter; user lookup for authentication only
[AllowAnonymous]
public partial class LoginModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly ILogger<LoginModel> _logger;
    private readonly IRateLimitingService _rateLimiting;
    private readonly IValidationService _validation;
    private readonly IGriffinConfigService _griffinConfigService;
    private readonly IGriffinService _griffinService;
    private readonly IFeatureFlagService _featureFlagService;
    private readonly IHierarchyService _hierarchyService;
    private readonly IGrantService _grantService;
    private readonly IRoleService _roleService;
    private readonly ICompanyMembershipService _companyMembershipService;
    private readonly IAuditLogService? _auditLogService;

    public LoginModel(
        AppDbContext db,
        ILogger<LoginModel> logger,
        IStringLocalizer<SharedResources> localizer,
        IRateLimitingService rateLimiting,
        IValidationService validation,
        IGriffinConfigService griffinConfigService,
        IGriffinService griffinService,
        IFeatureFlagService featureFlagService,
        IHierarchyService hierarchyService,
        IGrantService grantService,
        IRoleService roleService,
        ICompanyMembershipService companyMembershipService,
        IAuditLogService? auditLogService = null)
        : base(localizer)
    {
        _auditLogService = auditLogService;
        _db = db;
        _logger = logger;
        _rateLimiting = rateLimiting;
        _validation = validation;
        _griffinConfigService = griffinConfigService;
        _griffinService = griffinService;
        _featureFlagService = featureFlagService;
        _hierarchyService = hierarchyService;
        _grantService = grantService;
        _roleService = roleService;
        _companyMembershipService = companyMembershipService;
    }

    [BindProperty] public string Email { get; set; } = string.Empty;
    [BindProperty] public string Password { get; set; } = string.Empty;

    // Set to "true" by the Ctrl+click escape-hatch handler when the regular login form is
    // revealed (only visible when FF_HIDE_REGULAR_LOGIN is enabled). Auditing this lets us
    // distinguish "admin used the escape hatch" from "Griffin was unavailable so the form
    // was always visible." Hidden field; never displayed to the user.
    [BindProperty] public bool EscapeHatchUsed { get; set; }
    public bool ShowAuthPrompt { get; set; }
    public bool ShowGriffinButton { get; set; }
    public bool ShowGriffinUnavailableMessage { get; set; }

    /// <summary>
    /// When true, the email+password form, the divider, and the secondary
    /// Forgot-Password / Request-Access links are hidden from the page.
    /// Admins with local passwords reveal them by Ctrl+clicking the Shifty logo.
    /// Driven by the FF_HIDE_REGULAR_LOGIN feature flag (default OFF).
    /// </summary>
    public bool HideRegularLogin { get; set; }

    public string? ReturnUrl { get; set; }

    // Account lockout warning properties
    public int? FailedAttemptsCount { get; set; }
    public bool ShowLockoutWarning => FailedAttemptsCount.HasValue && FailedAttemptsCount.Value >= 3;
    public bool IsAccountLocked { get; set; }
    public int? LockoutMinutesRemaining { get; set; }

    public async Task OnGetAsync(string? reason = null, string? returnUrl = null)
    {
        ReturnUrl = returnUrl ?? "/Home/Index";

        // ✅ PHASE 18: Show auth required prompt if user was redirected due to unauthorized access
        ShowAuthPrompt = reason == "authRequired";

        // FF_HIDE_REGULAR_LOGIN gates the email+password form on /Auth/Login. The view still
        // RENDERS the form (so the Ctrl+click escape hatch can show it) — it just initially
        // hides it via inline display:none. Server-side POST is intentionally NOT blocked:
        // the existing PasswordHash.Length==0 check below already prevents SSO-provisioned
        // users from authenticating with credentials, so the only people who can complete a
        // POST are admins with real local passwords (the intended escape-hatch population).
        HideRegularLogin = await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.HideRegularLogin);

        // ✅ FIX: Improved Griffin availability check with detailed logging
        var griffinConfig = await _griffinConfigService.GetGriffinConfigAsync();

        if (griffinConfig == null)
        {
            // Not configured at all (database table missing or appsettings disabled)
            ShowGriffinButton = false;
            ShowGriffinUnavailableMessage = false;
            LogGriffinConfigNotFound(_logger);
        }
        else if (!griffinConfig.Enabled)
        {
            // Configured but explicitly disabled
            ShowGriffinButton = false;
            ShowGriffinUnavailableMessage = false;
            LogGriffinDisabled(_logger, griffinConfig.CompanyId);
        }
        else if (string.IsNullOrWhiteSpace(griffinConfig.BaseUrl) ||
                 string.IsNullOrWhiteSpace(griffinConfig.TokenConsumerUrl))
        {
            // Enabled but incomplete configuration
            ShowGriffinButton = false;
            ShowGriffinUnavailableMessage = true;
            LogGriffinIncomplete(_logger,
                griffinConfig.BaseUrl ?? "(null)",
                griffinConfig.TokenConsumerUrl ?? "(null)");
        }
        else
        {
            // Fully configured — show the button based on configuration alone.
            // Connectivity is validated when the user clicks "Login with ADFS"
            // and can be diagnosed via /GriffinDiagnostic.
            // Previously, a live HTTP connection test ran here on every page load,
            // which silently hid the button on transient network/SSL/timeout failures.
            ShowGriffinButton = true;
            ShowGriffinUnavailableMessage = false;
            LogGriffinReady(_logger, griffinConfig.BaseUrl);
        }

        // ✅ SUB-PHASE 18.14: Prevent browser caching to ensure link renders correctly
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["Expires"] = "0";
    }

    /// <summary>PT-25a: one audit row for a sign-in event of a KNOWN account. The person is both the actor and the subject (nobody is signed
    /// in yet, so the service cannot find the actor itself) and the row belongs to the person's own desk. Never carries the typed
    /// password or e-mail. The audit service never throws (fail-open), so a sign-in is never refused because its row failed.</summary>
    private Task AuditLoginAsync(AppUser person, string action, string description)
        => _auditLogService.TryLogUserActionAsync(person.Id, new AuditEntry(
            action, "User", person.Id, description, SubjectUserId: person.Id, CompanyId: person.CompanyId > 0 ? person.CompanyId : null));

    /// <summary>PT-25a: the row of a failed sign-in whose address matches nobody. A row needs an existing desk and an unknown account
    /// has none, so it goes to the lowest-numbered desk; no desk at all (an empty database) writes nothing. The source address goes in
    /// <c>Details</c> because a system row carries no address of its own.</summary>
    private async Task AuditUnknownAccountAsync(string ipAddress)
    {
        if (_auditLogService is null)
            return;
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here - the anonymous sign-in flow has no tenant; this reads ONLY the id of the
        // lowest-numbered desk, to attach the row to an existing desk; nothing read is shown to the caller.
        var deskId = await _db.Companies.IgnoreQueryFilters().AsNoTracking().OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefaultAsync();
        if (deskId is null)
            return;
        await _auditLogService.LogSystemActionAsync(new AuditEntry(
            "LoginFailed", "User", null, "Failed sign-in for an unknown account", $"FromIp={ipAddress}", CompanyId: deskId));
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        try
        {
            // ✅ SECURITY FIX: Rate limiting — per-IP AND per-account
            var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var ipRateLimitKey = $"login:ip:{ipAddress}";

            // Audit the escape-hatch usage so an admin reviewing security logs can see
            // who bypassed FF_HIDE_REGULAR_LOGIN and from which IP. The escape hatch is
            // not a security boundary (PasswordHash.Length==0 still blocks ADFS users)
            // but the audit trail is.
            if (EscapeHatchUsed)
            {
                _logger.LogWarning(
                    "Login escape hatch used (Ctrl+click on logo) for {Email} from {IP}",
                    Services.PiiMasker.MaskEmail(Email ?? ""), ipAddress);
            }

            if (!_rateLimiting.IsAllowed(ipRateLimitKey, 10, 15))
            {
                LogIpRateLimitExceeded(_logger, ipAddress);
                Error = _localizer["Error_Login_RateLimitExceeded"];
                return Page();
            }

            // Per-account rate limiting (protects against multi-IP attacks on single account)
            var normalizedEmail = Email?.Trim().ToLowerInvariant() ?? "";
            if (!string.IsNullOrEmpty(normalizedEmail))
            {
                var accountRateLimitKey = $"login:account:{normalizedEmail}";
                if (!_rateLimiting.IsAllowed(accountRateLimitKey, 15, 15))
                {
                    LogAccountRateLimitExceeded(_logger,
                        Services.PiiMasker.MaskEmail(normalizedEmail), ipAddress);
                    Error = _localizer["Error_Login_RateLimitExceeded"];
                    return Page();
                }
            }

            // ✅ SECURITY FIX: Input validation
            if (string.IsNullOrWhiteSpace(Email) || string.IsNullOrWhiteSpace(Password))
            {
                Error = _localizer["Error_Login_FieldsRequired"];
                return Page();
            }

            if (Email.Length > 255 || Password.Length > 500)
            {
                LogOversizedInput(_logger, ipAddress);
                Error = _localizer["Error_InvalidInput"];
                return Page();
            }

            // ✅ SECURITY FIX: Proper email format validation with regex
            var emailVerdict = _validation.ValidateEmail(Email);
            if (emailVerdict == ValidationVerdict.TimedOut)
            {
                // C30: the check could not finish (the validator already logged a warning, without the address).
                // That is not a typo in the address: refuse the attempt with the generic failure, not
                // "Invalid email format.".
                Error = _localizer["Error_UnexpectedError"];
                return Page();
            }

            if (emailVerdict != ValidationVerdict.Valid)
            {
                Error = _localizer["Error_InvalidEmailFormat"];
                return Page();
            }

            // SECURITY-AUDITED: SAFE — login must search across all companies to authenticate users.
            // Case-insensitive email match (consistent with GriffinService, GriffinSignup,
            // ForgotPassword). A user signed up with "Foo@x.com" can log in with "foo@x.com" —
            // before this fix the lookup was case-sensitive and the case-mismatched user was a
            // ghost account that could not authenticate. .ToLower() translates to SQL LOWER();
            // .ToLowerInvariant() does NOT translate (root cause of GRIFFIN-USERLOOKUP-510).
            var emailLower = (Email ?? string.Empty).ToLowerInvariant();
            var user = await _db.Users
                .IgnoreQueryFilters() // Allow login across all companies
                .Include(u => u.RoleTemplate)
                .Include(u => u.JobType)
                .FirstOrDefaultAsync(u => u.Email.ToLower() == emailLower && u.IsActive);

            // ✅ SECURITY FIX: Account lockout protection
            if (user != null)
            {
                // Check if account is locked out
                if (user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTime.UtcNow)
                {
                    var remainingMinutes = (int)(user.LockoutEnd.Value - DateTime.UtcNow).TotalMinutes + 1;
                    LogAccountAlreadyLocked(_logger, ShiftManager.Services.PiiMasker.MaskEmail(Email), remainingMinutes);

                    // PT-25a: a refused attempt on a locked account is a failed sign-in too (the typed password is never recorded).
                    await AuditLoginAsync(user, "LoginFailed",
                        $"Sign-in refused for {AuditText.Person(user.Id, user.DisplayName)}: the account is locked");

                    // Set lockout properties for UI display
                    IsAccountLocked = true;
                    LockoutMinutesRemaining = remainingMinutes;
                    Error = _localizer["Error_Login_AccountLocked", remainingMinutes];
                    return Page();
                }

                // Record login attempt time
                user.LastLoginAttempt = DateTime.UtcNow;
            }

            // SSO users have no local password — redirect them to ADFS login
            if (user != null && user.PasswordHash.Length == 0)
            {
                LogSsoUserLocalAttempt(_logger, ShiftManager.Services.PiiMasker.MaskEmail(Email));
                Error = _localizer["Error_Login_SSOUserUseADFS"];
                return Page();
            }

            // Verify password
            if (user == null || !PasswordHasher.Verify(Password, user.PasswordHash, user.PasswordSalt))
            {
                // ✅ SECURITY FIX: Track failed login attempts
                if (user != null)
                {
                    user.FailedLoginAttempts++;

                    // Lock account after 10 failed attempts
                    if (user.FailedLoginAttempts >= 10)
                    {
                        user.LockoutEnd = DateTime.UtcNow.AddMinutes(3);
                        await _db.SaveChangesAsync();

                        LogAccountLockedAfterAttempts(_logger, ShiftManager.Services.PiiMasker.MaskEmail(Email), user.FailedLoginAttempts);

                        // PT-25a: the attempt that locked the account is a failed sign-in, and the lockout is its own event.
                        await AuditLoginAsync(user, "LoginFailed",
                            $"Failed sign-in for {AuditText.Person(user.Id, user.DisplayName)} (attempt {user.FailedLoginAttempts} of 10)");
                        await AuditLoginAsync(user, "AccountLockedOut",
                            $"Locked {AuditText.Person(user.Id, user.DisplayName)} out for 3 minutes after {user.FailedLoginAttempts} failed sign-ins");

                        // Set lockout properties for UI display
                        IsAccountLocked = true;
                        LockoutMinutesRemaining = 3;
                        Error = _localizer["Error_Login_AccountLockedAfterAttempts"];
                        return Page();
                    }

                    await _db.SaveChangesAsync();
                    LogLoginFailedAttempt(_logger, ShiftManager.Services.PiiMasker.MaskEmail(Email), user.FailedLoginAttempts);

                    // PT-25a: the Locked users page reads this row's person and address for its "last failing address" column.
                    await AuditLoginAsync(user, "LoginFailed",
                        $"Failed sign-in for {AuditText.Person(user.Id, user.DisplayName)} (attempt {user.FailedLoginAttempts} of 10)");

                    // Set failed attempts count for warning display (only if user exists)
                    FailedAttemptsCount = user.FailedLoginAttempts;
                }
                else
                {
                    LogLoginFailedUserNotFound(_logger, ShiftManager.Services.PiiMasker.MaskEmail(Email));

                    // PT-25a: an unknown account. The typed address is NOT recorded (it may be anyone's, or a password typed into the
                    // wrong box); only that it failed, and from which address.
                    await AuditUnknownAccountAsync(ipAddress);
                }

                Error = _localizer["Error_Login_InvalidCredentials"];
                return Page();
            }

            // ✅ SECURITY FIX: Reset failed attempts and rate limit on successful login
            user.FailedLoginAttempts = 0;
            user.LockoutEnd = null;
            await _db.SaveChangesAsync();

            // Reset rate limits for this IP and account after successful login
            _rateLimiting.Reset(ipRateLimitKey);
            _rateLimiting.Reset($"login:account:{normalizedEmail}");

            // Login-time backfill safety net: if user has no RoleTemplate, derive from Role + JobType
            if (user.RoleTemplateId == null)
            {
                var templateKey = MapUserRoleToRoleTemplateKey(user.Role, user.JobType?.Name);
                var template = await _roleService.GetRoleTemplateByKeyAsync(templateKey);
                if (template != null)
                {
                    user.RoleTemplateId = template.Id;
                    user.RoleTemplate = template;
                    if (template.DerivedUserRole.HasValue)
                        user.Role = template.DerivedUserRole.Value;
                    await _db.SaveChangesAsync();
                    LogRoleTemplateBackfill(_logger, template.Id, user.Id);
                }
            }

            // v3.0 Organizational Hierarchy - fetch early so we can use for grant provisioning and claims
            var hierarchyContext = await _hierarchyService.GetUserHierarchyContextAsync(user.Id);

            // Login-time grant reconciliation: ensure user's grants match their RoleTemplate's AutoGrants.
            // ApplyAutoGrantsAsync is idempotent — it only inserts grants that don't already exist,
            // so this safely picks up any new grants added to the template since the user was last provisioned.
            if (user.RoleTemplateId.HasValue)
            {
                var roleScope = new GrantScope(
                    ProjectId: hierarchyContext?.Path.Project?.Id,
                    AreaId: hierarchyContext?.Path.Area?.Id,
                    MoleculeId: hierarchyContext?.Path.Molecule?.Id,
                    DepartmentId: user.DepartmentId,
                    CompanyId: user.CompanyId,
                    JobTypeId: hierarchyContext?.JobType?.Id
                );
                await _grantService.ApplyAutoGrantsAsync(user.Id, user.RoleTemplateId.Value, roleScope);
            }

            // Parity with GriffinService.BuildPrincipalFromClaimsAsync (2026-05-17):
            // GivenName drives the dashboard greeting / sidebar / page title via the
            // _Layout firstName helper. PreferredName wins so a user named "Gabriel" who
            // set their preferred name to "Gabi" sees "Gabi" instead of "Gabriel". Falls
            // back to first-token-of-DisplayName when PreferredName is empty — identical
            // to the legacy Name.Split('') heuristic, so existing users without a
            // PreferredName see no behavior change.
            var givenNameForClaim = !string.IsNullOrEmpty(user.PreferredName)
                ? user.PreferredName!
                : (user.DisplayName.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? user.DisplayName);

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.DisplayName),
                new Claim(ClaimTypes.GivenName, givenNameForClaim),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
                new Claim("CompanyId", user.CompanyId.ToString())
            };

            // Avatar claim for sidebar display (prevents 404 for users without avatars)
            if (!string.IsNullOrWhiteSpace(user.AvatarFileName))
            {
                claims.Add(new Claim("AvatarFileName", user.AvatarFileName));
            }

            // RoleTemplateKey claim for display and grant resolution
            if (user.RoleTemplate != null)
            {
                claims.Add(new Claim("RoleTemplateKey", user.RoleTemplate.Key));
            }
            if (hierarchyContext != null)
            {
                claims.Add(new Claim("MoleculeId", hierarchyContext.Path.Molecule.Id.ToString()));
                claims.Add(new Claim("AreaId", hierarchyContext.Path.Area.Id.ToString()));
                claims.Add(new Claim("ProjectId", hierarchyContext.Path.Project.Id.ToString()));
                claims.Add(new Claim("IsWorkforce", hierarchyContext.IsWorkforce.ToString()));
                claims.Add(new Claim("IsTech", hierarchyContext.IsTech.ToString()));

                if (hierarchyContext.JobType != null)
                {
                    claims.Add(new Claim("JobTypeId", hierarchyContext.JobType.Id.ToString()));
                    claims.Add(new Claim("JobTypeName", hierarchyContext.JobType.Name));
                }

                if (hierarchyContext.Path.Department != null)
                    claims.Add(new Claim("DepartmentId", hierarchyContext.Path.Department.Id.ToString()));
            }

            // Multi-company: expose the user's active membership company-id set so TenantResolver can
            // validate a member's active-company switch synchronously (no DB call in the resolver).
            // Owners are excluded — they switch companies via IOwnerCompanySelectorService and the
            // member rung explicitly ignores Owners, so baking a claim we'd only have to ignore is a footgun.
            var memberships = await _companyMembershipService.GetMembershipsAsync(user.Id);
            if (memberships.Count > 1 && user.Role != UserRole.Owner)
            {
                claims.Add(new Claim("MemberCompanyIds",
                    string.Join(",", memberships.Select(m => m.CompanyId).Distinct())));
            }

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

            // Seed the theme cookie from DB so the next render derives --primary-* tokens
            // without a DB hit. Mirrors what /Api/My/Theme sets on save; readable by
            // theme-engine.js (HttpOnly=false) for pre-paint FOUC prevention.
            if (!string.IsNullOrEmpty(user.ThemeColor) || !string.IsNullOrEmpty(user.ThemeMode))
            {
                var themePayload = System.Text.Json.JsonSerializer.Serialize(new { color = user.ThemeColor, mode = user.ThemeMode });
                Response.Cookies.Append("theme", themePayload, new CookieOptions
                {
                    HttpOnly = false,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = Request.IsHttps,
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                    Path = "/"
                });
            }

            // Re-seed .AspNetCore.Culture from the stored language preference (#10) so a fresh
            // browser (no culture cookie yet) renders in the user's last-known language on the
            // very next request instead of falling back to the site default — root cause of
            // "switched UI to Hebrew, later it reverted to English". Mirrors the theme re-seed
            // above; the same gap is closed for the Griffin/ADFS path in GriffinCallback.cshtml.cs.
            if (!string.IsNullOrEmpty(user.PreferredLanguage))
            {
                ReseedCultureCookie(HttpContext, user.PreferredLanguage);
            }

            LogSignedInSuccessfully(_logger, user.Id, ShiftManager.Services.PiiMasker.MaskEmail(user.Email), user.Role);

            // PT-25a: the person has just signed in; the row names their own desk (the request has no signed-in person yet).
            await AuditLoginAsync(user, "LoginSucceeded", $"Signed in as {AuditText.Person(user.Id, user.DisplayName)}");

            // A-07: Force redirect to password change page if MustChangePassword flag is set
            if (user.MustChangePassword)
            {
                LogMustChangePassword(_logger, user.Id);
                return RedirectToPage("/Auth/ForgotPassword");
            }

            // B-05: Redirect new users to onboarding wizard on first login
            if (!user.HasCompletedOnboarding)
            {
                LogOnboardingPending(_logger, user.Id);
                return RedirectToPage("/My/Onboarding");
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);

            // ✅ PHASE 18: Redirect based on role - Owner uses old home, others use new redesigned home
            if (user.Role == UserRole.Owner)
                return RedirectToPage("/Home/Index");
            else
                return Redirect("/");
        }
        catch (Exception ex)
        {
            LogUnhandledLoginException(_logger, ex, ShiftManager.Services.PiiMasker.MaskEmail(Email));
            Error = _localizer["Error_UnexpectedError"];
            return Page();
        }
    }

    public async Task<IActionResult> OnPostGriffinAsync(string? returnUrl = null)
    {
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        LogGriffinAuthInitiated(_logger, ipAddress);

        var griffinConfig = await _griffinConfigService.GetGriffinConfigAsync();

        // Validate Griffin is enabled
        if (griffinConfig?.Enabled != true)
        {
            LogGriffinPostNotEnabled(_logger);
            Error = _localizer["Error_Login_AdfsNotConfigured"];
            ReturnUrl = returnUrl ?? "/";
            ShowGriffinButton = true;
            ShowGriffinUnavailableMessage = true;
            await OnGetAsync(returnUrl: returnUrl);
            return Page();
        }

        // Validate required configuration fields
        if (string.IsNullOrWhiteSpace(griffinConfig.BaseUrl))
        {
            LogGriffinPostBaseUrlMissing(_logger);
            Error = _localizer["Error_Login_AdfsNotConfigured"];
            ReturnUrl = returnUrl ?? "/";
            ShowGriffinButton = true;
            ShowGriffinUnavailableMessage = true;
            await OnGetAsync(returnUrl: returnUrl);
            return Page();
        }

        if (string.IsNullOrWhiteSpace(griffinConfig.TokenConsumerUrl))
        {
            LogGriffinPostTokenConsumerMissing(_logger);
            Error = _localizer["Error_Login_AdfsNotConfigured"];
            ReturnUrl = returnUrl ?? "/";
            ShowGriffinButton = true;
            ShowGriffinUnavailableMessage = true;
            await OnGetAsync(returnUrl: returnUrl);
            return Page();
        }

        // ✅ CRITICAL FIX: Validate URLs have proper scheme (http:// or https://)
        if (!Uri.TryCreate(griffinConfig.BaseUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            LogGriffinBaseUrlInvalidScheme(_logger, griffinConfig.BaseUrl);
            LogGriffinBaseUrlSchemeAdvice(_logger);
            Error = "Griffin ADFS configuration error: Base URL must start with http:// or https://. Please contact your administrator to fix this in /Owner/GriffinConfig.";
            ReturnUrl = returnUrl ?? "/";
            ShowGriffinButton = false;
            ShowGriffinUnavailableMessage = true;
            await OnGetAsync(returnUrl: returnUrl);
            return Page();
        }

        if (!Uri.TryCreate(griffinConfig.TokenConsumerUrl, UriKind.Absolute, out var callbackUri) ||
            (callbackUri.Scheme != Uri.UriSchemeHttp && callbackUri.Scheme != Uri.UriSchemeHttps))
        {
            LogGriffinTokenConsumerInvalidScheme(_logger, griffinConfig.TokenConsumerUrl);
            LogGriffinTokenConsumerSchemeAdvice(_logger);
            Error = "Griffin ADFS configuration error: Callback URL must start with http:// or https://. Please contact your administrator to fix this in /Owner/GriffinConfig.";
            ReturnUrl = returnUrl ?? "/";
            ShowGriffinButton = false;
            ShowGriffinUnavailableMessage = true;
            await OnGetAsync(returnUrl: returnUrl);
            return Page();
        }

        // ✅ FIX: Use configured TokenConsumerUrl from database (not Request.Scheme/Host)
        // IMPORTANT: Do NOT append returnUrl as a query parameter to the callback URL.
        // Adding ?returnUrl=... introduces a '?' that breaks the outer Griffin auth URL's
        // query string parsing — Griffin sees a truncated tokenConsumerURL and may not
        // redirect correctly (causing "token missing" errors).
        // Instead, store returnUrl in a temporary cookie and read it in the callback.
        var callbackUrl = griffinConfig.TokenConsumerUrl;

        if (!string.IsNullOrEmpty(returnUrl))
        {
            // Validate returnUrl is local BEFORE storing in the cookie. Url.IsLocalUrl correctly
            // rejects "//evil.com" (protocol-relative), "javascript:", "\evil.com", and absolute
            // off-site URLs. The same check runs at the callback's redirect site, but enforcing
            // here too means a poisoned returnUrl is never even stored.
            if (Url.IsLocalUrl(returnUrl))
            {
                Response.Cookies.Append("griffin.returnUrl", returnUrl, new CookieOptions
                {
                    HttpOnly = true,
                    Secure = Request.IsHttps,
                    // SameSite=Lax is intentional and load-bearing: the Griffin redirect-back is
                    // a top-level cross-site GET and Strict would suppress the cookie, breaking
                    // returnUrl preservation. Lax is the correct mode for this exact pattern.
                    SameSite = SameSiteMode.Lax,
                    MaxAge = TimeSpan.FromMinutes(5),
                    // Belt-and-suspenders: set both MaxAge AND Expires. IE (still on some
                    // military workstations) does not honor Max-Age and would otherwise treat
                    // this as a session cookie. Expires uses the same 5-minute horizon.
                    Expires = DateTimeOffset.UtcNow.AddMinutes(5),
                    // Path="/" so the cookie is visible at /Auth/GriffinCallback regardless
                    // of IIS path-prefix configuration. The previous "/Auth" path scoping was
                    // fragile under virtual-directory deployments. The cookie name itself
                    // (griffin.returnUrl) is unique enough to avoid collisions site-wide.
                    Path = "/"
                });
                LogGriffinReturnUrlStored(_logger, returnUrl);
            }
            else
            {
                _logger.LogWarning(
                    "Refusing to store non-local returnUrl in griffin.returnUrl cookie: {ReturnUrl}",
                    returnUrl);
            }
        }

        LogGriffinDebugBanner(_logger);
        LogGriffinDebugConfigHeader(_logger);
        LogGriffinDebugBaseUrl(_logger, griffinConfig.BaseUrl);
        LogGriffinDebugTokenConsumerUrl(_logger, griffinConfig.TokenConsumerUrl);
        LogGriffinDebugCallbackUrl(_logger, callbackUrl);

        // Build authentication URL
        var authUrl = _griffinService.BuildAuthenticationUrl(griffinConfig.BaseUrl, callbackUrl);

        LogGriffinAuthUrlGenerated(_logger, authUrl);

        // ✅ CRITICAL FIX: Validate the generated URL is absolute before redirecting
        if (!Uri.TryCreate(authUrl, UriKind.Absolute, out var authUri))
        {
            LogGriffinAuthUrlNotAbsolute(_logger, authUrl);
            LogGriffinAuthUrlNotAbsoluteCause(_logger);
            LogGriffinAuthUrlNotAbsoluteAdvice(_logger);
            Error = "Griffin ADFS configuration error: Generated authentication URL is invalid. Please contact your administrator.";
            ReturnUrl = returnUrl ?? "/";
            ShowGriffinButton = false;
            ShowGriffinUnavailableMessage = true;
            await OnGetAsync(returnUrl: returnUrl);
            return Page();
        }

        LogGriffinUrlValidationHeader(_logger);
        LogGriffinUrlIsAbsolute(_logger);
        LogGriffinUrlScheme(_logger, authUri.Scheme);
        LogGriffinUrlHost(_logger, authUri.Host);
        LogGriffinUrlPath(_logger, authUri.AbsolutePath);
        LogGriffinUrlQuery(_logger, authUri.Query.Length > 100 ? authUri.Query.Substring(0, 100) + "..." : authUri.Query);
        LogGriffinRedirecting(_logger);
        LogGriffinDebugFooter(_logger);

        // Redirect to Griffin
        return Redirect(authUrl);
    }

    /// <summary>
    /// Maps legacy UserRole + JobType to RoleTemplate key for login-time backfill.
    /// Delegates to centralized RoleTemplateMapper to ensure consistency across codebase.
    /// </summary>
    private static string MapUserRoleToRoleTemplateKey(UserRole role, string? jobTypeName)
        => Helpers.RoleTemplateMapper.MapUserRoleToRoleTemplateKey(role, jobTypeName);

    /// <summary>
    /// Re-seeds the <c>.AspNetCore.Culture</c> cookie (+ the <c>.culture_explicit</c> marker)
    /// from a stored <c>AppUser.PreferredLanguage</c> value (#10). Called right after sign-in on
    /// both auth paths — from <see cref="OnPostAsync"/> above (local login) and from
    /// <c>GriffinCallback.cshtml.cs</c> (ADFS) — so a fresh/cookieless browser renders in the
    /// user's last-known language on the very next request instead of falling back to the site
    /// default. Also called synchronously from <c>Pages/Api/My/Language.cshtml.cs</c> after a
    /// toggle persists, so the server-set cookie attributes (notably <c>Secure</c>) stay correct
    /// even though the client-side toggle scripts also write the cookie directly.
    ///
    /// Public static and parameterized on <see cref="HttpContext"/> (rather than an instance
    /// method) specifically so it is a plain, directly-testable unit and is callable from the
    /// other page model without instantiating <see cref="LoginModel"/>.
    ///
    /// Writing <c>.culture_explicit</c> alongside the culture cookie is load-bearing:
    /// <c>LegacyCultureCookieResetMiddleware</c> (FF_HEBREW_DEFAULT only) strips an *unmarked*
    /// <c>en-US</c> culture cookie because it cannot distinguish a re-seeded preference from a
    /// stale pre-Hebrew-default artifact. Without the marker, a re-seeded <c>en-US</c> preference
    /// would be wiped again on the very next request. Must be kept in sync with the two
    /// client-side writers: <c>LanguageToggle/Default.cshtml</c> and <c>Login.cshtml</c>'s own
    /// toggle script — all writer sites set both cookies together.
    ///
    /// Validates <paramref name="culture"/> against <see cref="RequestLocalizationSetup.SupportedCultures"/>
    /// (not just non-empty) because <c>PreferredLanguage</c> is a loosely-typed persisted string;
    /// <c>new RequestCulture(culture)</c> throws <see cref="CultureNotFoundException"/> for
    /// anything else, which would otherwise fail sign-in outright for a user with a stale or
    /// corrupted value.
    /// </summary>
    public static void ReseedCultureCookie(HttpContext httpContext, string? culture)
    {
        if (string.IsNullOrEmpty(culture) || !RequestLocalizationSetup.SupportedCultures.Contains(culture))
            return;

        httpContext.Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
            new CookieOptions
            {
                Path = "/",
                Expires = DateTimeOffset.UtcNow.AddYears(1),
                HttpOnly = false, // localization-api.js + both JS toggles read this cookie directly
                SameSite = SameSiteMode.Lax,
                Secure = httpContext.Request.IsHttps
            });

        // Dual-write marker — see remarks above. Matches the client-side toggles' own
        // ".culture_explicit=v2" value; any non-empty value satisfies
        // LegacyCultureCookieResetMiddleware's branch-1 check, but "v2" keeps all writer sites
        // byte-identical.
        httpContext.Response.Cookies.Append(".culture_explicit", "v2", new CookieOptions
        {
            Path = "/",
            Expires = DateTimeOffset.UtcNow.AddYears(1),
            SameSite = SameSiteMode.Lax
        });
    }
}
