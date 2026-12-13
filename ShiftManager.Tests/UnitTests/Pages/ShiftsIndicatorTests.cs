using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// SH-02: the cross-view contextual indicators of the Shifts page (<c>button.cal-ctx-ind</c> inside a chip), measured on the
/// REAL page: the real page model (<see cref="ShiftsPageKit"/>: <c>OnGetAsync</c>, the mode configuration, the grid
/// component with the real <see cref="CalendarAnnotationGridBuilder"/>) and the real <c>Default.cshtml</c> /
/// <c>_CalendarRow.cshtml</c> markup it renders. A By Person chip shows the indicator when the slot (shift type, date) of
/// the viewed level has Free Text or a live note; a By Shift chip when that person's day of the viewed level has. The flags
/// come from the SAME range read as the cells (no extra query), a "busy elsewhere" ghost carries none, no row is ever added
/// for an annotation, and the cell marker counts only its own anchor's notes (AC 5, 6, 7).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ShiftsIndicatorTests : IAsyncLifetime
{
    private const string GridView = "~/Pages/Shared/Components/ExcelCalendarTable/Default.cshtml";

    private static readonly DateOnly D = W.D;
    private static readonly CalendarRef All = CalendarRef.Shifts(W.Molecule1, W.Alhut);
    private static readonly CalendarRef Geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);

    private readonly RazorPartialRenderer _host;
    private H _h = null!;
    private W World => _h.World;

    public ShiftsIndicatorTests(RazorPartialRenderer host) => _host = host;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    // ---- the page, rendered -----------------------------------------------------------------------------------------

    private sealed record Page(ShiftsModel Model, string Html);

    private async Task<Page> RenderAsync(string mode, int? tab = null, int viewer = W.PMoleculeAdmin, Action<ShiftsModel>? shape = null)
    {
        using var kit = new ShiftsPageKit(World, viewer);
        var (model, _, drawn) = await kit.RenderAsync(W.Molecule1, W.Alhut, tab, mode);
        drawn.Should().BeTrue();
        shape?.Invoke(model);
        if (shape is not null)
            await kit.InvokeGridAsync(model.CalendarData);
        var html = await _host.RenderAsync(GridView, model.CalendarData);
        return new Page(model, html);
    }

    private static string RowHtml(string html, string rowId, int occurrence = 0)
    {
        var matches = Regex.Matches(html, "<tr data-row-id=\"" + Regex.Escape(rowId) + "\".*?</tr>", RegexOptions.Singleline);
        matches.Count.Should().BeGreaterThan(occurrence, "row {0} must be drawn", rowId);
        return matches[occurrence].Value;
    }

    private static string CellHtml(string rowHtml, DateOnly date)
    {
        var m = Regex.Match(rowHtml, "<td [^>]*data-date=\"" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\".*?</td>",
            RegexOptions.Singleline);
        m.Success.Should().BeTrue("the row has a cell on {0}", date);
        return m.Value;
    }

    private static List<string> Chips(string cellHtml) =>
        Regex.Matches(cellHtml, "<div class=\"excel-calendar__assignment[^\"]*\"[^>]*>.*?</div>", RegexOptions.Singleline)
            .Select(m => m.Value).ToList();

    private static string ChipOf(string cellHtml, int shiftTypeId, int userId) =>
        Chips(cellHtml).Single(c => c.Contains($"data-shift-type-id=\"{shiftTypeId}\"", StringComparison.Ordinal)
            && c.Contains($"data-user-id=\"{userId}\"", StringComparison.Ordinal));

    /// <summary>True when the chip carries a SHOWN indicator; false for a hidden one; fails when it carries none.</summary>
    private static bool Shown(string chip)
    {
        chip.Should().Contain("cal-ctx-ind", "a live shift chip of a Shifts grid carries an indicator button");
        return !chip.Contains("class=\"cal-ctx-ind\" hidden", StringComparison.Ordinal);
    }

    private static int? MarkerCount(string cellHtml)
    {
        var m = Regex.Match(cellHtml, "class=\"cal-notes-marker\"[^>]*>(\\d+)</button>");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>One more person on the day's instance of <paramref name="shiftTypeId"/> (the page keeps ONE instance per type and
    /// date; <see cref="W.AddAssignment"/> would add a second instance that the page ignores).</summary>
    private void Assign(int shiftTypeId, DateOnly date, int userId)
    {
        var instance = World.Db.ShiftInstances.FirstOrDefault(i => i.ShiftTypeId == shiftTypeId && i.WorkDate == date);
        if (instance is null)
        {
            World.AddAssignment(shiftTypeId, date, W.Desk1, userId);
            return;
        }
        World.Db.ShiftAssignments.Add(new ShiftManager.Models.ShiftAssignment
        {
            ShiftInstanceId = instance.Id, CompanyId = instance.CompanyId, UserId = userId
        });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    private Task SlotTextAsync(int shiftTypeId, string text = "slot text", CalendarRef? level = null) =>
        _h.SaveFreeTextAsync(H.Slot(level ?? All, shiftTypeId, D), text, 0, W.PMoleculeAdmin);

    private Task DayTextAsync(int userId, DateOnly? date = null, string text = "day text", CalendarRef? level = null) =>
        _h.SaveFreeTextAsync(H.Person(level ?? All, userId, date ?? D), text, 0, W.PMoleculeAdmin);

    // ---- AC 5: a slot text lights the By Person chips of that slot ---------------------------------------------------------

    [Fact]
    public async Task AC5_ASlotText_LightsBothPeoplesChips_OnThatDayOnly_AndTouchesNoPersonDay()
    {
        Assign(W.AlhutMorning, D, W.Alice);                      // Alice + Bob (already) on Morning D
        Assign(W.AlhutMorning, D.AddDays(1), W.Alice);            // Alice on Morning D+1 (no text there)
        await SlotTextAsync(W.AlhutMorning, "Alice until 12:00; Bob afterward");

        var page = await RenderAsync("user");

        var aliceDay = CellHtml(RowHtml(page.Html, $"user-{W.Alice}"), D);
        var bobDay = CellHtml(RowHtml(page.Html, $"user-{W.Bob}"), D);
        Shown(ChipOf(aliceDay, W.AlhutMorning, W.Alice)).Should().BeTrue();
        Shown(ChipOf(bobDay, W.AlhutMorning, W.Bob)).Should().BeTrue("both chips lead to the same slot record");
        Shown(ChipOf(CellHtml(RowHtml(page.Html, $"user-{W.Alice}"), D.AddDays(1)), W.AlhutMorning, W.Alice))
            .Should().BeFalse("the slot has no text on D+1");
        page.Model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.PersonDay, D, W.Alice).Should().BeNull("person Free Text is untouched");
        page.Model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.PersonDay, D, W.Bob).Should().BeNull();
    }

    // ---- AC 6: a person-day text lights that person's By Shift chips; no synthetic row -------------------------------------------

    [Fact]
    public async Task AC6_APersonDayText_LightsOnlyTheDaysSheIsAssigned_AndAddsNoRow()
    {
        Assign(W.AlhutMorning, D, W.Alice);
        Assign(W.AlhutMorning, D.AddDays(2), W.Alice);
        var before = (await RenderAsync("shift")).Model.CalendarData.Rows.Select(r => r.Id).ToList();

        await DayTextAsync(W.Alice, D, "Arriving at 10:00");
        await DayTextAsync(W.Alice, D.AddDays(1), "Not assigned that day");
        var page = await RenderAsync("shift");

        var morning = RowHtml(page.Html, $"shift-{W.AlhutMorning}");
        Shown(ChipOf(CellHtml(morning, D), W.AlhutMorning, W.Alice)).Should().BeTrue("Alice is assigned on D and has text there");
        Shown(ChipOf(CellHtml(morning, D.AddDays(2)), W.AlhutMorning, W.Alice)).Should().BeFalse("assigned on D+2 but no text that day");
        Chips(CellHtml(morning, D.AddDays(1))).Should().BeEmpty("she is not assigned on D+1: no chip, so nothing to light");
        page.Model.CalendarData.Rows.Select(r => r.Id).Should().Equal(before, "an annotation never adds a row (no synthetic rows)");
        page.Html.Should().NotContain($"data-row-id=\"user-{W.Alice}\"", "a By Shift grid has no person rows");
    }

    // ---- AC 7: the markers count their own anchor only ---------------------------------------------------------------------

    [Fact]
    public async Task AC7_ThreeSlotNotes_AreCountedOnTheSlot_NotOnThePersonDay()
    {
        Assign(W.AlhutMorning, D, W.Alice);
        for (var i = 0; i < 3; i++)
            await _h.CreateNoteAsync(H.Slot(All, W.AlhutMorning, D), "slot note " + i, W.PEmployee);
        await _h.CreateNoteAsync(H.Person(All, W.Alice, D), "day note", W.PEmployee);

        var byShift = await RenderAsync("shift");
        MarkerCount(CellHtml(RowHtml(byShift.Html, $"shift-{W.AlhutMorning}"), D)).Should().Be(3, "the slot marker counts the slot's notes");

        var byPerson = await RenderAsync("user");
        var aliceDay = CellHtml(RowHtml(byPerson.Html, $"user-{W.Alice}"), D);
        MarkerCount(aliceDay).Should().Be(1, "the person-day corner marker counts only person-day notes");
        Shown(ChipOf(aliceDay, W.AlhutMorning, W.Alice)).Should().BeTrue("the slot notes light the chip");
        var bobDay = CellHtml(RowHtml(byPerson.Html, $"user-{W.Bob}"), D);
        MarkerCount(bobDay).Should().BeNull("Bob's day has no notes of its own");
        Shown(ChipOf(bobDay, W.AlhutMorning, W.Bob)).Should().BeTrue();
    }

    // ---- sad paths ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task APersonOnTwoShiftsTheSameDay_HasTwoChipsTwoIndicators_OfTheSamePersonDay()
    {
        Assign(W.AlhutMorning, D, W.Alice);
        Assign(W.AlhutEvening, D, W.Alice);
        await DayTextAsync(W.Alice, D);

        var byShift = await RenderAsync("shift");
        Shown(ChipOf(CellHtml(RowHtml(byShift.Html, $"shift-{W.AlhutMorning}"), D), W.AlhutMorning, W.Alice)).Should().BeTrue();
        Shown(ChipOf(CellHtml(RowHtml(byShift.Html, $"shift-{W.AlhutEvening}"), D), W.AlhutEvening, W.Alice)).Should().BeTrue();

        await SlotTextAsync(W.AlhutMorning);                                         // only Morning has slot text
        var byPerson = await RenderAsync("user");
        var cell = CellHtml(RowHtml(byPerson.Html, $"user-{W.Alice}"), D);
        Chips(cell).Where(c => c.Contains("data-shift-type-id", StringComparison.Ordinal)).Should().HaveCount(2);
        Shown(ChipOf(cell, W.AlhutMorning, W.Alice)).Should().BeTrue();
        Shown(ChipOf(cell, W.AlhutEvening, W.Alice)).Should().BeFalse("each chip answers for ITS slot");
    }

    [Fact]
    public async Task AGhostChip_OfAShiftOnAnotherTab_CarriesNoIndicatorAtAll()
    {
        Assign(W.AlhutMorning, D, W.Alice);                      // on Geo
        Assign(W.AlhutEvening, D, W.Alice);                      // not on Geo: a ghost there
        await SlotTextAsync(W.AlhutMorning, "geo text", Geo);

        var page = await RenderAsync("user", W.TabGeo);

        var cell = CellHtml(RowHtml(page.Html, $"user-{W.Alice}"), D);
        var ghost = Chips(cell).Single(c => c.Contains("is-busy-elsewhere", StringComparison.Ordinal));
        ghost.Should().NotContain("cal-ctx-ind", "a ghost is view-only and not a row of this level (pointer-events: none)");
        Shown(ChipOf(cell, W.AlhutMorning, W.Alice)).Should().BeTrue("the live chip of the tab's slot is lit");
    }

    [Fact]
    public async Task AHomeChip_IsLitBothWays()
    {
        await _h.SaveFreeTextAsync(H.Slot(All, W.HomePmAlhut, D), "home slot", 0, W.PMoleculeAdmin);
        await DayTextAsync(W.Hana);

        var byPerson = await RenderAsync("user");
        var homeChip = ChipOf(CellHtml(RowHtml(byPerson.Html, $"user-{W.Hana}"), D), W.HomePmAlhut, W.Hana);
        homeChip.Should().Contain("chip-home");
        Shown(homeChip).Should().BeTrue("the HOME slot has text");

        var byShift = await RenderAsync("shift");
        Shown(ChipOf(CellHtml(RowHtml(byShift.Html, $"shift-{W.HomePmAlhut}"), D), W.HomePmAlhut, W.Hana)).Should().BeTrue("Hana's day has text");
    }

    [Fact]
    public async Task ATraineeChip_AnswersForTheWorkersDay_AndTheTraineesOwnRowForTheSlot()
    {
        // Alice shadows Bob on Morning D. By Shift draws ONE chip (two cubes) for Bob; its indicator is Bob's day.
        World.Db.ShiftAssignments.Single(a => a.UserId == W.Bob && a.ShiftInstance.WorkDate == D).TraineeUserId = W.Alice;
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        await DayTextAsync(W.Alice, D, "trainee day");

        var byShift = await RenderAsync("shift");
        var chip = ChipOf(CellHtml(RowHtml(byShift.Html, $"shift-{W.AlhutMorning}"), D), W.AlhutMorning, W.Bob);
        chip.Should().Contain("has-trainee");
        Shown(chip).Should().BeFalse("the chip stands for the worker: the trainee's day does not light it");
        await DayTextAsync(W.Bob, D, "worker day");
        Shown(ChipOf(CellHtml(RowHtml((await RenderAsync("shift")).Html, $"shift-{W.AlhutMorning}"), D), W.AlhutMorning, W.Bob))
            .Should().BeTrue();

        await SlotTextAsync(W.AlhutMorning);
        var byPerson = await RenderAsync("user");
        var traineeCell = CellHtml(RowHtml(byPerson.Html, $"user-{W.Alice}"), D);
        Shown(ChipOf(traineeCell, W.AlhutMorning, W.Bob)).Should().BeTrue("the trainee's own row shows the shift chip, lit for its slot");
    }

    [Fact]
    public async Task APersonMovedOffTheRoster_KeepsHerStoredDay_ShowsNoRow_AndHerChipStaysReadable()
    {
        Assign(W.AlhutMorning, D, W.Alice);
        await DayTextAsync(W.Alice, D, "written before she moved");
        var alice = World.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Alice);
        alice.JobTypeId = W.Text;                                                      // no longer on the Alhut By Person roster
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();

        var byPerson = await RenderAsync("user");
        byPerson.Html.Should().NotContain($"data-row-id=\"user-{W.Alice}\"", "she is no longer a row of this calendar, and nothing creates one");
        byPerson.Model.CalendarData.Rows.Select(r => r.Id).Should().NotContain($"user-{W.Alice}");

        var byShift = await RenderAsync("shift");
        var chip = ChipOf(CellHtml(RowHtml(byShift.Html, $"shift-{W.AlhutMorning}"), D), W.AlhutMorning, W.Alice);
        Shown(chip).Should().BeTrue("the stored day text is still hers and is still indicated on her assigned chip");

        // The click opens a read-only view: GET Cell answers 200 and offers no write (she is off the roster).
        var get = await _h.GetAsync(W.PMoleculeAdmin, H.CellQuery(H.Person(All, W.Alice, D)), s => new CellModel(s), p => p.OnGetAsync());
        H.StatusOf(get).Should().Be(200);
        H.JsonOf(get).GetProperty("permissions").GetProperty("canWriteFreeText").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task MirroredRows_OfOnePerson_ShareTheSameAnchorCountsAndIndicators()
    {
        Assign(W.AlhutMorning, D, W.Alice);
        await DayTextAsync(W.Alice);
        await _h.CreateNoteAsync(H.Person(All, W.Alice, D), "n1", W.PEmployee);
        await _h.CreateNoteAsync(H.Person(All, W.Alice, D), "n2", W.PEmployee);
        await SlotTextAsync(W.AlhutMorning);

        // The category / distribution-list arrangements draw the same user under several groups (same row id).
        var page = await RenderAsync("user", shape: m =>
        {
            var row = m.CalendarData.Rows.Single(r => r.Id == $"user-{W.Alice}");
            m.CalendarData.Groups = new List<ExcelCalendarGroup>
            {
                new() { Id = "category-1", Name = "One", SortOrder = 1 },
                new() { Id = "category-2", Name = "Two", SortOrder = 2 }
            };
            row.GroupId = "category-1";
            m.CalendarData.Rows.Add(new ExcelCalendarRow { Id = row.Id, Label = row.Label, GroupId = "category-2", Cells = row.Cells });
            m.CalendarData.Rows.Add(new ExcelCalendarRow { Id = row.Id, Label = row.Label, GroupId = null, Cells = row.Cells });
        });

        var mirrors = Enumerable.Range(0, 3).Select(i => CellHtml(RowHtml(page.Html, $"user-{W.Alice}", i), D)).ToList();
        mirrors.Select(MarkerCount).Should().OnlyContain(c => c == 2, "every mirror counts the same person-day notes");
        mirrors.Select(c => Shown(ChipOf(c, W.AlhutMorning, W.Alice))).Should().OnlyContain(s => s);
        Enumerable.Range(0, 3).Select(i => Regex.Match(RowHtml(page.Html, $"user-{W.Alice}", i), "data-anchor-kind=\"[^\"]*\" data-anchor-target=\"\\d+\" data-anchor-writable=\"[a-z]+\"").Value)
            .Distinct().Should().HaveCount(1, "mirrored rows are the same anchor");
    }

    // ---- PDR-01 on a tab; headers identical to By Shift -----------------------------------------------------------------------

    [Fact]
    public async Task OnATab_ThePersonDaysOwnValueIsEditable_AndTheCalendarLevelValueIsAReadOnlyInheritedLine()
    {
        Assign(W.AlhutMorning, D, W.Alice);
        await DayTextAsync(W.Alice, D, "calendar level text", All);
        await DayTextAsync(W.Alice, D, "geo level text", Geo);

        // Rendered first: a tab render is remembered as the viewer's tab and would become the next untabbed render.
        var onCalendar = await RenderAsync("user");
        var all = onCalendar.Model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.PersonDay, D, W.Alice)!;
        all.Preview.Should().Be("calendar level text", "All shows its own value");
        all.Inherited.Should().ContainSingle(i => !i.IsCalendarLevel && i.Preview == "geo level text", "and the tab's as the inherited line");

        var onTab = await RenderAsync("user", W.TabGeo);
        var view = onTab.Model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.PersonDay, D, W.Alice)!;
        view.Preview.Should().Be("geo level text", "the tab's own value is the cell's value");
        view.CanWrite.Should().BeTrue("and it is the editable one");
        view.Inherited.Should().ContainSingle(i => i.IsCalendarLevel && i.Preview == "calendar level text");
        var cell = CellHtml(RowHtml(onTab.Html, $"user-{W.Alice}"), D);
        cell.Should().Contain("cal-annot--inherited").And.Contain("calendar level text");
        Regex.Matches(cell, "cal-annot__edit\"").Count.Should().Be(1, "one pencil: the tab's own value; the inherited line has no control");
    }

    [Fact]
    public async Task AHeaderTextWrittenOnTheCalendar_IsTheSameAnchorOnByShiftAndByPerson()
    {
        await _h.SaveFreeTextAsync(H.Header(All, D), "Fire drill at 11", 0, W.PMoleculeAdmin);

        var byShift = await RenderAsync("shift");
        var byPerson = await RenderAsync("user");

        byShift.Model.CalendarData.AnnotationConfig!.ScopeKey.Should().Be(byPerson.Model.CalendarData.AnnotationConfig!.ScopeKey);
        foreach (var page in new[] { byShift, byPerson })
        {
            page.Model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.DateHeader, D, 0)!.Preview.Should().Be("Fire drill at 11");
            page.Html.Should().Contain("Fire drill at 11");
        }
    }

    // ---- the flags are the same range map as GET CellFragment's -----------------------------------------------------------------

    [Fact]
    public async Task EveryChipIndicator_IsWhatGetCellFragmentSaysForItsAnchor_ForTextNoteClearedAndDeletedContent()
    {
        Assign(W.AlhutMorning, D, W.Alice);
        Assign(W.AlhutEvening, D, W.Alice);
        // Text on Morning; a note only on Evening; a text that was cleared on HOME_PM; a deleted note on Alice's day; text on Bob's day.
        await SlotTextAsync(W.AlhutMorning);
        await _h.CreateNoteAsync(H.Slot(All, W.AlhutEvening, D), "note only", W.PEmployee);
        await SlotTextAsync(W.HomePmAlhut, "to be cleared");
        await _h.SaveFreeTextAsync(H.Slot(All, W.HomePmAlhut, D), "", 1, W.PMoleculeAdmin);
        var gone = await _h.CreateNoteAsync(H.Person(All, W.Alice, D), "deleted", W.PEmployee);
        await _h.DeleteNoteAsync(gone, W.PMoleculeAdmin, asModerator: true);
        await DayTextAsync(W.Bob);

        using var scope = _host.Services.CreateScope();
        var renderer = scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;

        async Task<bool> FragmentSaysAsync(CellAnchor anchor)
        {
            var result = await _h.GetAsync(W.PMoleculeAdmin, H.CellQuery(anchor),
                s => new CellFragmentModel(s, renderer, DraftAnnotationTestKit.Staging(s)), p => p.OnGetAsync());
            return H.JsonOf(result).GetProperty("indicators")[0].GetProperty("hasAnnotations").GetBoolean();
        }

        var compared = 0;
        var lit = 0;
        var byPerson = await RenderAsync("user");
        foreach (var rowId in new[] { $"user-{W.Alice}", $"user-{W.Bob}", $"user-{W.Hana}" })
        {
            foreach (var chip in Chips(CellHtml(RowHtml(byPerson.Html, rowId), D)).Where(c => c.Contains("cal-ctx-ind", StringComparison.Ordinal)))
            {
                var type = int.Parse(Regex.Match(chip, "data-shift-type-id=\"(\\d+)\"").Groups[1].Value, CultureInfo.InvariantCulture);
                var shown = Shown(chip);
                (await FragmentSaysAsync(H.Slot(All, type, D))).Should().Be(shown, "By Person {0} slot {1}", rowId, type);
                compared++;
                if (shown) lit++;
            }
        }
        var byShift = await RenderAsync("shift");
        foreach (var rowId in new[] { $"shift-{W.AlhutMorning}", $"shift-{W.AlhutEvening}", $"shift-{W.HomePmAlhut}" })
        {
            foreach (var chip in Chips(CellHtml(RowHtml(byShift.Html, rowId), D)).Where(c => c.Contains("cal-ctx-ind", StringComparison.Ordinal)))
            {
                var user = int.Parse(Regex.Match(chip, "data-user-id=\"(\\d+)\"").Groups[1].Value, CultureInfo.InvariantCulture);
                var shown = Shown(chip);
                (await FragmentSaysAsync(H.Person(All, user, D))).Should().Be(shown, "By Shift {0} person {1}", rowId, user);
                compared++;
                if (shown) lit++;
            }
        }
        compared.Should().BeGreaterThan(8, "the walk covered many chips");
        lit.Should().BeGreaterThan(0).And.BeLessThan(compared, "both lit and unlit chips were compared");
    }

    // ---- no extra query -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheIndicators_AddNoAnnotationQuery_ToAPersonOrShiftRender()
    {
        Assign(W.AlhutMorning, D, W.Alice);
        await SlotTextAsync(W.AlhutMorning);
        await DayTextAsync(W.Alice);
        foreach (var mode in new[] { "user", "shift" })
        {
            var counter = new AnnotationQueryCounter();
            using var kit = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);
            await kit.RenderAsync(W.Molecule1, W.Alhut, null, mode);
            counter.AnnotationContentCommands.Should().HaveCount(2, "the chip flags come from the one range read ({0})", mode);
        }
    }
}
