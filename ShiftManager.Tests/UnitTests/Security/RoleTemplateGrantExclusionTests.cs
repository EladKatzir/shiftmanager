using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Owner.Hub.RoleTemplates;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.RoleGuardWorld;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// H7 (second half): a shipped grant the Owner REMOVES from a system template stays removed. The start-up seeding inserts every
/// seed row a template lacks (that is how a release delivers a new grant to an existing deployment), so before the exclusion record
/// a removed row came back at the next restart and every user of the template was re-provisioned with it.
/// </summary>
public class RoleTemplateGrantExclusionTests
{
    private const int Lead = 3, ManageJoinRequests = 116, EditCompanyUsers = 118;

    private static IReadOnlyDictionary<int, string> Sentinels => RoleTemplateSeed.JobTypeSentinelMap;

    private static async Task<List<RoleTemplateGrant>> MissingAsync(W w) =>
        await RoleTemplateGrantReconciler.MissingSeedRowsAsync(w.Db, RoleTemplateSeed.GetRoleTemplateGrants(), Sentinels);

    private static bool IsMissing(List<RoleTemplateGrant> missing, int template, int grantType) =>
        missing.Any(m => m.RoleTemplateId == template && m.GrantTypeId == grantType && m.TargetJobTypeId == null);

    private static async Task<RoleTemplateGrant> RowAsync(W w, int template, int grantType) =>
        await w.Db.RoleTemplateGrants.AsNoTracking().SingleAsync(r => r.RoleTemplateId == template && r.GrantTypeId == grantType && r.TargetJobTypeId == null);

    private static async Task<bool> ExcludedAsync(W w, int template, int grantType) =>
        await w.Db.RoleTemplateGrantExclusions.AsNoTracking().AnyAsync(e => e.RoleTemplateId == template && e.GrantTypeId == grantType);

    [Fact]
    public async Task ARowDeletedWithoutAnyRecord_IsStillDeliveredAgain_ThatIsHowAReleaseAddsAGrant()
    {
        using var w = await W.CreateAsync();
        var row = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == EditCompanyUsers);
        w.Db.RoleTemplateGrants.Remove(row);
        await w.Db.SaveChangesAsync();

        IsMissing(await MissingAsync(w), Lead, EditCompanyUsers).Should().BeTrue();
    }

    [Fact]
    public async Task ARowTheOwnerRemovedOnTheEditPage_IsNotDeliveredAgain_AndTheRemovalIsRemembered()
    {
        using var w = await W.CreateAsync();
        var owner = await w.UserAsync("owner@t", "Owner", W.C1);
        var row = await RowAsync(w, Lead, ManageJoinRequests);

        await w.RoleTemplateEditPage(owner, Lead).OnPostRemoveGrantAsync(new EditModel.RemoveGrantRequest { GrantId = row.Id });

        (await w.Db.RoleTemplateGrants.AnyAsync(r => r.Id == row.Id)).Should().BeFalse("the row is gone");
        IsMissing(await MissingAsync(w), Lead, ManageJoinRequests).Should().BeFalse("the next start must not put it back");
        var memory = await w.Db.RoleTemplateGrantExclusions.AsNoTracking().SingleAsync();
        memory.RemovedByUserId.Should().Be(owner);
        (memory.RoleTemplateId, memory.GrantTypeId, memory.TargetJobTypeId).Should().Be((Lead, ManageJoinRequests, (int?)null));
    }

    [Fact]
    public async Task ARowTheOwnerRemovedOnTheGrantsPage_IsNotDeliveredAgain()
    {
        using var w = await W.CreateAsync();
        var owner = await w.UserAsync("owner@t", "Owner", W.C1);
        var row = await RowAsync(w, Lead, ManageJoinRequests);

        await w.OwnerGrantsPage(owner).OnPostRemoveRoleTemplateGrantAsync(new ShiftManager.Pages.Owner.Hub.GrantsModel.RemoveRoleTemplateGrantRequest { GrantId = row.Id });

        IsMissing(await MissingAsync(w), Lead, ManageJoinRequests).Should().BeFalse();
        (await ExcludedAsync(w, Lead, ManageJoinRequests)).Should().BeTrue();
    }

    [Fact]
    public async Task AddingTheGrantBack_ForgetsTheRemoval()
    {
        using var w = await W.CreateAsync();
        var owner = await w.UserAsync("owner@t", "Owner", W.C1);
        var row = await RowAsync(w, Lead, ManageJoinRequests);
        await w.RoleTemplateEditPage(owner, Lead).OnPostRemoveGrantAsync(new EditModel.RemoveGrantRequest { GrantId = row.Id });

        await w.RoleTemplateEditPage(owner, Lead).OnPostAddGrantAsync(new EditModel.AddGrantRequest
        {
            GrantTypeId = ManageJoinRequests, ScopeMode = GrantScopeMode.ExpandToMolecule
        });

        (await ExcludedAsync(w, Lead, ManageJoinRequests)).Should().BeFalse();
        (await RowAsync(w, Lead, ManageJoinRequests)).IsOverride.Should().BeTrue();
    }

    [Fact]
    public async Task MovingAGrantToAnotherJobType_RemembersTheOldIdentityAsRemoved()
    {
        using var w = await W.CreateAsync();
        var owner = await w.UserAsync("owner@t", "Owner", W.C1);
        var row = await RowAsync(w, Lead, ManageJoinRequests);

        await w.RoleTemplateEditPage(owner, Lead).OnPostUpdateGrantAsync(new EditModel.UpdateGrantRequest
        {
            GrantId = row.Id, ScopeMode = row.ScopeMode, CanOwn = row.CanOwn, CanGive = row.CanGive, TargetJobTypeId = W.Alhut
        });

        IsMissing(await MissingAsync(w), Lead, ManageJoinRequests).Should().BeFalse("the null-job-type identity was given up on purpose");
        (await w.Db.RoleTemplateGrants.AsNoTracking().SingleAsync(r => r.Id == row.Id)).TargetJobTypeId.Should().Be(W.Alhut);
    }

    [Fact]
    public async Task AGrantRemovedFromACustomTemplate_LeavesNoRecord_ThereIsNoSeedToResist()
    {
        using var w = await W.CreateAsync();
        var owner = await w.UserAsync("owner@t", "Owner", W.C1);
        var custom = new RoleTemplate { Key = "Custom1", NameKey = "x", DisplayNameEN = "Custom", IsSystem = false, IsActive = true };
        w.Db.RoleTemplates.Add(custom);
        await w.Db.SaveChangesAsync();
        var grant = new RoleTemplateGrant { RoleTemplateId = custom.Id, GrantTypeId = ManageJoinRequests, ScopeMode = GrantScopeMode.SameAsRole, IsOverride = true };
        w.Db.RoleTemplateGrants.Add(grant);
        await w.Db.SaveChangesAsync();

        await w.RoleTemplateEditPage(owner, custom.Id).OnPostRemoveGrantAsync(new EditModel.RemoveGrantRequest { GrantId = grant.Id });

        (await w.Db.RoleTemplateGrantExclusions.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ARemovalStoredWithTheResolvedJobTypeId_IsAlsoRecognisedUnderTheSeedsSentinel()
    {
        // The seed says "BR" as -1; the database stores the resolved job type id. The twin must not be inserted again on either path.
        using var w = await W.CreateAsync();
        var br = new JobType { Id = 50, AreaId = W.Area1, Name = "BR", DisplayName = "BR" };
        w.Db.JobTypes.Add(br);
        var seedWithSentinel = RoleTemplateSeed.GetRoleTemplateGrants().First(g => g.TargetJobTypeId == RoleTemplateSeed.JT_SENTINEL_BR);
        w.Db.RoleTemplateGrants.RemoveRange(w.Db.RoleTemplateGrants.Where(g => g.RoleTemplateId == seedWithSentinel.RoleTemplateId
            && g.GrantTypeId == seedWithSentinel.GrantTypeId && g.TargetJobTypeId == RoleTemplateSeed.JT_SENTINEL_BR));
        w.Db.RoleTemplateGrantExclusions.Add(new RoleTemplateGrantExclusion
        {
            RoleTemplateId = seedWithSentinel.RoleTemplateId, GrantTypeId = seedWithSentinel.GrantTypeId, TargetJobTypeId = br.Id
        });
        await w.Db.SaveChangesAsync();

        var missing = await MissingAsync(w);

        missing.Should().NotContain(m => m.RoleTemplateId == seedWithSentinel.RoleTemplateId && m.GrantTypeId == seedWithSentinel.GrantTypeId
                                         && m.TargetJobTypeId == RoleTemplateSeed.JT_SENTINEL_BR);
    }

    // ---- restore defaults ---------------------------------------------------------------------------------------

    [Fact]
    public async Task RestoreDefaults_PutsEveryShippedRowBackAndKeepsWhatTheOwnerAdded()
    {
        using var w = await W.CreateAsync();
        var edited = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == EditCompanyUsers);
        edited.ScopeMode = GrantScopeMode.ExpandToArea; edited.CanGive = true; edited.IsOverride = true;
        var removed = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == ManageJoinRequests);
        w.Db.RoleTemplateGrants.Remove(removed);
        w.Db.RoleTemplateGrantExclusions.Add(new RoleTemplateGrantExclusion { RoleTemplateId = Lead, GrantTypeId = ManageJoinRequests });
        var addedType = (await w.Db.GrantTypes.Where(g => !w.Db.RoleTemplateGrants.Any(r => r.RoleTemplateId == Lead && r.GrantTypeId == g.Id)).FirstAsync()).Id;
        w.Db.RoleTemplateGrants.Add(new RoleTemplateGrant { RoleTemplateId = Lead, GrantTypeId = addedType, ScopeMode = GrantScopeMode.SameAsRole, IsOverride = true });
        await w.Db.SaveChangesAsync();

        var result = await RoleTemplateGrantReconciler.RestoreDefaultsAsync(w.Db, Lead, RoleTemplateSeed.GetRoleTemplateGrants(), Sentinels);

        result.ValuesReset.Should().Be(1);
        result.RowsRestored.Should().Be(1);
        result.RemovalsForgotten.Should().Be(1);
        var back = await RowAsync(w, Lead, EditCompanyUsers);
        back.ScopeMode.Should().Be(GrantScopeMode.ExpandToMolecule);
        back.CanGive.Should().BeFalse();
        back.IsOverride.Should().BeFalse();
        (await RowAsync(w, Lead, ManageJoinRequests)).ScopeMode.Should().Be(GrantScopeMode.ExpandToMolecule, "the removed shipped row is back, at the shipped scope");
        (await w.Db.RoleTemplateGrantExclusions.CountAsync()).Should().Be(0);
        (await w.Db.RoleTemplateGrants.AnyAsync(r => r.RoleTemplateId == Lead && r.GrantTypeId == addedType)).Should().BeTrue("an Owner-added row is not a shipped default");
    }

    [Fact]
    public async Task RestoreDefaults_IsANoOpForACustomTemplate()
    {
        using var w = await W.CreateAsync();
        var custom = new RoleTemplate { Key = "Custom1", NameKey = "x", DisplayNameEN = "Custom", IsSystem = false, IsActive = true };
        w.Db.RoleTemplates.Add(custom);
        await w.Db.SaveChangesAsync();

        var result = await RoleTemplateGrantReconciler.RestoreDefaultsAsync(w.Db, custom.Id, RoleTemplateSeed.GetRoleTemplateGrants(), Sentinels);

        result.Should().Be(new RoleTemplateGrantReconciler.RestoreResult(0, 0, 0));
    }
}
