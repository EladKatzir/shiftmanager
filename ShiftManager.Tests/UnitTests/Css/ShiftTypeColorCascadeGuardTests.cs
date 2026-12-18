using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11 (A2): a coloured surface paints with ordinary specificity (the grid) or with its own <c>!important</c> (Month/Week/Day, whose
/// page styles come later). An <c>!important</c> colour or background on the same elements anywhere else would silently beat it, so every
/// one that exists is named here. A new one fails the test, and its author decides whether the coloured state needs a counter-rule.
/// </summary>
public sealed class ShiftTypeColorCascadeGuardTests
{
    private static readonly Regex Surface = new(@"excel-calendar__assignment|worker-cube|row-label|calendar-item|day-item", RegexOptions.Compiled);

    private static readonly string[] Properties = { "color", "background", "background-color", "background-image" };

    [Fact]
    public void EveryImportantColourOrBackground_OnTheColouredSurfaces_IsOnTheKnownList()
    {
        var found = new List<(string File, CssRule Rule, string Property)>();
        var css = Path.Combine(CssTestHelpers.LocateRepoRoot(), "wwwroot", "css");
        foreach (var file in Directory.EnumerateFiles(css, "*.css").Where(f => !f.EndsWith(".min.css", StringComparison.OrdinalIgnoreCase)))
            AddFound(found, Path.GetFileName(file), CssRuleReader.Parse(File.ReadAllText(file)));

        var pages = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages");
        foreach (var file in Directory.EnumerateFiles(pages, "*.cshtml", SearchOption.AllDirectories))
            AddFound(found, Path.GetRelativePath(CssTestHelpers.LocateRepoRoot(), file).Replace('\\', '/'), CssRuleReader.ParseStyleBlocks(File.ReadAllText(file)));

        found.Should().NotBeEmpty("print.css and calendar.css state !important colours for these surfaces");

        // known: the HOME / commitment chips (their own pairs, calendar.css), the print stylesheet (its black-on-white pairs), and this feature's own file
        bool Known((string File, CssRule Rule, string Property) f) =>
            f.File is "print.css" or "shift-type-colors.css"
            || (f.File == "calendar.css" && (f.Rule.Selector.Contains(".chip-home") || f.Rule.Selector.Contains(".chip-commitment")));

        found.Where(f => !Known(f)).Select(f => $"{f.File}: {f.Rule.Selector} {{ {f.Property}: !important }}").Distinct().Should().BeEmpty(
            "a new !important colour/background on the chip, the worker cube, the name cell or an item beats the coloured state");
    }

    private static void AddFound(List<(string, CssRule, string)> found, string file, List<CssRule> rules)
    {
        foreach (var rule in rules.Where(r => Surface.IsMatch(r.Selector)))
            foreach (var d in rule.Declarations.Where(d => d.Important && Properties.Contains(d.Property)))
                found.Add((file, rule, d.Property));
    }
}
