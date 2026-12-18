using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11 (A.3.4): everything new about coloured shift types is styled from ONE file, <c>wwwroot/css/shift-type-colors.css</c>, and
/// every rule in it is scoped to a marker that only the new markup and data emit, so no existing page can change by accident. Logical
/// properties only (the app is bilingual: no <c>left</c> / <c>right</c>). The file is linked from <c>_Layout.cshtml</c> OUTSIDE the
/// area-palette <c>@if</c> (inside it the file would load only for areas that have a palette) and before the print stylesheet.
/// Batch A1 owns the preview and swatch rules; the markers of the calendar surfaces are added with their rules in A2.
/// </summary>
public sealed class ShiftTypeColorCssScopeTests
{
    private static readonly Regex Comment = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>The classes that only the new markup emits (A1: the Blueprints preview, its form block and the row swatch).</summary>
    private static readonly string[] Markers = { ".shift-color-preview", ".shift-color-create", ".shift-type-swatch" };

    private static string Css() => Comment.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "shift-type-colors.css"), string.Empty);

    /// <summary>The selector of every rule, including the rules inside an at-rule block (@media), one entry per comma-separated selector.</summary>
    private static List<string> Selectors(string css)
    {
        var selectors = new List<string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{"))
        {
            var text = m.Groups["sel"].Value.Trim();
            if (text.StartsWith('@')) continue; // @media / @supports: its inner rules are listed on their own
            selectors.AddRange(text.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " ")).Where(s => s.Length > 0));
        }
        return selectors;
    }

    [Fact]
    public void EverySelector_CarriesAMarkerOnlyTheNewMarkupEmits()
    {
        var selectors = Selectors(Css());

        selectors.Should().NotBeEmpty();
        selectors.Where(s => !Markers.Any(s.Contains)).Should().BeEmpty(
            "every selector must carry one of {0}, so the file cannot restyle an existing element", string.Join(", ", Markers));
    }

    [Fact]
    public void TheFile_UsesLogicalPropertiesOnly()
    {
        // `left` / `right` as a word: margin-left, padding-right, text-align: left, float: right, an inset
        Regex.Matches(Css(), @"\b(left|right)\b").Select(m => m.Value).Should().BeEmpty("the app is bilingual: use inline-start / inline-end");
    }

    [Fact]
    public void TheLayout_LinksTheFile_OutsideThePaletteIf_AndBeforeThePrintStylesheet()
    {
        var layout = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_Layout.cshtml").Replace("\r\n", "\n");

        var ifAt = layout.IndexOf("@if (__paletteOverride != null)", StringComparison.Ordinal);
        ifAt.Should().BeGreaterThan(0, "the palette block exists");
        var open = layout.IndexOf('{', ifAt);
        var depth = 0;
        var close = -1;
        for (var i = open; i < layout.Length; i++)
        {
            if (layout[i] == '{') depth++;
            else if (layout[i] == '}' && --depth == 0) { close = i; break; }
        }
        close.Should().BeGreaterThan(open, "the palette @if closes (brace-matched)");

        const string link = "<link rel=\"stylesheet\" href=\"~/css/shift-type-colors.css\" asp-append-version=\"true\" />";
        var linkAt = layout.IndexOf(link, StringComparison.Ordinal);
        linkAt.Should().BeGreaterThan(close, "linked after the palette @if closes: inside it, it would load only for areas with a palette");
        layout.IndexOf(link, linkAt + 1, StringComparison.Ordinal).Should().Be(-1, "linked once");
        var printAt = layout.IndexOf("href=\"~/css/print.css\"", StringComparison.Ordinal);
        printAt.Should().BeGreaterThan(linkAt, "linked before the print stylesheet");
    }
}
