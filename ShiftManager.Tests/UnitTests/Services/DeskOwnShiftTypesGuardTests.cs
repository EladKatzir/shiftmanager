using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.DeskReleaseWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// D3 (PT-16 follow-up): the desk delete and the molecule move also delete the leaving desk's OWN shift types
/// (<c>ShiftType.CompanyId == desk</c>), and ShiftInstance.ShiftTypeId is ON DELETE CASCADE, so every instance of such a type, and
/// the other desks' assignments on it, go with the type. The release cannot spare them (the type itself is deleted), so both flows
/// refuse, with the number of affected shifts, while any such instance carries another desk's assignment. Real SQLite, FK on.
/// </summary>
public sealed class DeskOwnShiftTypesGuardTests : IDisposable
{
    public const string RefusalKey = "Error_DeskShiftTypesCarryOtherDesksShifts";

    private readonly DeskReleaseWorld _world = Create();

    public void Dispose() => _world.Dispose();

    private CompanyMoleculeTransferService BuildTransfer(AppDbContext db)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.BuildRoleTemplateScopeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new GrantScope(CompanyId: DeskA));
        grants.Setup(g => g.AssignRoleTemplateGrantsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>(), It.IsAny<int?>())).ReturnsAsync(1);
        var concurrency = new Mock<IConcurrencyService>();
        concurrency
            .Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
        return new CompanyMoleculeTransferService(db, grants.Object, concurrency.Object, Mock.Of<IAuditLogService>(),
            NullLogger<CompanyMoleculeTransferService>.Instance);
    }

    // --- the count -------------------------------------------------------------------------------

    [Fact]
    public async Task Count_IsTheNumberOfInstancesOfTheDesksOwnTypesThatCarryAnotherDesksAssignment()
    {
        _world.AddDeskOwnShiftType(DeskA, _world.UserA, DeskB, _world.UserB1, sharedInstances: 2);

        using var db = _world.Filtered(DeskC);
        var count = await new ShiftInstanceDeskReleaseService(db).CountOtherDesksShiftsOnOwnShiftTypesAsync(DeskA);

        count.Should().Be(2, "two instances of desk A's own type carry desk B's rows; the instance with only desk A's row is not counted");
    }

    [Fact]
    public async Task Count_IsZero_ForADeskWhoseShiftTypesAreMoleculeWide()
    {
        // The default world: desk A's instances carry other desks' rows, but on MOLECULE types: the PT-16 release spares those.
        using var db = _world.Filtered(DeskC);

        (await new ShiftInstanceDeskReleaseService(db).CountOtherDesksShiftsOnOwnShiftTypesAsync(DeskA)).Should().Be(0);
    }

    [Fact]
    public async Task Count_IsZero_WhenTheDesksOwnTypeCarriesOnlyItsOwnAssignments()
    {
        _world.AddDeskOwnShiftType(DeskA, _world.UserA, DeskB, _world.UserB1, sharedInstances: 0);

        using var db = _world.Filtered(DeskC);

        (await new ShiftInstanceDeskReleaseService(db).CountOtherDesksShiftsOnOwnShiftTypesAsync(DeskA)).Should().Be(0);
    }

    [Fact]
    public async Task Count_IgnoresAnotherDesksOwnTypes()
    {
        _world.AddDeskOwnShiftType(DeskB, _world.UserB1, DeskA, _world.UserA, sharedInstances: 3);

        using var db = _world.Filtered(DeskC);
        var service = new ShiftInstanceDeskReleaseService(db);

        (await service.CountOtherDesksShiftsOnOwnShiftTypesAsync(DeskA)).Should().Be(0, "desk A carries rows on desk B's type, but A owns no type");
        (await service.CountOtherDesksShiftsOnOwnShiftTypesAsync(DeskB)).Should().Be(3);
    }

    // --- the molecule move -----------------------------------------------------------------------

    [Fact]
    public async Task Move_Refuses_WhileTheDesksOwnTypesCarryAnotherDesksShifts_AndChangesNothing()
    {
        var own = _world.AddDeskOwnShiftType(DeskA, _world.UserA, DeskB, _world.UserB1, sharedInstances: 2);
        var before = _world.TakeSnapshot();

        using var db = _world.Filtered(DeskC);
        var result = await BuildTransfer(db).MoveCompanyToMoleculeAsync(DeskA, M2, actingAdminId: 999);

        result.Success.Should().BeFalse();
        result.ErrorKey.Should().Be(RefusalKey);
        result.ErrorArg.Should().Be("2", "the message names how many shifts are in the way");
        _world.TakeSnapshot().Should().BeEquivalentTo(before, "nothing was deleted, re-stamped or moved");
        _world.InstanceIds().Should().Contain(own.SharedInstanceIds);
        _world.AssignmentIds().Should().Contain(own.OtherDeskAssignmentIds);
    }

    [Fact]
    public async Task Move_StillMoves_WhenTheDesksOwnTypesCarryOnlyItsOwnAssignments()
    {
        var own = _world.AddDeskOwnShiftType(DeskA, _world.UserA, DeskB, _world.UserB1, sharedInstances: 0);

        using var db = _world.Filtered(DeskC);
        var result = await BuildTransfer(db).MoveCompanyToMoleculeAsync(DeskA, M2, actingAdminId: 999);

        result.Success.Should().BeTrue(result.ErrorKey);
        using var check = _world.Raw();
        (await check.ShiftTypes.AnyAsync(t => t.Id == own.TypeId)).Should().BeFalse("behaviour as before: the desk's own types go with the move");
        (await check.Companies.SingleAsync(c => c.Id == DeskA)).MoleculeId.Should().Be(M2);
    }

    [Fact]
    public async Task Move_StillMoves_WhenOtherDesksRowsAreOnlyOnMoleculeWideTypes()
    {
        using var db = _world.Filtered(DeskC);
        var result = await BuildTransfer(db).MoveCompanyToMoleculeAsync(DeskA, M2, actingAdminId: 999);

        result.Success.Should().BeTrue(result.ErrorKey);
        _world.AssignmentIds().Should().Contain(new[] { _world.BShared, _world.BThree, _world.CThree }, "PT-16 still spares them");
    }
}
