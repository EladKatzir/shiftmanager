using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11 (A.3.8 fix 4): an area can replace the calendar palette (<c>--shift-morning</c>, <c>--onduty</c>, ...). A palette colour used
/// as a BACKGROUND must not carry text that assumed the default colour. Every such use in the stylesheets and the page style blocks is
/// listed here with the text colour of the same rule (none: each of these is a small dot, bar, tint or gradient with no text of its own,
/// or a card whose text is white on the gradient and is stated by another rule). A new pair, or a text colour added to a listed rule, fails.
/// </summary>
public sealed class AreaPaletteBackgroundUseTests
{
    private static readonly Regex PaletteVariable = new(
        @"var\(\s*--(shift-morning|shift-afternoon|shift-night|shift-home|shift-hakam|shift-noon|onduty|chore|vacation)\s*[,)]", RegexOptions.Compiled);

    /// <summary>"file | selector | text colour of the same rule ('-' = none)". 26 uses today.</summary>
    private static readonly string[] Known =
    {
        // calendar-landing.css: the card gradients (their text is the card's own white, set on .calendar-card)
        "calendar-landing.css | .calendar-card--shifts | -",
        "calendar-landing.css | .calendar-card--oncall | -",
        "calendar-landing.css | :root[data-theme=\"dark\"] .calendar-card--shifts | -",
        "calendar-landing.css | :root[data-theme=\"dark\"] .calendar-card--oncall | -",
        // calendar.css: indicator dots, line markers and the legend swatches (no text inside)
        "calendar.css | .shift-badge--morning .shift-badge__indicator | -",
        "calendar.css | .shift-badge--afternoon .shift-badge__indicator | -",
        "calendar.css | .shift-badge--night .shift-badge__indicator | -",
        "calendar.css | .shift-badge--home .shift-badge__indicator | -",
        "calendar.css | .shift-badge--hakam .shift-badge__indicator | -",
        "calendar.css | .shift-line__type--morning | -",
        "calendar.css | .shift-line__type--afternoon | -",
        "calendar.css | .shift-line__type--night | -",
        "calendar.css | .shift-line__type--hakam | -",
        "calendar.css | .calendar-legend__color--morning | -",
        "calendar.css | .calendar-legend__color--afternoon | -",
        "calendar.css | .calendar-legend__color--night | -",
        "calendar.css | .calendar-legend__color--hakam | -",
        // components.css: the 10% tints of the Month/Week/Day item classes (the text stays the page text colour)
        "components.css | .shift-morning | -",
        "components.css | .shift-middle | -",
        "components.css | .shift-noon | -",
        "components.css | .shift-night | -",
        "components.css | .onduty-hakam | -",
        // Overview.cshtml: the legend dots
        "Pages/Calendar/Overview.cshtml | .legend-item--vacation .legend-dot | -",
        "Pages/Calendar/Overview.cshtml | .legend-item--shift .legend-dot | -",
        "Pages/Calendar/Overview.cshtml | .legend-item--chore .legend-dot | -",
        "Pages/Calendar/Overview.cshtml | .legend-item--duty .legend-dot | -",
    };

    [Fact]
    public void EveryBackgroundUse_OfAPaletteColour_IsOnTheKnownList_WithItsTextColour()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        var found = new SortedSet<string>(StringComparer.Ordinal);

        void Scan(string file, IEnumerable<CssRule> rules)
        {
            foreach (var rule in rules)
            {
                var uses = rule.Declarations.Any(d => d.Property is "background" or "background-color" or "background-image" && PaletteVariable.IsMatch(d.Value));
                if (!uses) continue;
                found.Add($"{file} | {rule.Selector} | {rule.Get("color") ?? "-"}");
            }
        }

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "wwwroot", "css"), "*.css"))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".min.css", StringComparison.OrdinalIgnoreCase) || name == "tokens.css") continue;
            Scan(name, CssRuleReader.Parse(File.ReadAllText(file)));
        }
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Pages"), "*.cshtml", SearchOption.AllDirectories))
            Scan(Path.GetRelativePath(root, file).Replace('\\', '/'), CssRuleReader.ParseStyleBlocks(File.ReadAllText(file)));

        found.Should().BeEquivalentTo(Known, "a new palette background (or a text colour next to one) must be reviewed with the area palette in mind");
    }
}
