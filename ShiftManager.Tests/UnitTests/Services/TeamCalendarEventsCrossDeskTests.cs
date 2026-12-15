using FluentAssertions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-13b (O4c, PD-1): the Team calendar (MyTeam week view) shows each member's day. Members' assignments were read through
/// the tenant filter on the instance, so a member working an instance stamped with another desk showed as free. Real
/// SQLite; tenant = the team's desk. The member list is the bound (validated same-company by <c>TeamCalendarService</c>).
/// </summary>
public sealed class TeamCalendarEventsCrossDeskTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static TeamCalendarEventAggregator Aggregator(AppDbContext db)
    {
        var localization = new Mock<ICompanyLocalizationService>();
        localization.Setup(l => l.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        return new TeamCalendarEventAggregator(db, localization.Object);
    }

    [Fact]
    public async Task WeekView_AMemberWorkingAnHqStampedInstance_ShowsTheShift()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var week = await Aggregator(db).GetWeekViewAsync(new List<int> { PersonShiftWorld.Viewer, PersonShiftWorld.Colleague }, PersonShiftWorld.Sunday);

        week[PersonShiftWorld.Viewer][DayOfWeek.Tuesday].Type.Should().Be(DayStatusType.Shift);
        week[PersonShiftWorld.Colleague][DayOfWeek.Tuesday].Type.Should().Be(DayStatusType.Free);
    }

    [Fact]
    public async Task WeekView_ANonMembersShiftOnTheSameInstance_NeverShowsForAMember()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var week = await Aggregator(db).GetWeekViewAsync(new List<int> { PersonShiftWorld.Colleague }, PersonShiftWorld.Sunday);

        week.Keys.Should().BeEquivalentTo(new[] { PersonShiftWorld.Colleague });
        week[PersonShiftWorld.Colleague].Values.Should().OnlyContain(s => s.Type == DayStatusType.Free);
    }

    [Fact]
    public async Task WeekView_HomeOnAnHqStampedInstance_StillShowsAsHome()
    {
        _world.Add(PersonShiftWorld.HomeType, PersonShiftWorld.Day(5), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var week = await Aggregator(db).GetWeekViewAsync(new List<int> { PersonShiftWorld.Viewer }, PersonShiftWorld.Sunday);

        week[PersonShiftWorld.Viewer][DayOfWeek.Friday].Type.Should().Be(DayStatusType.Home);
    }

    [Fact]
    public async Task WeekView_MultiDeskMemberViewedFromTheSecondDesk_StillShowsTheShift()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Own, (PersonShiftWorld.MultiDesk, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);

        var week = await Aggregator(db).GetWeekViewAsync(new List<int> { PersonShiftWorld.MultiDesk }, PersonShiftWorld.Sunday);

        week[PersonShiftWorld.MultiDesk][DayOfWeek.Wednesday].Type.Should().Be(DayStatusType.Shift);
    }

    [Fact]
    public async Task WeekView_SingleDeskMember_UnchangedOnTheirOwnDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var week = await Aggregator(db).GetWeekViewAsync(new List<int> { PersonShiftWorld.Viewer }, PersonShiftWorld.Sunday);

        week[PersonShiftWorld.Viewer][DayOfWeek.Thursday].Type.Should().Be(DayStatusType.Shift);
    }
}
