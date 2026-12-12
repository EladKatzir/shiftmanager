using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// LEG-01 (D13, D36, D40; AC 20, A part): with the annotation switch ON the day notes that exist today ("A") stay where
/// they are — the date header's chips, the "+N" trigger and the day-notes panel — but are labelled as LEGACY, so nobody
/// takes them for the new Free Text / Cell Notes. Switch OFF: not a byte of that markup changes
/// (<see cref="LegacyDayNoteSwitchOffPinTests"/> pins the bytes; here nothing "legacy" may appear at all).
///
/// <para>The label lives in the server-rendered markup only (the panel script builds no string): the chip gets the
/// <c>excel-calendar__day-note--legacy</c> class and a first tooltip line, the trigger names itself "legacy day notes",
/// the panel is titled "Legacy day notes" and carries <c>cal-day-notes--legacy</c>. The delete × (author or assign tier)
/// and the panel's rows are untouched — <see cref="DayNoteDeleteVisibilityTests"/> pins the rule per persona.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LegacyDayNoteRenderTests
{
    private const string LegacyChipClass = "excel-calendar__day-note excel-calendar__day-note--legacy";

    private readonly RazorPartialRenderer _renderer;

    public LegacyDayNoteRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    /// <summary>Three notes on the first day, one on the second; a wide column shows two chips on the first day.</summary>
    private static ExcelCalendarTableViewModel Grid(bool switchOn, bool allTab = true, int dayWidth = 150) =>
        LegacyDayNoteGridKit.Grid(canWriteNote: true, isReadOnly: false, allTab: allTab, dayWidth: dayWidth,
            annotationConfig: switchOn ? LegacyDayNoteGridKit.SwitchOn() : null);

    private Task<string> RenderAsync(ExcelCalendarTableViewModel model, CultureInfo? culture = null) =>
        _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model, culture);

    private sealed record Chip(string Class, string Title);

    /// <summary>The header chips, in document order: their class list and their DECODED tooltip.</summary>
    private static List<Chip> Chips(string html) =>
        Regex.Matches(html, "<span class=\"(?<cls>excel-calendar__day-note[^\"]*)\" title=\"(?<title>[^\"]*)\" aria-hidden=\"true\">")
            .Select(m => new Chip(m.Groups["cls"].Value, WebUtility.HtmlDecode(m.Groups["title"].Value)))
            .ToList();

    private static string Decoded(string html) => WebUtility.HtmlDecode(html);

    /// <summary>No legacy label of LEG-01 anywhere: the class modifiers, the tooltip line, the trigger's and the panel's names.
    /// (The word "legacy" alone is no test: the grid's own fixture text has it.)</summary>
    private static void ShouldCarryNoLegacyLabel(string html) =>
        html.Should().NotContain("--legacy").And.NotContain("Legacy note").And.NotContain("Legacy day notes");

    private static string Attribute(string html, string tagStart, string attribute)
    {
        var start = html.IndexOf(tagStart, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, tagStart);
        var tag = html[start..html.IndexOf('>', start)];
        var m = Regex.Match(tag, attribute + "=\"(?<v>[^\"]*)\"");
        m.Success.Should().BeTrue($"{attribute} on {tagStart}");
        return WebUtility.HtmlDecode(m.Groups["v"].Value);
    }

    // ---- the chips ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithTheSwitchOn_EveryHeaderChip_CarriesTheLegacyClass()
    {
        var chips = Chips(await RenderAsync(Grid(switchOn: true)));

        chips.Should().HaveCount(3, "two inline chips on the first day (a 150 px column) and the second day's one");
        chips.Should().OnlyContain(c => c.Class == LegacyChipClass);
    }

    [Fact]
    public async Task WithTheSwitchOn_TheChipTooltip_StartsWithTheLegacyLabel_AndKeepsTheOriginalTooltipAfterIt()
    {
        var off = Chips(await RenderAsync(Grid(switchOn: false)));
        var on = Chips(await RenderAsync(Grid(switchOn: true)));

        on.Should().HaveCount(off.Count);
        for (var i = 0; i < on.Count; i++)
            on[i].Title.Should().Be("Legacy note\n" + off[i].Title, "the label is a first line; the text and author lines follow unchanged");
    }

    // ---- the trigger and the panel ------------------------------------------------------------------------------------

    [Fact]
    public async Task WithTheSwitchOn_TheTrigger_NamesItselfLegacyDayNotes()
    {
        var html = await RenderAsync(Grid(switchOn: true));

        var first = Regex.Match(html,
            "class=\"excel-calendar__day-notes-trigger\"[^>]*?data-date=\"2099-01-03\"[^>]*?aria-label=\"(?<l>[^\"]*)\"[^>]*?title=\"(?<t>[^\"]*)\"");
        first.Success.Should().BeTrue("the first day's trigger");
        WebUtility.HtmlDecode(first.Groups["l"].Value).Should().Be("Legacy day notes for 03/01 (3)");
        WebUtility.HtmlDecode(first.Groups["t"].Value).Should().Be("Legacy day notes for 03/01 (3)");
    }

    [Fact]
    public async Task WithTheSwitchOn_ThePanel_IsTitledLegacyDayNotes_AndStyledAsLegacy()
    {
        var html = await RenderAsync(Grid(switchOn: true));

        Regex.Match(html, "<h2 class=\"modal__title\" id=\"calDayNotesTitle\">(?<t>[^<]*)</h2>").Groups["t"].Value
            .Should().Be("Legacy day notes");
        Attribute(html, "<div class=\"cal-day-notes", "class").Should().Be("cal-day-notes modal modal--sm cal-day-notes--legacy");
    }

    [Fact]
    public async Task WithTheSwitchOn_ThePanelsRows_AreExactlyTheLegacyRows()
    {
        var off = await RenderAsync(Grid(switchOn: false));
        var on = await RenderAsync(Grid(switchOn: true));

        Templates(on).Should().Equal(Templates(off), "the rows (text, author, tab badge, delete ×) are the original ones");
        Templates(on).Should().HaveCount(2);
    }

    private static List<string> Templates(string html) =>
        Regex.Matches(html, "<template class=\"excel-calendar__day-notes-template\".*?</template>", RegexOptions.Singleline)
            .Select(m => m.Value).ToList();

    // ---- the switch off ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithTheSwitchOff_NothingIsLabelledLegacy_AndTheTitlesAreTheOriginalOnes()
    {
        var html = await RenderAsync(Grid(switchOn: false));

        ShouldCarryNoLegacyLabel(html);
        Chips(html).Should().OnlyContain(c => c.Class == "excel-calendar__day-note" && !c.Title.StartsWith("Legacy", StringComparison.Ordinal));
        Regex.Match(html, "<h2 class=\"modal__title\" id=\"calDayNotesTitle\">(?<t>[^<]*)</h2>").Groups["t"].Value.Should().Be("Day notes");
        Attribute(html, "<div class=\"cal-day-notes", "class").Should().Be("cal-day-notes modal modal--sm");
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("no scope")]
    [InlineData("no calendar")]
    public async Task AnUnnamedOrDisabledConfig_IsTheSwitchOff(string kind)
    {
        var config = kind switch
        {
            "disabled" => new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = false },
            "no scope" => new AnnotationConfig { ScopeKey = "", CalendarKey = "shifts:1:1", Enabled = true },
            _ => new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "", Enabled = true }
        };
        var model = Grid(switchOn: false);
        model.AnnotationConfig = config;

        var html = await RenderAsync(model);

        ShouldCarryNoLegacyLabel(html);
    }

    // ---- nothing else moves --------------------------------------------------------------------------------------------

    /// <summary>The switch-on markup with the four things the switch is allowed to change put back to what they were: the
    /// grid root's annotation attributes (UI-02/EVT-04), the chip class and its tooltip line, the trigger's name and the
    /// panel's class and title. What is left must be the switch-off grid, byte for byte.</summary>
    private static string BackToSwitchOff(string on)
    {
        var html = on
            .Replace(" data-annotation-scope=\"shifts:1:1\" data-annotation-calendar=\"shifts:1:1\" data-annotation-tab=\"\" data-annotations-enabled", "")
            .Replace(" " + "excel-calendar__day-note--legacy\" title=\"Legacy note&#xA;", "\" title=\"")
            .Replace("aria-label=\"Legacy day notes for", "aria-label=\"Day notes for")
            .Replace("title=\"Legacy day notes for", "title=\"Day notes for")
            .Replace("modal--sm cal-day-notes--legacy\"", "modal--sm\"")
            .Replace(">Legacy day notes</h2>", ">Day notes</h2>");
        return html;
    }

    [Theory]
    [InlineData(true, 150)]
    [InlineData(false, 100)]
    [InlineData(true, 60)]
    public async Task TheSwitchOnGrid_DiffersFromTheSwitchOffGrid_OnlyByTheLegacyLabelling(bool allTab, int dayWidth)
    {
        var off = await RenderAsync(Grid(switchOn: false, allTab, dayWidth));
        var on = await RenderAsync(Grid(switchOn: true, allTab, dayWidth));

        on.Should().NotBe(off).And.Contain("cal-day-notes--legacy", "the panel is labelled whatever the column width");
        BackToSwitchOff(on).Should().Be(off);
    }

    // ---- Hebrew ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task InHebrew_TheLabels_AreHebrew()
    {
        var html = Decoded(await RenderAsync(Grid(switchOn: true), CultureInfo.GetCultureInfo("he-IL")));

        html.Should().Contain("הערה ישנה\n", "the chip tooltip's first line");
        html.Should().Contain(">הערות יום ישנות</h2>", "the panel title");
        html.Should().Contain("הערות יום ישנות ל־", "the trigger's name");
        // the class modifiers are language-neutral and stay; only the English WORDS must not leak into the Hebrew page
        html.Should().NotContain("Legacy note").And.NotContain("Legacy day notes");
    }

    [Fact]
    public async Task InHebrew_WithTheSwitchOff_TheOriginalLabelsRemain()
    {
        var html = Decoded(await RenderAsync(Grid(switchOn: false), CultureInfo.GetCultureInfo("he-IL")));

        html.Should().Contain(">הערות יום</h2>");
        html.Should().NotContain("ישנ");
    }
}
