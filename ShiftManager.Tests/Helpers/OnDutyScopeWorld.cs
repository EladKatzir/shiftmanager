using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// P0-07 (DEF-ODX): a two-Project organisation with one on-call editor at every grant scope the role templates
/// use, over a REAL SQLite database with the REAL <see cref="GrantService"/> and <see cref="HierarchyService"/>,
/// so the grant cascade itself is exercised. Mocking <c>HasGrantWithScopeAsync</c> would only prove that the
/// callers trust it, which is the wrong thing to prove for a scoping fix.
///
/// <para>Project 1: Area 1 = Molecule 1 = { DeskA (1), DeskB (2) }; Area 2 = Molecule 2 = { DeskC (3) }.<br/>
/// Project 2: Area 3 = Molecule 3 = { DeskP2 (4) }.</para>
///
/// <para>Foreign keys are OFF so a target without a desk (CompanyId 0) and a duty row whose user was deleted
/// can both exist, as they can in legacy data.</para>
/// </summary>
public sealed class OnDutyScopeWorld : IDisposable
{
    public const int Project1 = 1, Project2 = 2;
    public const int Area1 = 1, Area2 = 2, Area3 = 3;
    public const int Molecule1 = 1, Molecule2 = 2, Molecule3 = 3;
    public const int DeskA = 1, DeskB = 2, DeskC = 3, DeskP2 = 4;

    // ---- actors -------------------------------------------------------------------------------------------
    /// <summary>EditOnCallCalendar at Area 1 (ExpandToArea: the Employee/Lead/Director templates).</summary>
    public const int AreaEditor = 1;
    /// <summary>EditOnCallCalendar at DeskA (SameAsRole: the Assigner template, RoleTemplateSeed "G(8, 131, SAR)").</summary>
    public const int Assigner = 2;
    /// <summary>EditOnCallCalendar with an all-null (self) scope. No role template seeds one; a manual grant can.</summary>
    public const int SelfHolder = 3;
    /// <summary>No on-call grant (the Trainee template omits EditOnCallCalendar).</summary>
    public const int Trainee = 4;
    /// <summary>AdminAccess at Project 1 only (no on-call grant).</summary>
    public const int Admin = 5;
    /// <summary>ManageOnDuty at Molecule 1.</summary>
    public const int MoleculeManager = 6;
    /// <summary>ManageOnDuty + AssignHakamDuties at Area 3 (Project 2): the BV-13d actor.</summary>
    public const int Project2Manager = 7;
    /// <summary>EditOnCallCalendar at Project 1 (ExpandToProject), without AdminAccess.</summary>
    public const int ProjectEditor = 8;
    /// <summary>Home DeskC (Area 2): ViewAllAreas + EditOnCallCalendar at Area 2 (sees Area 1, may not edit it).</summary>
    public const int OtherAreaDirector = 9;

    // ---- targets ------------------------------------------------------------------------------------------
    public const int UserA = 10;       // DeskA, Area 1
    public const int UserB = 11;       // DeskB, Area 1
    public const int UserC = 12;       // DeskC, Area 2
    public const int UserP2 = 13;      // DeskP2, Project 2
    public const int Deskless = 14;    // CompanyId 0
    public const int MultiDesk = 15;   // home DeskC (Area 2), extra CompanyMembership in DeskA
    public const int DeletedUser = 99; // no AppUser row

    private static readonly string[] SeededGrantKeys =
    {
        "AdminAccess", "AssignHakamDuties", "AssignKatzinDuties", "ManageOnDuty", "EditOnCallCalendar", "ViewAllAreas"
    };

    public SqliteConnection Connection { get; }
    public AppDbContext Db { get; }
    public GrantService Grants { get; }

    private OnDutyScopeWorld()
    {
        Connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        Connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(Connection).Options;
        Db = new AppDbContext(options);
        SchemaTemplate.EnsureCreated(Db);
        Grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<IAuditLogService>());
    }

    public static OnDutyScopeWorld Create()
    {
        var w = new OnDutyScopeWorld();
        w.Seed();
        return w;
    }

    public void Dispose()
    {
        Db.Dispose();
        Connection.Dispose();
    }

    private void Seed()
    {
        Db.GrantTypes.AddRange(GrantTypeSeed.GetGrantTypes().Where(g => SeededGrantKeys.Contains(g.Key)));

        Db.Projects.AddRange(
            new Project { Id = Project1, Name = "P1", DisplayName = "P1" },
            new Project { Id = Project2, Name = "P2", DisplayName = "P2" });
        Db.Areas.AddRange(
            new Area { Id = Area1, ProjectId = Project1, Name = "A1", DisplayName = "Area 1" },
            new Area { Id = Area2, ProjectId = Project1, Name = "A2", DisplayName = "Area 2" },
            new Area { Id = Area3, ProjectId = Project2, Name = "A3", DisplayName = "Area 3" });
        Db.Molecules.AddRange(
            new Molecule { Id = Molecule1, AreaId = Area1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule2, AreaId = Area2, Name = "M2", DisplayName = "M2", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule3, AreaId = Area3, Name = "M3", DisplayName = "M3", Type = MoleculeType.Workforce });
        Db.Companies.AddRange(
            new Company { Id = DeskA, Name = "DeskA", Slug = "desk-a", DisplayName = "Desk A", MoleculeId = Molecule1 },
            new Company { Id = DeskB, Name = "DeskB", Slug = "desk-b", DisplayName = "Desk B", MoleculeId = Molecule1 },
            new Company { Id = DeskC, Name = "DeskC", Slug = "desk-c", DisplayName = "Desk C", MoleculeId = Molecule2 },
            new Company { Id = DeskP2, Name = "DeskP2", Slug = "desk-p2", DisplayName = "Desk P2", MoleculeId = Molecule3 });

        Db.Users.AddRange(
            User(AreaEditor, DeskA, "area-editor"),
            User(Assigner, DeskA, "assigner"),
            User(SelfHolder, DeskA, "self-holder"),
            User(Trainee, DeskA, "trainee"),
            User(Admin, DeskA, "admin"),
            User(MoleculeManager, DeskA, "molecule-manager"),
            User(Project2Manager, DeskP2, "p2-manager"),
            User(ProjectEditor, DeskA, "project-editor"),
            User(OtherAreaDirector, DeskC, "other-area-director"),
            User(UserA, DeskA, "user-a"),
            User(UserB, DeskB, "user-b"),
            User(UserC, DeskC, "user-c"),
            User(UserP2, DeskP2, "user-p2"),
            User(Deskless, 0, "deskless"),
            User(MultiDesk, DeskC, "multi-desk"));
        Db.CompanyMemberships.Add(new CompanyMembership { UserId = MultiDesk, CompanyId = DeskA, IsPrimary = false, GrantedBy = Admin });

        Db.SaveChanges();

        AddGrant(AreaEditor, "EditOnCallCalendar", areaId: Area1);
        AddGrant(Assigner, "EditOnCallCalendar", companyId: DeskA);
        AddGrant(SelfHolder, "EditOnCallCalendar");
        AddGrant(Admin, "AdminAccess", projectId: Project1);
        AddGrant(MoleculeManager, "ManageOnDuty", moleculeId: Molecule1);
        AddGrant(Project2Manager, "ManageOnDuty", areaId: Area3);
        AddGrant(Project2Manager, "AssignHakamDuties", areaId: Area3);
        AddGrant(ProjectEditor, "EditOnCallCalendar", projectId: Project1);
        AddGrant(OtherAreaDirector, "EditOnCallCalendar", areaId: Area2);
        AddGrant(OtherAreaDirector, "ViewAllAreas", projectId: Project1);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    private static AppUser User(int id, int companyId, string handle) => new()
    {
        Id = id,
        CompanyId = companyId,
        Email = $"{handle}@p007.test",
        DisplayName = handle,
        IsActive = true,
        Role = UserRole.Employee,
        Rank = MilitaryRank.Seren
    };

    private void AddGrant(int userId, string key, int? projectId = null, int? areaId = null,
        int? moleculeId = null, int? companyId = null)
    {
        var typeId = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == key).Id;
        Db.Grants.Add(new Grant
        {
            UserId = userId,
            GrantTypeId = typeId,
            ProjectId = projectId,
            AreaId = areaId,
            MoleculeId = moleculeId,
            CompanyId = companyId,
            CanOwn = true
        });
    }

    /// <summary>A real <see cref="OnDutyService"/> over this world. <paramref name="http"/> feeds the claim-based
    /// <c>CreateOnDutyAsync</c>/<c>CancelOnDutyAsync</c> overloads that the page handlers call.</summary>
    public OnDutyService NewOnDutyService(HttpContext? http = null)
    {
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.Setup(a => a.HttpContext).Returns(http);
        return new OnDutyService(
            Db,
            accessor.Object,
            Mock.Of<IDirectorService>(),
            Grants,
            NullLogger<OnDutyService>.Instance,
            Mock.Of<IFeatureFlagService>(),
            BusyServiceMockFactory.NoOp());
    }

    public static ClaimsPrincipal Principal(int userId, int companyId) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        new Claim("CompanyId", companyId.ToString(System.Globalization.CultureInfo.InvariantCulture))
    }, "p007-test"));

    public static int HomeDeskOf(int userId) => userId switch
    {
        Project2Manager or UserP2 => DeskP2,
        OtherAreaDirector or UserC or MultiDesk => DeskC,
        UserB => DeskB,
        Deskless => 0,
        _ => DeskA
    };

    public async Task<int> AddLiveDutyAsync(int userId, DateOnly date, OnDutyType type = OnDutyType.Hakam)
    {
        var row = new OnDuty { UserId = userId, Date = date, Type = type, CreatedBy = Admin, CreatedAt = DateTime.UtcNow };
        Db.OnDuties.Add(row);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return row.Id;
    }

    public Task<bool> HasActiveDutyAsync(int userId, DateOnly date, OnDutyType type = OnDutyType.Hakam)
        => Db.OnDuties.AsNoTracking().AnyAsync(o => o.UserId == userId && o.Date == date && o.Type == type && o.CanceledAt == null);

    public Task<bool> IsActiveDutyAsync(int onDutyId)
        => Db.OnDuties.AsNoTracking().AnyAsync(o => o.Id == onDutyId && o.CanceledAt == null);

    public Task<int> CountDutiesAsync() => Db.OnDuties.AsNoTracking().CountAsync();

    public async Task RevokeAllGrantsAsync(int userId)
    {
        await Db.Grants.Where(g => g.UserId == userId).ExecuteDeleteAsync();
        Db.ChangeTracker.Clear();
    }
}
