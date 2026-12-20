using System.Globalization;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// The green "Add" button of /Admin/HomeTypes (the people of a rotation) was white text on a white button until it was hovered. Cause: components.css gives
/// <c>.btn--success</c> its green, but site.css <c>.btn { background: var(--surface) }</c> has the same specificity and is loaded later, so it painted
/// <c>--surface</c> over the green; the :hover rule is more specific and won, which is why the label only appeared on hover. In the dark theme the
/// token pair (white on <c>--success</c> #52B788, and on the lighter hover green) is 2.5:1 / 2.0:1. <c>.btn--primary</c> and <c>.btn--danger</c> are
/// rescued by the stylesheet that error-states.js injects into every page; <c>.btn--success</c> is not. The fix is scoped to the Add form in home-types.css.
/// </summary>
public sealed class HomeTypesAddButtonContrastTests
{
    private const string Add = ".home-types-users__add .btn--success";

    private static readonly List<CssRule> HomeTypes = CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "home-types.css"));
    private static readonly List<CssRule> Components = CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "components.css"));

    private static double Luminance(string hex)
    {
        double Channel(int start)
        {
            var c = int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static double Ratio(string text, string background, bool dark)
    {
        var tokens = CssColor.Tokens(dark);
        var (a, b) = (Luminance(CssColor.Resolve(text, tokens)), Luminance(CssColor.Resolve(background, tokens)));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static string HoverBackground() =>
        Components.Single(r => r.Selector == ".btn--success:hover:not(:disabled)" && r.AtContext.Length == 0).Get("background-color")!;

    [Fact]
    public void TheAddButtonsOwnBackgroundRule_OutranksSiteCssBtn_SoTheGreenIsNotPaintedOver()
    {
        var rule = HomeTypes.Single(r => r.Selector == Add && r.AtContext.Length == 0);

        rule.Get("background-color").Should().Be("var(--success)");
        rule.Get("border-color").Should().Be("var(--success)");
        // site.css `.btn` is (0,1,0) and comes after components.css; the page rule must be more specific, not merely later.
        CssRuleReader.Compare(CssRuleReader.Specificity(Add), CssRuleReader.Specificity(".btn")).Should().BeGreaterThan(0);
        // The hover rule of components.css stays in charge of the hover colour (the page rule must not out-rank it with a fixed colour).
        CssRuleReader.Compare(CssRuleReader.Specificity(".btn--success:hover:not(:disabled)"), CssRuleReader.Specificity(Add)).Should().BeGreaterThan(0);
    }

    [Fact]
    public void TheAddLabel_IsReadableInTheLightTheme_AtRestAndOnHover()
    {
        var rule = HomeTypes.Single(r => r.Selector == Add && r.AtContext.Length == 0);

        Ratio(rule.Get("color")!, rule.Get("background-color")!, dark: false).Should().BeGreaterThanOrEqualTo(4.5, "the label at rest, light theme");
        Ratio(rule.Get("color")!, HoverBackground(), dark: false).Should().BeGreaterThanOrEqualTo(4.5, "the label on hover, light theme");
    }

    [Fact]
    public void TheAddLabel_IsReadableInTheDarkTheme_AtRestAndOnHover_ExplicitAndFollowingTheOs()
    {
        var rule = HomeTypes.Single(r => r.Selector == Add && r.AtContext.Length == 0);
        var explicitDark = HomeTypes.Single(r => r.Selector == ":root[data-theme=\"dark\"] " + Add && r.AtContext.Length == 0);
        var autoDark = HomeTypes.Single(r => r.Selector == ":root:not([data-theme=\"light\"]) " + Add && r.AtContext.Contains("prefers-color-scheme: dark", StringComparison.Ordinal));

        foreach (var (name, dark) in new[] { ("data-theme=dark", explicitDark), ("OS dark, no explicit light", autoDark) })
        {
            dark.Get("color").Should().NotBeNull($"{name}: the dark theme sets its own label colour");
            Ratio(dark.Get("color")!, rule.Get("background-color")!, dark: true).Should().BeGreaterThanOrEqualTo(4.5, $"{name}: the label at rest");
            Ratio(dark.Get("color")!, HoverBackground(), dark: true).Should().BeGreaterThanOrEqualTo(4.5, $"{name}: the label on hover");
        }
        explicitDark.Get("color").Should().Be(autoDark.Get("color"), "both dark paths use the same label colour");
    }
}
