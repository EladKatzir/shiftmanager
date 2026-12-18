using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11 (A2, 5.5.3): the colour of every state of a coloured custom shift type is READABLE in both themes. The pairs are not
/// restated here: they are read from the CSS itself (<c>wwwroot/css/shift-type-colors.css</c>: each state sets <c>--stc-bg</c> and
/// <c>--stc-ink</c>) and resolved against <c>tokens.css</c> for the theme, so changing a percentage or a token breaks a test, not a screen.
/// The golden colours are the 25 distinct rows of plan 5.5.1, with their pale contrast in the light and the dark theme.
/// </summary>
public sealed class ShiftTypeColorContrastTests
{
    private const double Aa = 4.5;

    /// <summary>hex, pale contrast light, pale contrast dark (plan 5.5.1; the lower-case #ffff00 row is the same colour as #FFFF00).</summary>
    private static readonly (string Hex, double PaleLight, double PaleDark)[] Golden =
    {
        ("#000000", 7.81, 15.07), ("#FFFFFF", 16.47, 4.99), ("#FF0000", 9.65, 10.88), ("#00FF00", 14.01, 6.13),
        ("#0000FF", 8.44, 12.83), ("#FFFF00", 15.85, 5.30), ("#00FFFF", 14.63, 5.73), ("#FF00FF", 10.28, 9.66),
        ("#808080", 11.66, 9.03), ("#777777", 11.36, 9.42), ("#767676", 11.32, 9.46), ("#757575", 11.29, 9.50),
        ("#CF0DCC", 9.97, 10.61), ("#038901", 10.80, 9.80), ("#028904", 10.80, 9.80), ("#3B82F6", 11.56, 8.86),
        ("#3D5A80", 10.32, 10.78), ("#008000", 10.56, 10.15), ("#800080", 8.91, 12.73), ("#F8E7B1", 15.48, 5.59),
        ("#FFB547", 13.90, 6.73), ("#E8EDF5", 15.71, 5.43), ("#1A2332", 8.75, 13.43), ("#F8F8F8", 16.18, 5.16),
        ("#202A3A", 8.94, 13.09),
    };

    private static readonly bool[] BothThemes = { false, true };

    public static IEnumerable<object[]> Rows() =>
        from dark in BothThemes
        from g in Golden
        select new object[] { g.Hex, g.PaleLight, g.PaleDark, dark };

    private static List<CssRule> Rules() => CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "shift-type-colors.css"));

    /// <summary>The rules (outside print) that set the variable pair of one state, picked by the selector.</summary>
    private static List<CssRule> StateRules(Func<string, bool> selector) =>
        Rules().Where(r => !r.InPrint && r.Has("--stc-bg") && selector(r.Selector)).ToList();

    private static bool Annotations(string s) => s.Contains(".excel-calendar[data-annotations-enabled]", StringComparison.Ordinal);

    private static bool NoAnnotations(string s) => s.Contains(".excel-calendar:not([data-annotations-enabled])", StringComparison.Ordinal);

    /// <summary>The SOLID states: the name cell (the row), the chip (its worker cube inherits the pair) and a Month/Week/Day item.</summary>
    private static readonly (string Name, Func<string, bool> Pick)[] SolidStates =
    {
        ("name cell", s => s.Contains("[data-type-colored]") && !s.Contains(":has(")),
        ("chip", s => s.Contains(".chip-type-colored") && !s.Contains("--past") && !s.Contains(".is-busy-elsewhere")),
        ("item", s => s.Contains(".shift-type-colored") && !s.Contains(".other") && !s.Contains("past-date") && !s.Contains("other-month")),
    };

    /// <summary>The PALE states, each with the selector that proves the rule belongs to it.</summary>
    private static readonly (string Name, Func<string, bool> Pick)[] PaleStates =
    {
        ("past day, annotations on", s => Annotations(s) && s.Contains(".excel-calendar__cell--past") && s.Contains(".chip-type-colored")),
        ("past day, annotations off", s => NoAnnotations(s) && s.Contains(".excel-calendar__cell--past") && s.Contains(".chip-type-colored")),
        ("busy elsewhere", s => s.Contains(".chip-type-colored") && s.Contains(".is-busy-elsewhere")),
        ("other person's item", s => s.Contains(".shift-type-colored") && s.Contains(".other")),
        ("Month past day", s => s.Contains(".calendar-cell.past-date") && s.Contains(".shift-type-colored")),
        ("Month other-month day", s => s.Contains(".calendar-cell.other-month") && s.Contains(".shift-type-colored")),
        ("Week past column", s => s.Contains(".week-column.past-date") && s.Contains(".shift-type-colored")),
    };

    private static Dictionary<string, string> Variables(string hex, bool dark)
    {
        var vars = CssColor.Tokens(dark);
        var text = ColorUtilities.ReadableTextOn(hex)!;
        vars["--type-fill"] = hex;
        vars["--type-text"] = text;
        vars["--row-color"] = hex;
        vars["--row-text"] = text;
        return vars;
    }

    private static double Contrast(CssRule rule, IReadOnlyDictionary<string, string> vars)
    {
        var bg = CssColor.Resolve(rule.Get("--stc-bg")!, vars);
        var ink = CssColor.Resolve(rule.Get("--stc-ink")!, vars);
        return ColorUtilities.ContrastRatio(ink, bg);
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void EveryState_OfTheColour_IsReadable_InTheTheme(string hex, double paleLight, double paleDark, bool dark)
    {
        var vars = Variables(hex, dark);
        var failures = new List<string>();

        foreach (var (name, pick) in SolidStates)
        {
            var rules = StateRules(pick);
            rules.Should().NotBeEmpty("the solid state '{0}' has a rule that sets --stc-bg / --stc-ink", name);
            foreach (var rule in rules)
            {
                var ratio = Contrast(rule, vars);
                if (ratio < Aa) failures.Add($"{name} {rule.Selector}: {ratio:0.00}");
            }
        }

        var expectedPale = dark ? paleDark : paleLight;
        foreach (var (name, pick) in PaleStates)
        {
            var rules = StateRules(pick);
            rules.Should().NotBeEmpty("the pale state '{0}' has a rule that sets --stc-bg / --stc-ink", name);
            foreach (var rule in rules)
            {
                var ratio = Contrast(rule, vars);
                if (ratio < Aa) failures.Add($"{name} {rule.Selector}: {ratio:0.00}");
                // the plan's table is the contrast of the exact mix; a browser paints the mix rounded to 8 bits per channel (this resolver does the same), so the
                // two differ by up to about 0.5% (the dark theme is the more sensitive). The readability floor above is the guarantee: this only catches a
                // changed percentage or text colour.
                if (Math.Abs(ratio - expectedPale) > expectedPale * 0.01 + 0.01) failures.Add($"{name} {rule.Selector}: {ratio:0.00} but plan 5.5.1 says {expectedPale:0.00}");
            }
        }

        failures.Should().BeEmpty("{0} in the {1} theme", hex, dark ? "dark" : "light");
    }

    [Fact]
    public void ThePaleMinimum_OverTheSixteenStepGrid_StaysAboveTheGuaranteedFloor_InBothThemes()
    {
        var rule = StateRules(PaleStates[0].Pick).Should().ContainSingle().Subject;
        foreach (var dark in new[] { false, true })
        {
            var min = double.MaxValue;
            for (var r = 0; r <= 255; r += 17)
                for (var g = 0; g <= 255; g += 17)
                    for (var b = 0; b <= 255; b += 17)
                    {
                        var hex = $"#{r:X2}{g:X2}{b:X2}";
                        min = Math.Min(min, Contrast(rule, Variables(hex, dark)));
                    }

            min.Should().BeGreaterThanOrEqualTo(dark ? 4.98 : 7.80, "the {0} theme's pale pair never drops below the plan's floor (black on light, white on dark)", dark ? "dark" : "light");
        }
    }

    [Fact]
    public void TheChipButtons_InAColouredChip_AreReadable_InBothThemes()
    {
        foreach (var dark in new[] { false, true })
        {
            var tokens = CssColor.Tokens(dark);

            // the remove button keeps its own opaque pair (calendar.css): danger on danger-soft
            ColorUtilities.ContrastRatio(CssColor.Resolve("var(--danger)", tokens), CssColor.Resolve("var(--danger-soft)", tokens))
                .Should().BeGreaterThanOrEqualTo(Aa, "the remove button of a coloured chip, {0}", dark ? "dark" : "light");

            // the add-trainee button is translucent by default, so a coloured chip gives it an opaque pair of its own
            var add = Rules().Where(r => r.Selector.Contains(".excel-calendar__add-trainee-btn") && r.Selector.Contains(".chip-type-colored") && r.Selector.Contains(":not(:hover)")).ToList();
            add.Should().NotBeEmpty();
            foreach (var rule in add)
            {
                rule.Get("background").Should().Be("var(--surface)");
                rule.Get("color").Should().Be("var(--text)");
                ColorUtilities.ContrastRatio(CssColor.Resolve("var(--text)", tokens), CssColor.Resolve("var(--surface)", tokens))
                    .Should().BeGreaterThanOrEqualTo(Aa, "the add-trainee button of a coloured chip, {0}", dark ? "dark" : "light");
            }
        }
    }

    [Fact]
    public void ThePalePercentage_IsAtMostThirty_AndMixesWithTheSurface()
    {
        var pale = Rules().Where(r => r.Has("--stc-bg") && r.Get("--stc-bg")!.StartsWith("color-mix", StringComparison.Ordinal)).ToList();
        pale.Should().NotBeEmpty();
        foreach (var rule in pale)
        {
            var m = Regex.Match(rule.Get("--stc-bg")!, @"^color-mix\(in srgb, var\(--type-fill\) (?<p>\d+)%, var\(--surface\)\)$");
            m.Success.Should().BeTrue("'{0}' mixes the fill with var(--surface), nothing else", rule.Get("--stc-bg"));
            int.Parse(m.Groups["p"].Value, CultureInfo.InvariantCulture).Should().BeLessThanOrEqualTo(30, "a paler share than 30% keeps the theme text readable (plan 5.5.1)");
            rule.Get("--stc-ink").Should().Be("var(--text)", "a pale state uses the theme text, not the fill's own readable text");
        }
    }

    [Fact]
    public void TheLegendSwatch_HasAnOutline_OfTheStrongBorderToken()
    {
        var swatch = Rules().Where(r => r.Selector == ".shift-type-legend__swatch").ToList();
        swatch.Should().NotBeEmpty();
        swatch.Any(r => (r.Get("outline") ?? string.Empty).Contains("var(--border-strong)")).Should().BeTrue(
            "a light colour on the white page (and a dark one on the dark page) needs a ring to be seen");
    }
}
