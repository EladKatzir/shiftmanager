using FluentAssertions;
using ShiftManager.Data;
using ShiftManager.Models.Schedule;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-13a (O4c, PD-1): the Home spine, the /My list and the /My stats are fed by <see cref="PersonalTimelineService"/>;
/// it joined the tenant-filtered instance set, so a person's shifts on instances stamped with another desk vanished.
/// Real SQLite, tenant filters ON for the viewer's desk.
/// </summary>
public sealed class PersonalTimelineCrossDeskTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static PersonalTimelineService Service(AppDbContext db)
        => new(db, new ShiftNameResolverDouble().Object, new ResxStringLocalizer(), new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));

    private static IEnumerable<DateOnly> ShiftDates(PersonalTimeline t)
        => t.Items.Where(i => i.Type == ItemType.Shift).Select(i => i.Date).OrderBy(d => d);

    [Fact]
    public async Task Timeline_ListsThreeShifts_TwoOnInstancesStampedWithTheHqDesk()
    {
        _world.SeedTaliaWeek();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var service = Service(db);

        var timeline = await service.GetTimelineAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(0), PersonShiftWorld.Day(4));

        ShiftDates(timeline).Should().Equal(new[] { PersonShiftWorld.Day(2), PersonShiftWorld.Day(3), PersonShiftWorld.Day(4) },
            "Tue and Wed are on HQ-stamped instances; Mon's slot belongs to another desk's person");
        timeline.Stats.ShiftCount.Should().Be(3, "the /My stats chart counts the same rows");
    }

    [Fact]
    public async Task Timeline_ShiftItems_CarryTheInstanceShiftTypeTimes()
    {
        _world.SeedTaliaWeek();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var service = Service(db);

        var timeline = await service.GetTimelineAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(2), PersonShiftWorld.Day(2));

        var tue = timeline.Items.Should().ContainSingle(i => i.Type == ItemType.Shift).Subject;
        tue.TimeRange.Should().Be("08:00 - 16:00");
        tue.Hours.Should().Be(8);
    }

    [Fact]
    public async Task Timeline_ForTheSecondDesksPerson_NeverContainsTheViewersShifts()
    {
        _world.SeedTaliaWeek();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var service = Service(db);

        var timeline = await service.GetTimelineAsync(PersonShiftWorld.Other, PersonShiftWorld.Day(0), PersonShiftWorld.Day(6));

        ShiftDates(timeline).Should().Equal(PersonShiftWorld.Day(1), PersonShiftWorld.Day(2));
    }

    [Fact]
    public async Task Timeline_Trainee_SeesTheShiftsTheyShadow_OnInstancesStampedWithAnotherDesk()
    {
        var hqInstance = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Db.ShiftAssignments.Find(hqInstance.SlotIds[0])!.TraineeUserId = PersonShiftWorld.Trainee;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var service = Service(db);

        var timeline = await service.GetTimelineAsync(PersonShiftWorld.Trainee, PersonShiftWorld.Day(0), PersonShiftWorld.Day(6));

        var shadow = timeline.Items.Should().ContainSingle(i => i.Type == ItemType.Shift).Subject;
        shadow.Date.Should().Be(PersonShiftWorld.Day(2));
        shadow.Title.Should().Contain("Shadowing");
    }

    [Fact]
    public async Task Timeline_SingleDeskUser_NoCrossDeskStamp_UnchangedItems()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, null));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var service = Service(db);

        var timeline = await service.GetTimelineAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(0), PersonShiftWorld.Day(6));

        ShiftDates(timeline).Should().Equal(PersonShiftWorld.Day(2));
        timeline.Items.Single(i => i.Type == ItemType.Shift).Title.Should().StartWith("Shift —");
    }
}
