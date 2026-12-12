using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Pages;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// LEG-03: what the grid markup says about a person note (type B) once the annotation switch is ON for the grid
/// (<see cref="ExcelCalendarTableViewModel.LegacyNotesEnabled"/>, decided by the grid component): a text-entry CHIP that has
/// an entry id of its own, and a text-entry BADGE whose id the page builder named
/// (<see cref="ExcelCalendarOverlay.TextEntryIds"/>), carry <c>data-legacy-note="B"</c> + <c>data-legacy-id</c> as the LAST
/// attributes of their tag (Razor stops treating the attributes after a dynamic piece as conditional, so anything placed
/// earlier would turn an omitted <c>title</c> into <c>title=""</c> and change the switch-off markup); the grid root carries
/// the scope they are opened under (<c>data-legacy-note-scope</c>). Everything else — and everything with the flag off,
/// ids or not — stays byte-identical (the SHA-256 pins of <see cref="LegacyNoteSwitchOffPinTests"/> say it against BASE;
/// here it is said by comparison).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LegacyNoteMarkupTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);

    private readonly RazorPartialRenderer _renderer;

    public LegacyNoteMarkupTests(RazorPartialRenderer renderer) => _renderer = renderer;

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

    /// <summary>The opening tags of the text-entry chips of a rendered row.</summary>
    private static List<string> TextChipTags(string html) =>
        Regex.Matches(html, "<div class=\"excel-calendar__assignment[^>]*data-entry-type=\"text\"[^>]*>").Select(m => m.Value).ToList();

    private static List<string> BadgeTags(string html) =>
        Regex.Matches(html, "<span class=\"excel-calendar__text-entry\"[^>]*>").Select(m => m.Value).ToList();

    // ---- chips -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ATextEntryChipWithAnId_CarriesTheLegacyNoteAttributes_AsTheLastOnesOfItsTag()
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(LegacyNoteSwitchOffPinTests.ByPersonRow(), "shifts", legacy: true));

        var tags = TextChipTags(html);
        tags.Should().HaveCount(4, "the fixture draws four note chips");
        foreach (var (id, tag) in new[] { 5, 6, 7, 8 }.Zip(tags))
            tag.Should().EndWith($" data-legacy-note=\"B\" data-legacy-id=\"{id}\">", "the attributes are the last thing in the tag, with one space each");
    }

    [Fact]
    public async Task OnlyANoteChipWithARealId_IsOpenable_NotAShiftChip_NotAnOverlayChip()
    {
        var row = LegacyNoteSwitchOffPinTests.ByPersonRow();
        row.Cells[Start].Assignments.Add(new ExcelCalendarAssignment { Id = 0, Name = "Unsaved", UserId = 21, Role = "text-entry" });
        row.Cells[Start].Assignments.Add(new ExcelCalendarAssignment { Id = 0, Name = "Desk note", Role = "overview-note" });

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(row, "shifts", legacy: true));

        Regex.Matches(html, "data-legacy-note=\"B\"").Count.Should().Be(4, "chips 5, 6, 7 and 8 only");
        html.Should().NotContain("data-legacy-id=\"0\"").And.NotContain("data-legacy-id=\"11\"", "the shift chip is not a person note");
    }

    [Fact]
    public async Task TheChipsVerdictOnTheRemoveButton_IsStillTheServersAnswer_NotChangedByTheLegacyFlag()
    {
        var plain = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(LegacyNoteSwitchOffPinTests.ByPersonRow(), "shifts", legacy: false));
        var legacy = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(LegacyNoteSwitchOffPinTests.ByPersonRow(), "shifts", legacy: true));

        // removing the two attributes of each note chip gives back exactly the plain markup
        Regex.Replace(legacy, " data-legacy-note=\"B\" data-legacy-id=\"[0-9]+\"", "").Should().Be(plain);
    }

    // ---- badges ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ATextEntryBadge_WhoseIdIsKnown_CarriesTheLegacyNoteAttributes_AsTheLastOnesOfItsTag()
    {
        var row = LegacyNoteSwitchOffPinTests.ByShiftRow();
        row.Cells[Start].Overlay!.TextEntryIds = new List<int> { 701, 702 };
        row.Cells[Start.AddDays(1)].Overlay!.TextEntryIds = new List<int> { 703 };

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(row, "shifts", legacy: true));

        var tags = BadgeTags(html);
        tags.Should().HaveCount(3);
        tags[0].Should().Be("<span class=\"excel-calendar__text-entry\" title=\"Left early\" data-legacy-note=\"B\" data-legacy-id=\"701\">");
        tags[1].Should().EndWith(" data-legacy-note=\"B\" data-legacy-id=\"702\">");
        tags[2].Should().EndWith(" data-legacy-note=\"B\" data-legacy-id=\"703\">");
    }

    [Fact]
    public async Task ABadgeWhoseIdIsNotKnown_StaysPlainText()
    {
        var row = LegacyNoteSwitchOffPinTests.ByShiftRow();
        row.Cells[Start].Overlay!.TextEntryIds = new List<int> { 701 };   // two texts, one id: the second is unknown

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(row, "shifts", legacy: true));

        var tags = BadgeTags(html);
        tags[0].Should().Contain("data-legacy-id=\"701\"");
        tags[1].Should().NotContain("data-legacy").And.EndWith("\">");
        tags[2].Should().NotContain("data-legacy", "that cell has no ids at all");
    }

    [Fact]
    public async Task TheBadgeText_IsStillEncoded_AndNeverCopiedIntoTheLegacyAttributes()
    {
        var row = LegacyNoteSwitchOffPinTests.ByShiftRow();
        row.Cells[Start].Overlay!.TextEntryIds = new List<int> { 701, 702 };

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(row, "shifts", legacy: true));

        html.Should().NotContain("<b>x</b>", "the stored text is HTML-encoded by Razor");
        Regex.Matches(html, "data-legacy-[a-z]+=\"([^\"]*)\"").Select(m => m.Groups[1].Value)
            .Should().OnlyContain(v => v == "B" || Regex.IsMatch(v, "^[0-9]+$"), "the only values are the kind and integers");
    }

    // ---- a badge that names its own scope (On-Call "all areas", R126b) ----------------------------------------------------------

    [Fact]
    public async Task ABadgeThatNamesItsOwnScope_CarriesItAsTheLastAttributeOfItsTag()
    {
        var row = LegacyNoteSwitchOffPinTests.ByShiftRow();
        row.Cells[Start].Overlay!.TextEntryIds = new List<int> { 701, 702 };
        row.Cells[Start].Overlay!.TextEntryScopeKeys = new List<string?> { "onduty:2", null };

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(row, "shifts", legacy: true));

        var tags = BadgeTags(html);
        tags[0].Should().Be("<span class=\"excel-calendar__text-entry\" title=\"Left early\" data-legacy-note=\"B\" data-legacy-id=\"701\" data-legacy-scope=\"onduty:2\">");
        tags[1].Should().EndWith(" data-legacy-note=\"B\" data-legacy-id=\"702\">", "no scope of its own: the grid's applies");
        tags[1].Should().NotContain("data-legacy-scope");
    }

    [Fact]
    public async Task ABadgeWithoutAnId_NeverCarriesAScope()
    {
        var row = LegacyNoteSwitchOffPinTests.ByShiftRow();
        row.Cells[Start].Overlay!.TextEntryIds = new List<int> { 0, 702 };           // the first holder's note cannot open
        row.Cells[Start].Overlay!.TextEntryScopeKeys = new List<string?> { "onduty:2", "onduty:3" };

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(row, "shifts", legacy: true));

        var tags = BadgeTags(html);
        tags[0].Should().NotContain("data-legacy", "no id, no scope: plain text");
        tags[1].Should().EndWith(" data-legacy-note=\"B\" data-legacy-id=\"702\" data-legacy-scope=\"onduty:3\">");
    }

    [Fact]
    public async Task TheOwnScope_IsEncoded_NeverRawMarkup()
    {
        var row = LegacyNoteSwitchOffPinTests.ByShiftRow();
        row.Cells[Start].Overlay!.TextEntryIds = new List<int> { 701 };
        row.Cells[Start].Overlay!.TextEntryScopeKeys = new List<string?> { "x\"><script>1</script>" };

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(row, "shifts", legacy: true));

        html.Should().NotContain("<script>1</script>");
        BadgeTags(html)[0].Should().Contain("data-legacy-scope=\"x&quot;&gt;&lt;script&gt;1&lt;/script&gt;\"");
    }

    [Fact]
    public async Task WithTheFlagOff_TheScopesOfTheBadges_ChangeNothing()
    {
        var withScopes = LegacyNoteSwitchOffPinTests.ByShiftRow();
        withScopes.Cells[Start].Overlay!.TextEntryIds = new List<int> { 701, 702 };
        withScopes.Cells[Start].Overlay!.TextEntryScopeKeys = new List<string?> { "onduty:2", "onduty:3" };

        var plain = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(LegacyNoteSwitchOffPinTests.ByShiftRow(), "shifts", legacy: false));
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(withScopes, "shifts", legacy: false));

        html.Should().Be(plain);
    }

    // ---- the flag off: ids or not, the bytes are the same -------------------------------------------------------------------

    [Fact]
    public async Task WithTheFlagOff_TheIdsOfTheBadges_ChangeNothing()
    {
        var withIds = LegacyNoteSwitchOffPinTests.ByShiftRow();
        withIds.Cells[Start].Overlay!.TextEntryIds = new List<int> { 701, 702 };
        withIds.Cells[Start.AddDays(1)].Overlay!.TextEntryIds = new List<int> { 703 };

        var plain = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(LegacyNoteSwitchOffPinTests.ByShiftRow(), "shifts", legacy: false));
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(withIds, "shifts", legacy: false));

        html.Should().Be(plain);
        html.Should().NotContain("data-legacy");
    }

    [Theory]
    [InlineData("shifts", true)]
    [InlineData("overview", true)]
    [InlineData("oncall", false)]
    public async Task WithTheFlagOff_NoRowKindCarriesALegacyAttribute(string calendarType, bool readOnly)
    {
        var row = calendarType == "oncall" ? LegacyNoteSwitchOffPinTests.DutyRow()
            : calendarType == "overview" ? LegacyNoteSwitchOffPinTests.OverviewRow() : LegacyNoteSwitchOffPinTests.ByPersonRow();
        foreach (var cell in row.Cells.Values.Where(c => c.Overlay is not null))
            cell.Overlay!.TextEntryIds = Enumerable.Range(901, cell.Overlay!.TextEntryTexts.Count).ToList();

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests_RowView, RowOf(row, calendarType, legacy: false, readOnly));

        html.Should().NotContain("data-legacy-note").And.NotContain("data-legacy-id");
    }

    // ---- the grid ----------------------------------------------------------------------------------------------------------------

    private const string CalendarGridSwitchOffPinTests_RowView = ShiftManager.Tests.UnitTests.ViewComponents.CalendarGridSwitchOffPinTests.RowView;
    private const string GridView = ShiftManager.Tests.UnitTests.ViewComponents.CalendarGridSwitchOffPinTests.GridView;

    [Fact]
    public async Task TheGridRoot_CarriesTheScope_WhenTheFlagIsOn_AndOnlyThen()
    {
        var on = LegacyNoteSwitchOffPinTests.Grid("overview", LegacyNoteSwitchOffPinTests.OverviewRow());
        on.LegacyNotesEnabled = true;
        on.LegacyNoteScopeKey = "overview:5";
        var off = LegacyNoteSwitchOffPinTests.Grid("overview", LegacyNoteSwitchOffPinTests.OverviewRow());
        off.LegacyNoteScopeKey = "overview:5";   // named by the page, but the component did not turn it on

        var htmlOn = await _renderer.RenderAsync(GridView, on);
        var htmlOff = await _renderer.RenderAsync(GridView, off);

        htmlOn.Should().Contain("data-max-col-width=\"")
            .And.MatchRegex("data-max-col-width=\"[0-9]+\" data-legacy-note-scope=\"overview:5\">");
        htmlOff.Should().NotContain("data-legacy-note-scope");
        htmlOff.Should().Be(await _renderer.RenderAsync(GridView, LegacyNoteSwitchOffPinTests.Grid("overview", LegacyNoteSwitchOffPinTests.OverviewRow())),
            "a scope the component did not enable changes nothing");
    }

    [Fact]
    public async Task TheGridRoot_OfAFlagWithoutAScope_CarriesNothing_AndNoChipIsOpenable()
    {
        var grid = LegacyNoteSwitchOffPinTests.Grid("shifts", LegacyNoteSwitchOffPinTests.ByPersonRow());
        grid.LegacyNotesEnabled = true;   // no scope: nothing to open a note under

        var html = await _renderer.RenderAsync(GridView, grid);

        html.Should().NotContain("data-legacy-note-scope").And.NotContain("data-legacy-id");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryRenderPathOfTheGrid_PassesTheFlagToItsRows(bool withGroups)
    {
        var row = LegacyNoteSwitchOffPinTests.ByPersonRow();
        var grid = LegacyNoteSwitchOffPinTests.Grid("shifts", row, LegacyNoteSwitchOffPinTests.ByShiftRow());
        if (withGroups)
        {
            grid.Groups = new List<ExcelCalendarGroup> { new() { Id = "g1", Name = "Group 1", SortOrder = 0, MemberCount = 1 } };
            row.GroupId = "g1";   // the By Person row sits in a group; the other row stays ungrouped
        }
        grid.Rows[1].Cells[Start].Overlay!.TextEntryIds = new List<int> { 701, 702 };
        grid.Rows[1].Cells[Start.AddDays(1)].Overlay!.TextEntryIds = new List<int> { 703 };
        grid.LegacyNotesEnabled = true;
        grid.LegacyNoteScopeKey = "shifts:1:1";

        var html = await _renderer.RenderAsync(GridView, grid);

        html.Should().Contain("data-legacy-note-scope=\"shifts:1:1\"");
        Regex.Matches(html, "data-legacy-note=\"B\" data-legacy-id=\"5\"").Count.Should().Be(1, "the By Person row's chip");
        Regex.Matches(html, "data-legacy-note=\"B\" data-legacy-id=\"70[123]\"").Count.Should().Be(3, "the By Shift row's three badges");
    }

    [Fact]
    public async Task TheScope_IsAttributeEncoded()
    {
        var grid = LegacyNoteSwitchOffPinTests.Grid("overview", LegacyNoteSwitchOffPinTests.OverviewRow());
        grid.LegacyNotesEnabled = true;
        grid.LegacyNoteScopeKey = "overview:5\" onclick=\"x";

        var html = await _renderer.RenderAsync(GridView, grid);

        html.Should().NotContain("onclick=\"x").And.Contain("data-legacy-note-scope=\"overview:5&quot; onclick=&quot;x\"");
    }
}
