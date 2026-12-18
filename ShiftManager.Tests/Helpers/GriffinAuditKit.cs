using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.DTOs;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Auth;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Plan 11 B1: the real <see cref="GriffinCallbackModel"/> (the ADFS sign-in callback) over <see cref="PageAuditKit"/> with a mocked
/// <see cref="IGriffinService"/>, so the audit rows an ADFS sign-in leaves can be read. The Griffin service is a configurable double (its
/// token exchange, authentication and claims calls answer what a test sets); the system audit writer is a fake that, like the real one,
/// IGNORES <see cref="AuditEntry.CompanyId"/> and files the row under the lowest desk. Both kinds of row land in
/// <see cref="Audit"/> in call order. The sentinels are values that must never appear in any field of any row.
/// </summary>
internal sealed class GriffinAuditKit : IDisposable
{
    /// <summary>The inbound hashed token (what Griffin puts in the callback URL). Letters, digits and dashes only, so it passes the shape gate.</summary>
    public const string SentinelToken = "SENTINEL-griffin-token-6c2f9a";

    /// <summary>The JWT the token exchange returns.</summary>
    public const string SentinelJwt = "SENTINEL-griffin-jwt-1d8e47.payload.signature";

    /// <summary>The e-mail address of the ADFS identity.</summary>
    public const string SentinelEmail = "sentinel@adfs.test";

    /// <summary>A value carried by an ADFS claim.</summary>
    public const string SentinelClaim = "SENTINEL-claim-b94a5e";

    /// <summary>The caller's address in every test.</summary>
    public const string Ip = "10.0.0.5";

    private readonly RateLimitingService _rateLimiting = new(Microsoft.Extensions.Logging.Abstractions.NullLogger<RateLimitingService>.Instance);

    public GriffinAuditKit()
    {
        Kit = new PageAuditKit();
        Kit.Use<ISystemAuditWriter>(new LowestDeskWriter(Kit));
        // The real limiter (one per kit, so one per test): the kit's loose double would answer "not allowed" to every call.
        Kit.Use<IRateLimitingService>(_rateLimiting);
        Config(enabled: true);
        Griffin.Setup(g => g.ExchangeTokenAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(GriffinApiResult<string>.Ok(SentinelJwt));
    }

    public PageAuditKit Kit { get; }

    public AuditRecorder Audit => Kit.Audit;

    public Mock<IGriffinService> Griffin => Kit.Double<IGriffinService>();

    public Mock<IFeatureFlagService> Flags => Kit.Double<IFeatureFlagService>();

    public Mock<IGriffinAuthDiagnostics> Diagnostics => Kit.Double<IGriffinAuthDiagnostics>();

    public void Dispose()
    {
        _rateLimiting.Dispose();
        Kit.Dispose();
    }

    /// <summary>Griffin is switched on (or off) for the desk.</summary>
    public void Config(bool enabled)
        => Kit.Double<IGriffinConfigService>().Setup(c => c.GetGriffinConfigAsync())
            .ReturnsAsync(new GriffinConfig { Enabled = enabled, BaseUrl = "http://griffin.test", TimeoutSeconds = 30 });

    /// <summary>The "allow new accounts through ADFS" flag.</summary>
    public void AllowSignups(bool allowed)
        => Flags.Setup(f => f.IsEnabledAsync(FeatureFlagSeed.Flags.AllowUsersCreationViaAdfs, It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(allowed);

    /// <summary>A person in the database (desk <paramref name="companyId"/>), as the ADFS identity maps to.</summary>
    public AppUser AddUser(int id, string displayName, int companyId = 1, bool active = true)
    {
        var user = Kit.AddUser(id, displayName, companyId);
        if (!active)
        {
            Kit.Db.Users.Where(u => u.Id == id).ExecuteUpdate(s => s.SetProperty(u => u.IsActive, false));
            Kit.Db.ChangeTracker.Clear();
        }
        return user;
    }

    /// <summary>The claims principal the service builds for an ADFS sign-in that works.</summary>
    public static ClaimsPrincipal PrincipalOf(int userId, string displayName, int? deskClaim)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, displayName),
            new(ClaimTypes.Email, SentinelEmail),
            new(ClaimTypes.Role, "Employee"),
            new("GriffinClaim", SentinelClaim)
        };
        if (deskClaim is { } desk)
            claims.Add(new Claim("CompanyId", desk.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "griffin"));
    }

    /// <summary>The ADFS identity's claims, as the claims cache holds them after a token was validated.</summary>
    public static GriffinClaimsDto ClaimsOf(string email = SentinelEmail)
        => new() { EmailAddress = email, UniqueID = SentinelClaim, DisplayName = SentinelClaim, GivenName = SentinelClaim, Surname = SentinelClaim };

    /// <summary>The service signs the person in.</summary>
    public void AuthenticationSucceeds(ClaimsPrincipal principal)
        => Griffin.Setup(g => g.AuthenticateUserAsync(It.IsAny<string>(), It.IsAny<GriffinConfig>(), It.IsAny<string>()))
            .ReturnsAsync(GriffinApiResult<ClaimsPrincipal>.Ok(principal));

    /// <summary>The service refuses with <paramref name="code"/> (and the validated claims are in the cache, as in production).</summary>
    public void AuthenticationFails(GriffinErrorCode code, GriffinStage stage = GriffinStage.UserLookup, string? claimsEmail = SentinelEmail)
    {
        Griffin.Setup(g => g.AuthenticateUserAsync(It.IsAny<string>(), It.IsAny<GriffinConfig>(), It.IsAny<string>()))
            .ReturnsAsync(GriffinApiResult<ClaimsPrincipal>.Fail(new GriffinApiError(stage, code, $"refused for {SentinelEmail} with {SentinelClaim}")));
        ClaimsAreCached(claimsEmail);
    }

    /// <summary>The service throws while authenticating.</summary>
    public void AuthenticationThrows(Exception exception)
    {
        Griffin.Setup(g => g.AuthenticateUserAsync(It.IsAny<string>(), It.IsAny<GriffinConfig>(), It.IsAny<string>())).ThrowsAsync(exception);
        ClaimsAreCached(SentinelEmail);
    }

    /// <summary>The validated claims of the token (what the callback reads to label a failure or to fill the sign-up form).</summary>
    public void ClaimsAreCached(string? email)
        => Griffin.Setup(g => g.ValidateAndGetClaimsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(email is null
                ? GriffinApiResult<GriffinClaimsDto>.Fail(new GriffinApiError(GriffinStage.TokenValidation, GriffinErrorCode.HttpUnauthorized, "no claims"))
                : GriffinApiResult<GriffinClaimsDto>.Ok(ClaimsOf(email)));

    /// <summary>The callback page, anonymous (nobody is signed in yet), called from <see cref="Ip"/>.</summary>
    public GriffinCallbackModel NewPage(string ip = Ip)
    {
        var http = Kit.Http(new ClaimsPrincipal(new ClaimsIdentity()));
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        var page = ActivatorUtilities.CreateInstance<GriffinCallbackModel>(Kit.Provider);
        page.PageContext = new PageContext { HttpContext = http };
        page.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return page;
    }

    /// <summary>The system audit writer as the real one behaves: the row goes under the lowest desk, whatever desk the entry names.</summary>
    private sealed class LowestDeskWriter : ISystemAuditWriter
    {
        private readonly PageAuditKit _kit;

        public LowestDeskWriter(PageAuditKit kit) => _kit = kit;

        public Task<bool> WriteAsync(AuditEntry entry, CancellationToken ct = default)
        {
            var desk = _kit.Db.Companies.AsNoTracking().OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefault();
            if (desk is null)
                return Task.FromResult(false);
            _kit.Audit.Entries.Add(new RecordedAudit(entry.Action, entry.EntityType, entry.EntityId, entry.Description, entry.Details,
                entry.SubjectUserId, desk, null));
            return Task.FromResult(true);
        }
    }
}
