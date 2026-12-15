using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-13b (O4c, PD-1): the legacy Chores pages ask "does this person already have a shift that day?" before offering the
/// shift-vs-chore conflict dialog. The two readers went through the tenant filter on the instance, so a person's shift on
/// an instance stamped with another desk was invisible (the chore was created on top of it / the conflict could not be
/// resolved). Real SQLite, tenant = the desk the chores page is viewing.
/// </summary>
public sealed class ChoreShiftCollisionCrossDeskTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private ChoreService Service(AppDbContext db)
        => new(db, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own), Mock.Of<IHttpContextAccessor>(),
            Mock.Of<IDirectorService>(), Mock.Of<IGrantService>(), NullLogger<ChoreService>.Instance,
            Mock.Of<ICompanyCacheService>(), BusyServiceMockFactory.NoOp(), Mock.Of<IEligibilityEvaluator>());

    [Fact]
    public async Task HasShiftOnDate_SeesTheShiftOnAnInstanceStampedWithTheHqDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await Service(db).HasShiftOnDateAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(2))).Should().BeTrue();
    }

    [Fact]
    public async Task GetShiftOnDate_ReturnsTheAssignmentOnAnInstanceStampedWithTheHqDesk()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var shift = await Service(db).GetShiftOnDateAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(2));

        shift.Should().NotBeNull();
        shift!.Id.Should().Be(hq.SlotIds[0]);
        shift.ShiftInstance.Should().NotBeNull();
    }

    [Fact]
    public async Task HasShiftOnDate_AnotherPersonsShiftIsNotThisPersons()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await Service(db).HasShiftOnDateAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(2))).Should().BeFalse();
        (await Service(db).GetShiftOnDateAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(2))).Should().BeNull();
    }

    [Fact]
    public async Task HasShiftOnDate_OtherDate_IsFalse()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await Service(db).HasShiftOnDateAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(3))).Should().BeFalse();
    }

    [Fact]
    public async Task HasShiftOnDate_SingleDeskPerson_UnchangedOnTheirOwnDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await Service(db).HasShiftOnDateAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Day(2))).Should().BeTrue();
    }
}
