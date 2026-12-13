using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Pages;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// LEG-02: what the grid markup says about a legacy overview note ("C") once the annotation switch is ON for the grid
/// (<see cref="ExcelCalendarTableViewModel.LegacyNotesEnabled"/>): every place that draws a C — the note text of an
/// Overview / Team cell, the By Person <c>overview-note</c> chip, the 📋 badge of a By Shift or On-Call cell — carries
/// <c>data-legacy-note="C"</c> + <c>data-legacy-id</c> as the LAST attributes of its tag (the LEG-03 contract: Razor stops
/// treating the attributes after a dynamic piece as conditional, so nothing may follow them), and a badge that holds several
/// people's notes is drawn as ONE BADGE PER NOTE so each opens its own details. With the flag off — ids or not — every byte
/// is BASE's (the SHA-256 pins of <see cref="LegacyNoteCSwitchOffPinTests"/> and <see cref="LegacyNoteSwitchOffPinTests"/>
/// say it; here it is said again over models that CARRY the new ids).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LegacyNoteCMarkupTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);
    private static readonly DateOnly Day2 = Start.AddDays(1);

    private readonly RazorPartialRenderer _renderer;

    public LegacyNoteCMarkupTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static ExcelCalendarRowViewModel RowOf(ExcelCalendarRow row, string calendarType, bool legacy, bool readOnly = false) => new()
    {
        Row = row,
        Days = Enumerable.Range(0, 7).Select(i => Start.AddDays(i)).ToList(),
        Today = new DateOnly(2098, 1, 1),
        IsReadOnly = readOnly,
        HasShiftCount = row.ShiftCount.HasValue,
        RowIndex = 2,
        CalendarType = calendarType,
        LegacyNotesEnabled = legacy
    };

    private Task<string> RenderAsync(ExcelCalendarRowViewModel model) =>
        _renderer.RenderAsync(CalendarGridSwitchOffPinTests.RowView, model);

    private static List<string> NoteSpanTags(string html) =>
        Regex.Matches(html, "<span class=\"excel-calendar__note\"[^>]*>").Select(m => m.Value).ToList();

    private static List<string> NoteBadgeTags(string html) =>
        Regex.Matches(html, "<span class=\"excel-calendar__badge excel-calendar__badge--note\"[^>]*>").Select(m => m.Value).ToList();

    private static List<string> OverviewChipTags(string html) =>
        Regex.Matches(html, "<div class=\"excel-calendar__assignment[^>]*data-role-color=\"overview-note\"[^>]*>").Select(m => m.Value).ToList();

    // ---- the Overview / Team note text ------------------------------------------------------------------------------------

    [Fact]
    public async Task TheNoteText_OfAnOverviewCell_WithAnId_CarriesTheLegacyAttributes_AsTheLastOnesOfItsTag()
    {
        var row = LegacyNoteSwitchOffPinTests.OverviewRow();
        row.Cells[Day2].NoteId = 77;

        var html = await RenderAsync(RowOf(row, "overview", legacy: true, readOnly: true));

        var tag = NoteSpanTags(html).Should().ContainSingle().Subject;
        tag.Should().EndWith(" data-legacy-note=\"C\" data-legacy-id=\"77\">", "the attributes are the last thing of the tag, one space each");
        tag.Should().Contain("title=", "the title stays where it was, before the new attributes");
    }

    [Fact]
    public async Task TheNoteText_WithoutAnId_StaysPlain()
    {
        var row = LegacyNoteSwitchOffPinTests.OverviewRow();   // NoteId = 0

        var html = await RenderAsync(RowOf(row, "overview", legacy: true, readOnly: true));

        NoteSpanTags(html).Should().ContainSingle().Which.Should().NotContain("data-legacy");
    }

    [Fact]
    public async Task TheNoteText_WithTheFlagOff_IsTheBaseBytes_EvenWhenTheModelCarriesAnId()
    {
        var row = LegacyNoteSwitchOffPinTests.OverviewRow();
        row.Cells[Day2].NoteId = 77;

        var html = await RenderAsync(RowOf(row, "overview", legacy: false, readOnly: true));

        LegacyNoteSwitchOffPinTests.Sha(html).Should().Be(LegacyNoteSwitchOffPinTests.PinRowOverviewBadges,
            "with the switch off the Overview row is byte-identical to BASE, a note id or not");
    }

    [Fact]
    public async Task TheAttributeValues_AreOnlyTheKindAndAnInteger_NeverTheNoteText()
    {
        var row = LegacyNoteSwitchOffPinTests.OverviewRow();
        row.Cells[Day2].NoteId = 77;

        var html = await RenderAsync(RowOf(row, "overview", legacy: true, readOnly: true));

        Regex.Matches(html, "data-legacy-(?:note|id)=\"([^\"]*)\"").Select(m => m.Groups[1].Value)
            .Should().OnlyContain(v => v == "C" || Regex.IsMatch(v, "^[0-9]+$"));
        html.Should().NotContain("<note>", "the stored text is HTML-encoded by Razor");
    }

    // ---- the By Person chip ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnOverviewNoteChip_WithAnId_CarriesTheLegacyAttributes_AsTheLastOnesOfItsTag()
    {
        var row = LegacyNoteCSwitchOffPinTests.ByPersonRowWithOverviewChips();
        row.Cells[Start].Assignments.Single(a => a.Role == "overview-note").OverviewNoteId = 31;

        var html = await RenderAsync(RowOf(row, "shifts", legacy: true));

        var tags = OverviewChipTags(html);
        tags.Should().HaveCount(2);
        tags[0].Should().EndWith(" data-legacy-note=\"C\" data-legacy-id=\"31\">");
        tags[1].Should().NotContain("data-legacy", "the second chip has no id: plain text");
    }

    [Fact]
    public async Task AnOverviewNoteChip_AddsNothingButTheTwoAttributes()
    {
        var row = LegacyNoteCSwitchOffPinTests.ByPersonRowWithOverviewChips();
        foreach (var chip in row.Cells.Values.SelectMany(c => c.Assignments).Where(a => a.Role == "overview-note"))
            chip.OverviewNoteId = 31;

        var plain = await RenderAsync(RowOf(LegacyNoteCSwitchOffPinTests.ByPersonRowWithOverviewChips(), "shifts", legacy: true));
        var withIds = await RenderAsync(RowOf(row, "shifts", legacy: true));

        // taking the two attributes off every chip gives back exactly the markup without ids
        Regex.Replace(withIds, " data-legacy-note=\"C\" data-legacy-id=\"[0-9]+\"", "").Should().Be(plain);
    }

    [Theory]
    [InlineData("shifts")]
    [InlineData("chores")]
    public async Task AnOverviewNoteChip_WithTheFlagOff_IsTheBaseBytes_EvenWhenTheModelCarriesAnId(string calendarType)
    {
        var row = LegacyNoteCSwitchOffPinTests.ByPersonRowWithOverviewChips();
        foreach (var chip in row.Cells.Values.SelectMany(c => c.Assignments).Where(a => a.Role == "overview-note"))
            chip.OverviewNoteId = 31;

        var html = await RenderAsync(RowOf(row, calendarType, legacy: false));

        LegacyNoteSwitchOffPinTests.Sha(html).Should().Be(LegacyNoteCSwitchOffPinTests.PinRowByPersonOverviewChips);
    }

    // ---- the 📋 badge of By Shift and On-Call cells -----------------------------------------------------------------------------

    private static ExcelCalendarRow BadgeRow(Action<ExcelCalendarOverlay> arrange)
    {
        var row = LegacyNoteCSwitchOffPinTests.OnCallRowWithOverviewBadge();
        arrange(row.Cells[Start].Overlay!);
        return row;
    }

    [Fact]
    public async Task ACellOfSeveralNotes_IsDrawnAsOneBadgePerNote_EachWithItsOwnTextAndId()
    {
        var row = BadgeRow(o =>
        {
            o.OverviewNoteTexts = new List<string> { "First <i>note</i>", "Second & last" };
            o.OverviewNoteIds = new List<int> { 51, 52 };
        });

        var html = await RenderAsync(RowOf(row, "oncall", legacy: true));

        var tags = NoteBadgeTags(html);
        tags.Should().HaveCount(3, "two notes of the first cell and the single note of the second");
        tags[0].Should().StartWith("<span class=\"excel-calendar__badge excel-calendar__badge--note\" title=\"First ").And
            .EndWith(" data-legacy-note=\"C\" data-legacy-id=\"51\">");
        tags[1].Should().Contain("title=\"Second ").And.EndWith(" data-legacy-note=\"C\" data-legacy-id=\"52\">");
        html.Should().NotContain("<i>note</i>", "the text is encoded");
    }

    [Fact]
    public async Task ABadgeOfASingleNote_WithItsId_CarriesTheLegacyAttributes()
    {
        var row = BadgeRow(o =>
        {
            o.OverviewNoteTexts = new List<string> { "First <i>note</i>", "Second & last" };
            o.OverviewNoteIds = new List<int> { 51, 52 };
        });
        row.Cells[Day2].Overlay!.OverviewNoteTexts = new List<string> { "Single desk note" };
        row.Cells[Day2].Overlay!.OverviewNoteIds = new List<int> { 53 };

        var html = await RenderAsync(RowOf(row, "oncall", legacy: true));

        NoteBadgeTags(html).Last().Should().Contain("title=\"Single desk note\"").And.EndWith(" data-legacy-note=\"C\" data-legacy-id=\"53\">");
    }

    [Fact]
    public async Task ABadgeThatNamesItsOwnScope_CarriesItAsTheLastAttributeOfItsTag()
    {
        var row = BadgeRow(o =>
        {
            o.OverviewNoteTexts = new List<string> { "First <i>note</i>", "Second & last" };
            o.OverviewNoteIds = new List<int> { 51, 52 };
            o.OverviewNoteScopeKeys = new List<string?> { "onduty:2", null };
        });

        var html = await RenderAsync(RowOf(row, "oncall", legacy: true));

        var tags = NoteBadgeTags(html);
        tags[0].Should().EndWith(" data-legacy-note=\"C\" data-legacy-id=\"51\" data-legacy-scope=\"onduty:2\">");
        tags[1].Should().EndWith(" data-legacy-note=\"C\" data-legacy-id=\"52\">", "no scope of its own: the grid's applies");
    }

    [Fact]
    public async Task ANoteWhoseIdIsNotKnown_GetsAPlainBadgeOfItsOwn()
    {
        var row = BadgeRow(o =>
        {
            o.OverviewNoteTexts = new List<string> { "First <i>note</i>", "Second & last" };
            o.OverviewNoteIds = new List<int> { 0, 52 };   // the first holder is staged in a Draft only
        });

        var html = await RenderAsync(RowOf(row, "oncall", legacy: true));

        var tags = NoteBadgeTags(html);
        tags[0].Should().NotContain("data-legacy");
        tags[1].Should().Contain("data-legacy-id=\"52\"");
    }

    [Fact]
    public async Task WhenTheListsDoNotLineUp_TheAggregatedBadgeIsDrawn_Plain()
    {
        var row = BadgeRow(o =>
        {
            o.OverviewNoteTexts = new List<string> { "First <i>note</i>", "Second & last" };
            o.OverviewNoteIds = new List<int> { 51 };   // one id for two texts: nothing can be trusted
        });

        var html = await RenderAsync(RowOf(row, "oncall", legacy: true));

        var tags = NoteBadgeTags(html);
        tags.Should().HaveCount(2, "one aggregated badge per cell, as before");
        tags.Should().OnlyContain(t => !t.Contains("data-legacy"));
    }

    [Fact]
    public async Task WithoutTheSplitLists_TheLegacyFlagChangesNothing_TheAggregatedBadgeIsToday()
    {
        var row = LegacyNoteCSwitchOffPinTests.OnCallRowWithOverviewBadge();

        var flagOn = await RenderAsync(RowOf(row, "oncall", legacy: true));
        var flagOff = await RenderAsync(RowOf(row, "oncall", legacy: false));

        flagOn.Should().Be(flagOff, "a model without ids has nothing to open");
    }

    [Fact]
    public async Task TheBadge_WithTheFlagOff_IsTheBaseBytes_EvenWhenTheModelCarriesTheSplitLists()
    {
        var row = BadgeRow(o =>
        {
            o.OverviewNoteTexts = new List<string> { "First <i>note</i>", "Second & last" };
            o.OverviewNoteIds = new List<int> { 51, 52 };
            o.OverviewNoteScopeKeys = new List<string?> { "onduty:2", null };
        });
        row.Cells[Day2].Overlay!.OverviewNoteTexts = new List<string> { "Single desk note" };
        row.Cells[Day2].Overlay!.OverviewNoteIds = new List<int> { 53 };

        var html = await RenderAsync(RowOf(row, "oncall", legacy: false));

        LegacyNoteSwitchOffPinTests.Sha(html).Should().Be(LegacyNoteCSwitchOffPinTests.PinRowOnCallOverviewBadge,
            "with the switch off the On-Call row is byte-identical to BASE: one aggregated badge, no attribute");
    }

    [Fact]
    public async Task TheByShiftBadge_FollowsTheSameRule()
    {
        var row = LegacyNoteSwitchOffPinTests.ByShiftRow();
        row.Cells[Start].Overlay!.OverviewNoteTexts = new List<string> { "Desk note" };
        row.Cells[Start].Overlay!.OverviewNoteIds = new List<int> { 61 };

        var on = await RenderAsync(RowOf(row, "shifts", legacy: true));
        var off = await RenderAsync(RowOf(row, "shifts", legacy: false));

        NoteBadgeTags(on).Should().ContainSingle().Which.Should().EndWith(" data-legacy-note=\"C\" data-legacy-id=\"61\">");
        LegacyNoteSwitchOffPinTests.Sha(off).Should().Be(LegacyNoteSwitchOffPinTests.PinRowByShiftBadges);
    }

    // ---- the person-note (B) markup is untouched ---------------------------------------------------------------------------------

    [Fact]
    public async Task TheBMarkup_OfAPersonNoteChip_IsStillB()
    {
        var row = LegacyNoteSwitchOffPinTests.ByPersonRow();

        var html = await RenderAsync(RowOf(row, "shifts", legacy: true));

        Regex.Matches(html, "data-legacy-note=\"B\"").Count.Should().Be(4);
        html.Should().NotContain("data-legacy-note=\"C\"");
    }
}
