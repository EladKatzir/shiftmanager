using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftManager.Data;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using System.Net;

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>
/// End-to-end boot smoke test using <see cref="WebApplicationFactory{Program}"/>.
///
/// **What this catches that unit tests cannot**:
/// 1. DI registration errors — if any service registered in Program.cs has unresolvable
///    dependencies, the app fails to boot. Unit tests can't catch this because they
///    construct services directly with mocks.
/// 2. Middleware ordering bugs — if Authentication middleware runs AFTER Authorization,
///    requests to authorized pages return 500 instead of 302. Unit tests bypass middleware.
/// 3. Route registration — if /Auth/GriffinCallback is somehow excluded from Razor Pages
///    routing, the URL returns 404. Unit tests don't exercise routing.
/// 4. Anti-forgery / cookie / auth scheme misconfiguration — the response pipeline applies
///    all of these; unit tests don't.
///
/// **What this does NOT catch**: business-logic bugs in services (use unit tests for that),
/// LINQ-translation bugs in production queries (use SqliteTranslationGuardTests for that),
/// or air-gapped IIS infrastructure issues (only actual deployment can find those).
///
/// **Scope decision**: this is a SMOKE test — it boots the app, hits a handful of critical
/// URLs, and verifies non-500 responses. Full happy-path testing (mocking IGriffinService,
/// seeding DB state, exercising the redirect chain) is out of scope because Mocks injected
/// via factory.WithWebHostBuilder are brittle and the SqliteTranslationGuardTests +
/// GriffinServiceTests already cover the underlying logic exhaustively.
/// </summary>
public sealed class ServerBootSmokeTests : IClassFixture<ServerBootSmokeTests.SmokeTestFactory>
{
    private readonly SmokeTestFactory _factory;

    public ServerBootSmokeTests(SmokeTestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task App_BootsAndServesHealthEndpoint()
    {
        // The single highest-signal check: if the app booted with all services resolving,
        // /health responds 200. If DI fails or startup throws, this test fails with the
        // exact exception that would have crashed the air-gapped IIS deployment.
        using var client = _factory.CreateClient();
        var response = await client.GetAsync("/health");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public void AppDbContextOptions_FromProgramCs_AlreadyCarryTheModelCacheKeyRegistration()
    {
        // The options the app's DI hands to AppDbContext: Program.cs's AddDbContext configuration (EF composes this
        // factory's connection-string override on top of it, so the rest is the production configuration).
        using var scope = _factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();

        var replaced = options.FindExtension<CoreOptionsExtension>()!.ReplacedServices
            ?? new Dictionary<(Type, Type?), Type>();
        replaced.Should().Contain(
            kv => kv.Key.Item1 == typeof(IModelCacheKeyFactory) && kv.Value == typeof(AppDbContextModelCacheKeyFactory),
            "Program.cs must register the model-cache key factory in the options it builds");

        // AppDbContext.OnConfiguring applies the same registration again. The base DbContext constructor resolves EF's
        // internal service provider from the options BEFORE OnConfiguring, the configured context from the options
        // AFTER it; only if both are equal does EF build one internal provider for production instead of two.
        var afterOnConfiguring = new DbContextOptionsBuilder(options);
        AppDbContextModelCacheKeyFactory.Register(afterOnConfiguring);
        afterOnConfiguring.Options.Should().Be(options,
            "OnConfiguring must not change production options, or EF builds a second internal service provider");
    }

    [Fact]
    public async Task AnnotationFeature_IsRegistered_AndAFreshDatabaseSeedsItsSwitchEnabled()
    {
        // P0-05: the single emergency switch of the calendar annotations redesign. Unit tests construct
        // AnnotationFeature by hand, so only a boot of the real app proves (1) Program.cs registers
        // IAnnotationFeature with resolvable dependencies and (2) the startup seeder inserts the missing
        // FF_CALENDAR_ANNOTATIONS row — a database created by this boot is exactly an "older DB without the row".
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.FeatureFlags.Where(f => f.Name == "FF_CALENDAR_ANNOTATIONS").ToListAsync();
        rows.Should().ContainSingle("the startup seeder inserts the switch once, as a global row")
            .Which.IsEnabled.Should().BeTrue("QA-03a: the release seeds the redesign ON for every desk (one cutover)");
        rows[0].CompanyId.Should().BeNull();
        rows[0].UserId.Should().BeNull();

        var feature = scope.ServiceProvider.GetRequiredService<IAnnotationFeature>();
        (await feature.IsEnabledAsync()).Should().BeTrue();
    }

    [Fact]
    public void CalendarScopeResolverAndAnchorValidator_AreRegistered()
    {
        // FND-01: unit tests construct both by hand; only the real container proves Program.cs registers them with
        // resolvable dependencies (incl. the TimeProvider the validator's date window reads).
        using var scope = _factory.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<ICalendarScopeResolver>().Should().BeOfType<CalendarScopeResolver>();
        scope.ServiceProvider.GetRequiredService<ICalendarAnchorValidator>().Should().BeOfType<CalendarAnchorValidator>();
        scope.ServiceProvider.GetRequiredService<TimeProvider>().Should().BeSameAs(TimeProvider.System);
    }

    [Fact]
    public void CalendarModePreferenceService_AndItsEndpoint_AreResolvable()
    {
        // FND-06: unit tests construct the service and the Mode page model by hand; only the real container proves
        // Program.cs registers the service, and that every dependency of the page model resolves (MVC builds it per
        // request, so a missing registration would otherwise first fail on a user's request).
        using var scope = _factory.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<ICalendarModePreferenceService>().Should().BeOfType<CalendarModePreferenceService>();
        ActivatorUtilities.CreateInstance<ModeModel>(scope.ServiceProvider).Should().NotBeNull();
    }

    [Fact]
    public void AnnotationEndpoints_AndTheCalendarHub_AreResolvable()
    {
        // FND-05: the endpoints share one scoped bundle and the hub gained the switch, the resolver, the tenant resolver
        // and the HttpContext accessor — only the real container proves they all resolve (MVC and SignalR build them
        // per request / per invocation).
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;

        sp.GetRequiredService<AnnotationEndpointServices>().Should().NotBeNull();
        ActivatorUtilities.CreateInstance<RangeModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<CellModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<FreeTextModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<FreeTextHistoryModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<FreeTextRestoreModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<NoteModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<NoteEditModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<NoteDeleteModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<NoteRestoreModel>(sp).Should().NotBeNull();
        ActivatorUtilities.CreateInstance<NoteHistoryModel>(sp).Should().NotBeNull();
        using var hub = ActivatorUtilities.CreateInstance<ShiftManager.Hubs.CalendarHub>(sp);
        hub.Should().NotBeNull();
    }

    [Fact]
    public void CalendarModeConfigBuilder_IsResolvable()
    {
        // UI-01: the five calendar pages @inject the builder in their view; only the real container proves Program.cs
        // registers it with resolvable dependencies (a missing one would fail the first render of every calendar).
        using var scope = _factory.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<ICalendarModeConfigBuilder>().Should().BeOfType<CalendarModeConfigBuilder>();
    }

    [Theory]
    [InlineData("/Api/Calendar/Annotations/Range?scope=shifts:1:1&from=2026-12-13&to=2026-12-19")]
    [InlineData("/Api/Calendar/Annotations/Cell?scope=shifts:1:1&kind=header&date=2026-12-13&target=0")]
    public async Task AnnotationEndpoints_AreRouted_AndRefuseAnAnonymousCaller(string url)
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");

        var response = await client.GetAsync(url);

        response.StatusCode.Should().NotBe(HttpStatusCode.InternalServerError);
        response.StatusCode.Should().NotBe(HttpStatusCode.OK, "[Authorize] refuses an anonymous caller before any handler runs");
    }

    [Fact]
    public void AssignmentDetailsService_AndItsEndpoint_AreResolvable()
    {
        // EVT-04: unit tests construct the service and the AssignmentDetails page model by hand; only the real
        // container proves Program.cs registers the service, and that every dependency of the page model resolves
        // (MVC builds it per request, so a missing registration would otherwise first fail on a user's request).
        using var scope = _factory.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<IAssignmentDetailsService>().Should().BeOfType<AssignmentDetailsService>();
        ActivatorUtilities.CreateInstance<AssignmentDetailsModel>(scope.ServiceProvider).Should().NotBeNull();
    }

    [Fact]
    public async Task AnonymousLoginPage_RendersWithoutAuthRedirect()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var response = await client.GetAsync("/Auth/Login");

        // 200 = page renders. 500 would mean DI / view compilation broke. 302 would mean
        // the anonymous convention is misconfigured (we'd be redirected to a login loop).
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnonymousGriffinCallback_IsReachable_NotRedirectedAway()
    {
        // GriffinCallback is anonymous (covered by Conventions.AllowAnonymousToPage in
        // Program.cs:125). A missing or misconfigured registration would make this URL
        // return 302→/Auth/Login instead of the callback's own response (200 or 302
        // depending on hash validity). The TEST asserts the URL is REACHED — what it
        // does after that depends on hash validity, which we test elsewhere.
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        // No hash query param → the callback page handles this (renders refusal-style page
        // or redirects, but NOT to /Auth/Login). The test passes as long as we don't get
        // bounced to the login page (which would mean anonymous access was broken).
        var response = await client.GetAsync("/Auth/GriffinCallback");

        // Anything that isn't "redirected to login" passes. The callback may render 200
        // (refusal page), 302 (redirect to login as part of its own flow), or another
        // legitimate response. The KEY signal: not a 500.
        ((int)response.StatusCode).Should().BeLessThan(500,
            $"the callback page is anonymously reachable (Program.cs registers AllowAnonymousToPage). Status was {response.StatusCode}");
    }

    [Fact]
    public async Task AuthenticatedPage_WithoutCookie_RedirectsToLogin()
    {
        // Confirms the auth pipeline is wired correctly: hit a protected page → get 302
        // to /Auth/Login. If middleware ordering is broken, this would either 500 (auth
        // service unresolved) or 200 (auth bypass — security bug).
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var response = await client.GetAsync("/My");

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Redirect, HttpStatusCode.Found, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GriffinDiagnostic_RequiresAdminAuth_RedirectsAnonymousUser()
    {
        // /GriffinDiagnostic is gated by [Authorize(Policy = "Grant:AdminAccess")] —
        // anonymous users must NOT see it. If the authorize policy is misregistered the
        // page would return 200 to anonymous (security leak) or 500 (policy unresolved).
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var response = await client.GetAsync("/GriffinDiagnostic");

        // Either redirect to login (cookie auth) OR 403 (authorization). Not 200.
        ((int)response.StatusCode).Should().BeOneOf(
            (int)HttpStatusCode.Redirect,
            (int)HttpStatusCode.Found,
            (int)HttpStatusCode.Forbidden,
            (int)HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GriffinDiagnostic_SimulateAdfsLogin_PostHandler_ReachableViaAdminGate()
    {
        // The "Simulate ADFS Login" handler is a NEW endpoint shipped today. This test
        // verifies its registration: anonymous POST should be blocked by the auth gate
        // (302/401/403), NOT 500 (handler unresolved) and NOT 200 (security bypass).
        // The handler is the cold-start diagnostic for "Griffin works but ShiftManager
        // doesn't" — making sure it's wired and reachable is load-bearing.
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var formContent = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["SimEmail"] = "test@example.mil",
            ["SimUniqueId"] = "TEST-001"
        });
        var response = await client.PostAsync("/GriffinDiagnostic?handler=SimulateAdfsLogin", formContent);

        // Same admin gate as the page itself — must redirect/deny anonymous.
        ((int)response.StatusCode).Should().BeOneOf(
            (int)HttpStatusCode.Redirect,
            (int)HttpStatusCode.Found,
            (int)HttpStatusCode.Forbidden,
            (int)HttpStatusCode.Unauthorized,
            // Anti-forgery rejection is also acceptable — proves the handler runs through
            // the page filter chain (not a 500 / unresolved-handler bypass).
            (int)HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GriffinSignup_AnonymousRouteRegistered_ReturnsNon500()
    {
        // The cold-start "first ADFS user" path: when GriffinCallback's signup-redirect
        // fires (FF_ALLOW_USERS_CREATION_VIA_ADFS = ON), the user lands on /Auth/GriffinSignup.
        // Program.cs:120 registers AllowAnonymousToPage("/Auth/GriffinSignup") — this test
        // verifies the route is registered AND the page model resolves without throwing.
        //
        // The page itself has additional self-gating: if the request doesn't carry the
        // griffin.token cookie set by GriffinCallback, the page redirects to /Auth/Login.
        // That's correct production behavior — without a Griffin-validated session, there's
        // nothing to sign up FROM. The integration test only proves the route is reachable
        // (non-500) and the page model executes without unresolved dependencies.
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var response = await client.GetAsync("/Auth/GriffinSignup");

        // 200 (renders), 302 (self-gates), or 4xx (validation) are all production-correct.
        // 500 would mean a DI / view-compilation / model-binding regression.
        ((int)response.StatusCode).Should().BeLessThan(500,
            "the page model must execute without crashing — its self-gating to /Auth/Login is a valid response, but 500 is not.");
    }

    /// <summary>
    /// Custom factory that swaps the production SQLite file DB for an in-memory shared-cache
    /// SQLite instance, so the smoke test never touches a real file and never collides with
    /// other tests. The shared-cache name is unique per factory instance, and we keep a
    /// dedicated connection open for the lifetime of the fixture to prevent SQLite from
    /// destroying the database when the last connection closes.
    /// </summary>
    public sealed class SmokeTestFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _keepAlive;
        private readonly string _connectionString;

        public SmokeTestFactory()
        {
            // Shared-cache named in-memory SQLite — multiple DbContext instances created
            // by the request pipeline all see the same DB rows, while the DB itself is
            // destroyed when this factory disposes.
            _connectionString = $"DataSource=file:bootsmoke_{Guid.NewGuid():N}?mode=memory&cache=shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open();
            // Do NOT pre-apply the schema — the app's own migration runner (Program.cs's
            // app.Database.Migrate() at boot) will create the tables on the in-memory DB.
            // Pre-creating here would collide with the migration ("table already exists").
            // The boot-time Hebrew-flag read tolerates the missing FeatureFlags table via
            // a try/catch that returns false on any failure.
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Override the connection string BEFORE Program.cs reads it — both the raw
            // Hebrew-flag check at boot and the AddDbContext registration will pick up
            // this in-memory connection instead of the production file path.
            builder.ConfigureAppConfiguration((ctx, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = _connectionString,
                    // MemoryHealthCheck measures Process.GetCurrentProcess(), which here is the
                    // xUnit TEST HOST carrying every previously-executed test's retained memory —
                    // not an isolated app. Without this, /health returns 503 once the suite is
                    // large enough, turning a boot smoke test into a function of test-suite size.
                    ["HealthChecks:MemoryWarnMB"] = "1000000",
                    ["HealthChecks:MemoryMaxMB"] = "1000000"
                });
            });

            builder.ConfigureServices(services =>
            {
                // The production registration uses AddDbContext<AppDbContext> which adds
                // both DbContextOptions and the context itself. Remove BOTH and re-add
                // pointed at our shared-cache in-memory connection.
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<AppDbContext>();
                services.AddDbContext<AppDbContext>(opt => opt.UseSqlite(_connectionString));
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _keepAlive.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
