using System.Data.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.DeskReleaseWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-16 (N1, S1): <see cref="ShiftInstanceDeskReleaseService"/> is what a desk delete and a desk move run instead of
/// "delete the desk's assignments, then delete every instance stamped with the desk". The instances are molecule-wide, so an
/// instance stamped with the leaving desk can carry other desks' assignments, and the database cascade
/// (ShiftAssignment.ShiftInstanceId is ON DELETE CASCADE) would destroy them with it. The C19-1 rule of the per-desk purge applies:
/// such an instance is kept and re-stamped to a desk that stays; only the leaving desk's own assignments are deleted.
///
/// Real SQLite with foreign keys ON (<see cref="DeskReleaseWorld"/>), the request's tenant filter on another desk (the admin's own
/// desk): the service must not depend on it. See the world's summary for who has an assignment on which instance.
/// </summary>
public sealed class ShiftInstanceDeskReleaseServiceTests : IDisposable
{
    private readonly DeskReleaseWorld _world = Create();

    public void Dispose() => _world.Dispose();

    private async Task<DeskShiftRelease> ReleaseAsync(int desk, int adminDesk = DeskC)
    {
        using var db = _world.Filtered(adminDesk);
        return await new ShiftInstanceDeskReleaseService(db).ReleaseDeskShiftsAsync(desk);
    }

    // ---------------------------------------------------------------------------------------------
    // Control: why the service has to spare the rows. The cascade does not look at the desk.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Control_DeletingTheInstanceRow_CascadesToEveryDesksAssignmentsOnIt()
    {
        using (var db = _world.Raw())
        {
            await db.ShiftInstances.Where(i => i.Id == _world.Shared).ExecuteDeleteAsync();
        }

        _world.AssignmentIds().Should().NotContain(new[] { _world.AShared, _world.BShared },
            "the foreign key cascade takes desk B's row with the instance: the bug this task closes");
    }

    // ---------------------------------------------------------------------------------------------
    // The rule
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Release_KeepsEveryInstanceThatCarriesAnotherDesksAssignment()
    {
        await ReleaseAsync(DeskA);

        _world.InstanceIds().Should().Contain(new[] { _world.Shared, _world.ThreeDesk, _world.ForeignOnly, _world.AreaWide },
            "each of them carries an assignment of desk B, C or D");
    }

    [Fact]
    public async Task Release_DeletesTheInstancesThatCarryOnlyTheLeavingDesksAssignmentsOrNothing()
    {
        await ReleaseAsync(DeskA);

        _world.InstanceIds().Should().NotContain(new[] { _world.OwnOnly, _world.Empty },
            "nobody else has a row on them: they go exactly as before");
    }

    [Fact]
    public async Task Release_NeverDeletesAnotherDesksAssignment()
    {
        await ReleaseAsync(DeskA);

        _world.AssignmentIds().Should().Contain(new[]
        {
            _world.BShared, _world.BThree, _world.CThree, _world.BForeign, _world.BOnB, _world.DArea, _world.DHq, _world.DLonely
        }, "N1: a desk delete or move must never delete another desk's assignment");
    }

    [Fact]
    public async Task Release_DeletesTheLeavingDesksOwnAssignments_EvenOnAnotherDesksInstance()
    {
        await ReleaseAsync(DeskA);

        _world.AssignmentsOf(DeskA).Should().BeEmpty("the desk's own assignments always go, as before, including its row on desk B's instance");
        _world.InstanceIds().Should().Contain(_world.OnB, "desk B's own instance is not the leaving desk's to delete");
        _world.InstanceDesk(_world.OnB).Should().Be(DeskB);
    }

    [Fact]
    public async Task Release_ReportsWhatItDeletedAndKept()
    {
        var result = await ReleaseAsync(DeskA);

        result.InstancesDeleted.Should().Be(2, "OwnOnly and Empty");
        result.InstancesKept.Should().Be(4, "Shared, ThreeDesk, ForeignOnly, AreaWide");
        result.AssignmentsDeleted.Should().Be(4, "desk A's own rows: on Shared, ThreeDesk, OwnOnly and (desk B's instance) OnB");
    }

    // ---------------------------------------------------------------------------------------------
    // Which desk a kept instance is stamped with afterwards
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Release_RestampsKeptInstancesToTheLowestNonHeadquartersDeskOfTheMolecule()
    {
        await ReleaseAsync(DeskA);

        // M1 = { HqM1 (2, headquarters), DeskB (3), DeskC (4), DeskA (10, leaving) }: the lowest NON-headquarters desk is B,
        // not the lowest id (the headquarters desk), as ShiftAssignScope stamps a new instance (R78).
        _world.InstanceDesk(_world.Shared).Should().Be(DeskB);
        _world.InstanceDesk(_world.ThreeDesk).Should().Be(DeskB);
        _world.InstanceDesk(_world.ForeignOnly).Should().Be(DeskB);
    }

    [Fact]
    public async Task Release_AnAreaWideShiftType_UsesTheLowestNonHeadquartersDeskOfTheArea()
    {
        await ReleaseAsync(DeskA);

        _world.InstanceDesk(_world.AreaWide).Should().Be(DeskB,
            "an Area-scope type's scope is every desk of the area's molecules: B (3) is still the lowest non-headquarters desk, never the leaving desk");
    }

    [Fact]
    public async Task Release_WhenTheOnlyOtherDeskOfTheMoleculeIsItsHeadquarters_UsesTheHeadquarters()
    {
        await ReleaseAsync(DeskE);

        _world.InstanceDesk(_world.HqOnly).Should().Be(HqM3, "R78: a headquarters desk only when nothing else lies in the scope");
        _world.AssignmentIds().Should().Contain(_world.DHq);
    }

    [Fact]
    public async Task Release_WhenTheLeavingDeskIsAloneInItsMolecule_UsesTheDeskThatHoldsTheAssignment()
    {
        await ReleaseAsync(DeskG);

        _world.InstanceIds().Should().Contain(_world.Lonely, "desk D's row is on it");
        _world.InstanceDesk(_world.Lonely).Should().Be(DeskD, "no other desk lies in M4: the stamp follows the desk that holds the row");
        _world.AssignmentIds().Should().Contain(_world.DLonely);
    }

    [Fact]
    public async Task Release_NeverRestampsToTheLeavingDesk_WhateverTheTenantFilterSays()
    {
        // The admin's own desk is the leaving desk itself: the query filter is live on it, as when a desk admin deletes their own desk.
        await ReleaseAsync(DeskA, adminDesk: DeskA);

        _world.InstanceDesk(_world.Shared).Should().Be(DeskB);
        _world.InstanceIds().Should().NotContain(new[] { _world.OwnOnly, _world.Empty });
        _world.AssignmentIds().Should().Contain(new[] { _world.BShared, _world.BThree, _world.CThree, _world.BForeign });
    }

    // ---------------------------------------------------------------------------------------------
    // Shape of the change
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Release_LeavesEveryOtherDesksInstancesAndAssignmentsAlone()
    {
        var instancesBefore = _world.InstanceIds();
        var assignmentsBefore = _world.AssignmentIds();
        var bBefore = _world.AssignmentsOf(DeskB);
        var cBefore = _world.AssignmentsOf(DeskC);
        var dBefore = _world.AssignmentsOf(DeskD);

        await ReleaseAsync(DeskA);

        _world.AssignmentsOf(DeskB).Should().BeEquivalentTo(bBefore);
        _world.AssignmentsOf(DeskC).Should().BeEquivalentTo(cBefore);
        _world.AssignmentsOf(DeskD).Should().BeEquivalentTo(dBefore);
        instancesBefore.Except(_world.InstanceIds()).Should().BeEquivalentTo(new[] { _world.OwnOnly, _world.Empty },
            "the only instances that disappear are the two nobody else has a row on");
        assignmentsBefore.Except(_world.AssignmentIds()).Should().BeEquivalentTo(
            new[] { _world.AShared, _world.AThree, _world.AOwn, _world.AOnB }, "the only assignments that disappear are desk A's own");
    }

    [Fact]
    public async Task Release_NoInstanceIsLeftStampedWithTheLeavingDesk()
    {
        await ReleaseAsync(DeskA);

        using var db = _world.Raw();
        (await db.ShiftInstances.AnyAsync(i => i.CompanyId == DeskA)).Should().BeFalse("the desk row is about to go: nothing may point at it");
    }

    [Fact]
    public async Task Release_IsIdempotent_AndANoOpForADeskWithoutShiftData()
    {
        await ReleaseAsync(DeskA);
        var instancesAfterFirst = _world.InstanceIds();
        var assignmentsAfterFirst = _world.AssignmentIds();

        var second = await ReleaseAsync(DeskA);
        var noData = await ReleaseAsync(HqM1);

        second.Should().Be(new DeskShiftRelease(0, 0, 0));
        noData.Should().Be(new DeskShiftRelease(0, 0, 0));
        _world.InstanceIds().Should().BeEquivalentTo(instancesAfterFirst);
        _world.AssignmentIds().Should().BeEquivalentTo(assignmentsAfterFirst);
    }

    [Fact]
    public async Task Release_TakesPartInTheCallersTransaction_AndRollsBackWithIt()
    {
        var instancesBefore = _world.InstanceIds();
        var assignmentsBefore = _world.AssignmentIds();

        using (var db = _world.Filtered(DeskC))
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await new ShiftInstanceDeskReleaseService(db).ReleaseDeskShiftsAsync(DeskA);
            await tx.RollbackAsync();
        }

        _world.InstanceIds().Should().BeEquivalentTo(instancesBefore, "the service neither commits nor opens a transaction of its own");
        _world.AssignmentIds().Should().BeEquivalentTo(assignmentsBefore);
        _world.InstanceDesk(_world.Shared).Should().Be(DeskA, "the re-stamp is rolled back too");
    }

    /// <summary>Runs <paramref name="onceAfterOwnAssignmentsDelete"/> right after the first DELETE on ShiftAssignments (the release's step 2) has executed.</summary>
    private sealed class InterleavedWriter : DbCommandInterceptor
    {
        private readonly Func<Task> _write;
        private bool _done;

        public InterleavedWriter(Func<Task> write) => _write = write;

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (!_done && command.CommandText.Contains("DELETE FROM \"ShiftAssignments\"", StringComparison.Ordinal))
            {
                _done = true;
                await _write();
            }
            return result;
        }
    }

    [Fact]
    public async Task Release_AnInstanceThatGainsAnotherDesksAssignmentMidRelease_IsNeverDeleted_AndTheReleaseFails()
    {
        // OwnOnly carried only desk A's row when the release decided what to keep. Desk B writes a row on it right after the release
        // deleted desk A's own assignments (the window between "decide" and "delete"). The delete re-asks the rule in its own statement,
        // so desk B's row survives, and the release fails instead of leaving the instance stamped with the departing desk.
        var interleaved = new InterleavedWriter(async () =>
        {
            using var raw = _world.Raw();
            raw.ShiftAssignments.Add(new ShiftAssignment { CompanyId = DeskB, ShiftInstanceId = _world.OwnOnly, UserId = _world.UserB1 });
            await raw.SaveChangesAsync();
        });

        using var db = _world.FilteredWith(DeskC, interleaved);
        var act = () => new ShiftInstanceDeskReleaseService(db).ReleaseDeskShiftsAsync(DeskA);

        await act.Should().ThrowAsync<InvalidOperationException>("an instance stamped with the departing desk is left: the caller's transaction must roll back");
        _world.InstanceIds().Should().Contain(_world.OwnOnly, "the instance carries desk B's new row: it must never be deleted");
        using var check = _world.Raw();
        (await check.ShiftAssignments.CountAsync(a => a.ShiftInstanceId == _world.OwnOnly && a.CompanyId == DeskB)).Should().Be(1);
    }

    // ---------------------------------------------------------------------------------------------
    // Preview (the move confirmation) says what the release does
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_ReportsExactlyWhatReleaseThenDoes_AndChangesNothing()
    {
        var instancesBefore = _world.InstanceIds();
        var assignmentsBefore = _world.AssignmentIds();

        DeskShiftRelease preview;
        using (var db = _world.Filtered(DeskC))
        {
            preview = await new ShiftInstanceDeskReleaseService(db).PreviewDeskShiftReleaseAsync(DeskA);
        }

        _world.InstanceIds().Should().BeEquivalentTo(instancesBefore, "a preview never writes");
        _world.AssignmentIds().Should().BeEquivalentTo(assignmentsBefore);

        var released = await ReleaseAsync(DeskA);
        preview.Should().Be(released);
    }

    // ---------------------------------------------------------------------------------------------
    // The shared rule the purge uses (a pin: it passes before and after)
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheSharedRule_ReturnsTheInstancesThatCarryAnotherDesksAssignment()
    {
        var candidates = new List<int> { _world.Shared, _world.ThreeDesk, _world.ForeignOnly, _world.OwnOnly, _world.Empty };

        List<int> kept;
        using (var db = _world.Filtered(DeskC))
        {
            kept = await ShiftInstanceDeskReleaseService.FindInstanceIdsCarryingOtherDesksAssignmentsAsync(db, candidates, DeskA);
        }

        kept.Should().BeEquivalentTo(new[] { _world.Shared, _world.ThreeDesk, _world.ForeignOnly });
    }
}
