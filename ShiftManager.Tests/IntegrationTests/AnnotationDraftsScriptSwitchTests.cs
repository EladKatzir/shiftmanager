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
/// UI-03b (05 §9, draft recovery): while FF_CALENDAR_ANNOTATIONS is on, <c>_Layout.cshtml</c> links
/// <c>calendar-annotation-drafts.js</c> on every page (it purges old drafts and clears the user's drafts when a logout form
/// is submitted) and <c>Pages/Auth/Logout.cshtml</c> links it with <c>data-clear-all</c> once the user is logged out.
/// With the switch off neither page may change by a byte: both tags are one constant glued to the end of an existing line,
/// so the text around the insertion point is compared between the two switch states.
/// Exercised through the real pipeline, like <see cref="LayoutAnnotationMetaSwitchTests"/>.
/// </summary>
public sealed class AnnotationDraftsScriptSwitchTests
{
    private const string LayoutPage = "/Public/OnDuty";
    private const string DraftsTag = "<script defer src=\"/js/calendar-annotation-drafts\\.js\\?v=[^\"]+\"( data-user-id=\"\\d+\")?></script>";

    // ---- the layout ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Layout_SwitchOff_NoDraftsScript_AndNothingAfterTheScriptLineItIsGluedTo(bool? fakeSwitch)
    {
        using var factory = new SwitchFactory(fakeSwitch); // null = the real IAnnotationFeature
        if (fakeSwitch is null) await RealAnnotationSwitch.TurnOffAsync(factory.Services); // QA-03a: the seed ships the flag ON; switch it off as the Owner page does
        var body = await GetAsync(factory, LayoutPage);

        body.Should().NotContain("calendar-annotation-drafts");
        AfterAnchorScript(body).Should().MatchRegex("^\r?\n\\s*<script>",
            "the line the constant is glued to ends exactly as it did before: a line break, then the next inline script");
    }

    [Fact]
    public async Task Layout_SwitchOn_TheDraftsScriptIsLinkedOnce_CacheBusted_RightAfterItsAnchorLine_AndNothingElseMoves()
    {
        using var on = new SwitchFactory(true);
        using var off = new SwitchFactory(false);
        var bodyOn = await GetAsync(on, LayoutPage);
        var bodyOff = await GetAsync(off, LayoutPage);

        Regex.Matches(bodyOn, "calendar-annotation-drafts\\.js").Should().HaveCount(1);
        var afterOn = AfterAnchorScript(bodyOn);
        var tag = Regex.Match(afterOn, "^\r\n    " + DraftsTag);
        tag.Success.Should().BeTrue("the tag sits on its own line right after cancel-or-shorten-dialog.js; got: {0}",
            afterOn[..Math.Min(200, afterOn.Length)]);
        tag.Groups[1].Success.Should().BeFalse("an anonymous page has no user id to write");

        // Removing the one tag gives exactly what the switch-off page has at that place.
        var offStart = AfterAnchorScript(bodyOff);
        afterOn[tag.Length..][..40].Should().Be(offStart[..40]);
    }

    [Fact]
    public void Layout_TheUserIdIsWritten_OnlyFromAParsedNumber()
    {
        // A signed-in layout needs a real user row, company and session (it is not renderable with a bare principal), so
        // the attribute of a signed-in page is a browser check (phase B). What is pinned here is that the value written is
        // the parsed integer, never the claim's text.
        var layout = ShiftManager.Tests.Helpers.CssTestHelpers.ReadRepoFile("Pages", "Shared", "_Layout.cshtml");

        layout.Should().Contain("int.TryParse(sidebarUserId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var draftsUserId)");
        layout.Should().Contain("\" data-user-id=\\\"\" + draftsUserId.ToString(System.Globalization.CultureInfo.InvariantCulture) + \"\\\"\"");
        Regex.Matches(layout, "data-user-id").Should().HaveCount(1, "no other place writes it");
    }

    // ---- the logout page -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logout_BeforeTheUserIsLoggedOut_NeverClearsDrafts(bool? fakeSwitch)
    {
        using var factory = new SwitchFactory(fakeSwitch);
        var body = await GetAsync(factory, "/Auth/Logout");

        body.Should().NotContain("calendar-annotation-drafts",
            "a GET of the logout page does not log anyone out: nothing may be removed");
        Normalize(body).Should().Contain("    </main>\n</body>");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Logout_SwitchOff_TheLoggedOutPageIsUnchanged(bool? fakeSwitch)
    {
        using var factory = new SwitchFactory(fakeSwitch);
        if (fakeSwitch is null) await RealAnnotationSwitch.TurnOffAsync(factory.Services); // QA-03a: the seed ships the flag ON
        var body = await PostLogoutAsync(factory);

        body.Should().NotContain("calendar-annotation-drafts").And.NotContain("data-clear-all");
        Normalize(body).Should().Contain("    </main>\n</body>\n</html>");
    }

    [Fact]
    public async Task Logout_SwitchOn_TheLoggedOutPageClearsEveryDraft()
    {
        using var factory = new SwitchFactory(true);
        var body = await PostLogoutAsync(factory);

        Regex.IsMatch(Normalize(body),
                "    </main>\n    <script src=\"/js/calendar-annotation-drafts\\.js\\?v=[^\"]+\" data-clear-all=\"true\"></script>\n</body>\n</html>")
            .Should().BeTrue("the script follows </main>, cache-busted, with data-clear-all and no user id");
        Regex.Matches(body, "calendar-annotation-drafts\\.js").Should().HaveCount(1);
        body.Should().NotContain("data-user-id");
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private static string Normalize(string body) => body.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>Everything after the script tag of cancel-or-shorten-dialog.js (the line the constant is glued to).</summary>
    private static string AfterAnchorScript(string body)
    {
        var anchor = Regex.Match(body, "<script defer src=\"/js/cancel-or-shorten-dialog\\.js\\?v=[^\"]+\"></script>");
        anchor.Success.Should().BeTrue("the layout links cancel-or-shorten-dialog.js");
        return body[(anchor.Index + anchor.Length)..];
    }

    private static async Task<string> GetAsync(WebApplicationFactory<Program> factory, string path)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync(path);
        response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} is anonymous", path);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>POSTs the logout form the way the layout's forms do: with an antiforgery token taken from the login page.</summary>
    private static async Task<string> PostLogoutAsync(WebApplicationFactory<Program> factory)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var login = await client.GetAsync("/Auth/Login");
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var token = Regex.Match(await login.Content.ReadAsStringAsync(),
            "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        token.Success.Should().BeTrue("the login page carries a form with an antiforgery token");

        var response = await client.PostAsync("/Auth/Logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token.Groups[1].Value
        }));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("http-equiv=\"refresh\"", "the handler answered with the logged-out page");
        return body;
    }

    private sealed class FixedSwitch : IAnnotationFeature
    {
        private readonly bool _on;
        public FixedSwitch(bool on) => _on = on;
        public Task<bool> IsEnabledAsync() => Task.FromResult(_on);
    }

    private sealed class SwitchFactory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _keepAlive;
        private readonly string _connectionString;
        private readonly bool? _fakeSwitch;

        public SwitchFactory(bool? fakeSwitch)
        {
            _fakeSwitch = fakeSwitch;
            _connectionString = $"DataSource=file:draftsscript_{Guid.NewGuid():N}?mode=memory&cache=shared";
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
