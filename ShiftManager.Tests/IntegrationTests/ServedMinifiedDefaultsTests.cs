using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftManager.Data;
using System.Net;

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>
/// FX-FINAL (final client review, minified <c>error-states.js</c>: "CONFIG is not defined"): the three scripts whose destructuring
/// defaults named a script-local identifier, requested through the real pipeline (WebOptimizer + NUglify, Program.cs), keep no
/// un-renamed reference. NUglify renames <c>const CONFIG</c> but leaves <c>duration = CONFIG.toastDuration</c> inside a destructuring
/// default alone, so the served <c>showToast</c> threw on every call without an explicit duration (same shape in partial-data.js
/// <c>getMessage</c> and error-boundary.js <c>element</c>). The unit-level rule for every script is
/// <see cref="ShiftManager.Tests.UnitTests.Frontend.MinifierSafeDestructuringTests"/>.
/// </summary>
public sealed class ServedMinifiedDefaultsTests
{
    [Theory]
    [InlineData("error-states.js", "=CONFIG.", "toastDuration")]
    [InlineData("partial-data.js", "=getMessage(", "sectionError")]
    [InlineData("error-boundary.js", "=element.", "WrappedElement")]
    public async Task TheServedScript_HasNoUnrenamedReferenceInADefault(string name, string badFragment, string stringThatSurvives)
    {
        using var factory = new ScriptFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/js/" + name);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var served = await response.Content.ReadAsStringAsync();

        served.Should().Contain(stringThatSurvives, "the served file is the script (minified), not an error page");
        served.Should().NotContain(badFragment,
            "the minifier did not rename the name inside a destructuring default, so the served script throws '<name> is not defined'");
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
