using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Security.Claims;

namespace ShiftManager.Pages.Admin.Organization.Grants;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires Grant:AssignGrants policy;
// grant assignment needs cross-company hierarchy references for scope selection
[Authorize(Policy = "Grant:AssignGrants")]
public class AssignModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly ILogger<AssignModel> _logger;
    private readonly IJobTypeService _jobTypeService;
    private readonly IAuditLogService _auditLogService;
    private readonly INotificationService _notificationService;
    private readonly IGrantService _grantService;

    public AssignModel(
        IStringLocalizer<SharedResources> localizer,
        AppDbContext db,
        ILogger<AssignModel> logger,
        IJobTypeService jobTypeService,
        IAuditLogService auditLogService,
        INotificationService notificationService,
        IGrantService grantService) : base(localizer)
    {
        _db = db;
        _logger = logger;
        _jobTypeService = jobTypeService;
        _auditLogService = auditLogService;
        _notificationService = notificationService;
        _grantService = grantService;
    }

    public record UserOption(int Id, string DisplayName, string Email);
    public record GrantTypeOption(int Id, string Key, string NameKey, Models.Support.GrantCategory Category, string? DescriptionKey);
    public record ScopeOption(int Id, string Name, string Type);

    public List<UserOption> AvailableUsers { get; set; } = new();
    public List<GrantTypeOption> AvailableGrantTypes { get; set; } = new();
    public List<ScopeOption> AvailableProjects { get; set; } = new();
    public List<ScopeOption> AvailableAreas { get; set; } = new();
    public List<ScopeOption> AvailableMolecules { get; set; } = new();
    public List<ScopeOption> AvailableCompanies { get; set; } = new();
    public List<ScopeOption> AvailableDepartments { get; set; } = new();
    public List<ScopeOption> AvailableJobTypes { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public int? UserId { get; set; }

    [BindProperty]
    public int SelectedUserId { get; set; }

    [BindProperty]
    public int SelectedGrantTypeId { get; set; }

    [BindProperty]
    public int? ScopeProjectId { get; set; }

    [BindProperty]
    public int? ScopeAreaId { get; set; }

    [BindProperty]
    public int? ScopeMoleculeId { get; set; }

    [BindProperty]
    public int? ScopeCompanyId { get; set; }

    [BindProperty]
    public int? ScopeDepartmentId { get; set; }

    [BindProperty]
    public int? ScopeJobTypeId { get; set; }

    [BindProperty]
    public bool CanOwn { get; set; } = true;

    [BindProperty]
    public bool CanGive { get; set; }

    [BindProperty]
    public string? Notes { get; set; }

    public string? SelectedUserName { get; set; }

    public async Task OnGetAsync()
    {

        await LoadDropdownOptionsAsync();

        if (UserId.HasValue)
        {
            SelectedUserId = UserId.Value;
            var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == UserId.Value);
            if (user != null)
            {
                SelectedUserName = user.DisplayName;
            }
        }
    }

    /// <summary>A refusal the user can SEE: this page never renders <c>Error</c> itself, so it also goes to TempData, which the layout turns into a FeedbackModal.</summary>
    private void Fail(string? message)
    {
        Error = message;
        TempData["ErrorMessage"] = message;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (SelectedUserId <= 0)
        {
            Fail(_localizer["Error_UserRequired"]);
            await LoadDropdownOptionsAsync();
            return Page();
        }

        if (SelectedGrantTypeId <= 0)
        {
            Fail(_localizer["Error_GrantTypeRequired"]);
            await LoadDropdownOptionsAsync();
            return Page();
        }

        // Verify user exists
        var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == SelectedUserId);
        if (user == null)
        {
            Fail(_localizer["Error_UserNotFound"]);
            await LoadDropdownOptionsAsync();
            return Page();
        }

        // Verify grant type exists
        var grantType = await _db.GrantTypes.FindAsync(SelectedGrantTypeId);
        if (grantType == null)
        {
            Fail(_localizer["Error_GrantTypeNotFound"]);
            await LoadDropdownOptionsAsync();
            return Page();
        }

        // "You cannot give away more than you hold." AdminAccess stays unrestricted; anyone else must
        // hold this grant type themselves. Holding AssignGrants used to be enough to grant yourself
        // AdminAccess. Scope/reach rules are unchanged, so in-scope assignments still work.
        var actorIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        int.TryParse(actorIdClaim, out var actorUserId);
        if (!await _grantService.HasGrantAsync(actorUserId, "AdminAccess")
            && !await _grantService.HasGrantAsync(actorUserId, grantType.Key))
        {
            _logger.LogWarning("SECURITY: User {ActorId} attempted to grant '{GrantKey}' which they do not hold", actorUserId, grantType.Key);
            Fail(_localizer["Error_CannotGrantWhatYouDoNotHold"]);
            await LoadDropdownOptionsAsync();
            return Page();
        }

        // Scope: the requested scope must lie inside the scope of one of the actor's own rows of this grant (AdminAccess
        // excepted). The check above only proves the grant TYPE is held somewhere. In-reach assignments are unchanged.
        var requestedScope = new GrantScope(ProjectId: ScopeProjectId, AreaId: ScopeAreaId, MoleculeId: ScopeMoleculeId,
            DepartmentId: ScopeDepartmentId, CompanyId: ScopeCompanyId, JobTypeId: ScopeJobTypeId);
        if (!await _grantService.CanAssignAtScopeAsync(actorUserId, grantType.Key, requestedScope, targetUserId: SelectedUserId))
        {
            _logger.LogWarning("SECURITY: User {ActorId} attempted to grant '{GrantKey}' outside the scope they hold it in", actorUserId, grantType.Key);
            Fail(_localizer["Error_GrantScopeOutsideYourReach"]);
            await LoadDropdownOptionsAsync();
            return Page();
        }
        if (CanGive && !await _grantService.CanAssignAtScopeAsync(actorUserId, grantType.Key, requestedScope, requireCanGive: true, targetUserId: SelectedUserId))
        {
            _logger.LogWarning("SECURITY: User {ActorId} attempted to let '{GrantKey}' be passed on without being allowed to pass it on", actorUserId, grantType.Key);
            Fail(_localizer["Error_CannotGrantRightToGive"]);
            await LoadDropdownOptionsAsync();
            return Page();
        }

        // Check if grant already exists
        var existingGrant = await _db.Grants
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(g =>
                g.UserId == SelectedUserId &&
                g.GrantTypeId == SelectedGrantTypeId &&
                g.ProjectId == ScopeProjectId &&
                g.AreaId == ScopeAreaId &&
                g.MoleculeId == ScopeMoleculeId &&
                g.CompanyId == ScopeCompanyId &&
                g.DepartmentId == ScopeDepartmentId &&
                g.JobTypeId == ScopeJobTypeId);

        if (existingGrant != null)
        {
            Fail(_localizer["Error_GrantAlreadyExists"]);
            await LoadDropdownOptionsAsync();
            return Page();
        }

        // Get current user ID for audit
        var currentUserIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        int.TryParse(currentUserIdClaim, out var currentUserId);

        var grant = new Grant
        {
            UserId = SelectedUserId,
            GrantTypeId = SelectedGrantTypeId,
            ProjectId = ScopeProjectId,
            AreaId = ScopeAreaId,
            MoleculeId = ScopeMoleculeId,
            CompanyId = ScopeCompanyId,
            DepartmentId = ScopeDepartmentId,
            JobTypeId = ScopeJobTypeId,
            CanOwn = CanOwn,
            CanGive = CanGive,
            GrantedByUserId = currentUserId > 0 ? currentUserId : null,
            GrantedAt = DateTime.UtcNow,
            Notes = Notes,
            IsAutoGrant = false
        };

        _db.Grants.Add(grant);
        await _db.SaveChangesAsync();

        _logger.LogInformation("Assigned grant {GrantType} to user {UserId} by {GrantedBy}",
            grantType.Key, SelectedUserId, currentUserId);

        await _auditLogService.LogAsync("GrantAssigned", "Grant", grant.Id,
            $"Assigned grant '{grantType.Key}' to user '{user.DisplayName}' (UserId={SelectedUserId})");

        // Notify the affected user of their new permission grant (impactful account change).
        await _notificationService.NotifyAsync(SelectedUserId, NotificationType.GrantChanged,
            ShiftManager.Services.Notifications.NotificationCategory.Account,
            _localizer["Notif_GrantChangedTitle"].Value, _localizer["Notif_GrantChangedMessage"].Value,
            personallyActionable: true);

        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_GrantAssigned"],
            _localizer[grantType.NameKey], user.DisplayName);

        return RedirectToPage("Index", new { ViewMode = "grants", FilterUserId = SelectedUserId });
    }

    private async Task LoadDropdownOptionsAsync()
    {
        AvailableUsers = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.IsActive)
            .OrderBy(u => u.DisplayName)
            .Select(u => new UserOption(u.Id, u.DisplayName, u.Email))
            .ToListAsync();

        AvailableGrantTypes = await _db.GrantTypes
            .IgnoreQueryFilters()
            .Where(gt => gt.IsActive)
            .OrderBy(gt => gt.Category).ThenBy(gt => gt.Key)
            .Select(gt => new GrantTypeOption(gt.Id, gt.Key, gt.NameKey, gt.Category, gt.DescriptionKey))
            .ToListAsync();

        AvailableProjects = await _db.Projects
            .IgnoreQueryFilters()
            .Where(p => p.IsActive)
            .OrderBy(p => p.Name)
            .Select(p => new ScopeOption(p.Id, p.DisplayName, "Project"))
            .ToListAsync();

        AvailableAreas = await _db.Areas
            .IgnoreQueryFilters()
            .Where(a => a.IsActive)
            .Include(a => a.Project)
            .OrderBy(a => a.Project.Name).ThenBy(a => a.Name)
            .Select(a => new ScopeOption(a.Id, $"{a.Project.DisplayName} / {a.DisplayName}", "Area"))
            .ToListAsync();

        AvailableMolecules = await _db.Molecules
            .IgnoreQueryFilters()
            .Where(m => m.IsActive)
            .Include(m => m.Area)
            .OrderBy(m => m.Area.Name).ThenBy(m => m.Name)
            .Select(m => new ScopeOption(m.Id, $"{m.Area.DisplayName} / {m.DisplayName}", "Molecule"))
            .ToListAsync();

        AvailableCompanies = (await _db.Companies
            .IgnoreQueryFilters()
            .Select(c => new { c.Id, c.Name, c.DisplayName, c.NameHe })
            .ToListAsync())
            .Select(c => new ScopeOption(c.Id, Company.ResolveLocalizedName(c.Name, c.DisplayName, c.NameHe), "Company"))
            .OrderBy(c => c.Name, StringComparer.Create(System.Globalization.CultureInfo.CurrentUICulture, ignoreCase: true))
            .ToList();

        AvailableDepartments = await _db.Departments
            .IgnoreQueryFilters()
            .Where(d => d.IsActive)
            .Include(d => d.Molecule)
            .OrderBy(d => d.Molecule.Name).ThenBy(d => d.Name)
            .Select(d => new ScopeOption(d.Id, $"{d.Molecule.DisplayName} / {d.DisplayName}", "Department"))
            .ToListAsync();

        var activeJobTypes = await _jobTypeService.GetAllJobTypesAsync();
        AvailableJobTypes = activeJobTypes
            .Select(jt => new ScopeOption(jt.Id, $"{jt.Area?.DisplayName ?? ""} / {jt.DisplayName}", "JobType"))
            .ToList();
    }
}
