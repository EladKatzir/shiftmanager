using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Plan 11 (A2, A.3.4 / A.3.7): the Overview (My Desk) and Team builder (<see cref="OverviewCalendarBuilder"/>, one class for both pages) draws the shifts of a
/// person as chips whose <c>Role</c> is the token <c>"shift"</c>. A shift of a CUSTOM type that carries a colour gets that colour as its <c>Role</c>
/// (so the 3px edge appears) and as <see cref="ExcelCalendarAssignment.TypeFill"/> with its <see cref="ExcelCalendarAssignment.TypeText"/>; every other shift (HOME, a built-in key, a custom type
/// without a colour) keeps <c>"shift"</c> and no fill. The colour key (<see cref="ExcelCalendarTableViewModel.TypeColorLegend"/>) lists each coloured type of the period once.
/// The builder's public signature is unchanged (it is mocked by other tests). Real SQLite over the FND-01 world; the viewer's context carries the tenant filters of the viewer's desk.
/// </summary>
public sealed class OverviewTypeColorTests : IDisposable
{
    private static readonly DateOnly Start = W.D;
    private static readonly DateOnly End = W.D.AddDays(6);
    private const string Stored = "#3d5a80";
    private const string Upper = "#3D5A80";

    private readonly W _world = W.Create();
    private readonly List<AppDbContext> _contexts = new();

    public void Dispose()
    {
        foreach (var context in _contexts) context.Dispose();
        _world.Dispose();
    }

    private void Paint(int shiftTypeId, string? rowColor, string? key = "CUSTOM_PAINTED")
    {
        var type = _world.Db.ShiftTypes.Single(st => st.Id == shiftTypeId);
        if (key is not null)
            type.Key = key + "_" + shiftTypeId;
        type.RowColor = rowColor;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    /// <summary>Puts <paramref name="userId"/> on the (type, day) instance of the world for <paramref name="desk"/>, creating the instance when none exists.</summary>
    private void Assign(int userId, int desk, int shiftTypeId, DateOnly date)
    {
        // SECURITY-AUDITED: SAFE - test fixture, looks the instance up across desks.
        var instance = _world.Db.ShiftInstances.IgnoreQueryFilters().FirstOrDefault(i => i.ShiftTypeId == shiftTypeId && i.WorkDate == date);
        if (instance is null)
        {
            instance = new ShiftInstance { CompanyId = desk, ShiftTypeId = shiftTypeId, WorkDate = date, Name = "OV", StaffingRequired = 2 };
            _world.Db.ShiftInstances.Add(instance);
            _world.Db.SaveChanges();
        }
        _world.Db.ShiftAssignments.Add(new ShiftAssignment { ShiftInstanceId = instance.Id, CompanyId = desk, UserId = userId });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task<ExcelCalendarTableViewModel> BuildAsync(int viewerDesk, int viewedDesk, params int[] rowUserIds)
    {
        var db = _world.ContextFor(viewerDesk);
        _contexts.Add(db);
        // SECURITY-AUDITED: SAFE - test fixture; reads the seeded users by id to hand them to the builder as rows.
        var rows = _world.Db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => rowUserIds.Contains(u.Id)).OrderBy(u => u.Id).ToList();
        return await OverviewBuilderFactory.Create(db, switchOn: true).BuildAsync(viewedDesk, rows, Start, End, "week", canEditNotes: false);
    }

    private static List<ExcelCalendarAssignment> ShiftChips(ExcelCalendarTableViewModel vm, int userId) =>
        vm.Rows.Single(r => r.Id == string.Create(CultureInfo.InvariantCulture, $"user-{userId}")).Cells.Values
            .SelectMany(c => c.Assignments).Where(a => a.UserId == userId && a.Role != "chore" && a.Role != "duty").ToList();

    [Fact]
    public async Task AShiftOfAColouredCustomType_GetsTheColourAsItsRole_ItsFill_AndItsText()
    {
        Paint(W.AlhutMorning, Stored);
        Assign(W.Alice, W.Desk1, W.AlhutMorning, Start);

        var vm = await BuildAsync(W.Desk1, W.Desk1, W.Alice);

        var chip = ShiftChips(vm, W.Alice).Should().ContainSingle().Subject;
        chip.Role.Should().Be(Upper);
        chip.TypeFill.Should().Be(Upper);
        chip.TypeText.Should().Be("#FFFFFF");
    }

    [Fact]
    public async Task EveryOtherShift_KeepsTheShiftRole_AndHasNoFill()
    {
        Paint(W.AlhutMorning, Stored, key: "MORNING");             // a built-in key, even with a colour
        Paint(W.AlhutEvening, null);                                // custom, no colour
        Paint(W.HomeShared, Stored, key: null);                     // HOME with a colour
        Assign(W.Alice, W.Desk1, W.AlhutMorning, Start);
        Assign(W.Alice, W.Desk1, W.AlhutEvening, Start.AddDays(1));
        Assign(W.Alice, W.Desk1, W.HomeShared, Start.AddDays(2));

        var vm = await BuildAsync(W.Desk1, W.Desk1, W.Alice);

        var chips = ShiftChips(vm, W.Alice);
        chips.Should().HaveCount(3);
        chips.Should().OnlyContain(c => c.Role == "shift" && c.TypeFill == null && c.TypeText == null);
        vm.TypeColorLegend.Should().BeEmpty();
    }

    [Fact]
    public async Task Team_ForAnotherDesk_ColoursTheViewedDesksPeopleTheSameWay()
    {
        Paint(W.AlhutMorning, Stored);
        Assign(W.Alice, W.Desk1, W.AlhutMorning, Start.AddDays(3));

        var vm = await BuildAsync(viewerDesk: W.Desk2, viewedDesk: W.Desk1, W.Alice);

        var chip = ShiftChips(vm, W.Alice).Should().ContainSingle().Subject;
        chip.Role.Should().Be(Upper);
        chip.TypeFill.Should().Be(Upper);
        chip.TypeText.Should().Be("#FFFFFF");
    }

    [Fact]
    public async Task TheLegend_ListsEachColouredTypeOfThePeriodOnce_ByName_AndNothingElse()
    {
        Paint(W.AlhutMorning, Stored);
        Paint(W.AlhutEvening, "#F8E7B1");
        Paint(W.SharedTactical, null);
        Assign(W.Alice, W.Desk1, W.AlhutMorning, Start);
        Assign(W.Alice, W.Desk1, W.AlhutMorning, Start.AddDays(1));   // the same type twice: one entry
        Assign(W.Alice, W.Desk1, W.AlhutEvening, Start.AddDays(2));
        Assign(W.Alice, W.Desk1, W.SharedTactical, Start.AddDays(3));  // custom without a colour: no entry

        var vm = await BuildAsync(W.Desk1, W.Desk1, W.Alice);

        vm.TypeColorLegend.Should().Equal(
            new ShiftTypeLegendEntry("CUSTOM_PAINTED_" + W.AlhutMorning, Upper),
            new ShiftTypeLegendEntry("CUSTOM_PAINTED_" + W.AlhutEvening, "#F8E7B1"));
    }
}
