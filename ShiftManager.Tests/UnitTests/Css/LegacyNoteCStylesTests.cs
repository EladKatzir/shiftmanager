using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// LEG-02 CSS guards: what a legacy overview note ("C") looks like when it opens its details lives ONLY in the LEG-02 section
/// of <c>wwwroot/css/calendar-annotations.css</c> (linked with the switch on) — never in <c>calendar.css</c> /
/// <c>components.css</c>. A note that opens something says so with a pointer; the Overview note text also reads as a link-like
/// note with a dashed underline of its text. The section declares no box metric, no border, no outline (a chip's box must be
/// the same with the switch on and off) and no colour (so there is no contrast to guard), no <c>!important</c>, and sits
/// BEFORE the LEG-03 section, which stays the last one of the file.
/// </summary>
public class LegacyNoteCStylesTests
{
    private const string Banner = "LEG-02";
    private const string Scope = ".excel-calendar[data-legacy-note-scope]";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Raw => CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");

    private static string Section
    {
        get
        {
            var raw = Raw;
            var label = raw.IndexOf(Banner + ":", StringComparison.Ordinal);
            label.Should().BeGreaterThan(-1, "the section is labelled");
            var start = raw.LastIndexOf("/*", label, StringComparison.Ordinal);
            var next = raw.IndexOf("/* ====", label, StringComparison.Ordinal);
            return CommentRegex.Replace(next < 0 ? raw[start..] : raw[start..next], "");
        }
    }

    private static List<(string Selector, string Body)> Rules(string css) =>
        Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}")
            .SelectMany(m => m.Groups["sel"].Value.Split(',').Select(s => (Regex.Replace(s.Trim(), @"\s+", " "), m.Groups["body"].Value)))
            .ToList();

    [Theory]
    [InlineData("calendar.css")]
    [InlineData("components.css")]
    public void TheProtectedStylesheets_HoldNoLegacyOverviewNoteRule(string file)
    {
        CssTestHelpers.ReadRepoFile("wwwroot", "css", file).Should().NotContain("data-legacy-note=\"C\"");
    }

    [Fact]
    public void TheSection_SitsBeforeTheLeg03Section_WhichStaysTheLastOneOfTheFile()
    {
        var raw = Raw;
        var mine = raw.IndexOf(Banner + ":", StringComparison.Ordinal);
        var leg03 = raw.IndexOf("LEG-03:", StringComparison.Ordinal);
        mine.Should().BeGreaterThan(-1);
        leg03.Should().BeGreaterThan(mine, "LEG-02's section goes in front of LEG-03's banner (a test of LEG-03 requires its banner to be the last)");
        raw.IndexOf("/* ====", leg03, StringComparison.Ordinal).Should().Be(-1);
        Section.Should().NotContain("LEG-03:");
    }

    [Fact]
    public void TheSection_NeedsNoImportant_UsesLogicalPropertiesOnly_AndTokens()
    {
        Section.Should().NotContain("!important");
        Regex.IsMatch(Section, @"(?<![\w-])(margin|padding|border)-(left|right|top|bottom)\s*:").Should().BeFalse();
        Regex.IsMatch(Section, @"(?<![\w-])(left|right|top|bottom|text-align)\s*:\s*(left|right)?").Should().BeFalse();
        Regex.IsMatch(Section, @"#[0-9A-Fa-f]{3,8}\b|rgba?\(|hsla?\(").Should().BeFalse("colours come from the theme tokens");
    }

    [Fact]
    public void EveryRule_IsScopedToAGridThatNamesALegacyScope_AndToAFlaggedNote()
    {
        var rules = Rules(Section);

        rules.Should().NotBeEmpty();
        foreach (var (selector, _) in rules)
        {
            selector.Should().StartWith(Scope + " ", "the switch off (no scope attribute) never matches");
            selector.Should().Contain("[data-legacy-note=\"C\"]");
        }
    }

    [Theory]
    [InlineData(".excel-calendar__note")]
    [InlineData(".excel-calendar__assignment")]
    [InlineData(".excel-calendar__badge--note")]
    public void ANoteThatOpensItsDetails_SaysSoWithAPointer(string element)
    {
        var selector = Scope + " " + element + "[data-legacy-note=\"C\"]";

        var body = string.Join("\n", Rules(Section).Where(r => r.Selector == selector).Select(r => r.Body));

        body.Should().NotBeEmpty($"a rule for '{selector}' must exist");
        Regex.IsMatch(body, @"cursor\s*:\s*pointer\s*;").Should().BeTrue();
    }

    [Fact]
    public void NoRuleOfTheSection_DeclaresABoxMetric_ABorder_AnOutline_OrAColour()
    {
        var forbidden = new[]
        {
            "padding", "margin", "font-size", "font-weight", "line-height", "height", "min-height", "max-height", "width",
            "min-width", "gap", "display", "letter-spacing", "transform", "position", "border", "outline", "color", "background"
        };
        foreach (var (selector, body) in Rules(Section))
        foreach (var property in forbidden)
            Regex.IsMatch(body, @"(?<![\w-])" + Regex.Escape(property) + @"[\w-]*\s*:").Should().BeFalse(
                $"'{property}' in '{selector}' would change the box or the colour of a note that sits in a tight cell");
    }

    [Fact]
    public void TheOverviewNoteText_GetsADashedUnderline_SoItReadsAsOpenable_WithoutTakingRoom()
    {
        var body = string.Join("\n", Rules(Section).Where(r => r.Selector == Scope + " .excel-calendar__note[data-legacy-note=\"C\"]").Select(r => r.Body));

        body.Should().Contain("text-decoration-line: underline").And.Contain("text-decoration-style: dashed");
        string.Join("\n", Rules(Section).Where(r => r.Selector == Scope + " .excel-calendar__note[data-legacy-note=\"C\"]:hover").Select(r => r.Body))
            .Should().Contain("text-decoration-style: solid");
    }
}
