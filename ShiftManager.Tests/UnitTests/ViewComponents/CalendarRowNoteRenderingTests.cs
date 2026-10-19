using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// P0-04 (DEF-HC), render level: the legacy overview note ("C", <see cref="ExcelCalendarCell.Note"/>) must be
/// visible in its cell even when the cell also has chips, and the cell must carry the note as
/// <c>data-legacy-overview-note</c> (for Overview's editor to read) only when
/// <see cref="ExcelCalendarRowViewModel.RenderNoteAttribute"/> / <see cref="ExcelCalendarTableViewModel.RenderNoteAttribute"/>
/// is set. Renders the real partial and the real table view through the P0-10 <see cref="RazorPartialRenderer"/>.
///
/// Before P0-04 the partial rendered the note in an <c>else if</c> of the chips, so a cell with a chip and a note
/// showed no note, the editor scraped that missing element, opened blank, and saving replaced the stored note.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarRowNoteRenderingTests
{
    private const string CalendarRowPartial = "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml";
    private const string CalendarTableView = "~/Pages/Shared/Components/ExcelCalendarTable/Default.cshtml";
    private const string Attribute = "data-legacy-overview-note";
    private static readonly DateOnly Today = new(2026, 10, 14);

    /// <summary>The note element the partial emits: <c>&lt;span class="excel-calendar__note" ...&gt;text&lt;/span&gt;</c>.</summary>
    private static readonly Regex NoteElement =
        new("<span class=\"excel-calendar__note\"([^>]*)>(.*?)</span>", RegexOptions.Singleline);

    /// <summary>A day cell's opening tag (the label cell's class is <c>excel-calendar__row-label</c>, so it never matches).</summary>
    private static readonly Regex DayCellOpeningTag = new("<td class=\"excel-calendar__cell [^>]*>", RegexOptions.Singleline);

    /// <summary>A whole day cell, <c>&lt;td ...&gt;...&lt;/td&gt;</c> (a cell never nests another <c>&lt;td&gt;</c>).</summary>
    private static readonly Regex DayCellMarkup = new("<td class=\"excel-calendar__cell [^>]*>.*?</td>", RegexOptions.Singleline);

    private readonly RazorPartialRenderer _renderer;

    public CalendarRowNoteRenderingTests(RazorPartialRenderer renderer) => _renderer = renderer;

    // ---- builders ---------------------------------------------------------------------------------------------

    public static TheoryData<string> ChipKinds() => new() { "shift", "home", "trainee", "text-entry", "overview-note" };

    private static ExcelCalendarAssignment ChipOfKind(string kind, int id) => kind switch
    {
        "home" => new ExcelCalendarAssignment { Id = id, Name = "Home chip", UserId = 7, IsHome = true, ShiftStart = "08:00", ShiftEnd = "16:00" },
        "trainee" => new ExcelCalendarAssignment { Id = id, Name = "Worker chip", UserId = 7, ShiftTypeId = 3, TraineeUserId = 8, TraineeName = "Trainee chip" },
        "text-entry" => new ExcelCalendarAssignment { Id = id, Name = "Free text chip", Role = "text-entry" },
        "overview-note" => new ExcelCalendarAssignment { Id = id, Name = "Overview note chip", Role = "overview-note" },
        _ => new ExcelCalendarAssignment { Id = id, Name = "Night Watch", UserId = 7, ShiftTypeId = 3 },
    };

    private static ExcelCalendarRowViewModel RowOf(ExcelCalendarCell cell, bool renderNoteAttribute = false) => new()
    {
        Row = new ExcelCalendarRow
        {
            Id = "user-7",
            Label = "Dana Levi",
            Cells = { [Today] = cell },
        },
        Days = new List<DateOnly> { Today },
        Today = Today,
        RenderNoteAttribute = renderNoteAttribute,
    };

    private static ExcelCalendarCell CellWith(string? note, params ExcelCalendarAssignment[] chips)
    {
        var cell = new ExcelCalendarCell { Note = note };
        cell.Assignments.AddRange(chips);
        return cell;
    }

    // ---- readers ----------------------------------------------------------------------------------------------

    private static List<Match> NotesIn(string html) => NoteElement.Matches(html).ToList();

    private static string InnerText(Match note) => WebUtility.HtmlDecode(note.Groups[2].Value);

    /// <summary>The decoded <c>title</c> of a note element, or null when it has none.</summary>
    private static string? TitleOf(Match note)
    {
        var m = Regex.Match(note.Groups[1].Value, "\\stitle=\"([^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    /// <summary>The decoded value of the cell's <c>data-legacy-overview-note</c>, or null when the attribute is absent.</summary>
    private static string? AttributeOf(string cellTag)
    {
        var m = Regex.Match(cellTag, "\\s" + Attribute + "=\"([^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    private static string OnlyDayCellTag(string html)
    {
        var tags = DayCellOpeningTag.Matches(html);
        tags.Should().ContainSingle("the row has exactly one day cell");
        return tags[0].Value;
    }

    // ---- the note is visible behind chips ---------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(ChipKinds))]
    public async Task CellWithChipAndNote_RendersTheNote_AfterTheChip_NotInsideIt(string chipKind)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial,
            RowOf(CellWith("Hand over the keys at 08:00", ChipOfKind(chipKind, 41))));

        var notes = NotesIn(html);
        notes.Should().ContainSingle("a cell with a chip and a legacy note must still show the note (DEF-HC)");
        InnerText(notes[0]).Should().Be("Hand over the keys at 08:00");
        html.Should().MatchRegex("</div>\\s*<span class=\"excel-calendar__note\"",
            "the note is a sibling that follows the chip's closing </div>, not a child of the chip");
    }

    [Fact]
    public async Task CellWithOnlyANote_StillRendersTheNote()
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowOf(CellWith("Only a note")));

        var notes = NotesIn(html);
        notes.Should().ContainSingle();
        InnerText(notes[0]).Should().Be("Only a note");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task CellWithoutANote_RendersNoNoteElement(string? note)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial,
            RowOf(CellWith(note, ChipOfKind("shift", 41)), renderNoteAttribute: true));

        NotesIn(html).Should().BeEmpty();
        html.Should().NotContain(Attribute, "no note means no attribute, even with the flag on");
    }

    [Fact]
    public async Task CellWithOverlayBadgesAndANote_RendersBoth()
    {
        var cell = CellWith("Note beside the badges", ChipOfKind("shift", 41));
        cell.Overlay = new ExcelCalendarOverlay { HasVacation = true, DayAtLabel = "Eilat" };

        var html = await _renderer.RenderAsync(CalendarRowPartial, RowOf(cell));

        NotesIn(html).Should().ContainSingle();
        html.Should().Contain("excel-calendar__badge--vacation");
        html.Should().Contain("excel-calendar__badge--dayat");
    }

    [Fact]
    public async Task ManyChips_StillRenderExactlyOneNote_AfterTheLastChip()
    {
        var chips = Enumerable.Range(1, 12).Select(i => ChipOfKind("shift", 100 + i)).ToArray();

        var html = await _renderer.RenderAsync(CalendarRowPartial, RowOf(CellWith("Twelve chips, one note", chips)));

        Regex.Matches(html, "<div class=\"excel-calendar__assignment[ \"]").Should().HaveCount(12);
        var notes = NotesIn(html);
        notes.Should().ContainSingle();
        notes[0].Index.Should().BeGreaterThan(html.LastIndexOf("excel-calendar__assignment-name", StringComparison.Ordinal),
            "the note comes after every chip");
        html.Should().MatchRegex("</div>\\s*<span class=\"excel-calendar__note\"");
    }

    [Fact]
    public async Task VeryLongNote_IsRenderedInFull_SoOnlyTheCssClampShortensIt()
    {
        // 2000 characters = the Cell Note limit (PDR-08). The two-line clamp is CSS; the server must not truncate,
        // because the editor reads the same text from the attribute and a truncated copy would be saved back.
        var note = string.Concat(Enumerable.Repeat("long note words ", 125))[..2000];
        note.Should().HaveLength(2000);

        var html = await _renderer.RenderAsync(CalendarRowPartial,
            RowOf(CellWith(note, ChipOfKind("shift", 41)), renderNoteAttribute: true));

        var notes = NotesIn(html);
        notes.Should().ContainSingle();
        InnerText(notes[0]).Should().Be(note);
        TitleOf(notes[0]).Should().Be(note, "the title is how a user reads the clamped remainder where there is no editor (Team)");
        AttributeOf(OnlyDayCellTag(html)).Should().Be(note);
    }

    // ---- markup in a note is encoded everywhere it is written ------------------------------------------------

    public static TheoryData<string> MarkupNotes() => new()
    {
        "<script>alert(1)</script>",
        "\"><img src=x onerror=alert(1)>",
        "' onmouseover='alert(1)",
        "\" onmouseover=\"alert(1)",
        "a & b < c > d &amp; &lt;",
        "first line\nsecond <b>line</b>",
    };

    [Theory]
    [MemberData(nameof(MarkupNotes))]
    public async Task NoteMarkup_IsEncoded_InTheElement_TheTitle_AndTheAttribute(string note)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial,
            RowOf(CellWith(note, ChipOfKind("shift", 41)), renderNoteAttribute: true));

        html.Should().NotContain("<script", "a note can never introduce an element");
        html.Should().NotContain("<img");
        html.Should().NotContain("<b>");

        var notes = NotesIn(html);
        notes.Should().ContainSingle();
        InnerText(notes[0]).Should().Be(note);
        TitleOf(notes[0]).Should().Be(note);

        var tag = OnlyDayCellTag(html);
        AttributeOf(tag).Should().Be(note, "the whole note round-trips through the attribute; a stray quote would truncate it");
        tag.Should().Contain("role=\"gridcell\"").And.Contain("tabindex=\"0\"",
            "the cell's own attributes after the note attribute are intact, so no payload escaped the value");
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task HebrewNote_RoundTrips_InBothCultures(string culture)
    {
        const string note = "הערה: מחליף את דני — חשוב \"לבדוק\" ('כן')";

        var html = await _renderer.RenderAsync(CalendarRowPartial,
            RowOf(CellWith(note, ChipOfKind("shift", 41)), renderNoteAttribute: true),
            CultureInfo.GetCultureInfo(culture));

        var notes = NotesIn(html);
        notes.Should().ContainSingle();
        InnerText(notes[0]).Should().Be(note);
        AttributeOf(OnlyDayCellTag(html)).Should().Be(note);
    }

    // ---- the attribute exists only when the flag is set -------------------------------------------------------

    [Fact]
    public async Task FlagOff_NeverRendersTheAttribute_AndTheFlagAddsNothingElse()
    {
        var model = RowOf(CellWith("A note", ChipOfKind("shift", 41)));
        model.RenderNoteAttribute = false;
        var off = await _renderer.RenderAsync(CalendarRowPartial, model);

        off.Should().NotContain(Attribute, "only Overview opts in; Team and every other calendar keep their markup");

        model.RenderNoteAttribute = true;
        var on = await _renderer.RenderAsync(CalendarRowPartial, model);

        AttributeOf(OnlyDayCellTag(on)).Should().Be("A note");
        Regex.Replace(on, "\\s+" + Attribute + "=\"[^\"]*\"", string.Empty).Should().Be(off,
            "the flag adds the one attribute and changes nothing else in the markup");
    }

    [Fact]
    public async Task FlagOn_RendersTheAttribute_OnlyOnCellsThatHaveANote()
    {
        var day2 = Today.AddDays(1);
        var day3 = Today.AddDays(2);
        var model = new ExcelCalendarRowViewModel
        {
            Row = new ExcelCalendarRow
            {
                Id = "user-7",
                Label = "Dana Levi",
                Cells =
                {
                    [Today] = CellWith("Day one note", ChipOfKind("shift", 41)),
                    [day2] = CellWith(null, ChipOfKind("shift", 42)),
                    // day3 has no cell at all
                },
            },
            Days = new List<DateOnly> { Today, day2, day3 },
            Today = Today,
            RenderNoteAttribute = true,
        };

        var html = await _renderer.RenderAsync(CalendarRowPartial, model);

        var tags = DayCellOpeningTag.Matches(html);
        tags.Should().HaveCount(3);
        AttributeOf(tags[0].Value).Should().Be("Day one note");
        AttributeOf(tags[1].Value).Should().BeNull("a cell without a legacy note carries no attribute");
        AttributeOf(tags[2].Value).Should().BeNull("a day with no cell at all carries no attribute");
    }

    // ---- flag off: the cell markup is pinned to what the partial rendered before P0-04 (563c647) ---------------

    /// <summary>The string with every whitespace run collapsed to one space, so a pin does not depend on the .cshtml's indentation or line endings.</summary>
    private static string Normalized(string markup) => Regex.Replace(markup, "\\s+", " ").Trim();

    /// <summary>
    /// The opening tag of a day cell of the chore-kind row "user-7" (future date, not read-only, not collapsed) exactly
    /// as the partial rendered it before P0-04. <paramref name="eligible"/> is data-justice-cell-eligible: "1" for a cell
    /// with no real assignment, "0" for one with a chip. Captured by rendering the 563c647 partial.
    /// </summary>
    private static string PreChangeCellOpeningTag(string date, string eligible) =>
        "<td class=\"excel-calendar__cell \" data-row-id=\"user-7\" data-date=\"" + date + "\""
        + " data-can-enter-timeoff=\"false\" data-justice-hole=\"0\" data-justice-row-kind=\"chore\""
        + " data-justice-cell-eligible=\"" + eligible + "\" role=\"gridcell\" tabindex=\"0\">";

    /// <summary>A whole such cell as the 563c647 partial rendered it, with <paramref name="content"/> inside the cell-content div.</summary>
    private static string PreChangeCell(string date, string eligible, string content) =>
        PreChangeCellOpeningTag(date, eligible)
        + " <button type=\"button\" class=\"excel-calendar__add-btn\" aria-label=\"Add Assignment\">+</button>"
        + " <div class=\"excel-calendar__cell-content\"> " + content + "</div> </td>";

    private async Task<List<string>> NormalizedCellsAsync(ExcelCalendarRowViewModel model)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, model);
        return DayCellMarkup.Matches(html).Select(m => Normalized(m.Value)).ToList();
    }

    private static ExcelCalendarRowViewModel RowOfCells(params (DateOnly Day, ExcelCalendarCell Cell)[] cells)
    {
        var row = new ExcelCalendarRow { Id = "user-7", Label = "Dana Levi" };
        foreach (var (day, cell) in cells) row.Cells[day] = cell;
        return new ExcelCalendarRowViewModel
        {
            Row = row,
            Days = cells.Select(c => c.Day).ToList(),
            Today = Today,
            RenderNoteAttribute = false,
        };
    }

    [Fact]
    public async Task FlagOff_CellWithoutANote_IsExactlyThePreChangeMarkup()
    {
        var cells = await NormalizedCellsAsync(RowOfCells((Today.AddDays(1), CellWith(null))));

        cells.Should().ContainSingle().Which.Should().Be(PreChangeCell("2026-10-15", "1", string.Empty));
    }

    [Fact]
    public async Task FlagOff_CellWithANote_KeepsThePreChangeOpeningTag()
    {
        var cells = await NormalizedCellsAsync(RowOfCells((Today.AddDays(1), CellWith("Note only"))));

        cells.Should().ContainSingle().Which.Should().StartWith(PreChangeCellOpeningTag("2026-10-15", "1"),
            "only Overview, with the flag, adds an attribute to the <td>");
    }

    [Fact]
    public async Task FlagOff_CellWithANote_DiffersFromThePreChangeMarkup_OnlyByTheTitleOnTheNote()
    {
        var cells = await NormalizedCellsAsync(RowOfCells((Today.AddDays(1), CellWith("Note only"))));

        var preChange = PreChangeCell("2026-10-15", "1", "<span class=\"excel-calendar__note\">Note only</span> ");
        cells.Should().ContainSingle().Which.Should().Be(
            preChange.Replace("<span class=\"excel-calendar__note\">", "<span class=\"excel-calendar__note\" title=\"Note only\">"),
            "the title (full text for the clamp) is the one intentional change to a cell that already showed its note");
    }

    [Fact]
    public async Task FlagOff_CellWithAChipAndANote_KeepsThePreChangeOpeningTag()
    {
        var cells = await NormalizedCellsAsync(RowOfCells((Today.AddDays(1), CellWith("Behind the chip", ChipOfKind("shift", 41)))));

        cells.Should().ContainSingle().Which.Should().StartWith(PreChangeCellOpeningTag("2026-10-15", "0"));
    }

    // ---- the table view threads the flag to every row (all three row loops) ------------------------------------

    public static TheoryData<string, bool> TableLayouts() => new()
    {
        { "no-groups", true }, { "no-groups", false },
        { "grouped-rows", true }, { "grouped-rows", false },
        { "ungrouped-rows-beside-groups", true }, { "ungrouped-rows-beside-groups", false },
    };

    [Theory]
    [MemberData(nameof(TableLayouts))]
    public async Task TableView_PassesTheFlagToTheRow_InEveryRowLoop(string layout, bool flag)
    {
        var rowGroupId = layout == "grouped-rows" ? "g1" : null;
        var table = new ExcelCalendarTableViewModel
        {
            StartDate = Today,
            EndDate = Today,
            CalendarType = "overview",
            RenderNoteAttribute = flag,
            TotalRows = 3,
            Rows =
            {
                new ExcelCalendarRow
                {
                    Id = "user-7",
                    Label = "Dana Levi",
                    GroupId = rowGroupId,
                    Cells = { [Today] = CellWith("Threaded note", ChipOfKind("shift", 41)) },
                },
            },
            Groups = layout == "no-groups"
                ? null
                : new List<ExcelCalendarGroup> { new() { Id = "g1", Name = "Group one", SortOrder = 1 } },
        };

        var html = await _renderer.RenderAsync(CalendarTableView, table);

        NotesIn(html).Should().ContainSingle("the note shows behind the chip on every layout");
        var tag = OnlyDayCellTag(html);
        if (flag)
            AttributeOf(tag).Should().Be("Threaded note");
        else
            AttributeOf(tag).Should().BeNull();
    }
}
