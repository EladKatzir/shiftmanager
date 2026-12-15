using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-15 fix round 1 (I-2, controller ruling D10): a desk view shows an assignment when its ROW STAMP is the viewed desk OR its
/// PERSON is a member of the viewed desk (a live <see cref="CompanyMembership"/>). The live assign service stamps a row with
/// the assignee's HOME desk, so a multi-desk member's row on an instance a second desk created carries the home desk's stamp;
/// the stamp-only reader dropped it from the second desk's Day/Week/Month/Table/export/manager card. A person who is not a
/// member of a desk never shows on that desk through a row stamped with another desk. Real SQLite, tenant filters ON.
/// The kit's multi-desk member (<c>MultiDesk</c>) has home desk 1 and a membership in desk 2.
/// </summary>
public sealed class PersonShiftQueriesMembershipTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>M's row stamped with HER HOME desk (1), on an instance a desk-2 manager created (stamped 2) - the production shape.</summary>
    private (int InstanceId, int[] SlotIds) MemberOnTheSecondDesksInstance()
        => _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Foreign, (PersonShiftWorld.MultiDesk, PersonShiftWorld.Own));

    [Fact]
    public async Task AssignmentsOfDesk_AMemberOfTheViewedDesk_ShowsThroughTheRowOfHerHomeDesk()
    {
        var shared = MemberOnTheSecondDesksInstance();
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);

        var rows = await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Foreign).ToListAsync();

        rows.Should().ContainSingle().Which.Id.Should().Be(shared.SlotIds[0], "she is a member of desk 2: her shift on desk 2's instance keeps showing there");
    }

    [Fact]
    public async Task AssignmentsOfDesks_UnionsTheStampAndTheMembership()
    {
        var shared = MemberOnTheSecondDesksInstance();
        var stamped = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);

        var rows = await PersonShiftQueries.AssignmentsOfDesks(db, new[] { PersonShiftWorld.Foreign }).ToListAsync();

        rows.Select(r => r.Id).Should().BeEquivalentTo(new[] { shared.SlotIds[0], stamped.SlotIds[0] });
    }

    [Fact]
    public async Task AssignmentsOfDesk_ANonMemberStampedWithAnotherDesk_NeverShows()
    {
        // Other lives on desk 2 and is not a member of desk 1: a row stamped 2 never shows on desk 1, even on desk 1's instance.
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Own).CountAsync()).Should().Be(0);
        (await PersonShiftQueries.AssignmentsOfDesks(db, new[] { PersonShiftWorld.Own }).CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task AssignmentsOfDesk_AMemberOnlyShowsOnTheDesksSheIsAMemberOf()
    {
        // M (home 1, member of 2) on an instance stamped 3 with a row stamped 1: shows on 1 (stamp) and 2 (membership), not on 3.
        var row = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.MultiDesk, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Hq);

        (await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Own).CountAsync()).Should().Be(1);
        (await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Foreign).CountAsync()).Should().Be(1);
        (await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Hq).CountAsync()).Should().Be(0, "desk 3 is neither her row's stamp nor a desk she belongs to");
        row.SlotIds.Should().ContainSingle();
    }

    [Fact]
    public async Task ADeletedMembership_DoesNotCount_ALiveOneDoes()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        var membership = new CompanyMembership { UserId = PersonShiftWorld.Other, CompanyId = PersonShiftWorld.Own, IsDeleted = true, GrantedBy = PersonShiftWorld.Colleague };
        _world.Db.CompanyMemberships.Add(membership);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        using (var db = _world.ForDesk(PersonShiftWorld.Own))
            (await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Own).CountAsync()).Should().Be(0, "a soft-deleted membership is not a membership");

        _world.Db.CompanyMemberships.Find(membership.Id)!.IsDeleted = false;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        using (var db = _world.ForDesk(PersonShiftWorld.Own))
            (await PersonShiftQueries.AssignmentsOfDesk(db, PersonShiftWorld.Own).CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task InstancesOfDesks_AnInstanceHoldingOnlyAMembersRow_IsShownOnTheMembersSecondDesk()
    {
        var shared = MemberOnTheSecondDesksInstance();
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);

        var instances = await PersonShiftQueries.InstancesOfDesks(db, new[] { PersonShiftWorld.Foreign }, PersonShiftWorld.Day(0), PersonShiftWorld.Day(6)).ToListAsync();

        instances.Select(i => i.Id).Should().BeEquivalentTo(new[] { shared.InstanceId }, "before the ruling this instance (stamped 2, its only row stamped 1) was dropped");
    }

    [Fact]
    public async Task InstancesOfDesks_AnotherDesksInstanceWithNoMemberOfThisDesk_StaysHidden()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        (await PersonShiftQueries.InstancesOfDesks(db, new[] { PersonShiftWorld.Own }, PersonShiftWorld.Day(0), PersonShiftWorld.Day(6)).CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task InstancesOfDesks_StillIncludesTheNeverStaffedInstancesStampedWithTheDesk()
    {
        var empty = _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own);
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var instances = await PersonShiftQueries.InstancesOfDesks(db, new[] { PersonShiftWorld.Own }, PersonShiftWorld.Day(0), PersonShiftWorld.Day(6)).ToListAsync();

        instances.Select(i => i.Id).Should().Equal(empty.InstanceId);
    }
}
