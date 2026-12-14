using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Hubs;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 round 2 (F1): a shift or leave write also refreshes the calendars that OVERLAY that data - the Chores calendar of the person's
/// home molecule (<c>chores-{m}</c>: leave, shifts and HOME chips on the person's row) and the Overview / Team of their home desk
/// (<c>overview-{c}</c>: time off, shifts) - and a chore write also refreshes the Shifts calendars the person is a row of and their
/// desk's Overview. The groups are the ones those pages already join; the events are the ones they already answer
/// (<c>AssignmentChanged</c> / <c>ChoreChanged</c> fall through to the page refresh); one event per distinct group, never broader than
/// the person's own molecule and desk, after the commit, best effort.
/// </summary>
public sealed class FxOverlayBroadcastTests : IDisposable
{
    private static readonly string[] GroupsOverview2 = { "overview-2" };
    private static readonly string[] GroupsChores1Overview1 = { "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts15Shifts16Chores1Overview1 = { "shifts-1-5", "shifts-1-6", "chores-1", "overview-1" };
    private static readonly string[] GroupsChores1Shifts15Shifts10Overview1 = { "chores-1", "shifts-1-5", "shifts-1-0", "overview-1" };
    private static readonly string[] GroupsChores1Shifts10Overview1Overview2 = { "chores-1", "shifts-1-0", "overview-1", "overview-2" };
    private static readonly string[] GroupsChores2Shifts20Overview3 = { "chores-2", "shifts-2-0", "overview-3" };
    private static readonly string[] GroupsChores1 = { "chores-1" };
    private static readonly string[] GroupsShifts15Chores1Overview1 = { "shifts-1-5", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts15Chores1Overview1Overview2 = { "shifts-1-5", "chores-1", "overview-1", "overview-2" };
    private static readonly string[] GroupsShifts15Shifts10Chores1Overview1 = { "shifts-1-5", "shifts-1-0", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts20Chores2Overview3 = { "shifts-2-0", "chores-2", "overview-3" };
    private static readonly string[] GroupsShifts15Shifts10Chores1 = { "shifts-1-5", "shifts-1-0", "chores-1" };

    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private IEnumerable<string> Assignments => _kit.Hub.Assignment.Select(a => a.Group);

    // ---- shift / leave writes -> Chores + Overview ------------------------------------------------------------------

    [Fact]
    public async Task AShiftAssignment_AlsoRefreshesTheChoresCalendar_AndTheDesksOverview()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var shiftType = await _kit.AddShiftTypeAsync(1, 5);
        var (instance, _) = await _kit.AddInstanceAsync(shiftType, Day, W.UserA);

        await _kit.Shifts.NotifyInstancesAsync(new[] { instance }, W.UserA, ShiftChange.Assigned);

        Assignments.Should().BeEquivalentTo(GroupsShifts15Chores1Overview1, "own calendar + the person's overlays, one each");
        _kit.Hub.Assignment.Single(a => a.Group == "overview-1").Event.UserId.Should().Be(W.UserA);
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task SeveralPeopleOfOneDesk_AreOneEventPerOverlayGroup_NotOnePerPerson()
    {
        var shiftType = await _kit.AddShiftTypeAsync(1, 5);
        var (instance, _) = await _kit.AddInstanceAsync(shiftType, Day, W.UserA, W.UserB);

        await _kit.Shifts.NotifyInstancesAsync(new[] { instance }, null, ShiftChange.Updated);

        Assignments.Should().BeEquivalentTo(GroupsShifts15Chores1Overview1Overview2,
            "UserA is on DeskA and UserB on DeskB (one molecule): one Chores group, one Overview per desk");
        _kit.Hub.Assignment.Where(a => a.Group != "shifts-1-5").Should().OnlyContain(a => a.Event.UserId == null || a.Event.UserId == W.UserA || a.Event.UserId == W.UserB);
    }

    [Fact]
    public async Task ATraineeOfTheInstance_IsARowToo_SoTheirDeskIsRefreshed()
    {
        var shiftType = await _kit.AddShiftTypeAsync(1, 5);
        var (instance, slots) = await _kit.AddInstanceAsync(shiftType, Day, W.UserA);
        await _kit.Db.ShiftAssignments.Where(s => s.Id == slots[0]).ExecuteUpdateAsync(s => s.SetProperty(x => x.TraineeUserId, W.UserB));
        _kit.Db.ChangeTracker.Clear();

        await _kit.Shifts.NotifyInstancesAsync(new[] { instance }, W.UserA, ShiftChange.Updated);

        Assignments.Should().Contain("overview-2");
    }

    [Fact]
    public async Task APersonsLeave_AlsoRefreshesTheirChoresCalendar_AndTheirDesksOverview()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await _kit.Shifts.NotifyPersonAsync(W.UserA, Day, ShiftChange.Updated);

        Assignments.Should().BeEquivalentTo(GroupsShifts15Shifts10Chores1Overview1);
    }

    [Fact]
    public async Task APersonOfAnotherMolecule_NeverReachesThisMoleculesCalendars()
    {
        await _kit.Shifts.NotifyPersonAsync(W.UserC, Day, ShiftChange.Updated);   // DeskC, molecule 2

        Assignments.Should().BeEquivalentTo(GroupsShifts20Chores2Overview3);
    }

    [Fact]
    public async Task APersonAtAKnownOldHome_RefreshesThatMoleculesChoresCalendar()
    {
        await _kit.Shifts.NotifyPersonAtAsync(W.UserC, 1, 5, Day, ShiftChange.Updated);   // UserC "used to be" at molecule 1 / job type 5

        Assignments.Should().Contain(GroupsShifts15Shifts10Chores1);
        Assignments.Should().NotContain(g => g.StartsWith("shifts-2"), "only the old home is announced here");
    }

    [Fact]
    public async Task ADesk_AnnouncesItsOverviewAndNothingElse()
    {
        await _kit.Shifts.NotifyDeskAsync(W.DeskB, Day, ShiftChange.Updated);

        Assignments.Should().BeEquivalentTo(GroupsOverview2);
        _kit.Hub.Total.Should().Be(1);
    }

    [Fact]
    public async Task APersonWithoutAHomeMolecule_AnnouncesNothing()
    {
        await _kit.Shifts.NotifyPersonAsync(W.Deskless, Day, ShiftChange.Updated);

        _kit.Hub.Total.Should().Be(0);
    }

    [Fact]
    public async Task ADeadHub_NeverThrows_AndTheOtherGroupsStillGetTheirTry()
    {
        _kit.Hub.Fail = true;
        var shiftType = await _kit.AddShiftTypeAsync(1, 5);
        var (instance, _) = await _kit.AddInstanceAsync(shiftType, Day, W.UserA);

        var act = () => _kit.Shifts.NotifyInstancesAsync(new[] { instance }, W.UserA, ShiftChange.Assigned);

        await act.Should().NotThrowAsync();
        _kit.Hub.Attempts.Should().Be(3, "shifts-1-5, chores-1 and overview-1 were each tried");
    }

    // ---- the old Table handlers: they already sent the shift type's own group ---------------------------------------

    [Fact]
    public async Task OtherCalendars_OfATypedShift_AreTheOverlaysOnly_TheOwnGroupIsNotSentTwice()
    {
        var shiftType = await _kit.AddShiftTypeAsync(1, 5);
        var (instance, _) = await _kit.AddInstanceAsync(shiftType, Day, W.UserA);

        await _kit.Shifts.NotifyOtherCalendarsOfInstancesAsync(new[] { instance }, new[] { W.UserA }, ShiftChange.Assigned);

        Assignments.Should().BeEquivalentTo(GroupsChores1Overview1);
    }

    [Fact]
    public async Task OtherCalendars_OfASharedShift_AreTheJobTypeCalendarsAndTheOverlays_NotShiftsMolecule0Again()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 6);
        var shared = await _kit.AddShiftTypeAsync(1, null, "HOME");
        var (instance, _) = await _kit.AddInstanceAsync(shared, Day, W.UserA);

        await _kit.Shifts.NotifyOtherCalendarsOfInstancesAsync(new[] { instance }, new[] { W.UserA }, ShiftChange.Assigned);

        Assignments.Should().BeEquivalentTo(GroupsShifts15Shifts16Chores1Overview1,
            "the handler already sent shifts-1-0 itself");
    }

    // ---- chore writes -> Shifts + Overview ---------------------------------------------------------------------------

    [Fact]
    public async Task AChore_AlsoRefreshesTheShiftsCalendarsOfThePerson_AndTheirDesksOverview()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var chore = await _kit.AddChoreAsync(W.UserA, 1, Day);

        await _kit.Chores.NotifyChoreAsync(chore, "assigned");

        _kit.Hub.Chore.Select(c => c.Group).Should().BeEquivalentTo(GroupsChores1Shifts15Shifts10Overview1);
        _kit.Hub.Chore.Should().OnlyContain(c => !c.InTransaction && c.Event.UserId == W.UserA);
        _kit.Hub.Assignment.Should().BeEmpty("a chore is announced with the chore event");
    }

    [Fact]
    public async Task ManyChores_AreOneEventPerGroup()
    {
        var one = await _kit.AddChoreAsync(W.UserA, 1, Day);
        var two = await _kit.AddChoreAsync(W.UserA, 1, Day.AddDays(1));
        var three = await _kit.AddChoreAsync(W.UserB, 1, Day.AddDays(2), companyId: W.DeskB);

        await _kit.Chores.NotifyChoresAsync(new[] { one, two, three }, "assigned");

        var groups = _kit.Hub.Chore.Select(c => c.Group).ToList();
        groups.Should().OnlyHaveUniqueItems();
        groups.Should().BeEquivalentTo(GroupsChores1Shifts10Overview1Overview2);
    }

    [Fact]
    public async Task AChoreOfAPersonOfAnotherMolecule_StaysInThatMolecule()
    {
        var chore = await _kit.AddChoreAsync(W.UserC, 2, Day, companyId: W.DeskC);

        await _kit.Chores.NotifyChoreAsync(chore, "assigned");

        _kit.Hub.Chore.Select(c => c.Group).Should().BeEquivalentTo(GroupsChores2Shifts20Overview3);
    }

    [Fact]
    public async Task AChoreWithoutAPerson_StaysOnTheChoresCalendar()
    {
        var chore = await _kit.AddChoreAsync(W.UserA, 1, Day);
        chore.UserId = 0;

        await _kit.Chores.NotifyChoreAsync(chore, "unassigned");

        _kit.Hub.Chore.Select(c => c.Group).Should().BeEquivalentTo(GroupsChores1);
    }
}
