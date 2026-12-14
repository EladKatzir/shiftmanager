using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 round 3 (review M-8): moving a whole desk to another molecule deletes its shift instances, assignments, programs and chores and
/// resets its people's job types - the OLD molecule's Shifts and Chores calendars lose all of that, the NEW molecule's calendars gain
/// the desk's people - yet no open calendar was told. After the commit the old molecule's Shifts calendars (captured BEFORE the move:
/// a job-type calendar whose only person was on the moved desk has no people afterwards) and its Chores calendar are announced, and the
/// desk's new molecule + Overview as for any company-wide change. Real service over the real SQLite world and the recording hub.
/// </summary>
public sealed class FxCompanyMoleculeTransferBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts10Shifts15Shifts16Shifts20Chores2Overview2 = { "shifts-1-0", "shifts-1-5", "shifts-1-6", "shifts-2-0", "chores-2", "overview-2" };
    private static readonly string[] GroupsShifts10Shifts15Shifts16Shifts20Chores2 = { "shifts-1-0", "shifts-1-5", "shifts-1-6", "shifts-2-0", "chores-2" };

    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private FxBroadcastKit _kit;

    public FxCompanyMoleculeTransferBroadcastTests() => _kit = new FxBroadcastKit();

    public void Dispose() => _kit.Dispose();

    private CompanyMoleculeTransferService Service()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.BuildRoleTemplateScopeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new GrantScope(CompanyId: W.DeskB));
        grants.Setup(g => g.AssignRoleTemplateGrantsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>(), It.IsAny<int?>())).ReturnsAsync(1);
        var concurrency = new Mock<IConcurrencyService>();
        concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
        return new CompanyMoleculeTransferService(_kit.Db, grants.Object, concurrency.Object, Mock.Of<IAuditLogService>(),
            NullLogger<CompanyMoleculeTransferService>.Instance, _kit.Shifts, _kit.Chores);
    }

    /// <summary>DeskA (Molecule 1) keeps UserA on job type 5; DeskB (Molecule 1) has UserB on job type 6 with a shift and a chore.</summary>
    private async Task SeedAsync()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 6);
        var type = await _kit.AddShiftTypeAsync(W.Molecule1, 6);
        var instance = new ShiftInstance { CompanyId = W.DeskB, ShiftTypeId = type, WorkDate = Day, Name = "x", StaffingRequired = 1 };
        _kit.Db.ShiftInstances.Add(instance);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ShiftAssignments.Add(new ShiftAssignment { CompanyId = W.DeskB, ShiftInstanceId = instance.Id, UserId = W.UserB });
        await _kit.Db.SaveChangesAsync();
        await _kit.AddChoreAsync(W.UserB, W.Molecule1, Day, companyId: W.DeskB);
        _kit.Db.ChangeTracker.Clear();
    }

    private void SwitchOff()
    {
        _kit.Dispose();
        _kit = new FxBroadcastKit(switchOn: false);
    }

    [Fact]
    public async Task MovingADesk_AnnouncesTheOldMoleculesCalendars_AndTheNew_AfterTheCommit()
    {
        await SeedAsync();

        var result = await Service().MoveCompanyToMoleculeAsync(W.DeskB, W.Molecule2, W.Admin);

        result.Success.Should().BeTrue();
        (await _kit.Db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == W.DeskB)).MoleculeId.Should().Be(W.Molecule2);
        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(
            GroupsShifts10Shifts15Shifts16Shifts20Chores2Overview2,
            "the old molecule's Shifts calendars (incl. job type 6, which has no people left), then the new molecule and the desk's Overview");
        _kit.Hub.Chore.Select(c => c.Group).Should().Equal("chores-1");
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
        _kit.Hub.Chore.Should().OnlyContain(c => !c.InTransaction);
    }

    [Fact]
    public async Task MovingADesk_WithTheSwitchOff_StillAnnouncesTheCalendarsItChanged()
    {
        SwitchOff();
        await SeedAsync();

        await Service().MoveCompanyToMoleculeAsync(W.DeskB, W.Molecule2, W.Admin);

        // Re-review m-1: the moved people are ROSTER rows of the new molecule's Chores calendar - its own data, so always on (like the old
        // molecule's Chores calendar); only the desk's Overview is an overlay (R159).
        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts10Shifts15Shifts16Shifts20Chores2,
            "no Overview overlay without the switch (R159), but the new Chores roster changed");
        _kit.Hub.Chore.Select(c => c.Group).Should().Equal("chores-1");
    }

    [Fact]
    public async Task ARefusedMove_AnnouncesNothing()
    {
        await SeedAsync();

        (await Service().MoveCompanyToMoleculeAsync(W.DeskB, W.Molecule1, W.Admin)).Success.Should().BeFalse("same molecule");
        (await Service().MoveCompanyToMoleculeAsync(W.DeskB, 987654, W.Admin)).Success.Should().BeFalse("unknown molecule");
        (await Service().MoveCompanyToMoleculeAsync(987654, W.Molecule2, W.Admin)).Success.Should().BeFalse("unknown company");

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task ADeadHub_DoesNotBreakTheMove()
    {
        _kit.Dispose();
        _kit = new FxBroadcastKit(switchOn: true, hubFails: true);
        await SeedAsync();

        var result = await Service().MoveCompanyToMoleculeAsync(W.DeskB, W.Molecule2, W.Admin);

        result.Success.Should().BeTrue();
        (await _kit.Db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == W.DeskB)).MoleculeId.Should().Be(W.Molecule2);
        _kit.Hub.Attempts.Should().BeGreaterThan(0);
    }
}
