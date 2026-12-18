using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11 (A.3.8 fix 2): the area palette reaches the DARK theme too (the layout's selector list names both dark forms), so a TEXT that
/// is a palette colour could now be a light-theme colour on a dark surface. Every such text gets a dark pin to the token built for text
/// on that theme (<c>--shift-morning-text</c>, ...), in both dark forms (the explicit <c>data-theme="dark"</c> and the dark preference
/// with the theme left on auto), in <c>shift-type-colors.css</c> (the only file this work may add CSS to).
/// Plan 5.2 listed nine known uses; three of them (<c>.drill-chip-branch</c>, <c>.drill-menu-item.dm-molecule</c>, <c>.ab-period-pill-b</c>)
/// lived in <c>justice.css</c>, which Justice batch B6 deleted. They are gone from the product (grep over wwwroot/css, wwwroot/js, Pages and
/// the code: no hit outside the generated FinalProductPublish copy), so six remain.
/// </summary>
public sealed class AreaPaletteDarkTextPinTests
{
    private const string DarkAttribute = ":root[data-theme=\"dark\"]";
    private const string DarkPreference = ":root:not([data-theme=\"light\"])";

    private static readonly Regex PaletteVariable = new(
        @"var\(\s*--(shift-morning|shift-afternoon|shift-night|shift-home|shift-hakam|shift-noon|onduty|chore|vacation)\s*[,)]", RegexOptions.Compiled);

    public static IEnumerable<object[]> KnownUses() => new[]
    {
        // file, the rule's selector as written there, the palette variable, its dark text partner, whether the original rule is !important
        new object[] { "calendar.css", ".excel-calendar__badge--onduty", "--shift-hakam", "--shift-hakam-text", false },
        new object[] { "components.css", ".busy-badge--home", "--shift-home", "--shift-home-text", true },
        new object[] { "components.css", ".busy-badge--chore", "--chore", "--chore-text", true },
        new object[] { "components.css", ".busy-badge--onduty", "--shift-hakam", "--shift-hakam-text", true },
        new object[] { "components.css", ".busy-badge--vacation", "--vacation", "--vacation-text", true },
        new object[] { "site.css", ":root[data-theme=\"dark\"] .rank-badge.officer", "--shift-morning", "--shift-morning-text", false },
    };

    private static List<CssRule> Pins() => CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "shift-type-colors.css"));

    [Theory]
    [MemberData(nameof(KnownUses))]
    public void EveryKnownTextUse_HasADarkPin_ToItsTextPartner_InBothDarkForms(string file, string selector, string paletteVariable, string partner, bool important)
    {
        // the use is real: the original rule still draws its text with the palette variable
        CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", file))
            .Should().Contain(r => r.Selector == selector && (r.Get("color") ?? string.Empty).Contains("var(" + paletteVariable), "the text use exists in {0}", file);

        // the pin targets the element, not the dark selector the rule may already carry
        var target = selector.StartsWith(DarkAttribute + " ", StringComparison.Ordinal) ? selector[(DarkAttribute.Length + 1)..] : selector;
        var pins = Pins();

        var attribute = pins.Where(r => r.Selector == DarkAttribute + " " + target && r.AtContext.Length == 0).ToList();
        attribute.Should().ContainSingle("the explicit dark theme pins {0}", target);
        attribute[0].Get("color").Should().Be($"var({partner})");
        attribute[0].Declaration("color")!.Important.Should().Be(important, "the original rule is{0} !important, the pin must match to win", important ? string.Empty : " not");

        var preference = pins.Where(r => r.Selector == DarkPreference + " " + target && r.AtContext == "@media (prefers-color-scheme: dark)").ToList();
        preference.Should().ContainSingle("the dark preference (theme on auto) pins {0}", target);
        preference[0].Get("color").Should().Be($"var({partner})");
        preference[0].Declaration("color")!.Important.Should().Be(important);

        // the partner is a real token of the dark theme, in both of tokens.css's dark blocks (the explicit theme and the preference)
        CssColor.Tokens(dark: true).Should().ContainKey(partner);
        CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css"))
            .Should().Contain(r => r.Selector == DarkPreference && r.AtContext.Contains("prefers-color-scheme: dark") && r.Has(partner),
                "{0} is declared for the dark preference too", partner);
    }

    [Fact]
    public void NoOtherTextUse_OfAPaletteColour_Exists()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        var found = new SortedSet<string>(StringComparer.Ordinal);

        void Scan(string file, IEnumerable<CssRule> rules)
        {
            foreach (var rule in rules.Where(r => r.Declarations.Any(d => d.Property == "color" && PaletteVariable.IsMatch(d.Value))))
                found.Add($"{file} | {rule.Selector}");
        }

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "wwwroot", "css"), "*.css"))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".min.css", StringComparison.OrdinalIgnoreCase) || name == "tokens.css") continue;
            Scan(name, CssRuleReader.Parse(File.ReadAllText(file)));
        }
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Pages"), "*.cshtml", SearchOption.AllDirectories))
            Scan(Path.GetRelativePath(root, file).Replace('\\', '/'), CssRuleReader.ParseStyleBlocks(File.ReadAllText(file)));

        found.Should().BeEquivalentTo(KnownUses().Select(u => $"{u[0]} | {u[1]}"),
            "a new text colour that is a palette variable needs a dark pin to its -text partner (and a row in KnownUses)");
    }
}
