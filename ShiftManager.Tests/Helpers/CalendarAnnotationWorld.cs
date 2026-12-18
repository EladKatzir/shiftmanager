using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// FND-01: a two-Project organisation over a REAL SQLite database for the calendar identity, scope resolver, anchor
/// validator and Shifts parity tests. The REAL <see cref="GrantService"/>, <see cref="HierarchyService"/> and
/// <see cref="TenantResolver"/> run per request (<see cref="As"/>), over a context that carries the tenant query
/// filters of the request's active desk, so a missing <c>IgnoreQueryFilters()</c> on a cross-desk read shows up as a
/// failing test instead of passing on an unfiltered context.
///
/// <para>Project 1: Area 1 = { Molecule 1 Workforce = { Desk1, Desk2 }, Molecule 2 Workforce = { Desk3 },
///                             Molecule 6 Tech = { Desk6 }, Molecule 8 Workforce INACTIVE = { Desk8 } };
///            Area 2 = { Molecule 7 Workforce, no job type resolvable = { Desk7 } };
///            Area 4 INACTIVE (no molecule).<br/>
/// Project 2: Area 3 = { Molecule 4 Workforce = { Desk4 } }.</para>
///
/// <para>Job types: Alhut and Text (Area 1), P2Job (Area 3). Area 2 has none, so Molecule 7 resolves no job type.</para>
///
/// <para>Tabs: Geo (M1/Alhut, active, shift types {AlhutMorning}, desks {Desk1}); Tacti (M1/Alhut, active, empty
/// selections = everything); Old (M1/Alhut, INACTIVE, {AlhutEvening}, {Desk2}); TextTab (M1/Text, active,
/// {TextOnly}, {Desk2}); TechTab (M6/Tech, active, {TechA}, no desk).</para>
///
/// <para>Foreign keys are OFF (same as <see cref="ShiftAssignScopeWorld"/>) so only the grant types the tests read
/// need to be seeded.</para>
/// </summary>
public sealed class CalendarAnnotationWorld : IDisposable
{
    // ---- hierarchy -----------------------------------------------------------------------------------------------
    public const int Project1 = 1, Project2 = 2;
    public const int Area1 = 1, Area2 = 2, Area3 = 3, Area4Inactive = 4;
    public const int Molecule1 = 1, Molecule2 = 2, Molecule4 = 4, Molecule6Tech = 6, Molecule7NoJobTypes = 7,
        Molecule8Inactive = 8;
    public const int Desk1 = 1, Desk2 = 2, Desk3 = 3, Desk4 = 4, Desk6 = 6, Desk7 = 7, Desk8 = 8;
    public const int Alhut = 1, Text = 2, P2Job = 3;

    // ---- tabs ----------------------------------------------------------------------------------------------------
    public const int TabGeo = 1, TabTacti = 2, TabOldInactive = 3, TabText = 4, TabTech = 5;

    // ---- shift types ---------------------------------------------------------------------------------------------
    public const int AlhutMorning = 100;   // M1, Alhut (Geo's selection)
    public const int AlhutEvening = 101;   // M1, Alhut (the inactive Old tab's selection; on no active selection)
    public const int TextOnly = 102;       // M1, Text (TextTab's selection)
    public const int SharedTactical = 103; // M1, no job type: shared by the Alhut and Text calendars
    public const int HomeShared = 104;     // M1, no job type, Key HOME
    public const int OfflineAlhut = 105;   // M1, Alhut, Key OFFLINE
    public const int HomePmAlhut = 106;    // M1, Alhut, Key HOME_PM
    public const int TextEvening = 107;    // M1, Text (not on TextTab)
    public const int AreaAlhut = 110;      // Area scope, Area 1, no molecule, Alhut
    public const int AreaShared = 111;     // Area scope, Area 1, no molecule, no job type
    public const int M2Alhut = 120;        // M2, Alhut
    public const int TechA = 130;          // M6 Tech (TechTab's selection)
    public const int TechB = 131;          // M6 Tech
    public const int TechHome = 132;       // M6 Tech, Key HOME
    public const int TechOffline = 133;    // M6 Tech, Key OFFLINE
    public const int P2Shift = 140;        // M4 (Project 2), P2Job

    // ---- actors (job type null: they are on no Alhut/Text roster) -------------------------------------------------
    /// <summary>Role Owner [Desk1]; Project-scoped grants in BOTH Projects (ViewShifts, ViewAllShifts, ViewChores,
    /// EditOnCallCalendar), AdminAccess and ViewAllAreas at Project 1; may select Desk4 (Project 2).</summary>
    public const int Owner = 1;
    /// <summary>No grant [Desk1].</summary>
    public const int Employee = 2;
    /// <summary>ViewAllShifts at Molecule 1 [Desk1]: may open Desk1 and Desk2 on Team.</summary>
    public const int Lead = 3;
    /// <summary>No grant [home Desk1, extra membership Desk7 in Area 2 — switchable].</summary>
    public const int MultiDesk = 4;
    /// <summary>ViewAllAreas (Project 1 scope) [Desk1].</summary>
    public const int AreaViewer = 5;
    /// <summary>EditOnCallCalendar at Molecule 1 [Desk7, Area 2].</summary>
    public const int OnCallEditor = 6;
    /// <summary>ViewChores at Area 1 — a grant row with an AreaId that is NOT an on-call grant [Desk7, Area 2].</summary>
    public const int AreaChoreViewer = 7;
    /// <summary>AssignChores at Molecule 2 [Desk1].</summary>
    public const int ChoreAssigner = 8;
    /// <summary>No grant [Desk4, Project 2].</summary>
    public const int P2User = 9;
    /// <summary>ViewShifts at Molecule 2 [Desk1].</summary>
    public const int M2ShiftViewer = 10;

    // ---- FND-04 personas (only after SeedPersonas): REAL role-template grants, applied by the real
    // GrantService.ApplyAutoGrantsAsync from RoleTemplateSeed at the persona's own hierarchy (job type Alhut unless
    // stated). Extra grants are named. ---------------------------------------------------------------------------
    /// <summary>Employee template [Desk1].</summary>
    public const int PEmployee = 50;
    /// <summary>Lead template [Desk1].</summary>
    public const int PLead = 51;
    /// <summary>BRDirector template [Desk1].</summary>
    public const int PBRDirector = 52;
    /// <summary>MoleculeAdmin template [Desk1].</summary>
    public const int PMoleculeAdmin = 53;
    /// <summary>Assigner template [Desk1]: AssignChores area-wide, EditOnCallCalendar desk-scoped (SameAsRole).</summary>
    public const int PAssigner = 54;
    /// <summary>Trainee template, role Trainee [Desk1]: no on-call grant, no assign grant.</summary>
    public const int PTrainee = 55;
    /// <summary>Employee template, AccountType GroupUser [Desk1 + membership Desk2].</summary>
    public const int PGroupUser = 56;
    /// <summary>Employee template, AccountType Mil [Desk1 + membership Desk3 (Molecule 2) — switchable].</summary>
    public const int PMil = 57;
    /// <summary>No RoleTemplateId, but auto-granted the Employee baseline (BV-11 "nogrants") [Desk1].</summary>
    public const int PTemplateless = 58;
    /// <summary>Employee template + ManageOnDuty at Area 1 (BV-11 "emp + ManageOnDuty") [Desk1].</summary>
    public const int POnDutyManager = 59;
    /// <summary>Owner template (Project 1 grants, AdminAccess), role Owner [Desk1].</summary>
    public const int POwner = 60;
    /// <summary>MoleculeAdmin template of Molecule 2 [Desk3] — same area as Molecule 1, other molecule.</summary>
    public const int POtherMoleculeAdmin = 61;
    /// <summary>Director template, role Director [Desk2]: Desk1's Overview is a Team projection for them.</summary>
    public const int POtherDeskDirector = 62;
    /// <summary>MoleculeAdmin template of Molecule 4 [Desk4, Project 2], job type P2Job.</summary>
    public const int PP2Manager = 63;
    /// <summary>Employee template [Desk3, Molecule 2] + AssignShifts at Molecule 2 + ViewShifts at Molecule 1: a
    /// sibling-molecule assigner who can open Molecule 1's Shifts calendar (RD-03).</summary>
    public const int PSiblingAssigner = 64;
    /// <summary>MoleculeAdmin template of the Tech Molecule 6 [Desk6], no job type.</summary>
    public const int PTechAdmin = 65;
    /// <summary>Employee template [Desk6, Tech], no job type.</summary>
    public const int PTechEmployee = 66;

    /// <summary>Every FND-04 persona.</summary>
    public static readonly int[] PersonaIds =
    {
        PEmployee, PLead, PBRDirector, PMoleculeAdmin, PAssigner, PTrainee, PGroupUser, PMil, PTemplateless,
        POnDutyManager, POwner, POtherMoleculeAdmin, POtherDeskDirector, PP2Manager, PSiblingAssigner, PTechAdmin,
        PTechEmployee
    };

    // ---- subjects ------------------------------------------------------------------------------------------------
    public const int Alice = 20;  // Desk1, Alhut
    public const int Bob = 21;    // Desk2, Alhut — live AlhutMorning on D (cross-over onto Geo)
    public const int Carol = 22;  // Desk1, Text
    public const int Dan = 23;    // Desk3 (Molecule 2), Alhut
    public const int Mila = 24;   // Desk1, Alhut, AccountType Mil
    public const int Gus = 25;    // Desk1, Alhut, AccountType GroupUser
    public const int Ina = 26;    // Desk1, Alhut, inactive
    public const int Tom = 27;    // Desk6 (Tech), no job type
    public const int Noa = 28;    // Desk1, Alhut, DoesChores = false and no chore category
    public const int Eve = 29;    // Desk2, Alhut — live AlhutMorning on EveDate (D + 40)
    public const int Frank = 30;  // Desk2, Alhut — live AlhutEvening on D (on no active tab selection)
    public const int Gil = 31;    // Desk2, Alhut — live AreaShared on D (a type without molecule: not in the page's assignments)
    public const int Pat = 32;    // Desk4 (Project 2), P2Job
    public const int Hana = 33;   // Desk2, Alhut — live HomePmAlhut on D (a HOME row: on every tab)
    public const int Tali = 34;   // Desk2, Text
    public const int Rina = 35;   // Desk1, no job type, DoesChores = false but member of a chore category

    /// <summary>The anchor date of the tests (a Sunday): the Shifts week view starts on it. Also "today".</summary>
    public static readonly DateOnly D = new(2026, 12, 13);

    /// <summary>The date of Eve's only assignment: outside the week of <see cref="D"/>.</summary>
    public static readonly DateOnly EveDate = D.AddDays(40);

    public static readonly int[] AllUserIds =
    {
        Owner, Employee, Lead, MultiDesk, AreaViewer, OnCallEditor, AreaChoreViewer, ChoreAssigner, P2User,
        M2ShiftViewer, Alice, Bob, Carol, Dan, Mila, Gus, Ina, Tom, Noa, Eve, Frank, Gil, Pat, Hana, Tali, Rina
    };

    private static readonly string[] SeededGrantKeys =
    {
        "AdminAccess", "ViewShifts", "ViewAllShifts", "ViewChores", "AssignChores", "ViewAllAreas",
        "EditOnCallCalendar", "ManageOnDuty", "AssignHakamDuties", "AssignKatzinDuties"
    };

    public SqliteConnection Connection { get; }
    public DbContextOptions<AppDbContext> Options { get; }
    /// <summary>Unfiltered context for seeding and assertions.</summary>
    public AppDbContext Db { get; }

    private CalendarAnnotationWorld()
    {
        Connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        Connection.Open();
        Options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(Connection).Options;
        Db = new AppDbContext(Options);
        SchemaTemplate.EnsureCreated(Db);
    }

    public static CalendarAnnotationWorld Create()
    {
        var w = new CalendarAnnotationWorld();
        w.Seed();
        return w;
    }

    public void Dispose()
    {
        Db.Dispose();
        Connection.Dispose();
    }

    public static int HomeDeskOf(int userId) => userId switch
    {
        OnCallEditor or AreaChoreViewer => Desk7,
        P2User or Pat => Desk4,
        Bob or Eve or Frank or Gil or Hana or Tali => Desk2,
        Dan => Desk3,
        Tom => Desk6,
        POtherMoleculeAdmin or PSiblingAssigner => Desk3,
        POtherDeskDirector => Desk2,
        PP2Manager => Desk4,
        PTechAdmin or PTechEmployee => Desk6,
        _ => Desk1
    };

    /// <summary>The callers whose role claim is Owner (the TenantResolver's Owner-selector rung).</summary>
    public static bool IsOwnerRole(int userId) => userId is Owner or POwner;

    /// <summary>A context whose tenant query filters follow <paramref name="activeDesk"/>, as a request's
    /// context does in production.</summary>
    public AppDbContext ContextFor(int activeDesk) => new(Options, new FixedTenant(activeDesk));

    private void Seed()
    {
        Db.GrantTypes.AddRange(GrantTypeSeed.GetGrantTypes().Where(g => SeededGrantKeys.Contains(g.Key)));

        Db.Projects.AddRange(
            new Project { Id = Project1, Name = "P1", DisplayName = "P1" },
            new Project { Id = Project2, Name = "P2", DisplayName = "P2" });
        Db.Areas.AddRange(
            new Area { Id = Area1, ProjectId = Project1, Name = "A1", DisplayName = "Area 1" },
            new Area { Id = Area2, ProjectId = Project1, Name = "A2", DisplayName = "Area 2" },
            new Area { Id = Area3, ProjectId = Project2, Name = "A3", DisplayName = "Area 3" },
            new Area { Id = Area4Inactive, ProjectId = Project1, Name = "A4", DisplayName = "Area 4", IsActive = false });
        Db.Molecules.AddRange(
            Mol(Molecule1, Area1, MoleculeType.Workforce),
            Mol(Molecule2, Area1, MoleculeType.Workforce),
            Mol(Molecule4, Area3, MoleculeType.Workforce),
            Mol(Molecule6Tech, Area1, MoleculeType.Tech),
            Mol(Molecule7NoJobTypes, Area2, MoleculeType.Workforce),
            Mol(Molecule8Inactive, Area1, MoleculeType.Workforce, active: false));
        Db.Companies.AddRange(
            Desk(Desk1, Molecule1), Desk(Desk2, Molecule1), Desk(Desk3, Molecule2), Desk(Desk4, Molecule4),
            Desk(Desk6, Molecule6Tech), Desk(Desk7, Molecule7NoJobTypes), Desk(Desk8, Molecule8Inactive));
        Db.JobTypes.AddRange(
            new JobType { Id = Alhut, AreaId = Area1, Name = "Alhut", DisplayName = "Alhut" },
            new JobType { Id = Text, AreaId = Area1, Name = "Text", DisplayName = "Text" },
            new JobType { Id = P2Job, AreaId = Area3, Name = "P2Job", DisplayName = "P2Job" });

        Db.ShiftTypes.AddRange(
            Type(AlhutMorning, "FND_ALHUT_MORNING", ShiftScope.Molecule, Molecule1, Alhut, start: 7),
            Type(AlhutEvening, "FND_ALHUT_EVENING", ShiftScope.Molecule, Molecule1, Alhut, start: 15),
            Type(TextOnly, "FND_TEXT_ONLY", ShiftScope.Molecule, Molecule1, Text, start: 8),
            Type(SharedTactical, "FND_SHARED_TACTICAL", ShiftScope.Molecule, Molecule1, null, start: 6),
            Type(HomeShared, ShiftType.KEY_HOME, ShiftScope.Molecule, Molecule1, null, start: 0),
            Type(OfflineAlhut, ShiftType.KEY_OFFLINE, ShiftScope.Molecule, Molecule1, Alhut, start: 1),
            Type(HomePmAlhut, ShiftType.KEY_HOME_PM, ShiftScope.Molecule, Molecule1, Alhut, start: 16),
            Type(TextEvening, "FND_TEXT_EVENING", ShiftScope.Molecule, Molecule1, Text, start: 17),
            Type(AreaAlhut, "FND_AREA_ALHUT", ShiftScope.Area, null, Alhut, start: 9, areaId: Area1),
            Type(AreaShared, "FND_AREA_SHARED", ShiftScope.Area, null, null, start: 10, areaId: Area1),
            Type(M2Alhut, "FND_M2_ALHUT", ShiftScope.Molecule, Molecule2, Alhut, start: 7),
            Type(TechA, "FND_TECH_A", ShiftScope.Molecule, Molecule6Tech, null, start: 7),
            Type(TechB, "FND_TECH_B", ShiftScope.Molecule, Molecule6Tech, null, start: 15),
            Type(TechHome, ShiftType.KEY_HOME, ShiftScope.Molecule, Molecule6Tech, null, start: 0),
            Type(TechOffline, ShiftType.KEY_OFFLINE, ShiftScope.Molecule, Molecule6Tech, null, start: 1),
            Type(P2Shift, "FND_P2", ShiftScope.Molecule, Molecule4, P2Job, start: 7));

        Db.ShiftTabs.AddRange(
            Tab(TabGeo, Molecule1, Alhut, "Geo", sort: 0),
            Tab(TabTacti, Molecule1, Alhut, "Tacti", sort: 1),
            Tab(TabOldInactive, Molecule1, Alhut, "Old", sort: 2, active: false),
            Tab(TabText, Molecule1, Text, "TextTab", sort: 0),
            Tab(TabTech, Molecule6Tech, null, "TechTab", sort: 0));
        Db.ShiftTabShiftTypes.AddRange(
            new ShiftTabShiftType { ShiftTabId = TabGeo, ShiftTypeId = AlhutMorning },
            new ShiftTabShiftType { ShiftTabId = TabOldInactive, ShiftTypeId = AlhutEvening },
            new ShiftTabShiftType { ShiftTabId = TabText, ShiftTypeId = TextOnly },
            new ShiftTabShiftType { ShiftTabId = TabTech, ShiftTypeId = TechA });
        Db.ShiftTabCompanies.AddRange(
            new ShiftTabCompany { ShiftTabId = TabGeo, CompanyId = Desk1 },
            new ShiftTabCompany { ShiftTabId = TabOldInactive, CompanyId = Desk2 },
            new ShiftTabCompany { ShiftTabId = TabText, CompanyId = Desk2 });

        foreach (var id in new[]
                 {
                     Owner, Employee, Lead, MultiDesk, AreaViewer, OnCallEditor, AreaChoreViewer, ChoreAssigner, P2User,
                     M2ShiftViewer
                 })
        {
            Db.Users.Add(User(id, jobTypeId: null, role: id == Owner ? UserRole.Owner : UserRole.Employee));
        }
        Db.Users.AddRange(
            User(Alice, Alhut), User(Bob, Alhut), User(Carol, Text), User(Dan, Alhut),
            User(Mila, Alhut, account: AccountType.Mil), User(Gus, Alhut, account: AccountType.GroupUser),
            User(Ina, Alhut, active: false), User(Tom, jobTypeId: null), User(Noa, Alhut, doesChores: false),
            User(Eve, Alhut), User(Frank, Alhut), User(Gil, Alhut), User(Pat, P2Job), User(Hana, Alhut),
            User(Tali, Text), User(Rina, jobTypeId: null, doesChores: false));
        Db.ChoreCategories.Add(new ChoreCategory { Id = 1, MoleculeId = Molecule1, Name = "FND01", DisplayName = "FND01" });
        Db.UserChoreCategories.Add(new UserChoreCategory { UserId = Rina, ChoreCategoryId = 1 });
        Db.CompanyMemberships.Add(new CompanyMembership { UserId = MultiDesk, CompanyId = Desk7, IsPrimary = false, GrantedBy = Owner });
        Db.CompanyMemberships.Add(new CompanyMembership { UserId = Owner, CompanyId = Desk4, IsPrimary = false, GrantedBy = Owner });

        Db.OnDutyTypeConfigs.AddRange(
            new OnDutyTypeConfig { Id = 1, TypeValue = 5, NameEn = "Katzin", NameHe = "קצין", IsActive = true },
            new OnDutyTypeConfig { Id = 2, TypeValue = 6, NameEn = "Retired", NameHe = "ישן", IsActive = false });

        Db.SaveChanges();

        foreach (var project in new[] { Project1, Project2 })
        {
            AddGrant(Owner, "ViewShifts", projectId: project);
            AddGrant(Owner, "ViewAllShifts", projectId: project);
            AddGrant(Owner, "ViewChores", projectId: project);
            AddGrant(Owner, "EditOnCallCalendar", projectId: project);
        }
        AddGrant(Owner, "AdminAccess", projectId: Project1);
        AddGrant(Owner, "ViewAllAreas", projectId: Project1);
        AddGrant(Lead, "ViewAllShifts", moleculeId: Molecule1);
        AddGrant(AreaViewer, "ViewAllAreas", projectId: Project1);
        AddGrant(OnCallEditor, "EditOnCallCalendar", moleculeId: Molecule1);
        AddGrant(AreaChoreViewer, "ViewChores", areaId: Area1);
        AddGrant(ChoreAssigner, "AssignChores", moleculeId: Molecule2);
        AddGrant(M2ShiftViewer, "ViewShifts", moleculeId: Molecule2);
        Db.SaveChanges();

        AddAssignment(AlhutMorning, D, Desk2, Bob);
        AddAssignment(AlhutMorning, EveDate, Desk2, Eve);
        AddAssignment(AlhutEvening, D, Desk2, Frank);
        AddAssignment(AreaShared, D, Desk2, Gil);
        AddAssignment(HomePmAlhut, D, Desk2, Hana);
        Db.ChangeTracker.Clear();
    }

    /// <summary>Adds one live instance of <paramref name="shiftTypeId"/> on <paramref name="date"/> stamped on
    /// <paramref name="companyId"/>, with one slot held by <paramref name="userId"/>.</summary>
    public void AddAssignment(int shiftTypeId, DateOnly date, int companyId, int userId)
    {
        var instance = new ShiftInstance
        {
            CompanyId = companyId,
            ShiftTypeId = shiftTypeId,
            WorkDate = date,
            Name = "FND01",
            StaffingRequired = 1
        };
        Db.ShiftInstances.Add(instance);
        Db.SaveChanges();
        Db.ShiftAssignments.Add(new ShiftAssignment { ShiftInstanceId = instance.Id, CompanyId = companyId, UserId = userId });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    /// <summary>
    /// FND-04: adds the remaining grant types, the real role templates (<see cref="RoleTemplateSeed"/>) and the
    /// <see cref="PersonaIds"/> users, then applies each persona's template through the real
    /// <see cref="GrantService.ApplyAutoGrantsAsync"/> at the persona's hierarchy — the grants production gives them.
    /// Opt-in, so the FND-01 world stays exactly as its tests expect.
    /// </summary>
    public async Task SeedPersonasAsync()
    {
        Db.GrantTypes.AddRange(GrantTypeSeed.GetGrantTypes().Where(g => !SeededGrantKeys.Contains(g.Key)));
        Db.RoleTemplates.AddRange(RoleTemplateSeed.GetRoleTemplates());
        Db.RoleTemplateGrants.AddRange(RoleTemplateSeed.GetRoleTemplateGrants());

        Db.Users.AddRange(
            User(PEmployee, Alhut), User(PLead, Alhut), User(PBRDirector, Alhut), User(PMoleculeAdmin, Alhut),
            User(PAssigner, Alhut, role: UserRole.Assigner), User(PTrainee, Alhut, role: UserRole.Trainee),
            User(PGroupUser, Alhut, account: AccountType.GroupUser), User(PMil, Alhut, account: AccountType.Mil),
            User(PTemplateless, Alhut), User(POnDutyManager, Alhut), User(POwner, Alhut, role: UserRole.Owner),
            User(POtherMoleculeAdmin, Alhut), User(POtherDeskDirector, Alhut, role: UserRole.Director),
            User(PP2Manager, P2Job), User(PSiblingAssigner, Alhut), User(PTechAdmin, jobTypeId: null),
            User(PTechEmployee, jobTypeId: null));
        Db.CompanyMemberships.AddRange(
            new CompanyMembership { UserId = PGroupUser, CompanyId = Desk2, IsPrimary = false, GrantedBy = Owner },
            new CompanyMembership { UserId = PMil, CompanyId = Desk3, IsPrimary = false, GrantedBy = Owner });
        Db.SaveChanges();

        const int employee = 1, brDirector = 2, lead = 3, director = 5, moleculeAdmin = 7, assigner = 8, owner = 11,
            trainee = 12;
        var templates = new (int UserId, int TemplateId)[]
        {
            (PEmployee, employee), (PLead, lead), (PBRDirector, brDirector), (PMoleculeAdmin, moleculeAdmin),
            (PAssigner, assigner), (PTrainee, trainee), (PGroupUser, employee), (PMil, employee),
            (PTemplateless, employee), (POnDutyManager, employee), (POwner, owner),
            (POtherMoleculeAdmin, moleculeAdmin), (POtherDeskDirector, director), (PP2Manager, moleculeAdmin),
            (PSiblingAssigner, employee), (PTechAdmin, moleculeAdmin), (PTechEmployee, employee)
        };
        var grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<IAuditLogService>());
        foreach (var (userId, templateId) in templates)
        {
            var desk = HomeDeskOf(userId);
            var (project, area, molecule) = desk switch
            {
                Desk3 => (Project1, Area1, Molecule2),
                Desk4 => (Project2, Area3, Molecule4),
                Desk6 => (Project1, Area1, Molecule6Tech),
                _ => (Project1, Area1, Molecule1)
            };
            int? jobType = desk switch { Desk4 => P2Job, Desk6 => null, _ => Alhut };
            await grants.ApplyAutoGrantsAsync(userId, templateId, new GrantScope(
                ProjectId: project, AreaId: area, MoleculeId: molecule, CompanyId: desk, JobTypeId: jobType));
        }
        // Only the template-less account keeps no RoleTemplateId (its grants are the Employee baseline).
        foreach (var (userId, templateId) in templates.Where(t => t.UserId != PTemplateless))
            Db.Users.Single(u => u.Id == userId).RoleTemplateId = templateId;

        AddGrant(POnDutyManager, "ManageOnDuty", areaId: Area1);
        AddGrant(PSiblingAssigner, "AssignShifts", moleculeId: Molecule2);
        AddGrant(PSiblingAssigner, "ViewShifts", moleculeId: Molecule1);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    /// <summary>Removes every <paramref name="grantKey"/> row of <paramref name="userId"/>.</summary>
    public void RevokeAll(int userId, string grantKey)
    {
        var typeId = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == grantKey).Id;
        Db.Grants.RemoveRange(Db.Grants.Where(g => g.UserId == userId && g.GrantTypeId == typeId));
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    /// <summary>Adds a (non-primary) desk membership, so the user may switch to <paramref name="companyId"/>.</summary>
    public void AddMembership(int userId, int companyId)
    {
        Db.CompanyMemberships.Add(new CompanyMembership { UserId = userId, CompanyId = companyId, IsPrimary = false, GrantedBy = Owner });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    /// <summary>Adds one grant row (CanOwn) to <paramref name="userId"/>; all-null scope = a self-scoped grant.</summary>
    public void Grant(int userId, string grantKey, int? projectId = null, int? areaId = null, int? moleculeId = null,
        int? companyId = null)
    {
        AddGrant(userId, grantKey, projectId, areaId, moleculeId, companyId);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    private static Molecule Mol(int id, int areaId, MoleculeType type, bool active = true) => new()
    {
        Id = id,
        AreaId = areaId,
        Name = string.Create(CultureInfo.InvariantCulture, $"M{id}"),
        DisplayName = string.Create(CultureInfo.InvariantCulture, $"M{id}"),
        Type = type,
        IsActive = active
    };

    private static Company Desk(int id, int moleculeId) => new()
    {
        Id = id,
        Name = string.Create(CultureInfo.InvariantCulture, $"Desk{id}"),
        Slug = string.Create(CultureInfo.InvariantCulture, $"desk{id}"),
        DisplayName = string.Create(CultureInfo.InvariantCulture, $"Desk{id}"),
        MoleculeId = moleculeId
    };

    private static ShiftType Type(int id, string key, ShiftScope scope, int? moleculeId, int? jobTypeId, int start,
        int? areaId = null) => new()
    {
        Id = id,
        Key = key,
        NameEn = string.Create(CultureInfo.InvariantCulture, $"{key}-{id}"),
        Scope = scope,
        MoleculeId = moleculeId,
        AreaId = areaId,
        JobTypeId = jobTypeId,
        Start = new TimeOnly(start, 0),
        End = new TimeOnly((start + 8) % 24, 0)
    };

    private static ShiftTab Tab(int id, int moleculeId, int? jobTypeId, string name, int sort, bool active = true) => new()
    {
        Id = id,
        MoleculeId = moleculeId,
        JobTypeId = jobTypeId,
        NameEn = name,
        NameHe = name + " he",
        SortOrder = sort,
        IsActive = active
    };

    private static AppUser User(int id, int? jobTypeId, UserRole role = UserRole.Employee,
        AccountType account = AccountType.Standard, bool active = true, bool doesChores = true) => new()
    {
        Id = id,
        CompanyId = HomeDeskOf(id),
        Email = string.Create(CultureInfo.InvariantCulture, $"u{id}@fnd01.test"),
        DisplayName = string.Create(CultureInfo.InvariantCulture, $"User {id:D2}"),
        IsActive = active,
        DoesShifts = true,
        DoesChores = doesChores,
        AccountType = account,
        JobTypeId = jobTypeId,
        Role = role,
        Rank = MilitaryRank.Seren
    };

    private void AddGrant(int userId, string key, int? projectId = null, int? areaId = null, int? moleculeId = null,
        int? companyId = null)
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

    // ---- requests -------------------------------------------------------------------------------------------------

    /// <summary>One authenticated request by <paramref name="userId"/>. <paramref name="switchedDesk"/> is the desk
    /// the caller switched to: the Owner selector for the Owner, the member cookie (validated against the
    /// MemberCompanyIds claim) for everyone else — the real <see cref="TenantResolver"/> rungs.</summary>
    public Caller As(int userId, int? switchedDesk = null) => new(this, userId, switchedDesk);

    public sealed class Caller : IDisposable
    {
        private readonly ServiceProvider _requestServices;

        public int UserId { get; }
        public HttpContext Http { get; }
        public ITenantResolver Tenant { get; }
        /// <summary>The request's context: tenant query filters follow the request's active desk.</summary>
        public AppDbContext Db { get; }
        public GrantService Grants { get; }
        public HierarchyService Hierarchy { get; }

        internal Caller(CalendarAnnotationWorld world, int userId, int? switchedDesk)
        {
            UserId = userId;
            var home = HomeDeskOf(userId);
            var isOwner = IsOwnerRole(userId);
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)),
                new(ClaimTypes.Name, string.Create(CultureInfo.InvariantCulture, $"u{userId}@fnd01.test")),
                new(ClaimTypes.Role, isOwner ? nameof(UserRole.Owner) : nameof(UserRole.Employee)),
                new("CompanyId", home.ToString(CultureInfo.InvariantCulture))
            };
            Http = new DefaultHttpContext();
            var owners = new Mock<IOwnerCompanySelectorService>();
            owners.Setup(o => o.GetSelectedCompanyId()).Returns(isOwner ? switchedDesk : null);
            var services = new ServiceCollection();
            services.AddSingleton(owners.Object);
            _requestServices = services.BuildServiceProvider();
            Http.RequestServices = _requestServices;
            if (!isOwner && switchedDesk is int desk)
            {
                claims.Add(new Claim("MemberCompanyIds", string.Create(CultureInfo.InvariantCulture, $"{home},{desk}")));
                Http.Request.Headers["Cookie"] = string.Create(CultureInfo.InvariantCulture, $"member_selected_company={desk}");
            }
            Http.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "fnd01-test"));

            Tenant = new TenantResolver(new HttpContextAccessor { HttpContext = Http });
            Db = new AppDbContext(world.Options, Tenant);
            Hierarchy = new HierarchyService(Db);
            Grants = new GrantService(Db, Hierarchy, Mock.Of<IAuditLogService>());
        }

        public void Dispose()
        {
            Db.Dispose();
            _requestServices.Dispose();
        }
    }

    // ---- services under test --------------------------------------------------------------------------------------

    /// <summary>The anchor validator over <paramref name="db"/> with the real job-type, tab and on-duty services;
    /// "today" is <see cref="D"/> unless <paramref name="time"/> says otherwise.</summary>
    public static CalendarAnchorValidator Validator(AppDbContext db, TimeProvider? time = null) =>
        new(db, JobTypes(db), new ShiftTabService(db), OnDuty(db), time ?? new FixedTime(D));

    /// <summary>The scope resolver for one request (its context, tenant resolver and grant service).</summary>
    public static CalendarScopeResolver Resolver(Caller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return new CalendarScopeResolver(caller.Db, caller.Tenant, caller.Grants, JobTypes(caller.Db));
    }

    /// <summary>FND-04: the annotation authorizer for one request, over the request's context, tenant resolver and
    /// grant service, with the REAL P0-09 <see cref="ShiftAssignScope"/>, the REAL P0-07 <see cref="OnDutyService"/>
    /// (its grant service is the request's), the real resolver and the real validator (unless one is given).</summary>
    public static CalendarAnnotationAuthorizer Authorizer(Caller caller, ICalendarAnchorValidator? validator = null)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var accessor = new HttpContextAccessor { HttpContext = caller.Http };
        var assignScope = new ShiftAssignScope(caller.Db, caller.Grants, caller.Tenant, accessor);
        var onDuty = new OnDutyService(caller.Db, accessor, Mock.Of<IDirectorService>(), caller.Grants,
            NullLogger<OnDutyService>.Instance, Mock.Of<IFeatureFlagService>(), Mock.Of<IBusyService>());
        var jobTypes = JobTypes(caller.Db);
        return new CalendarAnnotationAuthorizer(caller.Db, caller.Grants, jobTypes, Resolver(caller),
            validator ?? Validator(caller.Db), assignScope, onDuty);
    }

    public static JobTypeService JobTypes(AppDbContext db) =>
        new(db, new HierarchyService(db), NullLogger<JobTypeService>.Instance, Mock.Of<IStringLocalizer<SharedResources>>());

    private static OnDutyService OnDuty(AppDbContext db) =>
        new(db, Mock.Of<IHttpContextAccessor>(), Mock.Of<IDirectorService>(), Mock.Of<IGrantService>(),
            NullLogger<OnDutyService>.Instance, Mock.Of<IFeatureFlagService>(), Mock.Of<IBusyService>());

    /// <summary>A clock that always reads noon UTC of one day (the local zone is UTC).</summary>
    public sealed class FixedTime : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTime(DateOnly today) =>
            _now = new DateTimeOffset(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>A tenant resolver pinned to one desk (for contexts that belong to no particular caller).</summary>
    public sealed class FixedTenant : ITenantResolver
    {
        private int _companyId;

        public FixedTenant(int companyId) => _companyId = companyId;

        public int GetCurrentTenantId() => _companyId;

        public void SetCurrentTenantId(int companyId) => _companyId = companyId;

        public bool HasTenant() => _companyId > 0;

        public int? GetDirectorSelectedMoleculeId() => null;
    }
}
