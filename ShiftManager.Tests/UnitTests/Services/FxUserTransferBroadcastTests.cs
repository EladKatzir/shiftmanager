using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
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
/// FX-2 (the sweep): moving a person to another desk cancels their future shifts, chores and duties and takes their row off the old
/// calendars - none of which told an open calendar. The announcement goes to the calendars of the OLD home (captured before the
/// move: the database no longer says where they were) and, for the row, to the new one. Real service over real SQLite.
/// </summary>
public sealed class FxUserTransferBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts15Shifts10Shifts20 = { "shifts-1-5", "shifts-1-0", "shifts-2-0" };

    private static readonly DateOnly Future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private static UserCompanyTransferService Service(FxBroadcastKit kit)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.BuildRoleTemplateScopeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new GrantScope(CompanyId: W.DeskC));
        grants.Setup(g => g.AssignRoleTemplateGrantsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>(), It.IsAny<int?>())).ReturnsAsync(1);
        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.WebRootPath).Returns(Path.Combine(Path.GetTempPath(), "fx2_" + Guid.NewGuid()));
        return new UserCompanyTransferService(kit.Db, grants.Object, FxBroadcastKit.PassThroughConcurrency(), Mock.Of<IAuditLogService>(),
            env.Object, NullLogger<UserCompanyTransferService>.Instance, kit.Chores, kit.Shifts, kit.OnCall);
    }

    private static async Task SeedUserAAsync(FxBroadcastKit kit)
    {
        await kit.SetJobTypeAsync(W.UserA, 5);
        var typeId = await kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        await kit.AddInstanceAsync(typeId, Future, W.UserA);
        await kit.AddChoreAsync(W.UserA, W.Molecule1, Future);
        await kit.World.AddLiveDutyAsync(W.UserA, Future);
    }

    [Fact]
    public async Task Move_AnnouncesTheRemovedShiftChoreAndDuty_ToTheOldDesksCalendars_AndTheRowToBothHomes()
    {
        await SeedUserAAsync(_kit);

        var result = await Service(_kit).MoveUserToCompanyAsync(W.UserA, W.DeskC, W.Admin);

        result.Success.Should().BeTrue();
        _kit.Hub.ChoreCalendars.Should().ContainSingle().Which.Group.Should().Be("chores-1");
        _kit.Hub.ChoreCalendars[0].Event.ChangeType.Should().Be("unassigned");
        var duty = _kit.Hub.OnCall.Should().ContainSingle().Subject;
        duty.Group.Should().Be("oncall-1", "the OLD home's area, not the destination's");
        duty.Event.ChangeType.Should().Be("unassigned");
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().Contain("shifts-1-5", "the future shift left the old calendar")
            .And.Contain("shifts-1-0", "the person's row left the old Tech calendar")
            .And.Contain("shifts-2-0", "and joined the destination's");
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Distinct().Should().BeEquivalentTo(GroupsShifts15Shifts10Shifts20,
            "only the two molecules the person was in / is in");
        _kit.Hub.ShiftCalendars.Should().OnlyContain(a => !a.InTransaction);
        _kit.Hub.ChoreCalendars.Should().OnlyContain(c => !c.InTransaction);
        _kit.Hub.OnCall.Should().OnlyContain(o => !o.InTransaction, "announced after the commit");
    }

    [Fact]
    public async Task Move_RefreshesTheOldDesksOverview_Once_AfterTheCommit()
    {
        await SeedUserAAsync(_kit);

        var result = await Service(_kit).MoveUserToCompanyAsync(W.UserA, W.DeskC, W.Admin);

        result.Success.Should().BeTrue();
        var oldDesk = _kit.Hub.Assignment.Where(a => a.Group == "overview-1").ToList();
        oldDesk.Should().HaveCount(1, "the person's row left the old desk's Overview / Team: one event (round 2)");
        oldDesk.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task Move_Refused_AnnouncesNothing()
    {
        await SeedUserAAsync(_kit);

        (await Service(_kit).MoveUserToCompanyAsync(W.UserA, W.DeskA, W.Admin)).Success.Should().BeFalse("already at that desk");
        (await Service(_kit).MoveUserToCompanyAsync(9999, W.DeskC, W.Admin)).Success.Should().BeFalse();

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Move_SwitchOff_StillAnnounces_AndMoves()
    {
        _kit.Dispose();
        _kit = new FxBroadcastKit(switchOn: false);
        await SeedUserAAsync(_kit);

        var result = await Service(_kit).MoveUserToCompanyAsync(W.UserA, W.DeskC, W.Admin);

        result.Success.Should().BeTrue();
        _kit.Hub.ShiftCalendars.Should().NotBeEmpty("FX-2 round 2 (R1): a bug fix, not gated by FF_CALENDAR_ANNOTATIONS");
        (await _kit.Db.Users.AsNoTracking().SingleAsync(u => u.Id == W.UserA)).CompanyId.Should().Be(W.DeskC);
    }
}
