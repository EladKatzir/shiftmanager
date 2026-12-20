using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Controllers.Api.V1;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Pages.Owner.Hub;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-25a (O9, sweep 8.B "permission changes"): every change of who may do what leaves ONE readable row - who changed it, for whom,
/// which grant or role - with the person as the structured subject: the Owner Hub grant actions (back-fill, apply, delegation,
/// role-template grant add / update / remove, revoke), the admin grant-repair endpoints, director-to-desk assignments and a user's
/// role change. A refused attempt, a missing target or a run that changed nothing leaves none. The handlers run for real over
/// SQLite; the audit service is the recording double. The existing grant, revoke and role-template-edit rows are not duplicated.
/// </summary>
public sealed class AuditCoveragePermissionsTests : IDisposable
{
    private readonly FxBroadcastKit _kit = new();
    private readonly AuditRecorder _audit = new();

    public void Dispose() => _kit.Dispose();

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return localizer.Object;
    }

    private static IConcurrencyService PassThrough()
    {
        var concurrency = new Mock<IConcurrencyService>();
        concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
        return concurrency.Object;
    }

    private static HttpContext Http(int actorId) => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, actorId.ToString(CultureInfo.InvariantCulture)) }, "pt25a-test"))
    };

    private async Task<string> NameOfAsync(int userId)
        => await _kit.Db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).SingleAsync();

    private async Task<int> EnsureGrantTypeAsync(string key)
    {
        var existing = await _kit.Db.GrantTypes.AsNoTracking().Where(g => g.Key == key).Select(g => (int?)g.Id).FirstOrDefaultAsync();
        if (existing is int id)
            return id;
        _kit.Db.GrantTypes.Add(GrantTypeSeed.GetGrantTypes().Single(g => g.Key == key));
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return await _kit.Db.GrantTypes.AsNoTracking().Where(g => g.Key == key).Select(g => g.Id).SingleAsync();
    }

    private async Task<int> AddRoleTemplateAsync(int id, string key, UserRole? derived = null)
    {
        _kit.Db.RoleTemplates.Add(new RoleTemplate { Id = id, Key = key, NameKey = "x", DescriptionKey = "x", DerivedUserRole = derived });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return id;
    }

    // ---------------------------------------------------------------- Owner Hub: Grants page

    private GrantsModel Grants(int actor = W.Admin, IGrantService? grants = null, IRoleService? roles = null, IGrantBackfillService? backfill = null)
    {
        var http = Http(actor);
        var model = new GrantsModel(_kit.Db, grants ?? Mock.Of<IGrantService>(), NullLogger<GrantsModel>.Instance, roles ?? Mock.Of<IRoleService>(),
            PassThrough(), backfill ?? Mock.Of<IGrantBackfillService>(), _audit.Object)
        {
            PageContext = new PageContext { HttpContext = http }
        };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    [Fact]
    public async Task Hub_BackfillExecute_AllTemplates_WritesOneSummaryRow()
    {
        var backfill = new Mock<IGrantBackfillService>();
        backfill.Setup(b => b.ExecuteAsync(null, W.Admin)).ReturnsAsync(new BackfillResult
        { UsersProcessed = 40, UsersUpdated = 3, TotalGrantsInserted = 7, TotalGrantsRemoved = 1, UsersFailed = 0 });

        await Grants(backfill: backfill.Object).OnPostBackfillExecuteAsync(null);

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("GrantBackfillExecuted");
        row.EntityType.Should().Be("Grant");
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be("Ran the grant back-fill for all role templates: 7 grants added and 1 removed for 3 of 40 people, 0 failed");
    }

    [Fact]
    public async Task Hub_BackfillExecute_OneTemplate_NamesTheTemplate()
    {
        await AddRoleTemplateAsync(900, "BRDirector");
        var backfill = new Mock<IGrantBackfillService>();
        backfill.Setup(b => b.ExecuteAsync(900, W.Admin)).ReturnsAsync(new BackfillResult { UsersProcessed = 5, UsersUpdated = 0, UsersFailed = 1 });

        await Grants(backfill: backfill.Object).OnPostBackfillExecuteAsync(900);

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("GrantBackfillExecuted");
        row.EntityId.Should().Be(900);
        row.Description.Should().Be("Ran the grant back-fill for role template BRDirector (900): 0 grants added and 0 removed for 0 of 5 people, 1 failed");
    }

    [Fact]
    public async Task Hub_ApplyOwnerGrants_WritesOneRow_NamingThePersonWhoReceivedThem()
    {
        await AddRoleTemplateAsync(901, "Owner");
        var roles = new Mock<IRoleService>();
        roles.Setup(r => r.GetRoleTemplateByKeyAsync("Owner")).ReturnsAsync(await _kit.Db.RoleTemplates.AsNoTracking().SingleAsync(t => t.Id == 901));

        await Grants(roles: roles.Object).OnPostApplyOwnerGrantsAsync();

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("OwnerGrantsApplied");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().Be(W.AreaEditor);
        row.SubjectUserId.Should().Be(W.AreaEditor);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Applied the Owner role template's grants to {await NameOfAsync(W.AreaEditor)} ({W.AreaEditor})");
    }

    [Fact]
    public async Task Hub_ApplyOwnerGrants_WithoutAnOwnerTemplate_WritesNoRow()
    {
        await Grants().OnPostApplyOwnerGrantsAsync();

        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Hub_ApplyUserManagementGrants_WritesOneRow_WithTheCountAdded()
    {
        await EnsureGrantTypeAsync("ViewUsers");
        await EnsureGrantTypeAsync("EditUsers");

        await Grants().OnPostApplyUserManagementGrantsAsync();

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("UserManagementGrantsApplied");
        row.SubjectUserId.Should().Be(W.AreaEditor);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Added 2 user-management grants to {await NameOfAsync(W.AreaEditor)} ({W.AreaEditor})");
    }

    [Fact]
    public async Task Hub_ApplyUserManagementGrants_WhenNothingIsMissing_WritesNoRow()
    {
        var typeId = await EnsureGrantTypeAsync("ViewUsers");
        _kit.Db.Grants.Add(new Grant { UserId = W.AreaEditor, GrantTypeId = typeId, CanOwn = true });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();

        await Grants().OnPostApplyUserManagementGrantsAsync();

        _audit.Entries.Should().BeEmpty();
    }

    private async Task<int> AddGrantAsync(int userId, string key)
    {
        var typeId = await EnsureGrantTypeAsync(key);
        var grant = new Grant { UserId = userId, GrantTypeId = typeId, CanOwn = true, CompanyId = W.DeskA };
        _kit.Db.Grants.Add(grant);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return grant.Id;
    }

    [Fact]
    public async Task Hub_UpdateGrantDelegation_WritesOneRow_WithThePersonAsSubject()
    {
        var grantId = await AddGrantAsync(W.UserA, "ViewUsers");

        await Grants().OnPostUpdateGrantDelegationAsync(new GrantsModel.UpdateDelegationRequest { GrantId = grantId, CanGive = true });

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("GrantDelegationChanged");
        row.EntityType.Should().Be("Grant");
        row.EntityId.Should().Be(grantId);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Allowed user-a ({W.UserA}) to pass on grant 'ViewUsers'");
    }

    [Fact]
    public async Task Hub_UpdateGrantDelegation_TurnedOff_SaysSo_AndAMissingGrantWritesNoRow()
    {
        var grantId = await AddGrantAsync(W.UserA, "ViewUsers");

        await Grants().OnPostUpdateGrantDelegationAsync(new GrantsModel.UpdateDelegationRequest { GrantId = grantId, CanGive = false });
        await Grants().OnPostUpdateGrantDelegationAsync(new GrantsModel.UpdateDelegationRequest { GrantId = 987654, CanGive = true });

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Description.Should().Be($"Stopped allowing user-a ({W.UserA}) to pass on grant 'ViewUsers'");
    }

    [Fact]
    public async Task Hub_RevokeGrant_PassesTheActorSoTheServiceWritesItsRow()
    {
        var grantId = await AddGrantAsync(W.UserA, "ViewUsers");
        var service = new GrantService(_kit.Db, new HierarchyService(_kit.Db), _audit.Object);

        await Grants(grants: service).OnPostRevokeGrantAsync(new GrantsModel.RevokeGrantRequest { GrantId = grantId });

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("GrantRevoked");
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Revoked 'ViewUsers' from user-a ({W.UserA})");
    }

    [Fact]
    public async Task Hub_RevokeGrant_OfAMissingGrant_WritesNoRow()
    {
        var service = new GrantService(_kit.Db, new HierarchyService(_kit.Db), _audit.Object);

        await Grants(grants: service).OnPostRevokeGrantAsync(new GrantsModel.RevokeGrantRequest { GrantId = 987654 });

        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Hub_AddRoleTemplateGrant_WritesOneRow_LikeTheRoleTemplateEditPage()
    {
        await AddRoleTemplateAsync(900, "BRDirector");
        var typeId = await EnsureGrantTypeAsync("ViewUsers");

        await Grants().OnPostAddRoleTemplateGrantAsync(new GrantsModel.AddRoleTemplateGrantRequest
        { RoleTemplateId = 900, GrantTypeId = typeId, CanOwn = true, CanGive = false });

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("RoleTemplateGrantAdded");
        row.EntityType.Should().Be("RoleTemplate");
        row.EntityId.Should().Be(900);
        row.Description.Should().Be($"Added grant ViewUsers ({typeId}) on role template BRDirector (900)");
        row.Details.Should().Contain("CanOwn=True").And.Contain("CanGive=False");
    }

    [Fact]
    public async Task Hub_AddRoleTemplateGrant_ThatAlreadyExists_WritesNoRow()
    {
        await AddRoleTemplateAsync(900, "BRDirector");
        var typeId = await EnsureGrantTypeAsync("ViewUsers");
        _kit.Db.RoleTemplateGrants.Add(new RoleTemplateGrant { RoleTemplateId = 900, GrantTypeId = typeId, CanOwn = true });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();

        await Grants().OnPostAddRoleTemplateGrantAsync(new GrantsModel.AddRoleTemplateGrantRequest { RoleTemplateId = 900, GrantTypeId = typeId, CanOwn = true });

        _audit.Entries.Should().BeEmpty();
    }

    private async Task<(int GrantId, int TypeId)> AddTemplateGrantAsync(int templateId, string key)
    {
        var typeId = await EnsureGrantTypeAsync(key);
        var grant = new RoleTemplateGrant { RoleTemplateId = templateId, GrantTypeId = typeId, CanOwn = true };
        _kit.Db.RoleTemplateGrants.Add(grant);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return (grant.Id, typeId);
    }

    [Fact]
    public async Task Hub_UpdateRoleTemplateGrant_WritesOneRow()
    {
        await AddRoleTemplateAsync(900, "BRDirector");
        var (grantId, typeId) = await AddTemplateGrantAsync(900, "ViewUsers");

        await Grants().OnPostUpdateRoleTemplateGrantAsync(new GrantsModel.UpdateRoleTemplateGrantRequest { GrantId = grantId, CanOwn = true, CanGive = true });

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("RoleTemplateGrantUpdated");
        row.EntityType.Should().Be("RoleTemplate");
        row.EntityId.Should().Be(900);
        row.Description.Should().Be($"Updated grant ViewUsers ({typeId}) on role template BRDirector (900) (GrantId={grantId})");
        row.Details.Should().Contain("CanGive=True");
    }

    [Fact]
    public async Task Hub_RemoveRoleTemplateGrant_WritesOneRow_AndAMissingOneWritesNone()
    {
        await AddRoleTemplateAsync(900, "BRDirector");
        var (grantId, typeId) = await AddTemplateGrantAsync(900, "ViewUsers");

        await Grants().OnPostRemoveRoleTemplateGrantAsync(new GrantsModel.RemoveRoleTemplateGrantRequest { GrantId = grantId });
        await Grants().OnPostRemoveRoleTemplateGrantAsync(new GrantsModel.RemoveRoleTemplateGrantRequest { GrantId = 987654 });
        await Grants().OnPostUpdateRoleTemplateGrantAsync(new GrantsModel.UpdateRoleTemplateGrantRequest { GrantId = 987654 });

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("RoleTemplateGrantRemoved");
        row.EntityId.Should().Be(900);
        row.Description.Should().Be($"Removed grant ViewUsers ({typeId}) on role template BRDirector (900) (GrantId={grantId})");
    }

    // ---------------------------------------------------------------- REST: AdminGrantsController (repair)

    private AdminGrantsController Repair(IGrantService grants, int? actor = W.Admin)
    {
        var controller = new AdminGrantsController(grants, NullLogger<AdminGrantsController>.Instance, _audit.Object, _kit.Db);
        var claims = actor is int id
            ? new[] { new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture)) }
            : Array.Empty<Claim>();
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "pt25a-test")) }
        };
        return controller;
    }

    [Fact]
    public async Task Repair_AllUsers_WritesOneRow_AndTheResponseIsUnchanged()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.RepairAllUserGrantsAsync(W.Admin)).ReturnsAsync(4);

        var result = await Repair(grants.Object).RepairAllGrants();

        var body = result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<GrantRepairResponse>().Subject;
        body.Success.Should().BeTrue();
        body.GrantsAdded.Should().Be(4);
        body.Message.Should().Be("Successfully added 4 missing grants");
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("AllGrantsRepaired");
        row.EntityType.Should().Be("Grant");
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be("Repaired the grants of all active users from their role templates: 4 missing grants added");
    }

    [Fact]
    public async Task Repair_OneUser_WritesOneRow_WithThePersonAsSubject_AndTheResponseIsUnchanged()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.RepairUserGrantsAsync(W.UserA, W.Admin)).ReturnsAsync(2);

        var result = await Repair(grants.Object).RepairUserGrants(W.UserA);

        var body = result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<GrantRepairResponse>().Subject;
        body.Message.Should().Be($"Successfully added 2 missing grants to user {W.UserA}");
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("UserGrantsRepaired");
        row.EntityType.Should().Be("Grant");
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Repaired the grants of user-a ({W.UserA}) from their role template: 2 missing grants added");
    }

    [Fact]
    public async Task Repair_ThatAddsNothing_WritesNoRow_AndTheResponseIsUnchanged()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.RepairAllUserGrantsAsync(It.IsAny<int?>())).ReturnsAsync(0);
        grants.Setup(g => g.RepairUserGrantsAsync(It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(0);

        var all = await Repair(grants.Object).RepairAllGrants();
        var one = await Repair(grants.Object).RepairUserGrants(W.UserA);

        all.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<GrantRepairResponse>().Subject.Message.Should().Be("All users already have correct grants");
        one.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<GrantRepairResponse>().Subject.Message.Should().Be($"User {W.UserA} already has correct grants");
        _audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- Directors page

    private DirectorsModel Directors(int actor = W.Admin)
    {
        var http = Http(actor);
        var model = new DirectorsModel(Localizer(), _kit.Db, NullLogger<DirectorsModel>.Instance, ShiftManager.Tests.Helpers.RoleGuardWorld.AlwaysAdministrator(), _audit.Object)
        {
            PageContext = new PageContext { HttpContext = http }
        };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task MakeDirectorAsync(int userId)
    {
        await _kit.Db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Director));
        _kit.Db.ChangeTracker.Clear();
    }

    private async Task<int> AssignDirectorAsync(int userId, int deskId)
    {
        var row = new DirectorCompany { UserId = userId, CompanyId = deskId, GrantedBy = W.Admin, GrantedAt = DateTime.UtcNow };
        _kit.Db.DirectorCompanies.Add(row);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return row.Id;
    }

    [Fact]
    public async Task Directors_Assign_WritesOneRow_NamingTheDirectorAndTheDesk()
    {
        await MakeDirectorAsync(W.UserA);
        var page = Directors();
        page.DirectorUserId = W.UserA;
        page.CompanyId = W.DeskB;

        await page.OnPostAssignAsync();

        var created = await _kit.Db.DirectorCompanies.AsNoTracking().SingleAsync(d => d.UserId == W.UserA && d.CompanyId == W.DeskB);
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("DirectorCompanyAssigned");
        row.EntityType.Should().Be("DirectorCompany");
        row.EntityId.Should().Be(created.Id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Assigned director user-a ({W.UserA}) to Desk B ({W.DeskB})");
    }

    [Fact]
    public async Task Directors_Assign_Refused_WritesNoRow()
    {
        await MakeDirectorAsync(W.UserA);
        await AssignDirectorAsync(W.UserA, W.DeskB);

        var notADirector = Directors(); notADirector.DirectorUserId = W.UserB; notADirector.CompanyId = W.DeskB;
        await notADirector.OnPostAssignAsync();
        var duplicate = Directors(); duplicate.DirectorUserId = W.UserA; duplicate.CompanyId = W.DeskB;
        await duplicate.OnPostAssignAsync();
        var unknownDesk = Directors(); unknownDesk.DirectorUserId = W.UserA; unknownDesk.CompanyId = 987654;
        await unknownDesk.OnPostAssignAsync();
        var nothingChosen = Directors();
        await nothingChosen.OnPostAssignAsync();

        _audit.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Directors_Revoke_WritesOneRow()
    {
        await MakeDirectorAsync(W.UserA);
        var id = await AssignDirectorAsync(W.UserA, W.DeskB);

        await Directors().OnPostRevokeAsync(id);
        await Directors().OnPostRevokeAsync(987654);

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("DirectorCompanyRevoked");
        row.EntityType.Should().Be("DirectorCompany");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Revoked director access of user-a ({W.UserA}) to Desk B ({W.DeskB})");
    }

    [Fact]
    public async Task Directors_Reassign_WritesOneRow_NamingBothDesks()
    {
        await MakeDirectorAsync(W.UserA);
        var id = await AssignDirectorAsync(W.UserA, W.DeskB);

        await Directors().OnPostReassignAsync(id, W.DeskC);

        var created = await _kit.Db.DirectorCompanies.AsNoTracking().SingleAsync(d => d.UserId == W.UserA && d.CompanyId == W.DeskC && !d.IsDeleted);
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("DirectorCompanyReassigned");
        row.EntityType.Should().Be("DirectorCompany");
        row.EntityId.Should().Be(created.Id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Moved director user-a ({W.UserA}) from Desk B ({W.DeskB}) to Desk C ({W.DeskC})");
    }

    [Fact]
    public async Task Directors_Reassign_Refused_WritesNoRow()
    {
        await MakeDirectorAsync(W.UserA);
        var id = await AssignDirectorAsync(W.UserA, W.DeskB);

        await Directors().OnPostReassignAsync(id, 987654);   // unknown desk
        await Directors().OnPostReassignAsync(id, W.DeskB);  // the desk they already have
        await Directors().OnPostReassignAsync(987654, W.DeskC);

        _audit.Entries.Should().BeEmpty();
    }

    // ---------------------------------------------------------------- Users page: role change

    private UsersModel Users(bool mayChange = true)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(mayChange);
        grants.Setup(g => g.HasGrantForCompanyAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(mayChange);
        var directors = new Mock<IDirectorService>();
        directors.Setup(d => d.CanAssignRoleAsync(It.IsAny<UserRole>())).ReturnsAsync(true);
        var roles = new Mock<IRoleService>();
        roles.Setup(r => r.GetRoleTemplateAsync(900)).ReturnsAsync(new RoleTemplate { Id = 900, Key = "Lead", NameKey = "x", DescriptionKey = "x", DerivedUserRole = UserRole.Manager });
        var http = Http(W.Admin);
        var model = new UsersModel(
            Localizer(), _kit.Db, NullLogger<UsersModel>.Instance, Mock.Of<ICompanyContext>(), directors.Object,
            Mock.Of<ITraineeService>(), _audit.Object, Mock.Of<IMailService>(), Mock.Of<INotificationService>(),
            grants.Object, roles.Object, Mock.Of<IJobTypeService>(), PassThrough(), Mock.Of<ITenantResolver>(),
            Mock.Of<IHierarchyService>(), Mock.Of<IUserCompanyTransferService>(), Mock.Of<IShiftCategoryService>(),
            Mock.Of<ICompanyMembershipService>(), new ChoreCategoryService(_kit.Db))
        {
            PageContext = new PageContext { HttpContext = http }
        };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    [Fact]
    public async Task Users_RoleChange_WritesOneAuditLogRow_AndKeepsTheRoleAssignmentAudit()
    {
        await AddRoleTemplateAsync(900, "Lead", UserRole.Manager);

        await Users().OnPostRoleAsync(W.UserA, 900);

        var changed = await _kit.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == W.UserA);
        changed.Role.Should().Be(UserRole.Manager);
        (await _kit.Db.RoleAssignmentAudits.AsNoTracking().CountAsync(a => a.TargetUserId == W.UserA)).Should().Be(1, "the role-assignment trail stays");
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("UserRoleChanged");
        row.EntityType.Should().Be("User");
        row.EntityId.Should().Be(W.UserA);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Changed the role of user-a ({W.UserA}) from Employee to Manager (role template Lead (900))");
    }

    [Fact]
    public async Task Users_RoleChange_Refused_WritesNoRow()
    {
        await AddRoleTemplateAsync(900, "Lead", UserRole.Manager);

        await Users(mayChange: false).OnPostRoleAsync(W.UserA, 900);   // no permission
        await Users().OnPostRoleAsync(0, 900);                         // invalid id
        await Users().OnPostRoleAsync(W.UserA, 12345);                 // unknown role template

        _audit.Entries.Should().BeEmpty();
        (await _kit.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == W.UserA)).Role.Should().Be(UserRole.Employee);
    }
}
