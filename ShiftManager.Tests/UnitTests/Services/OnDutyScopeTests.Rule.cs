using FluentAssertions;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-07: the two rules on <c>IOnDutyService</c>, tested directly.
/// <list type="bullet">
/// <item><c>CanManageDutyForUserAsync(actor, target)</c>: the per-target rule every duty writer calls.</item>
/// <item><c>GetManageableUserIdsAsync(actor, targets)</c>: the same rule over a set (the On-Call picker and the
/// per-chip ×), so the page never re-implements it.</item>
/// <item><c>CanEditOnCallAreaAsync(actor, areaId)</c>: the On-Call page rule. AdminAccess, or one of the four grants
/// whose scope covers the area or a molecule/desk inside it, computed over the actor's grant rows WITHOUT the
/// self-scoped ones. No area ("all areas") → read-only unless AdminAccess.</item>
/// </list>
/// </summary>
public sealed partial class OnDutyScopeTests
{
    [Theory]
    // area-scoped editor
    [InlineData(W.AreaEditor, W.UserA, true)]
    [InlineData(W.AreaEditor, W.UserB, true)]
    [InlineData(W.AreaEditor, W.UserC, false)]
    [InlineData(W.AreaEditor, W.UserP2, false)]
    [InlineData(W.AreaEditor, W.Deskless, false)]
    [InlineData(W.AreaEditor, W.DeletedUser, false)]
    [InlineData(W.AreaEditor, W.MultiDesk, false)]
    // desk-scoped Assigner
    [InlineData(W.Assigner, W.UserA, true)]
    [InlineData(W.Assigner, W.Assigner, true)]
    [InlineData(W.Assigner, W.UserB, false)]
    [InlineData(W.Assigner, W.MultiDesk, false)]
    // molecule-scoped manager
    [InlineData(W.MoleculeManager, W.UserB, true)]
    [InlineData(W.MoleculeManager, W.UserC, false)]
    // project-scoped editor (no AdminAccess)
    [InlineData(W.ProjectEditor, W.UserC, true)]
    [InlineData(W.ProjectEditor, W.Deskless, false)]
    [InlineData(W.ProjectEditor, W.DeletedUser, false)]
    // self-scoped holder
    [InlineData(W.SelfHolder, W.SelfHolder, true)]
    [InlineData(W.SelfHolder, W.UserA, false)]
    // no grant
    [InlineData(W.Trainee, W.UserA, false)]
    [InlineData(W.Trainee, W.Trainee, false)]
    // AdminAccess (unscoped: accepted limitation DEF-PRJ)
    [InlineData(W.Admin, W.UserP2, true)]
    [InlineData(W.Admin, W.DeletedUser, true)]
    // the BV-13d actor
    [InlineData(W.Project2Manager, W.UserA, false)]
    [InlineData(W.Project2Manager, W.UserP2, true)]
    public async Task CanManageDutyForUser_FollowsTheTargetsHomeDesk(int actor, int target, bool expected)
        => (await _w.NewOnDutyService().CanManageDutyForUserAsync(actor, target)).Should().Be(expected);

    [Theory]
    [InlineData(0, W.UserA)]
    [InlineData(-1, W.UserA)]
    [InlineData(W.AreaEditor, 0)]
    [InlineData(W.Admin, 0)]
    public async Task CanManageDutyForUser_RefusesNonPositiveIds(int actor, int target)
        => (await _w.NewOnDutyService().CanManageDutyForUserAsync(actor, target)).Should().BeFalse();

    [Fact]
    public async Task GetManageableUserIds_AppliesTheSameRuleToEveryCandidate()
    {
        var svc = _w.NewOnDutyService();
        var all = new[] { W.AreaEditor, W.Assigner, W.SelfHolder, W.UserA, W.UserB, W.UserC, W.UserP2, W.Deskless, W.MultiDesk, W.DeletedUser };

        (await svc.GetManageableUserIdsAsync(W.AreaEditor, all)).Should().BeEquivalentTo(
            new[] { W.AreaEditor, W.Assigner, W.SelfHolder, W.UserA, W.UserB });
        (await svc.GetManageableUserIdsAsync(W.Assigner, all)).Should().BeEquivalentTo(
            new[] { W.AreaEditor, W.Assigner, W.SelfHolder, W.UserA }, "DeskA only");
        (await svc.GetManageableUserIdsAsync(W.SelfHolder, all)).Should().BeEquivalentTo(new[] { W.SelfHolder });
        (await svc.GetManageableUserIdsAsync(W.Trainee, all)).Should().BeEmpty();
        (await svc.GetManageableUserIdsAsync(W.Admin, all)).Should().BeEquivalentTo(all);

        foreach (var target in all)
        {
            var single = await svc.CanManageDutyForUserAsync(W.Assigner, target);
            (await svc.GetManageableUserIdsAsync(W.Assigner, new[] { target })).Contains(target).Should().Be(single,
                "the set form must agree with the single-target rule for user {0}", target);
        }
    }

    [Theory]
    // area-scoped editor
    [InlineData(W.AreaEditor, W.Area1, true)]
    [InlineData(W.AreaEditor, W.Area2, false)]
    [InlineData(W.AreaEditor, W.Area3, false)]
    // desk-scoped Assigner: their desk is inside Area 1
    [InlineData(W.Assigner, W.Area1, true)]
    [InlineData(W.Assigner, W.Area2, false)]
    // molecule-scoped manager
    [InlineData(W.MoleculeManager, W.Area1, true)]
    [InlineData(W.MoleculeManager, W.Area2, false)]
    // project-scoped editor
    [InlineData(W.ProjectEditor, W.Area1, true)]
    [InlineData(W.ProjectEditor, W.Area2, true)]
    [InlineData(W.ProjectEditor, W.Area3, false)]
    // a self-scoped grant never opens the area edit mode
    [InlineData(W.SelfHolder, W.Area1, false)]
    // no grant
    [InlineData(W.Trainee, W.Area1, false)]
    // Area 2's director looking at Area 1
    [InlineData(W.OtherAreaDirector, W.Area1, false)]
    [InlineData(W.OtherAreaDirector, W.Area2, true)]
    // the BV-13d actor
    [InlineData(W.Project2Manager, W.Area3, true)]
    [InlineData(W.Project2Manager, W.Area1, false)]
    // AdminAccess
    [InlineData(W.Admin, W.Area1, true)]
    [InlineData(W.Admin, W.Area3, true)]
    public async Task CanEditOnCallArea_CoversTheAreaOrADeskInsideIt(int actor, int areaId, bool expected)
        => (await _w.NewOnDutyService().CanEditOnCallAreaAsync(actor, areaId)).Should().Be(expected);

    [Theory]
    [InlineData(W.AreaEditor, false)]
    [InlineData(W.ProjectEditor, false)]
    [InlineData(W.SelfHolder, false)]
    [InlineData(W.Trainee, false)]
    [InlineData(W.Admin, true)]
    public async Task CanEditOnCallArea_WithNoArea_IsReadOnlyUnlessAdminAccess(int actor, bool expected)
        => (await _w.NewOnDutyService().CanEditOnCallAreaAsync(actor, null)).Should().Be(expected);

    [Fact]
    public async Task CanEditOnCallArea_UnknownArea_IsFalse()
        => (await _w.NewOnDutyService().CanEditOnCallAreaAsync(W.ProjectEditor, 4242)).Should().BeFalse();
}
