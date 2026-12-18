using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-25b: builds any Razor page model or API controller over a real SQLite database (EnsureCreated, foreign keys off) with the
/// recording audit double, and a service provider that hands every INTERFACE the class asks for a loose Moq double (so a page whose
/// constructor takes eight services needs no hand-written wiring). Register a real or configured service with <see cref="Use{T}"/>
/// before building. The signed-in person is a claims principal (NameIdentifier, CompanyId, and for API calls UserId / ApiKeyId).
/// </summary>
internal sealed class PageAuditKit : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Dictionary<Type, object> _registered = new();
    private readonly Dictionary<Type, object> _doubles = new();

    public PageAuditKit()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        SchemaTemplate.EnsureCreated(Db);
        Db.Companies.AddRange(
            new Company { Id = 1, Name = "DeskOne", DisplayName = "Desk One", Slug = "desk-one", MoleculeId = 5 },
            new Company { Id = 2, Name = "DeskTwo", DisplayName = "Desk Two", Slug = "desk-two" });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
        Provider = new FallbackProvider(this);
    }

    public AppDbContext Db { get; }

    public AuditRecorder Audit { get; } = new();

    public IServiceProvider Provider { get; }

    /// <summary>Registers the instance every constructor parameter of type <typeparamref name="T"/> receives.</summary>
    public PageAuditKit Use<T>(T instance) where T : class
    {
        _registered[typeof(T)] = instance;
        return this;
    }

    /// <summary>The loose double the kit hands out for an interface (configure it with <c>Mock.Get</c>).</summary>
    public Mock<T> Double<T>() where T : class
    {
        if (!_doubles.TryGetValue(typeof(T), out var existing))
            _doubles[typeof(T)] = existing = new Mock<T>();
        return (Mock<T>)existing;
    }

    public AppUser AddUser(int id, string displayName, int companyId = 1, UserRole role = UserRole.Employee)
    {
        var user = new AppUser
        {
            Id = id, Email = $"u{id}@pt25b.test", DisplayName = displayName, CompanyId = companyId, IsActive = true, Role = role
        };
        Db.Users.Add(user);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
        return user;
    }

    /// <summary>One shift (type, instance, one slot held by <paramref name="userId"/>) of desk 1; returns (instance id, assignment id).</summary>
    public (int InstanceId, int AssignmentId) AddShift(DateOnly date, int? userId, string key = "MORNING")
    {
        var type = new ShiftType { Scope = ShiftScope.Molecule, MoleculeId = 5, Key = key, Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0) };
        Db.ShiftTypes.Add(type);
        Db.SaveChanges();
        var instance = new ShiftInstance { CompanyId = 1, ShiftTypeId = type.Id, WorkDate = date, Name = "x", StaffingRequired = 1 };
        Db.ShiftInstances.Add(instance);
        Db.SaveChanges();
        var slot = new ShiftAssignment { CompanyId = 1, ShiftInstanceId = instance.Id, UserId = userId };
        Db.ShiftAssignments.Add(slot);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
        return (instance.Id, slot.Id);
    }

    public static ClaimsPrincipal Principal(int userId, int companyId = 1, params Claim[] extra)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("CompanyId", companyId.ToString(System.Globalization.CultureInfo.InvariantCulture))
        };
        claims.AddRange(extra);
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "pt25b-test"));
    }

    public HttpContext Http(ClaimsPrincipal user)
        => new DefaultHttpContext { User = user, RequestServices = Provider };

    /// <summary>The page model <typeparamref name="T"/> built by constructor injection, signed in as <paramref name="actorId"/>.</summary>
    public T Page<T>(int actorId, int companyId = 1, params object[] extra) where T : PageModel
    {
        var http = Http(Principal(actorId, companyId));
        var page = ActivatorUtilities.CreateInstance<T>(Provider, extra);
        page.PageContext = new PageContext { HttpContext = http };
        page.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return page;
    }

    /// <summary>The API controller <typeparamref name="T"/> built by constructor injection, authenticated like an API key.</summary>
    public T Controller<T>(int ownerUserId, int apiKeyId = 77, int companyId = 1, params object[] extra) where T : ControllerBase
    {
        var http = Http(Principal(ownerUserId, companyId,
            new Claim("UserId", ownerUserId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim("ApiKeyId", apiKeyId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim("AuthenticationType", "ApiKey")));
        var controller = ActivatorUtilities.CreateInstance<T>(Provider, extra);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }

    private sealed class FallbackProvider : IServiceProvider
    {
        private readonly PageAuditKit _kit;

        public FallbackProvider(PageAuditKit kit) => _kit = kit;

        public object? GetService(Type type)
        {
            if (_kit._registered.TryGetValue(type, out var registered))
                return registered;
            if (type == typeof(AppDbContext))
                return _kit.Db;
            if (type == typeof(IAuditLogService))
                return _kit.Audit.Object;
            if (type == typeof(IStringLocalizer<SharedResources>))
                return Localizer();
            if (type == typeof(IConcurrencyService))
                return PassThrough();
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ILogger<>))
                return typeof(NullLogger<>).MakeGenericType(type.GetGenericArguments()).GetField("Instance")!.GetValue(null);
            if (type.IsInterface && !type.IsGenericTypeDefinition)
            {
                if (!_kit._doubles.TryGetValue(type, out var mock))
                    _kit._doubles[type] = mock = Activator.CreateInstance(typeof(Mock<>).MakeGenericType(type))!;
                return ((Mock)mock).Object;
            }
            return null;
        }

        private static IStringLocalizer<SharedResources> Localizer()
        {
            var localizer = new Mock<IStringLocalizer<SharedResources>>();
            localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
            localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
            return localizer.Object;
        }

        private static IConcurrencyService PassThrough()
        {
            var concurrency = new Mock<IConcurrencyService>();
            concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
                .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
            return concurrency.Object;
        }
    }
}
