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
/// UI-06: <c>calendar-clash-dialog.js</c> and <c>calendar-draft-commit.js</c> are served MINIFIED (WebOptimizer + NUglify),
/// so the bytes a browser runs are not the source the Node unit tests load. Each is requested through the real pipeline:
/// the minifier accepted it (200, JavaScript, smaller than the source), the markers the pages rely on survived (the
/// globals, the switch gate, the endpoints, the Node export guard), nothing the source forbids appeared, and - when Node is
/// on the PATH - <c>node --check</c> accepts the served text.
/// <para>Opt-in dump: with <c>SM_TEST_SERVED_JS_OUT</c> set to a folder, the served bodies are also written there, so
/// <c>SM_TEST_JS_DIR=&lt;folder&gt; node --test tests/js/</c> can run the Node unit tests against the minified output.</para>
/// </summary>
public sealed class ServedDraftScriptsTests
{
    [Theory]
    [InlineData("calendar-clash-dialog.js", "CalendarClashDialog", "keepLive|useDraft|liveVersion|aria-modal|cal-clash")]
    [InlineData("calendar-draft-commit.js", "CalendarDraftCommit",
        "CalendarDraftStaging|/Api/Calendar/Annotations/|Draft/CommitPreview?draftSessionId=|Draft/|ANNOTATION_CLASHES|DRAFT_INACTIVE|annotationResolutions|RequestVerificationToken")]
    public async Task TheServedScript_IsMinified_KeepsItsContract_AndParses(string name, string global, string markers)
    {
        using var factory = new ScriptFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/js/" + name);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Contain("javascript");
        var served = await response.Content.ReadAsStringAsync();
        var source = CssTestHelpers.ReadRepoFile("wwwroot", "js", name);

        served.Should().NotBeNullOrWhiteSpace();
        served.Length.Should().BeLessThan((int)(source.Length * 0.8), "the minifier accepted the file (one it cannot parse is served unminified or empty)");

        served.Should().Contain(global, "the global");
        served.Should().Contain("data-calendar-modes", "the switch gate");
        served.Should().Contain("module.exports", "the Node guard must survive: the unit tests can run against the served file");
        served.Should().Contain("typeof module");
        foreach (var marker in markers.Split('|'))
            served.Should().Contain(marker);

        foreach (var forbidden in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "new Function" })
            served.Should().NotContain(forbidden, $"'{forbidden}' is not in the source and not in the served text");
        Regex.IsMatch(served, @"(?<![\w$.])(eval|alert|confirm|prompt)\s*\(").Should().BeFalse("no eval and no native dialog");
        Regex.IsMatch(served, @"window\.(alert|confirm|prompt)\b").Should().BeFalse();

        var dump = Environment.GetEnvironmentVariable("SM_TEST_SERVED_JS_OUT");
        if (!string.IsNullOrWhiteSpace(dump))
        {
            Directory.CreateDirectory(dump);
            await File.WriteAllTextAsync(Path.Combine(dump, name), served);
        }

        await NodeCheckAsync(served);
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
            _connectionString = $"DataSource=file:serveddraft_{Guid.NewGuid():N}?mode=memory&cache=shared";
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
