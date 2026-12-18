using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11 (A.3.8 fixes 1 and 3): the area palette override in <c>_Layout.cshtml</c> must (1) reach the dark theme: tokens.css redeclares the
/// palette variables under <c>:root[data-theme="dark"]</c> and, for the dark preference, under <c>:root:not([data-theme="light"])</c>, both with
/// a specificity above a plain <c>:root</c>, so the override names all three; (2) re-sanitise every value at the sink (defence in depth: the
/// service validates before persistence, the sink does not trust that); (3) sit between the site stylesheet and shift-type-colors.css / print.css.
/// </summary>
public sealed class AreaPaletteOverrideLayoutTests
{
    private static readonly string[] ExpectedSelectors = { ":root", ":root[data-theme=\"dark\"]", ":root:not([data-theme=\"light\"])" };
    private static readonly string[] PaletteProperties = { "ShiftMorning", "ShiftAfternoon", "ShiftNight", "ShiftHome", "OnDuty", "Chore", "Vacation" };

    private static string Layout() => CssTestHelpers.ReadRepoFile("Pages", "Shared", "_Layout.cshtml").Replace("\r\n", "\n");

    private static string PaletteBlock(string layout)
    {
        var start = layout.IndexOf("var __paletteOverride", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var end = layout.IndexOf("</style>", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return layout[start..end];
    }

    [Fact]
    public void TheSelectorList_HoldsThePlainRoot_AndBothDarkForms()
    {
        var block = PaletteBlock(Layout());
        var styleAt = block.IndexOf("<style id=\"area-palette-override\">", StringComparison.Ordinal);
        styleAt.Should().BeGreaterThan(0);
        var open = block.IndexOf('{', styleAt);
        var selectors = block[(styleAt + "<style id=\"area-palette-override\">".Length)..open].Split(',').Select(s => s.Trim()).ToList();

        selectors.Should().BeEquivalentTo(ExpectedSelectors);
    }

    [Fact]
    public void EveryPaletteValue_IsSanitisedAtTheSink()
    {
        var block = PaletteBlock(Layout());

        var reads = Regex.Matches(block, @"__paletteOverride\??\.(?<p>\w+)").Cast<Match>().ToList();
        reads.Select(m => m.Groups["p"].Value).Distinct().Should().BeEquivalentTo(
            PaletteProperties, "the seven palette values");
        foreach (var read in reads)
        {
            block[..read.Index].Should().EndWith("ColorUtilities.SanitizeHexColor(",
                "__paletteOverride.{0} is read only as the argument of SanitizeHexColor", read.Groups["p"].Value);
        }

        // what the <style> emits are the sanitised locals, never the raw property
        var style = block[block.IndexOf("<style id=\"area-palette-override\">", StringComparison.Ordinal)..];
        style.Should().NotContain("__paletteOverride");
        Regex.Matches(style, @"@:--[\w-]+: @(?<v>\w+);").Cast<Match>().Select(m => m.Groups["v"].Value).Should().OnlyContain(v => v.StartsWith("__pal"));
        Regex.Matches(style, @"@if \(!string.IsNullOrEmpty\((?<v>\w+)\)\)").Count.Should().Be(7, "each of the seven values tests its sanitised local");
    }

    [Fact]
    public void TheOrder_IsThePaletteStyle_ThenOurStylesheet_ThenThePrintStylesheet()
    {
        var layout = Layout();

        var palette = layout.IndexOf("<style id=\"area-palette-override\">", StringComparison.Ordinal);
        var ours = layout.IndexOf("href=\"~/css/shift-type-colors.css\"", StringComparison.Ordinal);
        var print = layout.IndexOf("href=\"~/css/print.css\"", StringComparison.Ordinal);

        palette.Should().BeGreaterThan(0);
        ours.Should().BeGreaterThan(palette);
        print.Should().BeGreaterThan(ours);
    }
}
