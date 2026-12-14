using FluentAssertions;
using ShiftManager.Hubs;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 round 3 (review I-1, ruling R159): the F1 OVERLAY sends - a shift / leave write refreshing the Chores calendar and the desk's
/// Overview, a chore write refreshing the Shifts calendars and the Overview of the person - go out only while FF_CALENDAR_ANNOTATIONS
/// is ON: with it off the Overview and Chores pages answer any event with an unguarded full reload (a typed note would be lost). The
/// calendar a write actually changes (its own group) is always announced, switch or not. Real SQLite, the real broadcasters, the
/// recording hub; the kit's <c>switchOn</c> is the flag.
/// </summary>
public sealed class FxOverlaySwitchTests : IDisposable
{
    private static readonly string[] GroupsShifts10Shifts15 = { "shifts-1-0", "shifts-1-5" };
    private static readonly string[] GroupsOverview1Shifts10Shifts15Chores1Overview1 = { "overview-1", "shifts-1-0", "shifts-1-5", "chores-1", "overview-1" };
    private static readonly string[] GroupsChores1Shifts15Shifts10Overview1 = { "chores-1", "shifts-1-5", "shifts-1-0", "overview-1" };
    private static readonly string[] GroupsShifts15Chores1Overview1 = { "shifts-1-5", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts15Shifts16 = { "shifts-1-5", "shifts-1-6" };
    private static readonly string[] GroupsShifts15Shifts10Shifts16 = { "shifts-1-5", "shifts-1-0", "shifts-1-6" };
    private static readonly string[] GroupsShifts15Shifts10Chores1Overview1 = { "shifts-1-5", "shifts-1-0", "chores-1", "overview-1" };

    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private FxBroadcastKit _kit;

    public FxOverlaySwitchTests() => _kit = new FxBroadcastKit(switchOn: false);

    public void Dispose() => _kit.Dispose();

    private void SwitchOn()
    {
        _kit.Dispose();
        _kit = new FxBroadcastKit(switchOn: true);
    }

    private IEnumerable<string> Groups => _kit.Hub.Assignment.Select(a => a.Group);

    private async Task<int> SeedInstanceAsync()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var shiftType = await _kit.AddShiftTypeAsync(1, 5);
        var (instance, _) = await _kit.AddInstanceAsync(shiftType, Day, W.UserA);
        return instance;
    }

    [Fact]
    public async Task ShiftWrite_SwitchOff_AnnouncesOnlyItsOwnCalendar()
    {
        var instance = await SeedInstanceAsync();

        await _kit.Shifts.NotifyInstancesAsync(new[] { instance }, W.UserA, ShiftChange.Assigned);

        Groups.Should().Equal("shifts-1-5");
        _kit.Hub.Total.Should().Be(1);
    }

    [Fact]
    public async Task ShiftWrite_SwitchOn_AlsoAnnouncesTheOverlays()
    {
        SwitchOn();
        var instance = await SeedInstanceAsync();

        await _kit.Shifts.NotifyInstancesAsync(new[] { instance }, W.UserA, ShiftChange.Assigned);

        Groups.Should().BeEquivalentTo(GroupsShifts15Chores1Overview1);
    }

    [Fact]
    public async Task SharedTypeFanOut_SwitchOff_StillReachesTheOtherShiftsCalendars_ButNoOverlay()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 6);
        var shared = await _kit.AddShiftTypeAsync(1, null, "MORNING");
        var (instance, _) = await _kit.AddInstanceAsync(shared, Day, W.UserA);

        await _kit.Shifts.NotifyOtherCalendarsOfInstancesAsync(new[] { instance }, new[] { W.UserA }, ShiftChange.Assigned);
        await _kit.Shifts.NotifyOtherCalendarsOfShiftTypeAsync(shared, Day, new[] { W.UserA }, ShiftChange.Updated);

        Groups.Distinct().Should().BeEquivalentTo(GroupsShifts15Shifts16, "the job-type calendars the shared type renders on are Shifts calendars: always announced");
    }

    [Fact]
    public async Task Person_SwitchOff_IsTheirShiftsRowsOnly()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await _kit.Shifts.NotifyPersonAsync(W.UserA, Day, ShiftChange.Updated);
        await _kit.Shifts.NotifyPersonAtAsync(W.UserA, 1, 5, Day, ShiftChange.Updated);
        await _kit.Shifts.NotifyPersonRosterAsync(W.UserA, 6, Day, ShiftChange.Updated);

        Groups.Distinct().Should().BeEquivalentTo(GroupsShifts15Shifts10Shifts16);
    }

    [Fact]
    public async Task Person_SwitchOn_AlsoReachesTheOverlays()
    {
        SwitchOn();
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await _kit.Shifts.NotifyPersonRosterAsync(W.UserA, null, Day, ShiftChange.Updated);

        Groups.Should().BeEquivalentTo(GroupsShifts15Shifts10Chores1Overview1);
    }

    [Fact]
    public async Task Desk_And_Company_SwitchOff_SendOnlyTheShiftsCalendars()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await _kit.Shifts.NotifyDeskAsync(W.DeskA, Day, ShiftChange.Updated);
        _kit.Hub.Total.Should().Be(0, "a desk's Overview is an overlay");

        await _kit.Shifts.NotifyCompanyCalendarsAsync(W.DeskA, ShiftChange.Updated);
        Groups.Should().BeEquivalentTo(GroupsShifts10Shifts15);
    }

    [Fact]
    public async Task Desk_And_Company_SwitchOn_ReachTheOverlaysToo()
    {
        SwitchOn();
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await _kit.Shifts.NotifyDeskAsync(W.DeskA, Day, ShiftChange.Updated);
        await _kit.Shifts.NotifyCompanyCalendarsAsync(W.DeskA, ShiftChange.Updated);

        Groups.Should().BeEquivalentTo(GroupsOverview1Shifts10Shifts15Chores1Overview1);
    }

    [Fact]
    public async Task ShiftTypeAndCompanyAnnouncements_CarryToday_NotTheDefaultDate()
    {
        SwitchOn();
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var shiftType = await _kit.AddShiftTypeAsync(1, 5);

        await _kit.Shifts.NotifyShiftTypeAsync(shiftType, ShiftChange.Deleted);
        await _kit.Shifts.NotifyCompanyCalendarsAsync(W.DeskA, ShiftChange.Updated);

        _kit.Hub.Assignment.Should().NotBeEmpty();
        _kit.Hub.Assignment.Should().OnlyContain(a => a.Event.Date == DateOnly.FromDateTime(DateTime.Today), "0001-01-01 is a wire value no consumer expects (review M-7)");
    }

    [Fact]
    public async Task ChoreWrite_SwitchOff_AnnouncesOnlyTheChoresCalendar()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var chore = await _kit.AddChoreAsync(W.UserA, W.Molecule1, Day);

        await _kit.Chores.NotifyChoreAsync(chore, ChoreChange.Assigned);
        await _kit.Chores.NotifyChoresAsync(new[] { chore }, ChoreChange.Updated);
        await _kit.Chores.NotifyAsync(W.Molecule1, new CalendarChoreChangedEvent(chore.Id, W.UserA, Day, 0, string.Empty, ChoreChange.Updated));

        _kit.Hub.Chore.Select(c => c.Group).Should().OnlyContain(g => g == "chores-1").And.HaveCount(3);
        _kit.Hub.Total.Should().Be(3, "no Shifts calendar and no Overview of the person is told");
    }

    [Fact]
    public async Task ChoreWrite_SwitchOn_AlsoAnnouncesTheOverlays()
    {
        SwitchOn();
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var chore = await _kit.AddChoreAsync(W.UserA, W.Molecule1, Day);

        await _kit.Chores.NotifyChoreAsync(chore, ChoreChange.Assigned);

        _kit.Hub.Chore.Select(c => c.Group).Should().BeEquivalentTo(GroupsChores1Shifts15Shifts10Overview1);
    }
}
