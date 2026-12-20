using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// The boot-time reconcile of system role templates against <see cref="RoleTemplateSeed"/> (H7). Before this it rewrote
/// ScopeMode / UseOwnJobType / CanOwn / CanGive on EVERY start and never read <see cref="RoleTemplateGrant.IsOverride"/>,
/// so a scope the Owner changed in the UI silently reverted at the next restart. A row the Owner changed
/// (IsOverride) now stays; every other row still follows the seed, exactly as before.
/// </summary>
public class RoleTemplateGrantReconcilerTests
{
    private const int Lead = 3, ManageJoinRequests = 116, EditCompanyUsers = 118;

    private static async Task<RoleTemplateGrant> RowAsync(RoleGuardWorld w, int templateId, int grantTypeId) =>
        await w.Db.RoleTemplateGrants.AsNoTracking().SingleAsync(r => r.RoleTemplateId == templateId && r.GrantTypeId == grantTypeId);

    [Fact]
    public async Task ARowTheOwnerHasNotChanged_StillFollowsTheSeed()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        var row = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == EditCompanyUsers);
        row.ScopeMode = GrantScopeMode.SameAsRole;      // drift, not an Owner edit
        row.CanGive = true;
        await w.Db.SaveChangesAsync();

        var changed = await RoleTemplateGrantReconciler.ReconcileAsync(w.Db, RoleTemplateSeed.GetRoleTemplateGrants());

        changed.Should().BeGreaterThan(0);
        var after = await RowAsync(w, Lead, EditCompanyUsers);
        after.ScopeMode.Should().Be(GrantScopeMode.ExpandToMolecule, "the seed owns every row nobody customised");
        after.CanGive.Should().BeFalse();
    }

    [Fact]
    public async Task ARowTheOwnerChanged_SurvivesTheNextStart()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        var row = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == ManageJoinRequests);
        row.ScopeMode = GrantScopeMode.SameAsRole;
        row.UseOwnJobType = true;
        row.CanGive = true;
        row.IsOverride = true;                           // what the Owner pages write on every edit
        await w.Db.SaveChangesAsync();

        await RoleTemplateGrantReconciler.ReconcileAsync(w.Db, RoleTemplateSeed.GetRoleTemplateGrants());

        var after = await RowAsync(w, Lead, ManageJoinRequests);
        after.ScopeMode.Should().Be(GrantScopeMode.SameAsRole, "an Owner edit must not be reverted at restart");
        after.UseOwnJobType.Should().BeTrue();
        after.CanGive.Should().BeTrue();
        after.IsOverride.Should().BeTrue();
    }

    [Fact]
    public async Task OneCustomisedRow_DoesNotStopTheOthersFromFollowingTheSeed()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        var custom = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == ManageJoinRequests);
        custom.ScopeMode = GrantScopeMode.ExpandToArea;
        custom.IsOverride = true;
        var drifted = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == EditCompanyUsers);
        drifted.ScopeMode = GrantScopeMode.SameAsRole;
        await w.Db.SaveChangesAsync();

        await RoleTemplateGrantReconciler.ReconcileAsync(w.Db, RoleTemplateSeed.GetRoleTemplateGrants());

        (await RowAsync(w, Lead, ManageJoinRequests)).ScopeMode.Should().Be(GrantScopeMode.ExpandToArea);
        (await RowAsync(w, Lead, EditCompanyUsers)).ScopeMode.Should().Be(GrantScopeMode.ExpandToMolecule);
    }

    [Fact]
    public async Task ACustomTemplate_IsStillLeftAlone()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        var custom = new RoleTemplate { Key = "OwnerMade", NameKey = "OwnerMade", DisplayNameEN = "Owner made", IsSystem = false, IsActive = true };
        w.Db.RoleTemplates.Add(custom);
        await w.Db.SaveChangesAsync();
        // Same ids as a seed row would have if the template shared an id - the template is NOT system, so nothing may touch it.
        w.Db.RoleTemplateGrants.Add(new RoleTemplateGrant
        {
            RoleTemplateId = custom.Id, GrantTypeId = ManageJoinRequests, CanOwn = true, CanGive = true,
            ScopeMode = GrantScopeMode.ExpandToProject
        });
        await w.Db.SaveChangesAsync();

        await RoleTemplateGrantReconciler.ReconcileAsync(w.Db, RoleTemplateSeed.GetRoleTemplateGrants());

        var row = await RowAsync(w, custom.Id, ManageJoinRequests);
        row.ScopeMode.Should().Be(GrantScopeMode.ExpandToProject);
        row.CanGive.Should().BeTrue();
    }
}
