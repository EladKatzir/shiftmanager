using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// L3 (release 6.3.0 open item): on the <c>/Calendar</c> landing page in the dark theme the text of the Shifts, Chores and On-call
/// cards was nearly invisible. The cards are links, and site.css <c>:root[data-theme="dark"] a { color: var(--primary) }</c> (0,2,1)
/// beat <c>.calendar-card { color: #FFFFFF }</c> (0,1,0), so the text was the primary blue on the card's own blue gradient (1.0:1 and
/// 1.7:1 on the two stops); in the system dark scheme the text stayed white on the (light) dark-token gradient (2.6:1 to 3.0:1).
/// The dark gradients are light, so the cards now take a dark ink there. These tests pin the rule for the explicit dark theme and for
/// the system dark scheme, hover and keyboard focus included, and the contrast of the ink on every gradient stop.
/// </summary>
public class CalendarLandingDarkCardTextTests
{
    private static readonly string[] Cards = { "shifts", "chores", "oncall" };

    // The hover rule of site.css the card text must beat: ":root[data-theme="dark"] a:hover" = (0,3,1).
    private static readonly (int Ids, int Classes, int Types) LinkHover = (0, 3, 1);

    private static List<CssRule> Rules() =>
        CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-landing.css"));

    private static double Luminance(string hex)
    {
        double Channel(int start)
        {
            var c = int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    [Theory]
    [InlineData("")]
    [InlineData(":hover")]
    [InlineData(":focus-visible")]
    public void TheShiftsChoresAndOnCallCards_TakeADarkInk_InTheExplicitDarkTheme(string state)
    {
        var rules = Rules();

        foreach (var card in Cards)
        {
            var selector = $":root[data-theme=\"dark\"] a.calendar-card--{card}{state}";
            var rule = rules.SingleOrDefault(r => r.Selector == selector && r.AtContext.Length == 0);
            rule.Should().NotBeNull($"{selector} sets the card text (the shared dark link rule would otherwise win)");
            rule!.Get("color").Should().Be("#0F172A");
            CssRuleReader.Compare(CssRuleReader.Specificity(selector), LinkHover).Should().BeGreaterThanOrEqualTo(0,
                $"{selector} must not lose to :root[data-theme=\"dark\"] a:hover");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(":hover")]
    public void TheShiftsChoresAndOnCallCards_TakeTheSameInk_InTheSystemDarkScheme(string state)
    {
        var rules = Rules();

        foreach (var card in Cards)
        {
            var selector = $":root:not([data-theme=\"light\"]) a.calendar-card--{card}{state}";
            var rule = rules.SingleOrDefault(r => r.Selector == selector && r.AtContext.Contains("prefers-color-scheme: dark", StringComparison.Ordinal));
            rule.Should().NotBeNull($"{selector} inside the dark media query");
            rule!.Get("color").Should().Be("#0F172A");
        }
    }

    [Fact]
    public void TheDarkInk_IsReadableOnEveryStopOfTheThreeDarkGradients()
    {
        var tokens = CssColor.Tokens(dark: true);
        var rules = Rules();

        foreach (var card in Cards)
        {
            var gradient = rules.Single(r => r.Selector == $":root[data-theme=\"dark\"] .calendar-card--{card}").Get("background")!;
            var stops = Regex.Matches(gradient, @"var\(--[a-z-]+\)").Select(m => CssColor.Resolve(m.Value, tokens)).ToList();
            stops.Should().HaveCount(2, $"the {card} gradient has two token stops");
            foreach (var stop in stops)
                Contrast("#0F172A", stop).Should().BeGreaterThanOrEqualTo(4.5, $"the {card} card text on {stop}");
        }
    }
}
