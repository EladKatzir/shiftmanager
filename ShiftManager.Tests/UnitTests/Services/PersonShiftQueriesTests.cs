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

    // ---- desk readers (PT-15) --------------------------------------------------------------------------------------

    [Fact]
    public async Task AssignmentsOfDesk_ReturnsTheRowsStampedWithTheDesk_OnAnyInstance_IncludingEmptySlots()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign), ((int?)null, PersonShiftWorld.Own));
        var own = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Own,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Own)
            .Include(sa => sa.ShiftInstance).ThenInclude(si => si.ShiftType).ToListAsync();

        rows.Select(r => r.Id).Should().BeEquivalentTo(new[] { hq.SlotIds[0], hq.SlotIds[2], own.SlotIds[0] },
            "the desk's two filled rows and its empty slot; the other desk's rows never");
        rows.Should().OnlyContain(r => r.CompanyId == PersonShiftWorld.Own && r.ShiftInstance != null && r.ShiftInstance.ShiftType != null);
    }

    [Fact]
    public async Task AssignmentsOfDesk_MultiDeskUserViewingTheSecondDesk_GetsBothRows_TheStampedOneAndTheOneHeldAsAMember()
    {
        // D10 (review I-2): before the ruling only the row stamped with the viewed desk showed; the member's row stamped with her
        // home desk (Own) now shows on the second desk too, because she is a live member of it.
        var shared = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.MultiDesk, PersonShiftWorld.Own), (PersonShiftWorld.MultiDesk, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);

        var rows = await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Foreign).ToListAsync();

        rows.Select(r => r.Id).Should().BeEquivalentTo(new[] { shared.SlotIds[0], shared.SlotIds[1] });
    }

    [Fact]
    public async Task AssignmentsOfDesks_ReturnsTheUnionOfTheListedDesks_AndNothingOfOthers()
    {
        var a = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign), (PersonShiftWorld.Colleague, PersonShiftWorld.Hq));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var rows = await PersonShiftQueries.AssignmentsOfDesks(db, new[] { PersonShiftWorld.Own, PersonShiftWorld.Foreign }).ToListAsync();

        rows.Select(r => r.Id).Should().BeEquivalentTo(new[] { a.SlotIds[0], a.SlotIds[1] });
        (await PersonShiftQueries.AssignmentsOfDesks(db, Array.Empty<int>()).CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task InstancesOfDesks_AreTheInstancesOfTheDesksRows_PlusNeverStaffedInstancesStampedWithTheDesk()
    {
        var hqWithOwnRow = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        var ownStampedOnlyForeignRow = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        var ownStampedRowless = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own);
        var foreignStampedRowless = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Foreign);
        var ownEmptySlotOnly = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(5), PersonShiftWorld.Hq, ((int?)null, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var ids = await PersonShiftQueries.InstancesOfDesks(db, new[] { PersonShiftWorld.Own }, PersonShiftWorld.Day(0), PersonShiftWorld.Day(6))
            .Select(si => si.Id).ToListAsync();

        ids.Should().BeEquivalentTo(new[] { hqWithOwnRow.InstanceId, ownStampedRowless.InstanceId, ownEmptySlotOnly.InstanceId });
        ids.Should().NotContain(new[] { ownStampedOnlyForeignRow.InstanceId, foreignStampedRowless.InstanceId });
    }

    [Fact]
    public async Task InstancesOfDesks_RangeIsInclusive_OnBothEnds()
    {
        var first = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var last = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(1), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(5), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var ids = await PersonShiftQueries.InstancesOfDesks(db, new[] { PersonShiftWorld.Own }, PersonShiftWorld.Day(2), PersonShiftWorld.Day(4))
            .Select(si => si.Id).ToListAsync();

        ids.Should().BeEquivalentTo(new[] { first.InstanceId, last.InstanceId });
    }

    [Fact]
    public async Task FilledSlotCounts_CountFilledSlotsAcrossAllDesks_NotEmptySlots()
    {
        var shared = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign), ((int?)null, PersonShiftWorld.Own));
        var staffedByOneDesk = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var empty = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own, ((int?)null, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var counts = await PersonShiftQueries.FilledSlotCountsAsync(db, new[] { shared.InstanceId, staffedByOneDesk.InstanceId, empty.InstanceId });

        counts[shared.InstanceId].Should().Be(2);
        counts[staffedByOneDesk.InstanceId].Should().Be(1);
        counts.ContainsKey(empty.InstanceId).Should().BeFalse("no filled slot: absent, read as 0");
    }

    [Fact]
    public async Task FilledSlotCounts_OnlyTheAskedInstances_AndEmptyInputIsEmpty()
    {
        var a = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await PersonShiftQueries.FilledSlotCountsAsync(db, new[] { a.InstanceId })).Keys.Should().BeEquivalentTo(new[] { a.InstanceId });
        (await PersonShiftQueries.FilledSlotCountsAsync(db, Array.Empty<int>())).Should().BeEmpty();
    }
}
