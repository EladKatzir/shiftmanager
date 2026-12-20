using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using System.Text;
using Xunit;
using Xunit.Abstractions;
using W = ShiftManager.Tests.Helpers.RoleGuardWorld;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// Phase B security guards (findings H1, H2/H2b, H3, H4, H6, H8 of the role-template investigation). Each test pair is the same:
/// the FORGED request (what a direct POST can send) is refused and writes nothing, and the LEGITIMATE request of the same
/// actor still works - so the guard removes an escalation, not a permission. Real SQLite, the real services, and every actor's
/// grants written by the production writer from the production role templates.
/// </summary>
public sealed class RoleGuardEscalationTests : IAsyncLifetime
{
    private readonly ITestOutputHelper _out;
    private W _w = null!;
    private int _owner, _molAdmin, _brDirector, _lead, _lead2, _brdGrantsOnLead, _e1, _e3;

    public RoleGuardEscalationTests(ITestOutputHelper output) => _out = output;

    public async Task InitializeAsync()
    {
        _w = await W.CreateAsync();
        _owner = await _w.UserAsync("owner@t", "Owner", W.C2);
        _molAdmin = await _w.UserAsync("moladmin@t", "MoleculeAdmin", W.C2);
        _brDirector = await _w.UserAsync("brd@t", "BRDirector", W.C1);
        _lead = await _w.UserAsync("lead@t", "Lead", W.C1);
        _lead2 = await _w.UserAsync("lead2@t", "Lead", W.C2);
        // 13 production users are "Lead" by template but hold the BRDirector grant set (DirectorHubAccess included).
        _brdGrantsOnLead = await _w.UserAsync("xl@t", "Lead", W.C1, grantsOfTemplate: "BRDirector");
        _e1 = await _w.UserAsync("e1@t", "Employee", W.C1);
        _e3 = await _w.UserAsync("e3@t", "Employee", W.C3);
    }

    public Task DisposeAsync() { _w.Dispose(); return Task.CompletedTask; }

    private int Tpl(string key) => _w.TemplateId(key);
    private int GrantTypeId(string key) => _w.Db.GrantTypes.Single(g => g.Key == key).Id;

    // ---- H1: join approval --------------------------------------------------------------------------------------

    [Fact]
    public async Task H1_Lead_CannotApproveAJoinRequest_AsAnOwner_ByPostingTheTemplate()
    {
        var jr = await _w.JoinRequestAsync(W.C1, "forged1@t");

        await _w.UsersPage(_lead).OnPostApproveJoinRequestAsync(jr, Tpl("Owner"));

        (await _w.FindUserAsync("forged1@t")).Should().BeNull("a posted template above the approver's authority must never create a user");
        (await _w.Db.UserJoinRequests.AsNoTracking().SingleAsync(j => j.Id == jr)).Status.Should().Be(JoinRequestStatus.Pending);
    }

    [Fact]
    public async Task H1_Lead_CannotApproveAJoinRequest_AsAnOwner_ByTheTemplateStoredOnTheRequest()
    {
        // An anonymous applicant can store any template id on their own request (Signup stores it raw).
        var jr = await _w.JoinRequestAsync(W.C1, "forged2@t", requestedTemplateId: Tpl("Owner"));

        await _w.UsersPage(_lead).OnPostApproveJoinRequestAsync(jr);

        (await _w.FindUserAsync("forged2@t")).Should().BeNull();
    }

    [Fact]
    public async Task H1_Lead_StillApprovesAnOrdinaryEmployeeRequest()
    {
        var jr = await _w.JoinRequestAsync(W.C1, "ok1@t");

        await _w.UsersPage(_lead).OnPostApproveJoinRequestAsync(jr);

        var created = await _w.FindUserAsync("ok1@t");
        created.Should().NotBeNull("approving an Employee request is the Lead's normal work");
        created!.RoleTemplateId.Should().Be(Tpl("Employee"));
        (await _w.GrantCountAsync(created.Id)).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task H1_Lead_StillApproves_WithTheEmployeeTemplateChosenInTheDropdown()
    {
        var jr = await _w.JoinRequestAsync(W.C1, "ok2@t");

        await _w.UsersPage(_lead).OnPostApproveJoinRequestAsync(jr, Tpl("Employee"));

        (await _w.FindUserAsync("ok2@t")).Should().NotBeNull();
    }

    [Fact]
    public async Task H1_Owner_StillApprovesIntoAnyTemplate()
    {
        var jr = await _w.JoinRequestAsync(W.C1, "ok3@t");

        await _w.UsersPage(_owner).OnPostApproveJoinRequestAsync(jr, Tpl("MoleculeAdmin"));

        (await _w.FindUserAsync("ok3@t"))!.RoleTemplateId.Should().Be(Tpl("MoleculeAdmin"));
    }

    [Fact]
    public async Task H1_BatchApproval_RefusesTheForgedTemplate_AndStillApprovesTheHonestRow()
    {
        var forged = await _w.JoinRequestAsync(W.C1, "batch-forged@t");
        var honest = await _w.JoinRequestAsync(W.C1, "batch-ok@t");
        var model = _w.UsersPage(_lead);
        model.SelectedRequests = new List<int> { forged, honest };
        model.PageContext.HttpContext.Request.Form = new FormCollection(new Dictionary<string, StringValues>
        {
            [$"RequestTemplateIds[{forged}]"] = Tpl("Owner").ToString(),
            [$"RequestTemplateIds[{honest}]"] = Tpl("Employee").ToString()
        });

        await model.OnPostBatchApproveJoinRequestsAsync();

        (await _w.FindUserAsync("batch-forged@t")).Should().BeNull();
        (await _w.FindUserAsync("batch-ok@t")).Should().NotBeNull();
    }

    [Fact]
    public async Task H1_BRDirector_CannotApproveIntoAMoleculeAdmin_SingleOrBatch()
    {
        // A BRDirector holds DirectorHubAccess, so the role-TYPE check (Manager) passes; only the rank rule stops this.
        var single = await _w.JoinRequestAsync(W.C1, "brd-single@t");
        await _w.UsersPage(_brDirector).OnPostApproveJoinRequestAsync(single, Tpl("MoleculeAdmin"));

        var batch = await _w.JoinRequestAsync(W.C1, "brd-batch@t");
        var model = _w.UsersPage(_brDirector);
        model.SelectedRequests = new List<int> { batch };
        model.PageContext.HttpContext.Request.Form = new FormCollection(new Dictionary<string, StringValues>
        {
            [$"RequestTemplateIds[{batch}]"] = Tpl("MoleculeAdmin").ToString()
        });
        await model.OnPostBatchApproveJoinRequestsAsync();

        (await _w.FindUserAsync("brd-single@t")).Should().BeNull();
        (await _w.FindUserAsync("brd-batch@t")).Should().BeNull();
    }

    [Fact]
    public async Task H1_BRDirector_StillApprovesIntoItsOwnRankAndBelow()
    {
        var jr = await _w.JoinRequestAsync(W.C1, "brd-ok@t");
        await _w.UsersPage(_brDirector).OnPostApproveJoinRequestAsync(jr, Tpl("Employee"));
        (await _w.FindUserAsync("brd-ok@t")).Should().NotBeNull();
    }

    // ---- H8: create user ----------------------------------------------------------------------------------------

    private async Task AddAsync(int actor, string email, string templateKey, int companyId)
    {
        var model = _w.UsersPage(actor);
        model.NewEmail = email;
        model.NewDisplayName = email;
        model.NewPassword = "Passw0rd!Passw0rd";
        model.NewRoleTemplateId = Tpl(templateKey);
        model.NewUserCompanyId = companyId;
        model.NewMoleculeId = W.Molecule1;   // Director/AreaAdmin templates resolve the molecule's HQ desk
        await model.OnPostAddAsync();
    }

    [Theory]
    [InlineData("MoleculeAdmin")]
    [InlineData("Director")]
    public async Task H8_BRDirector_CannotCreateAUserMoreSeniorThanThemselves(string templateKey)
    {
        await AddAsync(_brDirector, "senior-by-brd@t", templateKey, W.C1);

        (await _w.FindUserAsync("senior-by-brd@t")).Should().BeNull();
    }

    [Fact]
    public async Task H8_ALeadHoldingTheBRDirectorGrantSet_CannotCreateAMoleculeAdmin()
    {
        await AddAsync(_brdGrantsOnLead, "senior-by-xl@t", "MoleculeAdmin", W.C1);

        (await _w.FindUserAsync("senior-by-xl@t")).Should().BeNull();
    }

    [Fact]
    public async Task H8_Lead_StillCreatesAnEmployee_InAnotherDeskOfTheMolecule()
    {
        await AddAsync(_lead, "new-employee@t", "Employee", W.C2);

        var created = await _w.FindUserAsync("new-employee@t");
        created.Should().NotBeNull("Lead holds EditCompanyUsers molecule-wide, so adding an Employee to a sibling desk is intended");
        created!.CompanyId.Should().Be(W.C2);
    }

    // ---- H2 / H2b: memberships ----------------------------------------------------------------------------------

    private int AddMembershipCalls => _w.Memberships.Invocations.Count(i => i.Method.Name == nameof(ICompanyMembershipService.AddMembershipAsync));
    private int UpdateMembershipCalls => _w.Memberships.Invocations.Count(i => i.Method.Name == nameof(ICompanyMembershipService.UpdateMembershipAsync));

    [Fact]
    public async Task H2_Lead_CannotGiveAnEmployeeAnOwnerMembership()
    {
        await _w.UsersPage(_lead).OnPostAddMembershipAsync(_e1, W.C2, Tpl("Owner"), W.Alhut, doesShifts: true);

        (await _w.GrantsOfAsync(_e1, "AdminAccess")).Should().BeEmpty("the membership template would have handed the Employee Owner grants");
        AddMembershipCalls.Should().Be(0);
    }

    [Fact]
    public async Task H2_Lead_StillAddsAnEmployeeMembership_ForAUserOfAnotherMolecule()
    {
        // Documented, deliberate design (Users.cshtml.Membership.cs): Add authorizes on the DESTINATION desk only.
        await _w.UsersPage(_lead).OnPostAddMembershipAsync(_e3, W.C2, Tpl("Employee"), W.Alhut, doesShifts: true);

        AddMembershipCalls.Should().Be(1);
    }

    [Fact]
    public async Task H2b_UpdateMembership_RefusesAMembershipIdThatBelongsToSomeoneElse()
    {
        var foreign = new CompanyMembership { UserId = _e3, CompanyId = W.C3, RoleTemplateId = Tpl("Employee"), IsPrimary = false };
        var own = new CompanyMembership { UserId = _e1, CompanyId = W.C2, RoleTemplateId = Tpl("Employee"), IsPrimary = false };
        _w.Db.CompanyMemberships.AddRange(foreign, own);
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();

        // The Lead is authorised for (E1, C2) but posts the id of E3's membership in another molecule.
        await _w.UsersPage(_lead).OnPostUpdateMembershipAsync(foreign.Id, _e1, W.C2, Tpl("Employee"), W.Alhut, doesShifts: true);

        UpdateMembershipCalls.Should().Be(0, "the membership id must belong to the user and desk the request was authorised for");
    }

    [Fact]
    public async Task H2b_UpdateMembership_StillWorksForTheUsersOwnMembership()
    {
        var own = new CompanyMembership { UserId = _e1, CompanyId = W.C2, RoleTemplateId = Tpl("Employee"), IsPrimary = false };
        _w.Db.CompanyMemberships.Add(own);
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();

        await _w.UsersPage(_lead).OnPostUpdateMembershipAsync(own.Id, _e1, W.C2, Tpl("Employee"), W.Alhut, doesShifts: true);

        UpdateMembershipCalls.Should().Be(1);
    }

    [Fact]
    public async Task H2_UpdateMembership_RefusesATemplateAboveTheActor()
    {
        var own = new CompanyMembership { UserId = _e1, CompanyId = W.C2, RoleTemplateId = Tpl("Employee"), IsPrimary = false };
        _w.Db.CompanyMemberships.Add(own);
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();

        await _w.UsersPage(_lead).OnPostUpdateMembershipAsync(own.Id, _e1, W.C2, Tpl("Owner"), W.Alhut, doesShifts: true);

        UpdateMembershipCalls.Should().Be(0);
        (await _w.GrantsOfAsync(_e1, "AdminAccess")).Should().BeEmpty();
    }

    // ---- H3: the two grant-assignment pages ---------------------------------------------------------------------

    private async Task<bool> PermissionsAssignAsync(int actor, int target, string key, int? area = null, int? molecule = null,
        int? company = null, bool canGive = false)
    {
        var before = await _w.GrantCountAsync(target);
        await _w.PermissionsPage(actor).OnPostAssignAsync(target, GrantTypeId(key), area, molecule, company, null, null, canGive, null);
        return await _w.GrantCountAsync(target) > before;
    }

    private async Task<bool> GrantsPageAssignAsync(int actor, int target, string key, int? area = null, int? molecule = null,
        int? company = null, bool canGive = false)
    {
        var before = await _w.GrantCountAsync(target);
        var page = _w.GrantAssignPage(actor);
        page.SelectedUserId = target;
        page.SelectedGrantTypeId = GrantTypeId(key);
        page.ScopeAreaId = area;
        page.ScopeMoleculeId = molecule;
        page.ScopeCompanyId = company;
        page.CanGive = canGive;
        await page.OnPostAsync();
        return await _w.GrantCountAsync(target) > before;
    }

    public enum Page { Permissions, GrantsPage }

    private Task<bool> AssignAsync(Page page, int actor, int target, string key, int? area = null, int? molecule = null,
        int? company = null, bool canGive = false) =>
        page == Page.Permissions
            ? PermissionsAssignAsync(actor, target, key, area, molecule, company, canGive)
            : GrantsPageAssignAsync(actor, target, key, area, molecule, company, canGive);

    [Theory]
    [InlineData(Page.Permissions)]
    [InlineData(Page.GrantsPage)]
    public async Task H3_Lead_CannotHandOutAGrant_OutsideTheScopeTheyHoldIt(Page page)
    {
        // The Lead holds EditCompanyUsers at Molecule 1 (CanGive off). Every one of these reaches beyond it.
        (await AssignAsync(page, _lead, _lead, "EditCompanyUsers", molecule: W.Molecule2)).Should().BeFalse("another molecule");
        (await AssignAsync(page, _lead, _e1, "EditCompanyUsers", company: W.C3)).Should().BeFalse("a desk of another molecule");
        (await AssignAsync(page, _lead, _e1, "EditCompanyUsers", area: W.Area1)).Should().BeFalse("a wider area");
        (await AssignAsync(page, _lead, _e1, "EditCompanyUsers", molecule: W.Molecule1, canGive: true))
            .Should().BeFalse("handing on the right to give more than they were given");
    }

    [Theory]
    [InlineData(Page.Permissions)]
    [InlineData(Page.GrantsPage)]
    public async Task H3_Lead_StillHandsOutAGrantTheyHold_InsideTheirOwnScope(Page page)
    {
        (await AssignAsync(page, _lead, _e1, "EditCompanyUsers", molecule: W.Molecule1)).Should().BeTrue("same scope as the Lead's own grant");
        (await AssignAsync(page, _lead, _lead2, "EditCompanyUsers", company: W.C2)).Should().BeTrue("a desk inside the Lead's molecule");
    }

    [Theory]
    [InlineData(Page.Permissions)]
    [InlineData(Page.GrantsPage)]
    public async Task H3_MoleculeAdmin_CanPassOnWhatTheyMayGive_WithinTheirMolecule_ButNotBeyond(Page page)
    {
        (await AssignAsync(page, _molAdmin, _e1, "AssignShifts", molecule: W.Molecule1, canGive: true)).Should().BeTrue();
        (await AssignAsync(page, _molAdmin, _e3, "AssignShifts", molecule: W.Molecule2, canGive: true)).Should().BeFalse();
        (await AssignAsync(page, _molAdmin, _e1, "AssignShifts", area: W.Area1)).Should().BeFalse("wider than the MoleculeAdmin's own molecule scope");
    }

    [Theory]
    [InlineData(Page.Permissions)]
    [InlineData(Page.GrantsPage)]
    public async Task H3_Owner_StillAssignsAnything_AtAnyScope(Page page)
    {
        (await AssignAsync(page, _owner, _e3, "EditCompanyUsers", molecule: W.Molecule2, canGive: true)).Should().BeTrue();
        (await AssignAsync(page, _owner, _e3, "ViewShifts", area: W.Area2)).Should().BeTrue();
    }

    // ---- H4: Roles/Assign ----------------------------------------------------------------------------------------

    private async Task<bool> RoleAssignAsync(int actor, int target, string templateKey, int? area = null, int? molecule = null,
        int? company = null, int? jobType = null)
    {
        var page = _w.RoleAssignPage(actor);
        page.SelectedUserId = target;
        page.SelectedRoleId = Tpl(templateKey);
        page.ScopeAreaId = area;
        page.ScopeMoleculeId = molecule;
        page.ScopeCompanyId = company;
        page.ScopeJobTypeId = jobType;
        return await page.OnPostAsync() is RedirectToPageResult;
    }

    [Fact]
    public async Task H4_Lead_CannotAssignARole_AtAnotherMoleculesScope_EvenToThemselves()
    {
        (await RoleAssignAsync(_lead, _lead, "Lead", company: W.C3, jobType: W.Alhut)).Should().BeFalse("self-assigning the Lead template at a desk of another molecule");
        (await RoleAssignAsync(_lead, _lead, "Lead", molecule: W.Molecule2, company: W.C1, jobType: W.Alhut))
            .Should().BeFalse("a forged mixed scope: own desk with another molecule's id");
        (await RoleAssignAsync(_lead, _e1, "Employee", molecule: W.Molecule2)).Should().BeFalse();
        (await _w.Db.UserRoleAssignments.AsNoTracking().CountAsync(a => a.UserId == _lead || a.UserId == _e1)).Should().Be(0);
    }

    [Fact]
    public async Task H4_Lead_StillAssignsARole_InsideTheirOwnDesk()
    {
        (await RoleAssignAsync(_lead, _e1, "Employee", company: W.C1)).Should().BeTrue();
    }

    [Fact]
    public async Task H4_Lead_StillPromotesAnEmployeeToLead_InTheirOwnDesk()
    {
        // Owner decision (2026-12-19): a Lead must be able to make an Employee a Lead, since one day they need someone to stand in
        // for them. Same rank is allowed by the rank rule; the Lead template's scope level (company + job type, enforced by the page
        // itself) is the Lead's own desk and job type.
        (await RoleAssignAsync(_lead, _e1, "Lead", company: W.C1, jobType: W.Alhut)).Should().BeTrue("own desk and job type");
    }

    [Fact]
    public async Task H4_Lead_StillAssignsAnImplicitRole_WithNoScopeAtAll()
    {
        // The form hides the scope pickers for Implicit templates (Employee, Trainee), so it posts no scope: that stays allowed.
        (await RoleAssignAsync(_lead, _e1, "Trainee")).Should().BeTrue();
    }

    // ---- Review round: the legacy role string, job-type-only scope, self-only scope, membership role kept/cleared ------------

    [Theory]
    [InlineData("Director")]
    [InlineData("Owner")]
    [InlineData("AreaAdmin")]
    public async Task F1_RoleChange_LegacyRoleString_CannotReachAMoreSeniorTemplate(string legacyRole)
    {
        // A BRDirector holds DirectorHubAccess, so the role-TYPE check passes for "Director"; the legacy `role=` string maps to a template
        // that outranks them. Posting no roleTemplateId used to skip the rank check entirely.
        var before = (await _w.FindUserAsync("e1@t"))!.RoleTemplateId;
        await _w.UsersPage(_brDirector).OnPostRoleAsync(_e1, 0, legacyRole);
        (await _w.FindUserAsync("e1@t"))!.RoleTemplateId.Should().Be(before, "the user's role must not change");
        (await _w.GrantsOfAsync(_e1, "AdminAccess")).Should().BeEmpty();
    }

    [Fact]
    public async Task F1_RoleChange_LegacyRoleString_StillWorksForARoleAtOrBelowTheActor()
    {
        await _w.UsersPage(_lead).OnPostRoleAsync(_e1, 0, "Trainee");
        (await _w.FindUserAsync("e1@t"))!.RoleTemplateId.Should().Be(Tpl("Trainee"));
    }

    [Fact]
    public async Task F2_Lead_CannotHandOutAJobTypeOnlyScope_WhenTheyHoldItForOneDesk()
    {
        // The Lead's ManageJoinRequests row is (own desk + own job type). "This job type in every company" is wider than that.
        var gt = GrantTypeId("ManageJoinRequests");
        var before = await _w.GrantCountAsync(_e1);
        await _w.PermissionsPage(_lead).OnPostAssignAsync(_e1, gt, null, null, null, null, W.Alhut, false, null);
        (await _w.GrantCountAsync(_e1)).Should().Be(before, "a job-type-only scope reaches every desk");

        await _w.PermissionsPage(_lead).OnPostAssignAsync(_e1, gt, null, null, W.C1, null, W.Alhut, false, null);
        (await _w.GrantCountAsync(_e1)).Should().Be(before + 1, "the same job type inside the Lead's own desk is exactly what they hold");
    }

    [Fact]
    public async Task F8_SelfOnlyScope_IsJudgedAsTheTargetsOwnDesk()
    {
        var gt = GrantTypeId("EditCompanyUsers");
        var inReach = await _w.GrantCountAsync(_e1);
        await _w.PermissionsPage(_lead).OnPostAssignAsync(_e1, gt, null, null, null, null, null, false, null);
        (await _w.GrantCountAsync(_e1)).Should().Be(inReach + 1, "a self-only grant for somebody in the Lead's molecule works as before");

        var foreign = await _w.GrantCountAsync(_e3);
        await _w.PermissionsPage(_lead).OnPostAssignAsync(_e3, gt, null, null, null, null, null, false, null);
        (await _w.GrantCountAsync(_e3)).Should().Be(foreign, "but not for somebody of another molecule");
    }

    [Fact]
    public async Task F7_UpdateMembership_KeepingASeniorMembershipRole_IsAllowed_ClearingOrReplacingItIsNot()
    {
        var senior = new CompanyMembership { UserId = _e1, CompanyId = W.C2, RoleTemplateId = Tpl("MoleculeAdmin"), IsPrimary = false };
        _w.Db.CompanyMemberships.Add(senior);
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();

        await _w.UsersPage(_lead).OnPostUpdateMembershipAsync(senior.Id, _e1, W.C2, null, W.Alhut, doesShifts: false);
        UpdateMembershipCalls.Should().Be(0, "a blank role would clear a membership role more senior than the Lead");

        await _w.UsersPage(_lead).OnPostUpdateMembershipAsync(senior.Id, _e1, W.C2, Tpl("Employee"), W.Alhut, doesShifts: true);
        UpdateMembershipCalls.Should().Be(0, "replacing it is acting on someone more senior");

        await _w.UsersPage(_lead).OnPostUpdateMembershipAsync(senior.Id, _e1, W.C2, Tpl("MoleculeAdmin"), W.Alhut, doesShifts: true);
        UpdateMembershipCalls.Should().Be(1, "saving other fields with the role left as it is stays allowed");
    }

    [Fact]
    public async Task H4_Owner_StillAssignsARole_AtAnyScope()
    {
        (await RoleAssignAsync(_owner, _e3, "Employee", company: W.C3)).Should().BeTrue();
    }

    // ---- H6: bulk import ---------------------------------------------------------------------------------------

    private async Task<string> ImportAsync(int actor, params (string Email, string Role)[] rows)
    {
        var csv = "Email,DisplayName,Password,Role\n" +
                  string.Join("\n", rows.Select(r => $"{r.Email},{r.Email},Passw0rd!Passw0rd,{r.Role}"));
        var bytes = Encoding.UTF8.GetBytes(csv);
        var model = _w.UsersPage(actor);
        model.BulkImportFile = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "BulkImportFile", "users.csv");
        await model.OnPostBulkImportAsync();
        return model.BulkImportResult ?? string.Empty;
    }

    [Fact]
    public async Task H6_Lead_CannotBulkImportSeniorUsers_ButStillImportsEmployeesAndTrainees()
    {
        await ImportAsync(_lead,
            ("imp-emp@t", "Employee"), ("imp-trn@t", "Trainee"),
            ("imp-mol@t", "MoleculeAdmin"), ("imp-brd@t", "BRDirector"), ("imp-lead@t", "Lead"));

        (await _w.FindUserAsync("imp-emp@t")).Should().NotBeNull();
        (await _w.FindUserAsync("imp-trn@t")).Should().NotBeNull();
        (await _w.FindUserAsync("imp-mol@t")).Should().BeNull();
        (await _w.FindUserAsync("imp-brd@t")).Should().BeNull();
        (await _w.FindUserAsync("imp-lead@t")).Should().BeNull();
    }

    [Fact]
    public async Task H6_Owner_StillBulkImportsAMoleculeAdmin()
    {
        await ImportAsync(_owner, ("imp-owner-mol@t", "MoleculeAdmin"));

        (await _w.FindUserAsync("imp-owner-mol@t"))!.RoleTemplateId.Should().Be(Tpl("MoleculeAdmin"));
    }

    // ---- proof that no intended permission is lowered -----------------------------------------------------------

    /// <summary>
    /// The shared rule (<see cref="RoleRankGuard.CanAssignRoleTemplateAsync"/>) against what every create/approve/import path
    /// enforced before (role-type authority alone), for every actor template x every template. The ONLY combinations that change
    /// are "the template is strictly more senior than the actor" - which a role-change already refused. Nothing at the actor's
    /// own rank or below is affected, and nothing becomes newly allowed. The table is printed for the report.
    /// </summary>
    [Fact]
    public async Task TheSharedRule_OnlyRemovesTemplates_StrictlyMoreSeniorThanTheActor()
    {
        var templates = await _w.Db.RoleTemplates.AsNoTracking().OrderBy(t => t.SortOrder).ToListAsync();
        var removed = new List<string>();
        var rank = new Dictionary<string, int>();

        foreach (var actorTpl in templates)
        {
            var actor = await _w.UserAsync($"actor-{actorTpl.Key}@t", actorTpl.Key, W.C1);
            var directors = _w.DirectorsFor(actor);
            rank[actorTpl.Key] = actorTpl.SortOrder;
            var allowedPerTemplate = new List<int>();

            foreach (var target in templates)
            {
                var before = !target.DerivedUserRole.HasValue || await directors.CanAssignRoleAsync(target.DerivedUserRole.Value);
                var after = await RoleRankGuard.CanAssignRoleTemplateAsync(_w.Db, _w.Grants, directors, actor, target);

                if (after) allowedPerTemplate.Add(target.Id);
                if (!before) after.Should().BeFalse($"{actorTpl.Key} -> {target.Key}: nothing may become newly allowed");
                if (before && !after)
                {
                    target.SortOrder.Should().BeLessThan(actorTpl.SortOrder,
                        $"{actorTpl.Key} -> {target.Key} changed, so the target must be strictly more senior than the actor");
                    removed.Add($"{actorTpl.Key,-15} (rank {actorTpl.SortOrder,3}) can no longer hand out {target.Key,-15} (rank {target.SortOrder,3})");
                }
            }

            // The dropdown filter makes the same decision, template by template.
            var offered = await RoleRankGuard.FilterAssignableAsync(_w.Db, _w.Grants, directors, actor, templates);
            offered.Select(t => t.Id).Should().BeEquivalentTo(allowedPerTemplate, $"the dropdown offered to {actorTpl.Key} must be exactly what the server accepts");
        }

        foreach (var line in removed) _out.WriteLine(line);
        _out.WriteLine($"{removed.Count} combinations change; all are strictly-more-senior templates.");
    }
}
