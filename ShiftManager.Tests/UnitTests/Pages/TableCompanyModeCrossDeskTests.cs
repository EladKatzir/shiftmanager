using System.Text.Json;
using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-15 (O4c, PD-1): the legacy Table in COMPANY mode (no molecule selected) loaded the desk's grid, the availability
/// cubes and the Radar conflicts through the tenant filter on the INSTANCE: an HQ-stamped instance holding the desk's
/// people was missing, and a desk-stamped instance showed other desks' people. Molecule mode is correct and untouched.
/// Real SQLite, a request on the viewer's home desk (talia, tenant = <c>Own</c>).
/// </summary>
public sealed class TableCompanyModeCrossDeskTests : IDisposable
{
    private const string TaliaName = "User 20";
    /// <summary>Company mode lists the shift types WITHOUT a job type (the shared / Tech shape).</summary>
    private const int Shared = ShiftAssignScopeWorld.StM1Shared;
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private ShiftAssignScopeWorld.RequestScope Caller()
    {
        var caller = _world.World.As(PersonShiftWorld.Viewer);
        caller.Programs.Setup(p => p.GetCompanyProgramsAsync(It.IsAny<int>(), It.IsAny<bool>())).ReturnsAsync(new List<ShiftProgram>());
        return caller;
    }

    private static List<string?> NamesIn(ShiftManager.Pages.Calendar.TableModel model, int shiftTypeId, DateOnly date)
        => model.AssignmentGrid[shiftTypeId][date].Select(a => a.EmployeeName).ToList();

    [Fact]
    public async Task Grid_ShowsTheDesksPersonOnAnHqStampedInstance_AndNotTheOtherDesksPerson()
    {
        _world.Add(Shared, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var caller = Caller();
        var model = caller.Table();

        await model.OnGetAsync("2026-12-13", "week");

        model.AssignmentGrid.Should().ContainKey(Shared, "the desk has a shift on an HQ-stamped instance");
        NamesIn(model, Shared, PersonShiftWorld.Day(2)).Should().Equal(new string?[] { TaliaName });
    }

    [Fact]
    public async Task Grid_AnInstanceStampedWithTheDesk_ThatHoldsOnlyAnotherDesksPerson_ShowsNoOneInTheCell()
    {
        _world.Add(Shared, PersonShiftWorld.Day(1), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var caller = Caller();
        var model = caller.Table();

        await model.OnGetAsync("2026-12-13", "week");

        var cell = model.AssignmentGrid.TryGetValue(Shared, out var row) && row.TryGetValue(PersonShiftWorld.Day(1), out var c)
            ? c.Select(a => a.EmployeeName).ToList()
            : new List<string?>();
        cell.Should().BeEmpty("none of the instance's rows belongs to the desk");
    }

    [Fact]
    public async Task Grid_SingleDeskInstance_Unchanged()
    {
        _world.Add(Shared, PersonShiftWorld.Day(4), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var caller = Caller();
        var model = caller.Table();

        await model.OnGetAsync("2026-12-13", "week");

        NamesIn(model, Shared, PersonShiftWorld.Day(4)).Should().Equal(new string?[] { TaliaName });
    }

    [Fact]
    public async Task Availability_ADeskMemberOnAnHqStampedInstance_IsNotFree()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        _world.Add(PersonShiftWorld.Normal, today, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var caller = Caller();
        var model = caller.Table();

        var body = ShiftAssignScopeWorld.BodyOf(await model.OnGetEmployeeAvailabilityAsync());

        var talia = body.EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == PersonShiftWorld.Viewer);
        talia.GetProperty("availability")[0].GetProperty("status").GetString().Should().Be("partial", "she works today, whichever desk stamped the instance");
    }

    [Fact]
    public async Task Availability_NoShift_IsFree()
    {
        using var caller = Caller();
        var model = caller.Table();

        var body = ShiftAssignScopeWorld.BodyOf(await model.OnGetEmployeeAvailabilityAsync());

        var talia = body.EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == PersonShiftWorld.Viewer);
        talia.GetProperty("availability").EnumerateArray().Should().OnlyContain(d => d.GetProperty("status").GetString() == "free");
    }

    [Fact]
    public async Task Conflicts_AnUnderfilledHqStampedInstanceOfTheDesk_IsReported_WithTheWholeInstancesFilledCount()
    {
        // required 3 (three slots): the desk's person + another desk's person filled, one empty slot of the desk
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign), ((int?)null, PersonShiftWorld.Own));
        using var caller = Caller();
        var model = caller.Table();

        var body = ShiftAssignScopeWorld.BodyOf(await model.OnGetGetConflictsAsync("2026-12-13", "week"));

        var conflicts = body.GetProperty("conflicts").EnumerateArray().ToList();
        var underfilled = conflicts.Should().ContainSingle().Subject;
        underfilled.GetProperty("type").GetString().Should().Be("underfilled");
        underfilled.GetProperty("filled").GetInt32().Should().Be(2, "filled slots of the whole instance, whichever desks they belong to");
        underfilled.GetProperty("required").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Conflicts_AFullyStaffedSharedInstance_IsNotUnderfilledForTheDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var caller = Caller();
        var model = caller.Table();

        var body = ShiftAssignScopeWorld.BodyOf(await model.OnGetGetConflictsAsync("2026-12-13", "week"));

        body.GetProperty("conflicts").EnumerateArray().Should().BeEmpty();
    }
}
