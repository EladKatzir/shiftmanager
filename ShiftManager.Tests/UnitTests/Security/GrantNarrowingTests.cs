using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// H5: narrowing a role template's scope must take effect for users who already hold the wider row.
///
/// The cleanup in ApplyAutoGrantsAsync recognised only the text the LOGIN writer leaves ("...from role: Lead"); the writer
/// every creation path uses leaves "...from role template: Lead" - 98% of the auto-grant rows in the playtest database - so a
/// narrowed scope was added next to the old wide row instead of replacing it and the Lead kept molecule-wide access for good.
/// Widening always worked (union). These tests use the PRODUCTION writer for the starting rows, never a hand-made note.
/// </summary>
public class GrantNarrowingTests
{
    private const int LeadTemplate = 3, ManageJoinRequests = 116;

    private static GrantScope FullScope(int company, int molecule = RoleGuardWorld.Molecule1, int area = RoleGuardWorld.Area1,
        int? jobType = RoleGuardWorld.Alhut) =>
        new(ProjectId: RoleGuardWorld.Project1, AreaId: area, MoleculeId: molecule, CompanyId: company, JobTypeId: jobType);

    private static async Task SetLeadRowAsync(RoleGuardWorld w, int grantTypeId, GrantScopeMode mode, bool ownJobType, bool canGive = false)
    {
        var row = await w.Db.RoleTemplateGrants.SingleAsync(r => r.RoleTemplateId == LeadTemplate && r.GrantTypeId == grantTypeId);
        row.ScopeMode = mode;
        row.UseOwnJobType = ownJobType;
        row.CanGive = canGive;
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();
    }

    private static Task<List<Grant>> RowsAsync(RoleGuardWorld w, int userId, string key) => w.GrantsOfAsync(userId, key);

    [Fact]
    public async Task NarrowingTheTemplate_RemovesTheWideRowTheOnboardingWriterMade()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        var lead = await w.UserAsync("lead@t", "Lead", RoleGuardWorld.C1);          // production seed: 116 at molecule scope
        (await RowsAsync(w, lead, "ManageJoinRequests")).Should().ContainSingle()
            .Which.Notes.Should().Contain("role template: Lead", "the starting row must be the production shape");

        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.SameAsRole, ownJobType: true);   // the Owner narrows it
        await w.Grants.ApplyAutoGrantsAsync(lead, LeadTemplate, FullScope(RoleGuardWorld.C1));        // next login / Apply

        var rows = await RowsAsync(w, lead, "ManageJoinRequests");
        rows.Should().ContainSingle("the molecule row is replaced, not kept next to the new one");
        rows[0].MoleculeId.Should().BeNull();
        rows[0].CompanyId.Should().Be(RoleGuardWorld.C1);
        rows[0].JobTypeId.Should().Be(RoleGuardWorld.Alhut);
    }

    [Fact]
    public async Task WideningTheTemplate_ReplacesTheOwnDeskRow()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.SameAsRole, ownJobType: true);   // yesterday's shape
        var lead = await w.UserAsync("lead@t", "Lead", RoleGuardWorld.C1);
        (await RowsAsync(w, lead, "ManageJoinRequests")).Should().ContainSingle().Which.CompanyId.Should().Be(RoleGuardWorld.C1);

        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.ExpandToMolecule, ownJobType: false);
        await w.Grants.ApplyAutoGrantsAsync(lead, LeadTemplate, FullScope(RoleGuardWorld.C1));

        var rows = await RowsAsync(w, lead, "ManageJoinRequests");
        rows.Should().ContainSingle();
        rows[0].MoleculeId.Should().Be(RoleGuardWorld.Molecule1);
        rows[0].CompanyId.Should().BeNull();
        rows[0].JobTypeId.Should().BeNull();
    }

    [Fact]
    public async Task ApplyingAnUnchangedTemplate_ShrinksNobodysReach_ForEveryShippedTemplate()
    {
        // The risk of a wider cleanup is deleting something a user is meant to keep. For every production template: write the user
        // with the production writer, apply the SAME template at the full hierarchy (what login does) and require that every removed
        // row is covered by a row the user still holds for that grant type (a replaced all-null "self" row is the only legal case).
        using var w = await RoleGuardWorld.CreateAsync();
        foreach (var key in new[] { "Owner", "AreaAdmin", "MoleculeAdmin", "Director", "BRDirector", "Lead", "Assigner", "Employee", "Trainee" })
        {
            var id = await w.UserAsync($"{key}@t", key, RoleGuardWorld.C1);
            var templateId = w.TemplateId(key);
            var before = await w.Db.Grants.IgnoreQueryFilters().AsNoTracking().Where(g => g.UserId == id).ToListAsync();

            await w.Grants.ApplyAutoGrantsAsync(id, templateId, FullScope(RoleGuardWorld.C1));
            w.Db.ChangeTracker.Clear();

            var after = await w.Db.Grants.IgnoreQueryFilters().AsNoTracking().Where(g => g.UserId == id).ToListAsync();
            var removed = before.Where(b => after.All(a => a.Id != b.Id)).ToList();
            foreach (var r in removed)
            {
                after.Any(a => a.GrantTypeId == r.GrantTypeId && Covers(a, r)).Should().BeTrue(
                    $"{key}: removed row (type {r.GrantTypeId}, company {r.CompanyId}, molecule {r.MoleculeId}, area {r.AreaId}, project {r.ProjectId}) " +
                    "must be covered by a row the user still holds");
            }
        }
    }

    [Fact]
    public async Task ASecondaryMembershipOfTheSameTemplate_KeepsItsOwnDeskGrants_WhenTheScopeIsNarrowed()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        var lead = await w.UserAsync("lead@t", "Lead", RoleGuardWorld.C1);
        // The same person also leads desk C2 (production writer, as AddMembership does).
        w.Db.CompanyMemberships.Add(new CompanyMembership
        {
            UserId = lead, CompanyId = RoleGuardWorld.C2, RoleTemplateId = LeadTemplate, JobTypeId = RoleGuardWorld.Alhut, IsPrimary = false
        });
        await w.Db.SaveChangesAsync();
        await w.Grants.AssignRoleTemplateGrantsAsync(lead, "Lead", await w.Grants.BuildRoleTemplateScopeAsync("Lead", RoleGuardWorld.C2, RoleGuardWorld.Alhut));
        w.Db.ChangeTracker.Clear();

        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.SameAsRole, ownJobType: true);
        await w.Grants.ApplyAutoGrantsAsync(lead, LeadTemplate, FullScope(RoleGuardWorld.C1));

        var rows = await RowsAsync(w, lead, "ManageJoinRequests");
        rows.Should().NotContain(r => r.MoleculeId != null, "the molecule row is gone once the template is own-desk");
        rows.Should().Contain(r => r.CompanyId == RoleGuardWorld.C1, "the home desk keeps the grant");
        rows.Should().Contain(r => r.CompanyId == RoleGuardWorld.C2, "the second desk keeps its own grant instead of losing access");
    }

    [Fact]
    public async Task ARowOfAnotherMolecule_AndManualGrants_AndOtherTemplatesRows_AreNeverTouched()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        var lead = await w.UserAsync("lead@t", "Lead", RoleGuardWorld.C1);
        var type = await w.Db.GrantTypes.SingleAsync(t => t.Key == "ManageJoinRequests");
        w.Db.Grants.AddRange(
            // looks like a Lead row, but belongs to another molecule's hierarchy: not this user's own scope
            new Grant { UserId = lead, GrantTypeId = type.Id, MoleculeId = RoleGuardWorld.Molecule2, IsAutoGrant = true, CanOwn = true,
                        Notes = "Onboarding grant from role template: Lead" },
            // a grant an administrator gave by hand
            new Grant { UserId = lead, GrantTypeId = type.Id, MoleculeId = RoleGuardWorld.Molecule3, IsAutoGrant = false, CanOwn = true,
                        Notes = "given by hand" },
            // a row another template's writer left (the 13 users whose template and grants disagree)
            new Grant { UserId = lead, GrantTypeId = type.Id, AreaId = RoleGuardWorld.Area1, IsAutoGrant = true, CanOwn = true,
                        Notes = "Onboarding grant from role template: BRDirector" });
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();

        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.SameAsRole, ownJobType: true);
        await w.Grants.ApplyAutoGrantsAsync(lead, LeadTemplate, FullScope(RoleGuardWorld.C1));

        var rows = await RowsAsync(w, lead, "ManageJoinRequests");
        rows.Should().Contain(r => r.MoleculeId == RoleGuardWorld.Molecule2, "an unanchored row is not this cleanup's to judge");
        rows.Should().Contain(r => r.MoleculeId == RoleGuardWorld.Molecule3 && !r.IsAutoGrant, "manual grants are never touched");
        rows.Should().Contain(r => r.AreaId == RoleGuardWorld.Area1, "another template's rows are never touched");
        rows.Should().NotContain(r => r.MoleculeId == RoleGuardWorld.Molecule1, "the old home-molecule row is the one removed");
    }

    [Fact]
    public async Task ChangedFlags_ReachTheRowsUsersAlreadyHold()
    {
        // Template CanGive/CanOwn edits used to touch the template only: the scope identity matched, so nothing was ever updated.
        using var w = await RoleGuardWorld.CreateAsync();
        var lead = await w.UserAsync("lead@t", "Lead", RoleGuardWorld.C1);
        (await RowsAsync(w, lead, "ManageJoinRequests")).Single().CanGive.Should().BeFalse();

        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.ExpandToMolecule, ownJobType: false, canGive: true);
        await w.Grants.ApplyAutoGrantsAsync(lead, LeadTemplate, FullScope(RoleGuardWorld.C1));

        (await RowsAsync(w, lead, "ManageJoinRequests")).Should().ContainSingle().Which.CanGive.Should().BeTrue();

        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.ExpandToMolecule, ownJobType: false, canGive: false);
        await w.Grants.ApplyAutoGrantsAsync(lead, LeadTemplate, FullScope(RoleGuardWorld.C1));

        (await RowsAsync(w, lead, "ManageJoinRequests")).Should().ContainSingle().Which.CanGive.Should().BeFalse("taking CanGive away must reach the user too");
    }

    private static ShiftManager.Services.GrantBackfillService Backfill(RoleGuardWorld w) =>
        new(w.Db, w.Grants, new ShiftManager.Services.HierarchyService(w.Db),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManager.Services.GrantBackfillService>.Instance);

    [Fact]
    public async Task Preview_NamesTheRowsApplyWillDelete_AndApplyDoesExactlyThat()
    {
        // The earlier dry run said "nothing to do" for a narrowing while Execute deleted rows.
        using var w = await RoleGuardWorld.CreateAsync();
        var lead = await w.UserAsync("lead@t", "Lead", RoleGuardWorld.C1);
        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.SameAsRole, ownJobType: true);
        var service = Backfill(w);

        var preview = await service.PreviewAsync(LeadTemplate);

        var entry = preview.Entries.Should().ContainSingle().Subject;
        entry.RowsToRemoveGrantKeys.Should().Contain("ManageJoinRequests", "the narrowed grant's molecule row is named");
        // The production writer also leaves an all-null "self" row for EditOnCallCalendar (template mode: area), which the login
        // writer replaces with the area row. That drift is real and the preview must show it too, not hide it.
        entry.RowsToRemoveGrantKeys.Should().BeSubsetOf(new[] { "ManageJoinRequests", "EditOnCallCalendar" });
        preview.UsersWithRowsToRemove.Should().Be(1);
        entry.ScopeMismatchGrantKeys.Should().Contain("ManageJoinRequests", "the user holds the grant, at another scope");

        var result = await service.ExecuteAsync(LeadTemplate, actingUserId: lead);

        result.TotalGrantsRemoved.Should().Be(preview.TotalRowsToRemove, "Execute deletes exactly the rows the preview named");
        result.TotalGrantsInserted.Should().BeGreaterThanOrEqualTo(1);
        result.UsersFailed.Should().Be(0);

        var again = await service.PreviewAsync(LeadTemplate);
        again.Entries.Should().BeEmpty("a second preview after Execute has nothing left to say");
    }

    [Fact]
    public async Task Preview_AndExecute_ReportFlagChanges()
    {
        using var w = await RoleGuardWorld.CreateAsync();
        var lead = await w.UserAsync("lead@t", "Lead", RoleGuardWorld.C1);
        await SetLeadRowAsync(w, ManageJoinRequests, GrantScopeMode.ExpandToMolecule, ownJobType: false, canGive: true);
        var service = Backfill(w);

        var preview = await service.PreviewAsync(LeadTemplate);
        preview.TotalFlagChanges.Should().Be(1);
        preview.Entries.Single().FlagChangeGrantKeys.Should().Equal("ManageJoinRequests");

        var result = await service.ExecuteAsync(LeadTemplate, actingUserId: lead);
        result.TotalGrantsUpdated.Should().Be(1);
        (await RowsAsync(w, lead, "ManageJoinRequests")).Single().CanGive.Should().BeTrue();
    }

    /// <summary>True when <paramref name="wide"/> reaches at least what <paramref name="narrow"/> reaches (same hierarchy chain).</summary>
    private static bool Covers(Grant wide, Grant narrow)
    {
        if (wide.ProjectId.HasValue) return true;
        if (wide.AreaId.HasValue) return narrow.ProjectId == null;
        if (wide.MoleculeId.HasValue) return narrow.ProjectId == null && narrow.AreaId == null
            && (narrow.MoleculeId == wide.MoleculeId || narrow.MoleculeId == null);
        if (wide.CompanyId.HasValue) return narrow.ProjectId == null && narrow.AreaId == null && narrow.MoleculeId == null
            && (narrow.CompanyId == wide.CompanyId || narrow.CompanyId == null);
        // an all-null "self" row covers only another all-null row
        return narrow.ProjectId == null && narrow.AreaId == null && narrow.MoleculeId == null && narrow.CompanyId == null;
    }
}
