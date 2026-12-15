using System.Globalization;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-07 x PT-04 (merge of notes-excel into the Blueprints branch): the Shifts page builders now carry BOTH the "Just mine" filter (PT-04)
/// and the per-desk hide (PT-07), and each keeps its own behaviour when the other is on. In the FND-01 world Bob works AlhutMorning on
/// the week of D, Frank AlhutEvening, nobody SharedTactical; the Owner views Desk 1.
/// </summary>
public sealed class ShiftsDeskHideWithJustMineTests : IDisposable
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

    private async Task<ShiftsModel> ByShiftAsync(int viewer, bool justMine, bool deskHide)
    {
        var page = new ShiftsPageKit(_world, W.Owner, deskHide: deskHide);
        var model = page.Model(W.Molecule1, W.Alhut, justMine: justMine);
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        model.CurrentUserId = viewer;
        await model.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);
        return model;
    }

    private static int[] RowTypeIds(ShiftsModel model) => model.CalendarData.Rows
        .Select(r => int.Parse(r.Id.AsSpan("shift-".Length), NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();

    [Fact]
    public async Task ByShift_JustMine_KeepsOnlyTheViewersRows_AndAHideNeverRemovesARowCarryingTheViewersChip()
    {
        var justMineAlone = RowTypeIds(await ByShiftAsync(W.Bob, justMine: true, deskHide: true));
        justMineAlone.Should().BeEquivalentTo(new[] { W.AlhutMorning }, "Just mine: only the type Bob works that week (no hide rows stored yet)");

        Hide(W.Desk1, W.AlhutMorning, W.AlhutEvening, W.SharedTactical);

        RowTypeIds(await ByShiftAsync(W.Bob, justMine: true, deskHide: true)).Should().BeEquivalentTo(justMineAlone,
            "AlhutMorning is hidden but carries Bob's chip; the other hidden types are not Bob's anyway");
    }

    [Fact]
    public async Task ByShift_BothFiltersAreStillThere_EachOnItsOwn()
    {
        var all = RowTypeIds(await ByShiftAsync(W.Owner, justMine: false, deskHide: true));
        all.Should().Contain(new[] { W.AlhutMorning, W.AlhutEvening, W.SharedTactical });
        Hide(W.Desk1, W.SharedTactical);

        // hide only: the unassigned hidden type leaves, everything else stays (including types of other people)
        RowTypeIds(await ByShiftAsync(W.Owner, justMine: false, deskHide: true))
            .Should().BeEquivalentTo(all.Where(id => id != W.SharedTactical));

        // just mine only (the switch off for the hide): Frank's row is not Bob's, so it goes, and the hide row is ignored
        var mineWithoutHide = RowTypeIds(await ByShiftAsync(W.Bob, justMine: true, deskHide: false));
        mineWithoutHide.Should().BeEquivalentTo(new[] { W.AlhutMorning });
    }

    [Fact]
    public async Task ByPerson_JustMine_ListsOnlyTheViewer_AndTheHideStillNarrowsTheOfferedShiftTypes_WhileTheChipRenders()
    {
        Hide(W.Desk1, W.AlhutMorning, W.SharedTactical);

        var page = new ShiftsPageKit(_world, W.Owner, deskHide: true);
        var model = page.Model(W.Molecule1, W.Alhut, mode: "user", justMine: true);
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        model.CurrentUserId = W.Bob;
        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);

        var bobRowId = string.Create(CultureInfo.InvariantCulture, $"user-{W.Bob}");
        model.CalendarData.Rows.Where(r => r.Id.StartsWith("user-", StringComparison.Ordinal)).Select(r => r.Id)
            .Should().OnlyContain(id => id == bobRowId, "Just mine lists the viewer only");
        model.ShiftTypes.Select(st => st.Id).Should().NotContain(new[] { W.AlhutMorning, W.SharedTactical }, "the desk hides them from the suggestions");
        model.CalendarData.Rows.Where(r => r.Id == bobRowId)
            .SelectMany(r => r.Cells[W.D].Assignments).Should().Contain(a => a.ShiftTypeId == W.AlhutMorning,
                "Bob's existing assignment on a hidden type still renders");
    }
}
