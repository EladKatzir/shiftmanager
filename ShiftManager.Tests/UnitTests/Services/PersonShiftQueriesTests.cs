using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-13a (PD-1): the stamped-desk matrix of <see cref="PersonShiftQueries"/> person readers, on real SQLite with the
/// tenant query filters ON. Viewer desk = Own (talia, desk 3); instances stamped Own, HQ (16) and Foreign (4).
/// </summary>
public sealed class PersonShiftQueriesTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>The viewer on instances stamped Own, HQ and Foreign; another desk's person on an Own-stamped one.</summary>
    private (int Own, int Hq, int Foreign, int OthersOnOwn) SeedMatrix()
    {
        var own = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var foreign = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Foreign, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var others = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(5), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        return (own.InstanceId, hq.InstanceId, foreign.InstanceId, others.InstanceId);
    }

    [Fact]
    public async Task Fixture_PlainDbSet_UnderTheViewersTenant_DropsTheShiftsOnOtherDesksInstances()
    {
        // The control for every test below: the tenant filters are really on, and the plain read loses two of three.
        SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        // (a Count would not do: EF drops an Include it does not need, and with it the join the filter lives in)
        var plain = (await db.ShiftAssignments.Include(sa => sa.ShiftInstance)
            .Where(sa => sa.UserId == PersonShiftWorld.Viewer).ToListAsync()).Count;

        plain.Should().Be(1, "only the instance stamped with the viewer's desk survives the filter on the required navigation");
    }

    [Fact]
    public async Task AssignmentsOf_ReturnsTheViewersThreeRows_WithInstanceAndShiftTypeLoaded()
    {
        var (own, hq, foreign, _) = SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.AssignmentsOf(db, PersonShiftWorld.Viewer)
            .Include(sa => sa.ShiftInstance).ThenInclude(si => si.ShiftType)
            .OrderBy(sa => sa.ShiftInstance.WorkDate)
            .ToListAsync();

        rows.Select(r => r.ShiftInstanceId).Should().Equal(new[] { own, hq, foreign });
        rows.Should().OnlyContain(r => r.UserId == PersonShiftWorld.Viewer, "another person's row never leaks in");
        rows.Should().OnlyContain(r => r.ShiftInstance != null && r.ShiftInstance.ShiftType != null,
            "IgnoreQueryFilters on the root drops the tenant filter on the included navigations too");
    }

    [Fact]
    public async Task AssignmentsOf_AnotherDesksPerson_GetsExactlyTheirOwnRow()
    {
        var (_, _, _, othersOnOwn) = SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.AssignmentsOf(db, PersonShiftWorld.Other)
            .Include(sa => sa.ShiftInstance).Include(sa => sa.User)
            .ToListAsync();

        rows.Should().ContainSingle().Which.ShiftInstanceId.Should().Be(othersOnOwn);
        rows[0].User.Should().NotBeNull("the user navigation is not filtered by the viewer's tenant either");
    }

    [Fact]
    public async Task AssignmentsOf_MultiDeskUserViewingTheSecondDesk_StillGetsRowsOfBothDesks()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.MultiDesk, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.MultiDesk, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);

        var rows = await PersonShiftQueries.AssignmentsOf(db, PersonShiftWorld.MultiDesk)
            .Include(sa => sa.ShiftInstance).ToListAsync();

        rows.Should().HaveCount(2, "Q5 = A: the person's own shifts, any desk, whichever desk is being viewed");
        rows.Select(r => r.CompanyId).Should().BeEquivalentTo(new[] { PersonShiftWorld.Own, PersonShiftWorld.Foreign });
    }

    [Fact]
    public async Task AssignmentsOf_ASlotFilledRowStampedWithTheInstanceDesk_IsStillThePersons()
    {
        // N4 latent: slot fill keeps the instance's desk (HQ) on the row.
        var slot = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, null));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.AssignmentsOf(db, PersonShiftWorld.Viewer).ToListAsync();

        rows.Should().ContainSingle().Which.Id.Should().Be(slot.SlotIds[0]);
        rows[0].CompanyId.Should().Be(PersonShiftWorld.Hq);
    }

    [Fact]
    public async Task ShadowingOf_ReturnsTheRowTheTraineeShadows_NotTheTrainersOtherRows()
    {
        var shadowed = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        _world.Db.ShiftAssignments.Find(shadowed.SlotIds[0])!.TraineeUserId = PersonShiftWorld.Trainee;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.ShadowingOf(db, PersonShiftWorld.Trainee)
            .Include(sa => sa.ShiftInstance).ToListAsync();

        rows.Should().ContainSingle().Which.Id.Should().Be(shadowed.SlotIds[0]);
        rows[0].ShiftInstance.Should().NotBeNull();
        (await PersonShiftQueries.AssignmentsOf(db, PersonShiftWorld.Trainee).CountAsync()).Should().Be(0, "a trainee shadows; they are not the assigned person");
    }

    [Fact]
    public async Task AssignmentsOfUsers_ReturnsOnlyTheRoster_AcrossStampedInstances()
    {
        SeedMatrix();
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(6), PersonShiftWorld.Hq, (PersonShiftWorld.Colleague, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.AssignmentsOfUsers(db, new[] { PersonShiftWorld.Viewer, PersonShiftWorld.Colleague })
            .Include(sa => sa.ShiftInstance).ToListAsync();

        rows.Should().HaveCount(4, "the viewer's three plus the colleague's one");
        rows.Select(r => r.UserId).Should().OnlyContain(u => u == PersonShiftWorld.Viewer || u == PersonShiftWorld.Colleague);
    }

    [Fact]
    public async Task AssignmentsOfUsers_EmptyRoster_ReturnsNothing_NotEverything()
    {
        SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.AssignmentsOfUsers(db, Array.Empty<int>()).ToListAsync();

        rows.Should().BeEmpty();
    }

    [Fact]
    public async Task AssignmentsOfUsers_NeverReturnsEmptySlots()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, ((int?)null, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.AssignmentsOfUsers(db, new[] { PersonShiftWorld.Viewer }).ToListAsync();

        rows.Should().BeEmpty();
    }
}
