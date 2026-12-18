using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Two defects seen in the browser on /Admin/HomeTypes that a render test cannot see (both live in the served CSS/JS):
///
/// 1. The editor has a Create button and a Save button, one of them <c>hidden</c>. A <c>.btn</c> is <c>display:inline-flex</c>, which beats
///    the user-agent <c>[hidden]{display:none}</c>, so BOTH showed. <c>home-types.css</c> must force <c>[hidden]</c> inside the editor.
/// 2. The rule preview (home-type-calendar.js) drew its date chips with inline <c>#f3f3f3</c>-style fallbacks and a token that does not
///    exist (<c>--surface-2</c>): pale chips with pale text in the dark theme. The chips now take their colours from the page stylesheet
///    (theme tokens), and the script carries no inline literal colour.
/// </summary>
public class HomeTypesEditorAssetsTests
{
    private static string Read(params string[] relative) =>
        File.ReadAllText(Path.Combine(new[] { CssTestHelpers.LocateRepoRoot() }.Concat(relative).ToArray()));

    [Fact]
    public void HomeTypesCss_ForcesTheHiddenAttribute_InsideTheEditor()
    {
        var css = Read("wwwroot", "css", "home-types.css");

        Regex.IsMatch(css, @"\.home-type-editor\s+\[hidden\]\s*\{[^}]*display:\s*none\s*!important", RegexOptions.Singleline)
            .Should().BeTrue("a .btn is inline-flex and would otherwise show both the Create and the Save button");
    }

    [Fact]
    public void HomeTypesCss_StylesThePreviewChips_WithThemeTokens()
    {
        var css = Read("wwwroot", "css", "home-types.css");

        var rule = Regex.Match(css, @"\.preview-date\s*\{(?<body>[^}]*)\}");
        rule.Success.Should().BeTrue("the preview chips are styled by the stylesheet, not inline");
        rule.Groups["body"].Value.Should().Contain("var(--text)").And.Contain("var(--primary-soft)")
            .And.NotMatchRegex("#[0-9a-fA-F]{3,8}", "a literal colour does not follow the theme");
    }

    [Fact]
    public void HomeTypeCalendarScript_CarriesNoInlineLiteralColour()
    {
        var js = Read("wwwroot", "js", "home-type-calendar.js");

        js.Should().NotContain("--surface-2", "that token does not exist; the chips are styled in home-types.css")
            .And.NotMatchRegex("style=\"[^\"]*#[0-9a-fA-F]{3,8}", "an inline literal colour does not follow the theme; the chips are styled in the stylesheet");
    }

    // Found by the combined-build browser run (lane 2, `test_p11d_hometype_combined`): three defects of the page that a render test cannot see.

    private static double Luminance(string hex)
    {
        double Channel(int start)
        {
            var c = int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static double ContrastOf(string textValue, string backgroundValue, bool dark)
    {
        var tokens = CssColor.Tokens(dark);
        var (la, lb) = (Luminance(CssColor.Resolve(textValue, tokens)), Luminance(CssColor.Resolve(backgroundValue, tokens)));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    [Fact]
    public void ThePreviewChipWeekday_AndTheOutOfDateBanner_AreReadableInBothThemes()
    {
        var rules = CssRuleReader.Parse(Read("wwwroot", "css", "home-types.css"));

        // The weekday in a preview chip was --text-muted on --primary-soft: 4.16:1 in the light theme.
        var chip = rules.Single(r => r.Selector == ".preview-date" && r.AtContext.Length == 0);
        var weekday = rules.Single(r => r.Selector == ".preview-date em" && r.AtContext.Length == 0);
        foreach (var dark in new[] { false, true })
            ContrastOf(weekday.Get("color")!, chip.Get("background")!, dark).Should().BeGreaterThanOrEqualTo(4.5, $"the chip weekday, {(dark ? "dark" : "light")} theme");

        // The "regenerate" banner is an .alert--warning (--warning on --warning-soft: 2.1:1 light); it reads in the page text colour, and its
        // "last generated" line has no opacity on top (that took it to 1.9:1).
        var banner = rules.Single(r => r.Selector == ".alert.regen-banner" && r.AtContext.Length == 0);
        foreach (var dark in new[] { false, true })
            ContrastOf(banner.Get("color")!, "var(--warning-soft)", dark).Should().BeGreaterThanOrEqualTo(4.5, $"the banner text, {(dark ? "dark" : "light")} theme");
        rules.Single(r => r.Selector == ".regen-banner__when").Has("opacity").Should().BeFalse("opacity on the banner's text lowers its contrast below the AA minimum");
    }

    [Fact]
    public void TheOverrideEditor_ResetsTheSharedModalsOwnCentring_SoTheCardIsOnScreen()
    {
        // The editor centres its card with flex inside a full-viewport overlay. The shared .modal also centres ITSELF (top/left 50% and
        // translate(-50%,-50%)), and `.modal.is-open` repeats the translate with a higher specificity than the page rule: the card ended up half
        // off-screen, under the sidebar (z-index 1020, the modal was 1000), and real clicks on Save and Cancel timed out (lane-2 browser run).
        var rules = CssRuleReader.Parse(Read("wwwroot", "css", "home-types.css"));

        var closed = rules.Single(r => r.Selector == ".modal.home-types-override" && r.AtContext.Length == 0);
        closed.Get("transform").Should().Be("none");
        closed.Get("width").Should().Be("auto");
        closed.Get("max-width").Should().Be("none");
        closed.Get("z-index").Should().Be("var(--z-modal)", "above the sidebar, like every other modal");
        closed.Get("top").Should().Be("0");
        closed.Get("left").Should().Be("0");

        rules.Single(r => r.Selector == ".modal.home-types-override.is-open" && r.AtContext.Length == 0)
            .Get("transform").Should().Be("none", "the open state must not translate the overlay again");
    }

    [Fact]
    public void TheOverrideEditor_IsOpenedAndClosed_WithTheModalOpenClass()
    {
        // `.modal` is visibility:hidden / opacity:0 until `.is-open` (components.css); clearing [hidden] alone left the "Edit override pattern"
        // editor invisible, so nobody could type a date.
        var js = Read("wwwroot", "js", "home-type-editor.js");

        js.Should().Contain("overrideEditor.classList.add('is-open')")
            .And.Contain("overrideEditor.classList.remove('is-open')");
    }
}
