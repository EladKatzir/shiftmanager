using System.Globalization;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-07 (R164, PD-4, Review Focus item 3): with FF_CALENDAR_ANNOTATIONS on, a shift type the viewer's CURRENT desk hides is not a row of
/// that desk's Shifts calendar - unless it carries an assignment in the viewed period, live or staged in the viewer's draft (hiding
/// never loses data). Another desk is unaffected, a switched viewer follows the VIEWED desk, and in By Person the hidden types leave the
/// shift-type list that feeds the assign suggestions while every existing chip still renders. The annotation anchor validator and the tab
/// map keep reading the unfiltered set: a note on a hidden row stays valid. Real SQLite (the FND-01 world), the real page builders.
/// <para>The world: Molecule 1 / Alhut calendar; the Owner views Desk 1. AlhutMorning has Bob on D (and Eve on D+40), AlhutEvening has Frank
/// on D, SharedTactical has no assignment at all.</para>
/// </summary>
public sealed class ShiftsDeskHiddenRowsTests : IDisposable
{
    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    private void Hide(int desk, params int[] shiftTypeIds)
    {
        foreach (var id in shiftTypeIds)
        {
            _world.Db.DeskHiddenShiftTypes.Add(new DeskHiddenShiftType
            {
                CompanyId = desk,
                ShiftTypeId = id,
                HiddenByUserId = W.Owner,
                HiddenAt = DateTime.UtcNow
            });
        }
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    /// <summary>Stages a draft cell of the Owner (week of <see cref="W.D"/>): <paramref name="staged"/> users replace <paramref name="baseline"/>.</summary>
    private void StageCell(int shiftTypeId, int[] baseline, int[] staged)
    {
        var session = new DraftSession
        {
            OwnerUserId = W.Owner,
            Surface = DraftSurface.Shifts,
            MoleculeId = W.Molecule1,
            JobTypeId = W.Alhut,
            WeekStart = W.D,
            WeekEnd = W.D.AddDays(6),
            Status = DraftSessionStatus.Active
        };
        _world.Db.DraftSessions.Add(session);
        _world.Db.SaveChanges();
        _world.Db.DraftCells.Add(new DraftCell
        {
            DraftSessionId = session.Id,
            ShiftTypeId = shiftTypeId,
            WorkDate = W.D,
            BaselineUserIds = DraftCell.Encode(baseline),
            StagedUserIds = DraftCell.Encode(staged),
            BaselineTrainees = string.Empty,
            StagedTrainees = string.Empty
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task<ShiftsModel> ByShiftAsync(ShiftsPageKit page, DateOnly? start = null, bool draft = false)
    {
        var model = page.Model(W.Molecule1, W.Alhut, draftMode: draft);
        model.StartDate = start ?? W.D;
        model.EndDate = model.StartDate.AddDays(6);
        model.CurrentUserId = W.Owner;
        await model.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);
        return model;
    }

    private static int[] RowTypeIds(ShiftsModel model) => model.CalendarData.Rows
        .Select(r => int.Parse(r.Id.AsSpan("shift-".Length), NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();

    /// <summary>The By Shift rows of the Owner on Desk 1 with the hide rows currently stored (a fresh request).</summary>
    private async Task<int[]> ByShiftRowsAsync(DateOnly? start = null, bool draft = false, int? switchedDesk = null)
    {
        using var page = new ShiftsPageKit(_world, W.Owner, switchedDesk: switchedDesk, deskHide: true);
        return RowTypeIds(await ByShiftAsync(page, start, draft));
    }

    // ---- By Shift ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task HiddenType_NoAssignmentsInPeriod_RowAbsent_ByShift()
    {
        var control = await ByShiftRowsAsync();
        control.Should().Contain(W.SharedTactical, "the control render draws the row");
        Hide(W.Desk1, W.SharedTactical);

        using var page = new ShiftsPageKit(_world, W.Owner, deskHide: true);
        var model = await ByShiftAsync(page);

        RowTypeIds(model).Should().BeEquivalentTo(control.Where(id => id != W.SharedTactical),
            "exactly the hidden row is gone");
        model.ShiftTypes.Select(st => st.Id).Should().BeEquivalentTo(RowTypeIds(model),
            "the by-shift shift-type list follows the rows");
    }

    [Fact]
    public async Task HiddenType_WithAnAssignmentInThePeriod_RowPresent()
    {
        var control = await ByShiftRowsAsync();
        Hide(W.Desk1, W.AlhutMorning, W.AlhutEvening);

        (await ByShiftRowsAsync()).Should().BeEquivalentTo(control, "Bob works AlhutMorning and Frank AlhutEvening on D");
    }

    [Fact]
    public async Task HiddenType_WhoseOnlyAssignmentIsOutsideThePeriod_RowAbsent()
    {
        var later = W.D.AddDays(14); // the week of D+14..D+20: Eve's AlhutMorning is on D+40, nobody else works it
        var control = await ByShiftRowsAsync(later);
        control.Should().Contain(W.AlhutMorning);
        Hide(W.Desk1, W.AlhutMorning);

        (await ByShiftRowsAsync(later)).Should().BeEquivalentTo(control.Where(id => id != W.AlhutMorning));
    }

    [Fact]
    public async Task HiddenType_WithAStagedDraftAssignment_RowPresent_OnlyWhileTheDraftIsShown()
    {
        Hide(W.Desk1, W.SharedTactical);
        StageCell(W.SharedTactical, baseline: Array.Empty<int>(), staged: new[] { W.Alice });

        (await ByShiftRowsAsync(draft: false)).Should().NotContain(W.SharedTactical, "no draft shown, nothing assigned: hidden");
        (await ByShiftRowsAsync(draft: true)).Should().Contain(W.SharedTactical, "the viewer's draft assigns someone to it");
    }

    [Fact]
    public async Task HiddenType_WhoseOnlyAssignmentIsStagedForRemoval_RowStaysWhileTheDraftIsShown()
    {
        // Frank is AlhutEvening's only live assignment on D; the draft removes him. Hiding must not make the row vanish under the
        // draft the viewer is working in (the staged cell still touches the type).
        Hide(W.Desk1, W.AlhutEvening);
        StageCell(W.AlhutEvening, baseline: new[] { W.Frank }, staged: Array.Empty<int>());

        (await ByShiftRowsAsync(draft: true)).Should().Contain(W.AlhutEvening);
    }

    [Fact]
    public async Task HiddenType_OnAnotherDesk_StillVisible()
    {
        var control = await ByShiftRowsAsync();
        Hide(W.Desk2, W.SharedTactical, W.TextEvening);

        (await ByShiftRowsAsync()).Should().BeEquivalentTo(control, "the Owner views Desk 1; Desk 2 hid those rows");
    }

    [Fact]
    public async Task ASwitchedViewer_FollowsTheViewedDesksHideRows_NotTheHomeDesks()
    {
        Hide(W.Desk1, W.SharedTactical);

        (await ByShiftRowsAsync()).Should().NotContain(W.SharedTactical, "Desk 1 is the viewed desk");
        (await ByShiftRowsAsync(switchedDesk: W.Desk2)).Should().Contain(W.SharedTactical, "the Owner switched to Desk 2, which hides nothing");

        Hide(W.Desk2, W.SharedTactical);
        (await ByShiftRowsAsync(switchedDesk: W.Desk2)).Should().NotContain(W.SharedTactical);
    }

    // ---- By Person ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task HiddenType_UserMode_NotOfferedInShiftTypesList_ButExistingChipsRender()
    {
        Hide(W.Desk1, W.AlhutMorning, W.SharedTactical);

        using var page = new ShiftsPageKit(_world, W.Owner, deskHide: true);
        var model = page.Model(W.Molecule1, W.Alhut, mode: "user");
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        model.CurrentUserId = W.Owner;
        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);

        var offered = model.ShiftTypes.Select(st => st.Id).ToList();
        offered.Should().NotContain(new[] { W.AlhutMorning, W.SharedTactical }, "the suggestions skip what the desk hides");
        offered.Should().Contain(W.AlhutEvening, "an unhidden type is still offered");

        var bob = model.CalendarData.Rows.Where(r => r.Id == string.Create(CultureInfo.InvariantCulture, $"user-{W.Bob}")).ToList();
        bob.Should().NotBeEmpty("Bob works AlhutMorning on D");
        var chips = bob.SelectMany(r => r.Cells[W.D].Assignments).Where(a => a.ShiftTypeId == W.AlhutMorning).ToList();
        chips.Should().NotBeEmpty("a hidden type's existing assignment still renders as a chip");
        chips.Should().OnlyContain(a => a.Name == "FND_ALHUT_MORNING", "with the viewer's localized name");
        model.LocalizedShiftTypeNames.Should().ContainKey(W.AlhutMorning);
    }

    [Fact]
    public async Task HiddenType_UserMode_StagedDraftChip_Renders_OnlyWhileTheDraftIsShown()
    {
        // PT-07 review M-2: By Person narrows ShiftTypes BEFORE the draft overlay, which reloads a staged cell's type that is not in
        // that list by id. Pin it: the viewer's draft assigns Alice to the hidden SharedTactical, and her chip must render under the draft.
        Hide(W.Desk1, W.SharedTactical);
        StageCell(W.SharedTactical, baseline: Array.Empty<int>(), staged: new[] { W.Alice });

        async Task<List<ShiftManager.ViewComponents.ExcelCalendarAssignment>> AliceChipsAsync(bool draft)
        {
            using var page = new ShiftsPageKit(_world, W.Owner, deskHide: true);
            var model = page.Model(W.Molecule1, W.Alhut, mode: "user", draftMode: draft);
            model.StartDate = W.D;
            model.EndDate = W.D.AddDays(6);
            model.CurrentUserId = W.Owner;
            await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);
            model.ShiftTypes.Select(st => st.Id).Should().NotContain(W.SharedTactical, "the hidden type is not offered, with or without the draft");
            var aliceRow = string.Create(CultureInfo.InvariantCulture, $"user-{W.Alice}");
            return model.CalendarData.Rows.Where(r => r.Id == aliceRow)
                .SelectMany(r => r.Cells.TryGetValue(W.D, out var cell) ? cell.Assignments : new())
                .Where(a => a.ShiftTypeId == W.SharedTactical).ToList();
        }

        (await AliceChipsAsync(draft: false)).Should().BeEmpty("nothing live, no draft shown");
        (await AliceChipsAsync(draft: true)).Should().NotBeEmpty("the staged chip of a hidden type still renders under the draft");
    }

    // ---- the unfiltered readers ----------------------------------------------------------------------------------------

    [Fact]
    public async Task AnnotationValidator_StillAcceptsAnchorsOnHiddenRows()
    {
        Hide(W.Desk1, W.SharedTactical, W.AlhutMorning);
        using var validatorDb = _world.ContextFor(W.Desk1);
        var validator = W.Validator(validatorDb);

        foreach (var shiftTypeId in new[] { W.SharedTactical, W.AlhutMorning })
        {
            var anchor = new CellAnchor(CalendarRef.Shifts(W.Molecule1, W.Alhut, null), AnnotationAnchorKind.ShiftSlot, W.D, shiftTypeId);
            (await validator.ValidateAsync(anchor)).Ok.Should().BeTrue("a note on a hidden row stays valid (shift type {0})", shiftTypeId);
        }
    }

    [Fact]
    public async Task TheTabMap_StillContainsHiddenShiftTypes()
    {
        Hide(W.Desk1, W.AlhutMorning, W.SharedTactical);
        using var db = _world.ContextFor(W.Desk1);

        var map = await new ShiftTabService(db).GetShiftTypeTabMapAsync(W.Molecule1, W.Alhut);

        map.Should().ContainKey(W.AlhutMorning);
        map[W.AlhutMorning].Should().Contain(W.TabGeo);
    }
}
