using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftManager.Data;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using System.Net;
using System.Text.RegularExpressions;

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>
/// UI-03a (05 §9 DOM contract): while FF_CALENDAR_ANNOTATIONS is on, <c>_Layout.cshtml</c> writes
/// <c>&lt;meta name="sm-build"&gt;</c> and <c>&lt;meta name="sm-annotations" content="on"&gt;</c>; calendar-annotations.js
/// compares them with the page an in-place refresh fetched and offers a reload when the build or the switch changed.
/// With the switch off the head must be exactly the base head (no meta at all: a page without them IS the "off" state
/// for a tab that still has the switch-on script). Exercised through the real pipeline on an anonymous page that renders
/// the layout, like <see cref="LayoutCalendarModesSwitchTests"/>.
/// </summary>
public sealed class LayoutAnnotationMetaSwitchTests
{
    private const string Page = "/Public/OnDuty";

    // The start of the base head (34c7ca4), CRLF folded to LF: everything from <head> to the <title> tag.
    private const string BaseHeadStart =
        "<head>\n" +
        "    <meta charset=\"utf-8\" />\n" +
        "    <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />\n" +
        "    <title>";

    [Theory]
    [InlineData(null)]
    [InlineData("he-IL")]
    public async Task SwitchOff_TheHeadStart_IsExactlyTheBaseHead_AndCarriesNoAnnotationMeta(string? culture)
    {
        using var factory = new LayoutFactory(fakeSwitch: null); // the real IAnnotationFeature
        await RealAnnotationSwitch.TurnOffAsync(factory.Services); // QA-03a: the seed ships the flag ON; switch it off as the Owner page does
        var body = await GetAsync(factory, culture);

        HeadStart(body).Should().Be(BaseHeadStart);
        body.Should().NotContain("sm-build").And.NotContain("sm-annotations");
    }

    [Fact]
    public async Task AFakeSwitchSetToOff_AlsoWritesTheBaseHead()
    {
        using var factory = new LayoutFactory(fakeSwitch: false);
        var body = await GetAsync(factory, "he-IL");

        HeadStart(body).Should().Be(BaseHeadStart);
        body.Should().NotContain("sm-build").And.NotContain("sm-annotations");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("he-IL")]
    public async Task SwitchOn_TheHeadCarriesTheBuildAndTheSwitchState_RightAfterTheViewport(string? culture)
    {
        using var factory = new LayoutFactory(fakeSwitch: true);
        var body = await GetAsync(factory, culture);

        HeadStart(body).Should().Be(
            "<head>\n" +
            "    <meta charset=\"utf-8\" />\n" +
            "    <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />\n" +
            "    <meta name=\"sm-build\" content=\"" + AnnotationBuildStamp.Value + "\">\n" +
            "    <meta name=\"sm-annotations\" content=\"on\">\n" +
            "    <title>");
        Regex.Matches(body, "name=\"sm-build\"").Should().HaveCount(1);
        Regex.Matches(body, "name=\"sm-annotations\"").Should().HaveCount(1);
    }

    [Fact]
    public void TheBuildStamp_IdentifiesTheBuild_AndCarriesNothingElse()
    {
        AnnotationBuildStamp.Value.Should().MatchRegex("^[0-9a-f]{32}$", "it lands in an HTML attribute: hex only");
        AnnotationBuildStamp.Value.Should().Be(
            typeof(Program).Assembly.ManifestModule.ModuleVersionId.ToString("N"),
            "the module version id changes with every build of the app, and only then");
        AnnotationBuildStamp.Value.Should().NotBe(Guid.Empty.ToString("N"));
    }

    private static string HeadStart(string body)
    {
        var normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = normalized.IndexOf("<head>", StringComparison.Ordinal);
        var title = normalized.IndexOf("<title>", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "the page renders the layout's head");
        title.Should().BeGreaterThan(start);
        return normalized[start..(title + "<title>".Length)];
    }

    private static async Task<string> GetAsync(WebApplicationFactory<Program> factory, string? culture)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, Page);
        if (culture is not null)
        {
            request.Headers.Add("Cookie", $".AspNetCore.Culture=c={culture}|uic={culture}");
        }
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} is anonymous and renders _Layout", Page);
        return await response.Content.ReadAsStringAsync();
    }

    private sealed class FixedSwitch : IAnnotationFeature
    {
        private readonly bool _on;
        public FixedSwitch(bool on) => _on = on;
        public Task<bool> IsEnabledAsync() => Task.FromResult(_on);
    }

    private sealed class LayoutFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _keepAlive;
        private readonly string _connectionString;
        private readonly bool? _fakeSwitch;

        public LayoutFactory(bool? fakeSwitch)
        {
            _fakeSwitch = fakeSwitch;
            _connectionString = $"DataSource=file:layoutmeta_{Guid.NewGuid():N}?mode=memory&cache=shared";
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

                if (_fakeSwitch is bool on)
                {
                    services.RemoveAll<IAnnotationFeature>();
                    services.AddSingleton<IAnnotationFeature>(new FixedSwitch(on));
                }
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
