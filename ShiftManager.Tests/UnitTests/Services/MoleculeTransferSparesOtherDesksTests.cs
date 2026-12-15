using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.DeskReleaseWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-16 (N1, S1): moving a desk to another molecule (<see cref="CompanyMoleculeTransferService"/>) deletes the desk's shift
/// scheduling data. It deleted every ShiftInstance stamped with the desk, and through the cascade the assignments of every other
/// desk on them. The other desks stay in the OLD molecule, so the fallback desk of a kept instance comes from the old molecule,
/// never from the destination. The confirmation preview counts what the move really deletes.
/// </summary>
public sealed class MoleculeTransferSparesOtherDesksTests : IDisposable
{
    private readonly DeskReleaseWorld _world = Create();

    public void Dispose() => _world.Dispose();

    private async Task<CompanyMoveResult> MoveAsync(int desk, int targetMolecule)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.BuildRoleTemplateScopeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new GrantScope(CompanyId: desk));
        grants.Setup(g => g.AssignRoleTemplateGrantsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>(), It.IsAny<int?>())).ReturnsAsync(1);
        var concurrency = new Mock<IConcurrencyService>();
        concurrency
            .Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });

        using var db = _world.Filtered(DeskC);
        var service = new CompanyMoleculeTransferService(db, grants.Object, concurrency.Object, Mock.Of<IAuditLogService>(),
            NullLogger<CompanyMoleculeTransferService>.Instance);
        return await service.MoveCompanyToMoleculeAsync(desk, targetMolecule, actingAdminId: 999);
    }

    [Fact]
    public async Task Move_KeepsTheInstancesThatCarryAnotherDesksAssignments_AndEveryOtherDesksRow()
    {
        var result = await MoveAsync(DeskA, M2);

        result.Success.Should().BeTrue(result.ErrorKey);
        _world.AssignmentIds().Should().Contain(new[]
        {
            _world.BShared, _world.BThree, _world.CThree, _world.BForeign, _world.BOnB, _world.DArea
        }, "N1: the assignments of desks B, C and D on instances stamped with the moving desk must survive the move");
        _world.InstanceIds().Should().Contain(new[] { _world.Shared, _world.ThreeDesk, _world.ForeignOnly, _world.AreaWide });
    }

    [Fact]
    public async Task Move_RestampsTheKeptInstancesToADeskOfTheOldMolecule_NotTheDestination()
    {
        await MoveAsync(DeskA, M2);

        // Old molecule M1 = { HqM1 (2, HQ), DeskB (3), DeskC (4), DeskA (moving) }. Destination M2 holds DeskD (20), which must NOT be chosen.
        _world.InstanceDesk(_world.Shared).Should().Be(DeskB);
        _world.InstanceDesk(_world.ThreeDesk).Should().Be(DeskB);
        _world.InstanceDesk(_world.ForeignOnly).Should().Be(DeskB);
        using var db = _world.Raw();
        (await db.ShiftInstances.AnyAsync(i => i.CompanyId == DeskA)).Should().BeFalse("nothing stays stamped with the desk that left the molecule");
    }

    [Fact]
    public async Task Move_StillDeletesTheDesksOwnShiftDataAndMovesTheDesk()
    {
        await MoveAsync(DeskA, M2);

        _world.AssignmentsOf(DeskA).Should().BeEmpty("the moving desk's own assignments go, as before");
        _world.InstanceIds().Should().NotContain(new[] { _world.OwnOnly, _world.Empty }, "instances nobody else has a row on go, as before");
        using var db = _world.Raw();
        (await db.Companies.SingleAsync(c => c.Id == DeskA)).MoleculeId.Should().Be(M2, "the desk is in the destination molecule");
        _world.InstanceDesk(_world.OnB).Should().Be(DeskB, "another desk's own instance is untouched");
    }

    [Fact]
    public async Task Preview_CountsTheInstancesTheMoveReallyDeletes()
    {
        using var db = _world.Filtered(DeskC);
        var service = new CompanyMoleculeTransferService(db, Mock.Of<IGrantService>(), Mock.Of<IConcurrencyService>(), Mock.Of<IAuditLogService>(),
            NullLogger<CompanyMoleculeTransferService>.Instance);

        var impact = await service.GetMoveImpactAsync(DeskA, M2);

        impact.ShiftInstances.Should().Be(2, "OwnOnly and Empty; the four instances that carry another desk's rows are kept");
        impact.ShiftAssignments.Should().Be(4, "the desk's own assignments, as before");
    }
}
