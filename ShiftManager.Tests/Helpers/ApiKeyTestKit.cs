using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Middleware;
using ShiftManager.Models;
using ShiftManager.Models.Api;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Harness for the P0-08 API-key tests (hash-only keys revealed once to their owner).
///
/// A real SQLite database FILE in WAL mode — the production journal mode — with foreign keys enforced (EF's
/// default), so ON DELETE SET NULL / RESTRICT behave as in production. Every operation runs on its own
/// <see cref="AppDbContext"/> and connection, like one HTTP request: the reveal and regenerate paths are conditional
/// <c>ExecuteUpdate</c>s that bypass the change tracker, so sharing one context between "requests" would read stale
/// tracked entities that production never sees. Parallel operations use separate connections, so SQLite's own
/// locking decides races exactly as in production.
/// </summary>
internal sealed class ApiKeyTestDb : IDisposable
{
    public const int CompanyId = 1;
    public const int OtherCompanyId = 2;
    public const int OwnerId = 10;          // requests keys -> the owner
    public const int ApproverId = 20;       // the admin who approves them
    public const int OtherUserId = 30;      // same company, no relation to the keys
    public const int AdminId = 40;          // a second admin (security regenerate, deletions, transfers)
    public const int OtherCompanyUserId = 50;

    /// <summary>Scopes every test key gets; <see cref="AuthenticateAsync"/> calls a chore endpoint by default.</summary>
    public const string Scopes = "chore:read,chore:write";

    private ApiKeyTestDb(string directory)
    {
        Directory = directory;
        DatabasePath = Path.Combine(directory, "app.db");
        ConnectionString = new SqliteConnectionStringBuilder { DataSource = DatabasePath }.ToString();
    }

    public string Directory { get; }
    public string DatabasePath { get; }
    public string ConnectionString { get; }

    public static async Task<ApiKeyTestDb> CreateAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ShiftManager.Tests", "p008-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        var db = new ApiKeyTestDb(dir);

        await using var ctx = db.CreateContext();
        await ctx.Database.EnsureCreatedAsync();
        await ctx.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

        var project = new Project { Name = "P", DisplayName = "P" };
        ctx.Projects.Add(project);
        await ctx.SaveChangesAsync();
        var area = new Area { ProjectId = project.Id, Name = "A", DisplayName = "A" };
        ctx.Areas.Add(area);
        await ctx.SaveChangesAsync();
        var molecule = new Molecule { AreaId = area.Id, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce };
        ctx.Molecules.Add(molecule);
        await ctx.SaveChangesAsync();
        ctx.Companies.AddRange(
            new Company { Id = CompanyId, MoleculeId = molecule.Id, Name = "C1", DisplayName = "C1" },
            new Company { Id = OtherCompanyId, MoleculeId = molecule.Id, Name = "C2", DisplayName = "C2" });
        ctx.Users.AddRange(
            User(OwnerId, "owner", CompanyId),
            User(ApproverId, "approver", CompanyId, UserRole.Manager),
            User(OtherUserId, "other", CompanyId),
            User(AdminId, "admin", CompanyId, UserRole.Owner),
            User(OtherCompanyUserId, "elsewhere", OtherCompanyId));
        await ctx.SaveChangesAsync();
        return db;
    }

    private static AppUser User(int id, string name, int companyId, UserRole role = UserRole.Employee) => new()
    {
        Id = id,
        Email = name + "@test.local",
        DisplayName = name,
        CompanyId = companyId,
        IsActive = true,
        Role = role,
    };

    public AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(ConnectionString).Options);

    public static ApiKeyService NewService(AppDbContext ctx, int tenantCompanyId = CompanyId)
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(tenantCompanyId);
        return new ApiKeyService(ctx, Mock.Of<IAuditLogService>(), tenant.Object, NullLogger<ApiKeyService>.Instance);
    }

    /// <summary>Runs one service call on its own context — one "request".</summary>
    public async Task<T> WithServiceAsync<T>(Func<ApiKeyService, Task<T>> call, int tenantCompanyId = CompanyId)
    {
        await using var ctx = CreateContext();
        return await call(NewService(ctx, tenantCompanyId));
    }

    /// <summary>Requests a key as <paramref name="ownerId"/> and approves it as <paramref name="approverId"/>.</summary>
    public async Task<int> CreateApprovedKeyAsync(int ownerId = OwnerId, int approverId = ApproverId, string? name = null)
    {
        name ??= "key-" + Guid.NewGuid().ToString("N")[..8];
        var (request, error) = await WithServiceAsync(s => s.RequestApiKeyAsync(CompanyId, ownerId, name, "integration", Scopes));
        if (error != null) throw new InvalidOperationException(error);
        var (approved, approveError) = await WithServiceAsync(s => s.ApproveRequestAsync(request!.Id, approverId));
        if (approveError != null) throw new InvalidOperationException(approveError);
        return approved!.GeneratedApiKeyId!.Value;
    }

    public Task<(string? apiKey, string? error)> RevealAsync(int keyId, int userId) =>
        WithServiceAsync(s => s.RevealApiKeyAsync(keyId, userId));

    public Task<(bool ok, string? error)> RegenerateAsync(int keyId, int userId, bool callerIsAdmin = false) =>
        WithServiceAsync(s => s.RegenerateApiKeyAsync(keyId, userId, callerIsAdmin));

    /// <summary>The stored row, read with raw SQL so the obsolete PlainTextKey column is checked without being mapped.</summary>
    public async Task<StoredKey?> ReadKeyAsync(int keyId)
    {
        await using var conn = new SqliteConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT \"CreatedBy\", \"ApprovedByUserId\", \"RevealedAt\", \"KeyHash\", \"IsActive\", \"PlainTextKey\" " +
                          "FROM \"ApiKeys\" WHERE \"Id\" = $id;";
        cmd.Parameters.AddWithValue("$id", keyId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new StoredKey(
            r.GetInt32(0),
            r.IsDBNull(1) ? null : r.GetInt32(1),
            r.IsDBNull(2) ? null : r.GetString(2),
            r.GetString(3),
            r.GetInt64(4) != 0,
            r.IsDBNull(5) ? null : r.GetString(5));
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var conn = new SqliteConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Runs the real <see cref="ApiAuthenticationMiddleware"/> for one REST request on its own context.</summary>
    public async Task<ApiAuthResult> AuthenticateAsync(string? apiKey, string path = "/api/v1/chores", string method = "GET")
    {
        await using var ctx = CreateContext();
        ClaimsPrincipal? forwardedUser = null;
        var middleware = new ApiAuthenticationMiddleware(
            c => { forwardedUser = c.User; return Task.CompletedTask; },
            NullLogger<ApiAuthenticationMiddleware>.Instance,
            new NoopBackgroundQueue());

        var http = new DefaultHttpContext();
        http.Request.Path = path;
        http.Request.Method = method;
        if (apiKey != null) http.Request.Headers["X-API-Key"] = apiKey;
        http.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(http, ctx);

        http.Response.Body.Position = 0;
        var body = await new StreamReader(http.Response.Body).ReadToEndAsync();
        return new ApiAuthResult(http.Response.StatusCode, forwardedUser, body);
    }

    /// <summary>The real hard-delete handler of /Admin/Users, run by <paramref name="actingAdminId"/> (AdminAccess).</summary>
    public async Task<IActionResult> DeleteUserViaAdminPageAsync(int userId, int actingAdminId = AdminId)
    {
        await using var ctx = CreateContext();
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(actingAdminId, "AdminAccess")).ReturnsAsync(true);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));

        var model = new UsersModel(
            localizer.Object, ctx, NullLogger<UsersModel>.Instance,
            Mock.Of<ICompanyContext>(), Mock.Of<IDirectorService>(), Mock.Of<ITraineeService>(),
            Mock.Of<IAuditLogService>(), Mock.Of<IMailService>(), Mock.Of<INotificationService>(),
            grants.Object, Mock.Of<IRoleService>(), Mock.Of<IJobTypeService>(),
            Mock.Of<IConcurrencyService>(), Mock.Of<ITenantResolver>(), Mock.Of<IHierarchyService>(),
            Mock.Of<IUserCompanyTransferService>(), Mock.Of<IShiftCategoryService>(),
            Mock.Of<ICompanyMembershipService>(), new ChoreCategoryService(ctx));

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, actingAdminId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test")),
        };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return await model.OnPostDeleteUserAsync(userId);
    }

    /// <summary>The real company transfer (<see cref="UserCompanyTransferService.MoveUserToCompanyAsync"/>).</summary>
    public async Task<MoveResult> MoveUserAsync(int userId, int destCompanyId, int actingAdminId = AdminId)
    {
        await using var ctx = CreateContext();
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.BuildRoleTemplateScopeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>()))
            .ReturnsAsync(new GrantScope(CompanyId: destCompanyId));
        grants.Setup(g => g.AssignRoleTemplateGrantsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>(), It.IsAny<int?>()))
            .ReturnsAsync(1);
        var concurrency = new Mock<IConcurrencyService>();
        concurrency
            .Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, __) => { await save(); return new ConcurrencySaveResult(true); });
        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.WebRootPath).Returns(Path.Combine(Directory, "wwwroot"));

        var service = new UserCompanyTransferService(ctx, grants.Object, concurrency.Object, Mock.Of<IAuditLogService>(),
            env.Object, NullLogger<UserCompanyTransferService>.Instance);
        return await service.MoveUserToCompanyAsync(userId, destCompanyId, actingAdminId);
    }

    public void Dispose()
    {
        SqliteConnection.ClearPool(new SqliteConnection(ConnectionString));
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // A temp folder another handle still holds is left for the OS temp cleanup; it never affects a result.
        }
    }
}

internal sealed record StoredKey(int CreatedBy, int? ApprovedByUserId, string? RevealedAt, string KeyHash, bool IsActive, string? PlainTextKey);

internal sealed record ApiAuthResult(int StatusCode, ClaimsPrincipal? ForwardedUser, string Body)
{
    /// <summary>True when the middleware let the request through to the endpoint.</summary>
    public bool Authenticated => ForwardedUser?.FindFirst("AuthenticationType")?.Value == "ApiKey";

    public string? UserIdClaim => ForwardedUser?.FindFirst("UserId")?.Value;
}

internal sealed class NoopBackgroundQueue : IBackgroundTaskQueue
{
    public bool Enqueue(BackgroundTask workItem) => true;

    public Task<bool> EnqueueAsync(BackgroundTask workItem, CancellationToken ct = default) => Task.FromResult(true);

    public System.Threading.Channels.ChannelReader<BackgroundTask> Reader =>
        System.Threading.Channels.Channel.CreateUnbounded<BackgroundTask>().Reader;
}

/// <summary>Collects log entries so a test can assert which events were (not) written.</summary>
internal sealed class ListLogger : ILogger
{
    private readonly List<(LogLevel Level, int EventId, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, int EventId, string Message)> Entries
    {
        get { lock (_entries) return _entries.ToList(); }
    }

    public bool Has(int eventId) => Entries.Any(e => e.EventId == eventId);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_entries) _entries.Add((logLevel, eventId.Id, formatter(state, exception)));
    }
}
