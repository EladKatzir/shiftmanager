using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Auth;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-25a: the real <see cref="LoginModel"/> and <see cref="LogoutModel"/> over SQLite with every collaborator a double (the
/// authentication service accepts the sign-in, the rate limiter allows, the e-mail check passes), so the audit rows the sign-in flow
/// writes can be read. Desk 1 and desk 2 exist; users are added with a real password hash.
/// </summary>
internal sealed class LoginAuditKit : IDisposable
{
    /// <summary>A throw-away test password for the rows' accounts; it is never a real credential.</summary>
    public const string RightPassword = "Pt25a-right-pw-31c7";

    /// <summary>A typed password that must never appear in any audit row (the secret-leak tests search every field for it).</summary>
    public const string SentinelPassword = "SENTINEL-pw-7f3a9c-never-log";

    private readonly SqliteConnection _connection;

    public LoginAuditKit()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        SchemaTemplate.EnsureCreated(Db);
        Db.Companies.Add(new Company { Id = 1, Name = "DeskOne", DisplayName = "Desk One", Slug = "desk-one" });
        Db.Companies.Add(new Company { Id = 2, Name = "DeskTwo", DisplayName = "Desk Two", Slug = "desk-two" });
        Db.SaveChanges();
    }

    public AppDbContext Db { get; }

    public AuditRecorder Audit { get; } = new();

    public Mock<IAuthenticationService> Authentication { get; } = new();

    public int AddUser(string email, string displayName, int companyId = 1, string password = RightPassword, int failedAttempts = 0, DateTime? lockoutEnd = null)
    {
        var (hash, salt) = PasswordHasher.CreateHash(password);
        var user = new AppUser
        {
            Email = email, DisplayName = displayName, CompanyId = companyId, IsActive = true, Role = UserRole.Employee,
            PasswordHash = hash, PasswordSalt = salt, FailedLoginAttempts = failedAttempts, LockoutEnd = lockoutEnd, HasCompletedOnboarding = true
        };
        Db.Users.Add(user);
        Db.SaveChanges();
        return user.Id;
    }

    public LoginModel NewLogin(string email, string password, IAuditLogService? audit = null, bool rateAllowed = true, string ip = "203.0.113.7")
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(key => new LocalizedString(key, key));
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((key, _) => new LocalizedString(key, key));
        var rateLimiting = new Mock<IRateLimitingService>();
        rateLimiting.Setup(r => r.IsAllowed(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>())).Returns(rateAllowed);
        var validation = new Mock<IValidationService>();
        validation.Setup(v => v.ValidateEmail(It.IsAny<string?>())).Returns(ValidationVerdict.Valid);
        var memberships = new Mock<ICompanyMembershipService>();
        memberships.Setup(m => m.GetMembershipsAsync(It.IsAny<int>())).ReturnsAsync(new List<CompanyMembership>());

        var model = new LoginModel(
            Db, NullLogger<LoginModel>.Instance, localizer.Object, rateLimiting.Object, validation.Object,
            Mock.Of<IGriffinConfigService>(), Mock.Of<IGriffinService>(), Mock.Of<IFeatureFlagService>(), Mock.Of<IHierarchyService>(),
            Mock.Of<IGrantService>(), Mock.Of<IRoleService>(), memberships.Object, audit ?? Audit.Object)
        {
            Email = email,
            Password = password
        };
        model.PageContext = new PageContext(new ActionContext(Http(ip), new RouteData(), new PageActionDescriptor()));
        return model;
    }

    public LogoutModel NewLogout(ClaimsPrincipal? principal)
    {
        var model = new LogoutModel(new MemoryCache(new MemoryCacheOptions()), NullLogger<LogoutModel>.Instance, Audit.Object);
        var http = Http("203.0.113.7");
        if (principal != null)
            http.User = principal;
        model.PageContext = new PageContext(new ActionContext(http, new RouteData(), new PageActionDescriptor()));
        return model;
    }

    public DefaultHttpContext Http(string ip)
    {
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(Authentication.Object).BuildServiceProvider()
        };
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        return http;
    }

    public static ClaimsPrincipal SignedIn(int userId, string displayName) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        new Claim(ClaimTypes.Name, displayName)
    }, "pt25a-test"));

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }
}
