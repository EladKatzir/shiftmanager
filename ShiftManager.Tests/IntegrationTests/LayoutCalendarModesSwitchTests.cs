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
/// UI-01 fix round 1 (review I-1): <c>_Layout.cshtml</c> puts <c>data-calendar-modes="on"</c> on the <c>&lt;html&gt;</c>
/// tag of EVERY page while FF_CALENDAR_ANNOTATIONS is on, and that attribute is Quick Entry's master switch
/// (calendar-quick-entry.js reads it). With the switch off the tag must be exactly the base tag. Exercised through the
/// real pipeline on an anonymous page that renders the layout (/Public/OnDuty), with the same in-memory SQLite boot as
/// <see cref="ServerBootSmokeTests"/>. Kept in its own file (ServerBootSmokeTests.cs is also edited by EVT-04).
/// </summary>
public sealed class LayoutCalendarModesSwitchTests
{
    private const string Page = "/Public/OnDuty";

    // The base tags (e7a791d). The test host's fresh database has no Hebrew-default flag, so a request without a culture
    // cookie renders English; the he-IL culture cookie renders Hebrew.
    private const string BaseTagEn = "<html lang=\"en\" dir=\"ltr\" data-theme=\"light\" class=\"english\">";
    private const string BaseTagHe = "<html lang=\"he\" dir=\"rtl\" data-theme=\"light\" class=\"hebrew\">";

    private static string BaseTag(string? culture) => culture == "he-IL" ? BaseTagHe : BaseTagEn;

    [Theory]
    [InlineData(null)]
    [InlineData("he-IL")]
    public async Task SwitchOff_TheHtmlTag_IsExactlyTheBaseTag(string? culture)
    {
        using var factory = new LayoutFactory(fakeSwitch: null); // the real IAnnotationFeature
        await RealAnnotationSwitch.TurnOffAsync(factory.Services); // QA-03a: the seed ships the flag ON; switch it off as the Owner page does
        var tag = await GetHtmlTagAsync(factory, culture);

        tag.Should().Be(BaseTag(culture), "the switch-off tag is the base tag (actual: {0})", tag);
        tag.Should().NotContain("data-calendar-modes");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("he-IL")]
    public async Task SwitchOn_TheHtmlTag_CarriesDataCalendarModesOn(string? culture)
    {
        using var factory = new LayoutFactory(fakeSwitch: true);
        var tag = await GetHtmlTagAsync(factory, culture);

        tag.Should().Be(BaseTag(culture)[..^1] + " data-calendar-modes=\"on\">");
    }

    [Fact]
    public async Task AFakeSwitchSetToOff_AlsoWritesTheBaseTag()
    {
        using var factory = new LayoutFactory(fakeSwitch: false);
        (await GetHtmlTagAsync(factory, "he-IL")).Should().Be(BaseTagHe);
    }

    private static async Task<string> GetHtmlTagAsync(WebApplicationFactory<Program> factory, string? culture)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, Page);
        if (culture is not null)
        {
            request.Headers.Add("Cookie", $".AspNetCore.Culture=c={culture}|uic={culture}");
        }
        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} is anonymous and renders _Layout", Page);
        var body = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(body, "<html\\b[^>]*>");
        match.Success.Should().BeTrue("the page renders the layout's <html> tag");
        return match.Value;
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
            _connectionString = $"DataSource=file:layoutmodes_{Guid.NewGuid():N}?mode=memory&cache=shared";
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
