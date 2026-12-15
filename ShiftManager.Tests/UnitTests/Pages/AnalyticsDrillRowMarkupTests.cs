using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-11 (O4a + the attribute-encoding class). <c>Pages/Admin/Analytics.cshtml</c> used to emit attributes through a Razor
/// expression that returns a whole <c>name="value"</c> string, for example
/// <c>@(drillHref == "" ? "" : $"data-drill-href=\"{drillHref}\"")</c>. Razor HTML-encodes the string an <c>@(...)</c> expression
/// returns, so the quote characters reach the browser as <c>&amp;quot;</c>: <c>tabindex</c> arrives as the text <c>"0"</c> (not a
/// number, the row is not focusable) and <c>data-drill-href</c> arrives with a literal quote at both ends (the script navigates to
/// a wrong URL). The same trick on the locked rows' <c>style</c> and on the sparkline's <c>stroke-dasharray</c> produced values the
/// browser ignores.
///
/// <para>The fix is plain markup: <c>name="@(condition ? value : null)"</c>. Razor drops an attribute whose value is <c>null</c> and
/// encodes the value correctly for the attribute.</para>
///
/// <para><b>Why a source scan.</b> The page cannot be rendered by <c>RazorPartialRenderer</c> (it sets its own layout and needs a
/// full page model); the encoding rule is Razor's, so the scan checks the one thing the page controls: no <c>@(...)</c> expression
/// of this file may contain an escaped quote after an equals sign (<c>=\"</c>), which is how a whole attribute is built in C#.
/// <see cref="Scan_FlagsTheBrokenIdiom_AndAcceptsThePlainForm"/> pins the matcher itself. The served result is Phase B (browser).</para>
/// </summary>
public sealed class AnalyticsDrillRowMarkupTests
{
    /// <summary>The page, read from the repository (the same text the Razor compiler sees).</summary>
    private static string PageSource() => CssTestHelpers.ReadRepoFile("Pages", "Admin", "Analytics.cshtml");

    /// <summary>Lines (1-based) that build a whole attribute in a Razor expression: an <c>@(</c> followed, on the same line, by <c>=\"</c>.</summary>
    internal static List<int> QuotedAttributeLines(string source)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        var hits = new List<int>();
        for (var i = 0; i < lines.Length; i++)
        {
            var at = lines[i].IndexOf("@(", StringComparison.Ordinal);
            if (at < 0) continue;
            if (lines[i].IndexOf("=\\\"", at, StringComparison.Ordinal) >= 0) hits.Add(i + 1);
        }
        return hits;
    }

    [Fact]
    public void Analytics_NoRazorExpression_BuildsAWholeAttribute()
    {
        var offenders = QuotedAttributeLines(PageSource());

        offenders.Should().BeEmpty(
            "Razor HTML-encodes what an @(...) expression returns, so an attribute built as a string reaches the browser with &quot; " +
            "around its value (tabindex=\"0\" becomes the text \"0\"; data-drill-href starts with a quote). Offending line numbers: " +
            string.Join(", ", offenders));
    }

    [Fact]
    public void Analytics_DrillRow_EmitsTabindexRoleAndHrefAsPlainAttributes()
    {
        var source = PageSource().Replace("\r\n", "\n");

        // name="@(cond ? value : null)" - Razor omits the attribute for null and encodes the value correctly.
        Regex.IsMatch(source, @"tabindex\s*=\s*""@\(.*\bnull\b.*""0"".*\)""").Should().BeTrue("the drillable row must be focusable (tabindex=\"0\")");
        Regex.IsMatch(source, @"role\s*=\s*""@\(.*\bnull\b.*""row"".*\)""").Should().BeTrue("the drillable row keeps role=\"row\"");
        Regex.IsMatch(source, @"data-drill-href\s*=\s*""@\(.*\bnull\b.*\bdrillHref\b.*\)""")
            .Should().BeTrue("the row's drill target is read by justice.js from data-drill-href");
    }

    [Fact]
    public void Analytics_LockedRowDimming_AndSparklineDash_UsePlainAttributes()
    {
        var source = PageSource().Replace("\r\n", "\n");

        // The locked rows' dimming and dashed sparkline were also built as strings (never applied). The sparkline keeps its own
        // plain style attribute; fix round 1 (M-3): the text carriers (the two dev pills and the delta badge) do NOT dim themselves,
        // the row's `tr.locked { opacity }` already dims them, and a second inline opacity multiplied the two (contrast).
        Regex.Matches(source, @"style\s*=\s*""@\(isLocked \? ""opacity:\.\d;"" : null\)""").Count
            .Should().BeGreaterThanOrEqualTo(1, "the sparkline svg carries a plain style attribute for locked rows");
        Regex.IsMatch(source, @"stroke-dasharray\s*=\s*""@\(isLocked \? ""4 2"" : null\)""").Should().BeTrue();
    }

    [Fact]
    public void Analytics_LockedRow_TextCarriers_AreDimmedOnlyByTheRowRule()
    {
        var source = PageSource().Replace("\r\n", "\n");

        var tags = Regex.Matches(source, @"<span[^>]*class=""[^""]*(?:dev-pill|delta-badge)[^""]*""[^>]*>");
        tags.Count.Should().BeGreaterThanOrEqualTo(3, "two dev pills and the delta badge");
        foreach (Match tag in tags)
            tag.Value.Should().NotContain("opacity", "tr.locked already dims the row; an inline opacity here multiplies with it: " + tag.Value);
    }

    [Fact]
    public void Scan_FlagsTheBrokenIdiom_AndAcceptsThePlainForm()
    {
        // The idiom found on the page before PT-11 (a verbatim copy of the two row attributes and a style).
        const string broken =
            "<tr class=\"x\"\n" +
            "    @(string.IsNullOrEmpty(drillHref) ? \"\" : \"tabindex=\\\"0\\\" role=\\\"row\\\"\")\n" +
            "    @(string.IsNullOrEmpty(drillHref) ? \"\" : $\"data-drill-href=\\\"{drillHref}\\\"\")>\n" +
            "<span @(isLocked ? \"style=\\\"opacity:.7;\\\"\" : \"\")>x</span>\n";
        QuotedAttributeLines(broken).Should().Equal(2, 3, 4);

        const string plain =
            "<tr class=\"x\"\n" +
            "    tabindex=\"@(string.IsNullOrEmpty(drillHref) ? null : \"0\")\"\n" +
            "    data-drill-href=\"@(string.IsNullOrEmpty(drillHref) ? null : drillHref)\">\n" +
            "<span style=\"@(isLocked ? \"opacity:.7;\" : null)\">x</span>\n";
        QuotedAttributeLines(plain).Should().BeEmpty();
    }
}
