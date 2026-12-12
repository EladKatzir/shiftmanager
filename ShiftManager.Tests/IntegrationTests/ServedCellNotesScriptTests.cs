using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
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

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>
/// UI-04: <c>calendar-cell-notes.js</c> is served MINIFIED (WebOptimizer + NUglify, Program.cs), so the bytes a browser runs
/// are not the source the Node unit tests load. This requests the script through the real pipeline and checks that the
/// minifier accepted it (200, JavaScript, smaller than the source), that the markers the page relies on survived (string
/// literals, the one global, the Node export guard, the switch gate, the endpoints), that the minified text still contains none
/// of the constructs the source forbids (markup strings, native dialogs), and — when Node is on the PATH — that
/// <c>node --check</c> accepts the served text.
/// <para>Opt-in dump: with <c>SM_TEST_SERVED_JS_OUT</c> set to a folder, the served body is also written there, so
/// <c>SM_TEST_JS_DIR=&lt;folder&gt; node --test tests/js/</c> can run the Node unit tests against the minified output.</para>
/// </summary>
public sealed class ServedCellNotesScriptTests
{
    private const string Name = "calendar-cell-notes.js";

    [Fact]
    public async Task TheServedScript_IsMinified_KeepsItsContract_AndParses()
    {
        using var factory = new ScriptFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/js/" + Name);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Contain("javascript");
        var served = await response.Content.ReadAsStringAsync();
        var source = CssTestHelpers.ReadRepoFile("wwwroot", "js", Name);

        served.Should().NotBeNullOrWhiteSpace();
        served.Length.Should().BeLessThan((int)(source.Length * 0.8), "the minifier accepted the file (one it cannot parse is served unminified or empty)");

        // string literals and property names survive minification
        served.Should().Contain("CalendarCellNotes", "the one global");
        served.Should().Contain("setDraftHook", "the UI-06 hook");
        served.Should().Contain("data-calendar-modes", "the switch gate");
        served.Should().Contain("calCellNotesAside").And.Contain("calNotesPage").And.Contain("calNotesPageRoot");
        served.Should().Contain("/Api/Calendar/Annotations/").And.Contain("CellLabels?").And.Contain("NoteHistory?noteId=");
        served.Should().Contain("/Calendar/Notes");
        served.Should().Contain("module.exports", "the Node guard must survive: the unit tests can run against the served file");
        served.Should().Contain("typeof module");

        // the source forbids these; the minifier must not have introduced them
        foreach (var forbidden in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "new Function" })
            served.Should().NotContain(forbidden, $"'{forbidden}' is not in the source and not in the served text");
        // A bare call (not a property such as deps.confirm(...), which is the controller's own injected dependency).
        Regex.IsMatch(served, @"(?<![\w$.])(eval|alert|confirm|prompt)\s*\(").Should().BeFalse("no eval and no native dialog");
        Regex.IsMatch(served, @"window\.(alert|confirm|prompt)\b").Should().BeFalse();

        var dump = Environment.GetEnvironmentVariable("SM_TEST_SERVED_JS_OUT");
        if (!string.IsNullOrWhiteSpace(dump))
        {
            Directory.CreateDirectory(dump);
            await File.WriteAllTextAsync(Path.Combine(dump, Name), served);
        }

        await NodeCheckAsync(served);
    }

    /// <summary>Through the real pipeline, with the app's own boot: a visitor without a session is sent to the normal login (never
    /// shown the page, never a 404 that would say the page exists only for some), for the page and for the endpoint the script
    /// reads. The switch is the seeded one (off): authentication comes first either way.</summary>
    [Theory]
    [InlineData("/Calendar/Notes?scope=shifts:1:1&kind=header&date=2026-12-13&target=0")]
    [InlineData("/Api/Calendar/Annotations/CellLabels?scope=shifts:1:1&kind=header&date=2026-12-13&target=0")]
    public async Task AnAnonymousVisitor_IsSentToTheLogin_NotShownThePage(string url)
    {
        using var factory = new ScriptFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync(url);

        ((int)response.StatusCode).Should().BeOneOf((int)HttpStatusCode.Redirect, (int)HttpStatusCode.Found, (int)HttpStatusCode.Unauthorized);
        if (response.Headers.Location is { } location)
            location.ToString().Should().Contain("Login", "the normal login page, with the way back");
    }

    /// <summary>Syntax-checks the served text with <c>node --check</c> when Node is available (it is a dev-machine tool; the
    /// test host does not need it to pass the other assertions).</summary>
    private static async Task NodeCheckAsync(string served)
    {
        var path = Path.Combine(Path.GetTempPath(), "sm-served-" + Guid.NewGuid().ToString("N") + ".js");
        await File.WriteAllTextAsync(path, served);
        try
        {
            Process? node;
            try
            {
                node = Process.Start(new ProcessStartInfo("node", $"--check \"{path}\"")
                {
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return; // no Node on this machine: the other assertions stand
            }
            using (node)
            {
                var error = await node!.StandardError.ReadToEndAsync();
                await node.WaitForExitAsync();
                node.ExitCode.Should().Be(0, "node --check accepts the served (minified) script: {0}", error);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class ScriptFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _keepAlive;
        private readonly string _connectionString;

        public ScriptFactory()
        {
            _connectionString = $"DataSource=file:servedcellnotes_{Guid.NewGuid():N}?mode=memory&cache=shared";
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
