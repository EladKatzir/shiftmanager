using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Access;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// The role-and-grant "who may hand out what" world: REAL SQLite, the REAL <see cref="GrantService"/>,
/// <see cref="DirectorService"/>, <see cref="RoleService"/> and <see cref="HierarchyService"/>, the production role
/// templates and grant types (<see cref="RoleTemplateSeed"/>, <see cref="GrantTypeSeed"/>), and every actor's grants
/// written by the PRODUCTION writer (<see cref="GrantService.AssignRoleTemplateGrantsAsync"/>), so the tests prove what a
/// real Lead / MoleculeAdmin / Owner can and cannot do - never what a mock was told to answer.
///
/// <para>Hierarchy: Project 1; Area 1 = { Molecule 1 = { C1, C2, Hq1 (HQ) }, Molecule 2 = { C3 } }; Area 2 = { Molecule 3 = { C4 } }.
/// Job type 1 = Alhut (Area 1).</para>
/// </summary>
public sealed class RoleGuardWorld : IDisposable
{
    public const int Project1 = 1, Area1 = 1, Area2 = 2, Molecule1 = 1, Molecule2 = 2, Molecule3 = 3;
    public const int C1 = 1, C2 = 2, Hq1 = 3, C3 = 4, C4 = 5;
    public const int Alhut = 1;

    private readonly SqliteConnection _conn;
    public AppDbContext Db { get; }
    public GrantService Grants { get; }
    public Mock<ICompanyMembershipService> Memberships { get; } = new();
    public Mock<IConcurrencyService> Concurrency { get; } = new();
    /// <summary>The company-move service behind the Companies page: records whether a move was attempted, and says yes when it is.</summary>
    public Mock<ICompanyMoleculeTransferService> CompanyMoves { get; } = new();

    private readonly Dictionary<int, int> _homeCompany = new();

    private RoleGuardWorld()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        SchemaTemplate.EnsureCreated(Db);
        Grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<IAuditLogService>());
        Concurrency
            .Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
    }

    public static async Task<RoleGuardWorld> CreateAsync()
    {
        var w = new RoleGuardWorld();
        await w.SeedAsync();
        return w;
    }

    public void Dispose()
    {
        Db.Dispose();
        _conn.Dispose();
    }

    private async Task SeedAsync()
    {
        Db.GrantTypes.AddRange(GrantTypeSeed.GetGrantTypes());
        Db.RoleTemplates.AddRange(RoleTemplateSeed.GetRoleTemplates());
        Db.RoleTemplateGrants.AddRange(RoleTemplateSeed.GetRoleTemplateGrants());
        Db.Projects.Add(new Project { Id = Project1, Name = "P1", DisplayName = "P1" });
        Db.Areas.AddRange(
            new Area { Id = Area1, ProjectId = Project1, Name = "A1", DisplayName = "A1" },
            new Area { Id = Area2, ProjectId = Project1, Name = "A2", DisplayName = "A2" });
        Db.Molecules.AddRange(
            new Molecule { Id = Molecule1, AreaId = Area1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule2, AreaId = Area1, Name = "M2", DisplayName = "M2", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule3, AreaId = Area2, Name = "M3", DisplayName = "M3", Type = MoleculeType.Workforce });
        Db.Companies.AddRange(
            new Company { Id = C1, MoleculeId = Molecule1, Name = "C1", DisplayName = "C1" },
            new Company { Id = C2, MoleculeId = Molecule1, Name = "C2", DisplayName = "C2" },
            new Company { Id = Hq1, MoleculeId = Molecule1, Name = "HQ1", DisplayName = "HQ1", IsHeadquarters = true },
            new Company { Id = C3, MoleculeId = Molecule2, Name = "C3", DisplayName = "C3" },
            new Company { Id = C4, MoleculeId = Molecule3, Name = "C4", DisplayName = "C4" });
        Db.JobTypes.Add(new JobType { Id = Alhut, AreaId = Area1, Name = "Alhut", DisplayName = "Alhut" });
        await Db.SaveChangesAsync();
    }

    public int TemplateId(string key) => Db.RoleTemplates.IgnoreQueryFilters().Single(t => t.Key == key).Id;

    /// <summary>Creates a user on <paramref name="companyId"/> with the production template <paramref name="templateKey"/> and
    /// that template's grants, written by the production writer at the user's own desk.</summary>
    public async Task<int> UserAsync(string email, string templateKey, int companyId, int? jobTypeId = Alhut, string? grantsOfTemplate = null)
    {
        var template = Db.RoleTemplates.IgnoreQueryFilters().Single(t => t.Key == templateKey);
        var user = new AppUser
        {
            CompanyId = companyId, Email = email, DisplayName = email, IsActive = true, JobTypeId = jobTypeId,
            Role = template.DerivedUserRole ?? UserRole.Employee, RoleTemplateId = template.Id,
            AccountType = AccountType.Standard, PasswordHash = new byte[] { 1 }, PasswordSalt = new byte[] { 2 }
        };
        Db.Users.Add(user);
        await Db.SaveChangesAsync();
        _homeCompany[user.Id] = companyId;
        var grantKey = grantsOfTemplate ?? templateKey;
        var scope = await Grants.BuildRoleTemplateScopeAsync(grantKey, companyId, jobTypeId);
        await Grants.AssignRoleTemplateGrantsAsync(user.Id, grantKey, scope);
        Db.ChangeTracker.Clear();
        return user.Id;
    }

    public async Task<int> JoinRequestAsync(int companyId, string email, int? jobTypeId = Alhut, int? requestedTemplateId = null,
        UserRole role = UserRole.Employee)
    {
        var jr = new UserJoinRequest
        {
            CompanyId = companyId, JobTypeId = jobTypeId, Email = email, DisplayName = email, RequestedRole = role,
            RequestedRoleTemplateId = requestedTemplateId, Status = JoinRequestStatus.Pending,
            PasswordHash = new byte[] { 1 }, PasswordSalt = new byte[] { 2 }
        };
        Db.UserJoinRequests.Add(jr);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return jr.Id;
    }

    // ---- observations -------------------------------------------------------------------------------------------

    public Task<AppUser?> FindUserAsync(string email) =>
        Db.Users.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(u => u.Email == email);

    public Task<int> GrantCountAsync(int userId) =>
        Db.Grants.IgnoreQueryFilters().AsNoTracking().CountAsync(g => g.UserId == userId);

    public Task<List<Grant>> GrantsOfAsync(int userId, string key) =>
        Db.Grants.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.UserId == userId && g.GrantType.Key == key).ToListAsync();

    public Task<bool> HasGrantRowAsync(int userId, string key, int? moleculeId = null, int? companyId = null, int? areaId = null) =>
        Db.Grants.IgnoreQueryFilters().AsNoTracking().AnyAsync(g =>
            g.UserId == userId && g.GrantType.Key == key && g.MoleculeId == moleculeId && g.CompanyId == companyId && g.AreaId == areaId);

    // ---- page builders (the real page models, a real actor) ------------------------------------------------------

    private static IStringLocalizer<SharedResources> Loc()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return loc.Object;
    }

    private static DefaultHttpContext Http(int actor) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, actor.ToString()) }, "guard-test"))
    };

    private IJobTypeService JobTypes()
    {
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetJobTypeAsync(It.IsAny<int>())).ReturnsAsync((int id) => Db.JobTypes.AsNoTracking().FirstOrDefault(x => x.Id == id));
        jobTypes.Setup(j => j.GetAllJobTypesAsync()).ReturnsAsync(() => Db.JobTypes.AsNoTracking().Include(j => j.Area).ToList());
        jobTypes.Setup(j => j.GetAllJobTypesWithAreaAsync()).ReturnsAsync(() => Db.JobTypes.AsNoTracking().Include(j => j.Area).ToList());
        return jobTypes.Object;
    }

    public DirectorService DirectorsFor(int actor) =>
        new(Db, Mock.Of<IHttpContextAccessor>(a => a.HttpContext == Http(actor)), Grants);

    public RoleService RoleServiceReal() => new(Db, Grants, NullLogger<RoleService>.Instance, Loc());

    public UsersModel UsersPage(int actor)
    {
        var company = new Mock<ICompanyContext>();
        company.Setup(c => c.GetCompanyIdOrThrow()).Returns(_homeCompany.GetValueOrDefault(actor, C1));
        var model = new UsersModel(
            Loc(), Db, NullLogger<UsersModel>.Instance, company.Object, DirectorsFor(actor), Mock.Of<ITraineeService>(),
            Mock.Of<IAuditLogService>(), Mock.Of<IMailService>(), Mock.Of<INotificationService>(), Grants, RoleServiceReal(),
            JobTypes(), Concurrency.Object, Mock.Of<ITenantResolver>(), Mock.Of<IHierarchyService>(),
            Mock.Of<IUserCompanyTransferService>(), Mock.Of<IShiftCategoryService>(), Memberships.Object, new ChoreCategoryService(Db));
        Wire(model, actor);
        return model;
    }

    /// <summary>A grant service that says "administrator" to everyone and holds nothing else: for page tests that are about what the page does, not who may press the button.</summary>
    public static IGrantService AlwaysAdministrator()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), "AdminAccess")).ReturnsAsync(true);
        return grants.Object;
    }

    public Pages.Owner.Hub.RoleTemplates.EditModel RoleTemplateEditPage(int actor, int templateId)
    {
        var model = new Pages.Owner.Hub.RoleTemplates.EditModel(
            Db, Grants, NullLogger<Pages.Owner.Hub.RoleTemplates.EditModel>.Instance, JobTypes(), Mock.Of<IAuditLogService>()) { Id = templateId };
        Wire(model, actor);
        return model;
    }

    public Pages.Owner.Hub.GrantsModel OwnerGrantsPage(int actor)
    {
        var model = new Pages.Owner.Hub.GrantsModel(
            Db, Grants, NullLogger<Pages.Owner.Hub.GrantsModel>.Instance, RoleServiceReal(), Concurrency.Object,
            Mock.Of<IGrantBackfillService>(), Mock.Of<IAuditLogService>());
        Wire(model, actor);
        return model;
    }

    public DirectorsModel DirectorsPage(int actor)
    {
        var model = new DirectorsModel(Loc(), Db, NullLogger<DirectorsModel>.Instance, Grants);
        Wire(model, actor);
        return model;
    }

    public Pages.Admin.Organization.Roles.IndexModel RolesIndexPage(int actor)
    {
        var model = new Pages.Admin.Organization.Roles.IndexModel(
            Loc(), Db, NullLogger<Pages.Admin.Organization.Roles.IndexModel>.Instance, RoleServiceReal(), Mock.Of<IAuditLogService>(), Grants);
        Wire(model, actor);
        return model;
    }

    public CompaniesModel CompaniesPage(int actor)
    {
        CompanyMoves.Setup(m => m.MoveCompanyToMoleculeAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new CompanyMoveResult(true));
        var model = new CompaniesModel(
            Loc(), Db, NullLogger<CompaniesModel>.Instance, Mock.Of<ISetupTaskService>(), Mock.Of<ICompanyCacheService>(),
            RoleServiceReal(), Concurrency.Object, CompanyMoves.Object, Grants);
        Wire(model, actor);
        return model;
    }

    /// <summary>An active role assignment of <paramref name="userId"/> for the given template at the given desk.</summary>
    public async Task<int> RoleAssignmentAsync(int userId, string templateKey, int companyId)
    {
        var row = new UserRoleAssignment
        {
            UserId = userId, RoleTemplateId = TemplateId(templateKey), CompanyId = companyId, AssignedByUserId = userId, IsActive = true
        };
        Db.UserRoleAssignments.Add(row);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return row.Id;
    }

    public PermissionsModel PermissionsPage(int actor)
    {
        var model = new PermissionsModel(Db, Grants, Mock.Of<IAuditLogService>(), Loc(), NullLogger<PermissionsModel>.Instance);
        Wire(model, actor);
        return model;
    }

    public Pages.Admin.Organization.Grants.AssignModel GrantAssignPage(int actor)
    {
        var model = new Pages.Admin.Organization.Grants.AssignModel(
            Loc(), Db, NullLogger<Pages.Admin.Organization.Grants.AssignModel>.Instance, JobTypes(),
            Mock.Of<IAuditLogService>(), Mock.Of<INotificationService>(), Grants);
        Wire(model, actor);
        return model;
    }

    public Pages.Admin.Organization.Roles.AssignModel RoleAssignPage(int actor)
    {
        var model = new Pages.Admin.Organization.Roles.AssignModel(
            Loc(), Db, NullLogger<Pages.Admin.Organization.Roles.AssignModel>.Instance, RoleServiceReal(),
            JobTypes(), Mock.Of<IAuditLogService>(), Grants);
        Wire(model, actor);
        return model;
    }

    private static void Wire(Microsoft.AspNetCore.Mvc.RazorPages.PageModel model, int actor)
    {
        var http = Http(actor);
        model.PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
    }
}
