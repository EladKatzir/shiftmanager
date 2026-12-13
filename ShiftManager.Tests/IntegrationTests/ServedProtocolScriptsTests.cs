using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftManager.Data;
using ShiftManager.Tests.Helpers;
using System.Net;

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>
/// UI-03a: the scripts this task adds or changes are served MINIFIED (WebOptimizer + NUglify, Program.cs), so the bytes a
/// browser runs are not the source the Node unit tests load. This requests them through the real pipeline and checks that
/// the minifier accepted each file: 200, JavaScript, smaller than the source, and — for the protocol script — the Node
/// export guard and the switch check survived.
/// <para>Opt-in dump: with the environment variable <c>SM_TEST_SERVED_JS_OUT</c> set to a folder, the served bodies are
/// also written there, so <c>SM_TEST_JS_DIR=&lt;folder&gt; node --test tests/js/</c> can run the Node unit tests against
/// the minified output (see tests/js/helpers.js).</para>
/// </summary>
public sealed class ServedProtocolScriptsTests
{
    public static TheoryData<string, string> Scripts => new()
    {
        { "calendar-annotations.js", "data-calendar-modes" },
        { "calendar-inline-edit.js", "calendar:grid-refreshed" },
        { "calendar-realtime.js", "pagehide" },
        { "calendar-quick-entry.js", "quickEntry" },
        { "calendar-annotation-expand.js", "calendar:annotation-patched" },
        // UI-03b: the Free Text editor, its draft store, and the period navigation that now asks the guard
        { "calendar-freetext-editor.js", "data-ft-action" },
        { "calendar-annotation-drafts.js", "sm.annot.draft.v1:" },
        { "calendar-keyboard-nav.js", "CalendarEditGuard" },
        // UI-05: touch and keyboard access, and the two consumers of the router it changed
        { "calendar-annotation-access.js", "data-cal-access-stop" },
        { "calendar-bottom-sheet.js", "data-calendar-modes" },
        { "calendar-modes.js", "touchstart" },
        // LEG-04: "Notify relevant people"
        { "calendar-annotation-notify.js", "cal-notify-dialog-open" },
    };

    [Theory]
    [MemberData(nameof(Scripts))]
    public async Task TheServedScript_IsMinified_AndKeepsItsMarker(string name, string marker)
    {
        using var factory = new ScriptFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/js/" + name);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Contain("javascript");
        var served = await response.Content.ReadAsStringAsync();
        var source = CssTestHelpers.ReadRepoFile("wwwroot", "js", name);

        served.Should().NotBeNullOrWhiteSpace();
        served.Length.Should().BeLessThan((int)(source.Length * 0.8),
            "the minifier accepted {0} (a file it cannot parse is served unminified or empty)", name);
        served.Should().Contain(marker, "string literals survive minification");

        if (name == "calendar-annotations.js")
        {
            served.Should().Contain("module.exports", "the Node guard must survive: the unit tests can run against the served file");
            served.Should().Contain("typeof module");
            served.Should().Contain("CalendarEditGuard");
        }

        if (name is "calendar-freetext-editor.js" or "calendar-annotation-drafts.js")
        {
            served.Should().Contain("module.exports", "the Node guard must survive: the unit tests can run against the served file");
            served.Should().Contain("typeof module");
        }

        var dump = Environment.GetEnvironmentVariable("SM_TEST_SERVED_JS_OUT");
        if (!string.IsNullOrWhiteSpace(dump))
        {
            Directory.CreateDirectory(dump);
            await File.WriteAllTextAsync(Path.Combine(dump, name), served);
        }
    }

    private sealed class ScriptFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _keepAlive;
        private readonly string _connectionString;

        public ScriptFactory()
        {
            _connectionString = $"DataSource=file:servedjs_{Guid.NewGuid():N}?mode=memory&cache=shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open(); // the app's own migration runner creates the schema at boot
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = _connectionString,
                    ["HealthChecks:MemoryWarnMB"] = "1000000",
                    ["HealthChecks:MemoryMaxMB"] = "1000000"
                });
            });

            builder.ConfigureServices(services =>
            {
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
