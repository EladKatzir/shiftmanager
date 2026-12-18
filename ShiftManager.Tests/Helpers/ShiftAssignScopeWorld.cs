using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Pages.Assignments;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Remediation;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// P0-09 (DEF-AES): a two-Project organisation over a REAL SQLite database with the REAL <see cref="GrantService"/>,
/// <see cref="HierarchyService"/>, <see cref="TenantResolver"/> and <see cref="CompanyContext"/>, so the grant
/// cascade, the switcher-aware desk and the tenant query filters are all exercised (mocking HasGrantWithScopeAsync
/// would only prove that callers trust it).
///
/// <para>Project 1: Area 1 = { Molecule 1 = { DeskA1 (1), DeskA2 (2), HqM1 (3, HQ) },
///                             Molecule 2 = { HqM2 (4, HQ), DeskB1 (5), DeskB2 (6) } };
///            Area 2 = { Molecule 3 = { DeskC (7) }, Molecule 5 = { HqM5 (9, HQ only) }, Molecule 6 = { no desk } }.<br/>
/// Project 2: Area 3 = { Molecule 4 = { DeskP2 (8) } }.</para>
///
/// <para>Page models are built by <see cref="ActivatorUtilities"/> from a per-request service provider, exactly as
/// the app's DI builds them, over a per-request <see cref="AppDbContext"/> that carries the tenant query filters
/// (the switcher-aware desk of the request). The world's own <see cref="Db"/> has no filters and is used for
/// seeding and for assertions.</para>
///
/// <para>The P0-09 scope service is registered by name (<see cref="RegisterShiftAssignScope"/>) so this file and the
/// page/draft behaviour classes compile against the code BEFORE the fix and fail there on assertions (TDD RED);
/// after the fix the page models' constructors require the service, so the lookup cannot silently skip it.</para>
/// </summary>
public sealed class ShiftAssignScopeWorld : IDisposable
{
    // ---- hierarchy -----------------------------------------------------------------------------------------------
    public const int Project1 = 1, Project2 = 2;
    public const int Area1 = 1, Area2 = 2, Area3 = 3;
    public const int Molecule1 = 1, Molecule2 = 2, Molecule3 = 3, Molecule4 = 4, Molecule5 = 5, Molecule6 = 6;
    public const int DeskA1 = 1, DeskA2 = 2, HqM1 = 3, HqM2 = 4, DeskB1 = 5, DeskB2 = 6, DeskC = 7, DeskP2 = 8, HqM5 = 9;
    public const int Alhut = 1, Text = 2;

    // ---- actors (home desk in brackets) ---------------------------------------------------------------------------
    /// <summary>AdminAccess at Project 1 [DeskA1]. AdminAccess is accepted as unscoped (RD-04).</summary>
    public const int Admin = 1;
    /// <summary>AssignShifts at Molecule 1 (ExpandToMolecule: Lead / MoleculeAdmin) [DeskA1]; ViewShifts Molecule 1.</summary>
    public const int M1Admin = 2;
    /// <summary>AssignShifts at Molecule 2 [DeskB1]; ViewShifts Molecule 2.</summary>
    public const int M2Admin = 3;
    /// <summary>AssignShifts at Area 1 (ExpandToArea: AreaAdmin) [DeskA1 — outside Molecule 2]; ViewShifts Area 1.</summary>
    public const int AreaAdmin = 4;
    /// <summary>AssignShifts at DeskA1 + a department (SameAsRole: DepartmentLead, RoleTemplateSeed G(9, 137, SAR)) [DeskA1].</summary>
    public const int DeptLead = 5;
    /// <summary>AssignShifts at Molecule 1 restricted to job type Alhut [DeskA1].</summary>
    public const int AlhutLead = 6;
    /// <summary>AssignShifts at Area 2 [DeskC].</summary>
    public const int OtherAreaAdmin = 7;
    /// <summary>AssignShifts at Project 2 while the holder's own desk is in Project 1 [DeskA1].</summary>
    public const int ForeignProjectHolder = 8;
    /// <summary>AssignShifts with an all-null (self) scope [DeskA1].</summary>
    public const int SelfHolder = 9;
    /// <summary>No grant at all [DeskA1].</summary>
    public const int NoGrant = 10;
    /// <summary>AssignShifts at Molecule 1 [home DeskA1, extra membership DeskA2 — switchable].</summary>
    public const int MultiDesk = 11;
    /// <summary>AssignShifts at Project 1 [DeskC, Area 2].</summary>
    public const int Project1Holder = 12;
    /// <summary>AssignShifts at DeskA1 restricted to job type Alhut [DeskA1].</summary>
    public const int AlhutDeskLead = 13;
    /// <summary>ViewShifts at Area 1 but AssignShifts only at Molecule 1 [DeskA1].</summary>
    public const int AreaViewerM1Assigner = 14;
    /// <summary>AssignShifts at Molecule 2 [DeskB2 — the molecule's OTHER desk]; ViewShifts Molecule 2.</summary>
    public const int M2AdminB2 = 15;

    // ---- assignees ------------------------------------------------------------------------------------------------
    public const int EmpA1 = 20, EmpA2 = 21, EmpB2 = 22, EmpC = 23, EmpHqM2 = 24, EmpP2 = 25, EmpB1 = 26;

    // ---- shift types ----------------------------------------------------------------------------------------------
    public const int StM1 = 100;           // Molecule scope, Molecule 1, Alhut
    public const int StM2 = 101;           // Molecule scope, Molecule 2, Alhut
    public const int StM1Text = 102;       // Molecule scope, Molecule 1, Text
    public const int StM1Shared = 103;     // Molecule scope, Molecule 1, no job type (shared / Tech shape)
    public const int StCompanyA2 = 104;    // CompanyId DeskA2 AND Scope = Molecule (ShiftScopeRedesign leftover shape)
    public const int StAreaWithMol = 105;  // Area scope, Area 1, creator MoleculeId = Molecule 1, Alhut
    public const int StAreaNoMol = 106;    // Area scope, Area 1, no MoleculeId, Alhut
    public const int StAreaShared = 107;   // Area scope, Area 1, no MoleculeId, no job type
    public const int StArea2 = 108;        // Area scope, Area 2, MoleculeId = Molecule 3, Alhut
    public const int StM6 = 109;           // Molecule scope, Molecule 6 (a molecule without any desk), Alhut
    public const int StM5 = 110;           // Molecule scope, Molecule 5 (HQ-only molecule), Alhut

    public static readonly DateOnly D = new(2026, 12, 13);

    private static readonly string[] SeededGrantKeys = { "AdminAccess", "AssignShifts", "ViewShifts" };

    public SqliteConnection Connection { get; }
    public DbContextOptions<AppDbContext> Options { get; }
    /// <summary>Unfiltered context for seeding and assertions.</summary>
    public AppDbContext Db { get; }
    public GrantService Grants { get; }

    private ShiftAssignScopeWorld()
    {
        Connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        Connection.Open();
        Options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(Connection).Options;
        Db = new AppDbContext(Options);
        SchemaTemplate.EnsureCreated(Db);
        Grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<IAuditLogService>());
    }

    public static ShiftAssignScopeWorld Create()
    {
        var w = new ShiftAssignScopeWorld();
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
        M2Admin or EmpB1 => DeskB1,
        EmpB2 or M2AdminB2 => DeskB2,
        OtherAreaAdmin or Project1Holder or EmpC => DeskC,
        EmpA2 => DeskA2,
        EmpHqM2 => HqM2,
        EmpP2 => DeskP2,
        _ => DeskA1
    };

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
            new Molecule { Id = Molecule2, AreaId = Area1, Name = "M2", DisplayName = "M2", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule3, AreaId = Area2, Name = "M3", DisplayName = "M3", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule4, AreaId = Area3, Name = "M4", DisplayName = "M4", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule5, AreaId = Area2, Name = "M5", DisplayName = "M5", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule6, AreaId = Area2, Name = "M6", DisplayName = "M6", Type = MoleculeType.Workforce });
        Db.Companies.AddRange(
            Desk(DeskA1, "DeskA1", Molecule1),
            Desk(DeskA2, "DeskA2", Molecule1),
            Desk(HqM1, "HqM1", Molecule1, hq: true),
            Desk(HqM2, "HqM2", Molecule2, hq: true),
            Desk(DeskB1, "DeskB1", Molecule2),
            Desk(DeskB2, "DeskB2", Molecule2),
            Desk(DeskC, "DeskC", Molecule3),
            Desk(DeskP2, "DeskP2", Molecule4),
            Desk(HqM5, "HqM5", Molecule5, hq: true));
        Db.JobTypes.AddRange(
            new JobType { Id = Alhut, AreaId = Area1, Name = "Alhut", DisplayName = "Alhut" },
            new JobType { Id = Text, AreaId = Area1, Name = "Text", DisplayName = "Text" });

        foreach (var id in new[]
                 {
                     Admin, M1Admin, M2Admin, AreaAdmin, DeptLead, AlhutLead, OtherAreaAdmin, ForeignProjectHolder,
                     SelfHolder, NoGrant, MultiDesk, Project1Holder, AlhutDeskLead, AreaViewerM1Assigner, M2AdminB2,
                     EmpA1, EmpA2, EmpB2, EmpC, EmpHqM2, EmpP2, EmpB1
                 })
        {
            Db.Users.Add(User(id, HomeDeskOf(id)));
        }
        Db.CompanyMemberships.Add(new CompanyMembership { UserId = MultiDesk, CompanyId = DeskA2, IsPrimary = false, GrantedBy = Admin });

        Db.ShiftTypes.AddRange(
            Type(StM1, "P009_M1", ShiftScope.Molecule, moleculeId: Molecule1, jobTypeId: Alhut),
            Type(StM2, "P009_M2", ShiftScope.Molecule, moleculeId: Molecule2, jobTypeId: Alhut),
            Type(StM1Text, "P009_M1_TEXT", ShiftScope.Molecule, moleculeId: Molecule1, jobTypeId: Text),
            Type(StM1Shared, "P009_M1_SHARED", ShiftScope.Molecule, moleculeId: Molecule1, jobTypeId: null),
            Type(StCompanyA2, "P009_CO_A2", ShiftScope.Molecule, moleculeId: Molecule1, jobTypeId: Alhut, companyId: DeskA2),
            Type(StAreaWithMol, "P009_AREA_M1", ShiftScope.Area, moleculeId: Molecule1, jobTypeId: Alhut, areaId: Area1),
            Type(StAreaNoMol, "P009_AREA", ShiftScope.Area, moleculeId: null, jobTypeId: Alhut, areaId: Area1),
            Type(StAreaShared, "P009_AREA_SHARED", ShiftScope.Area, moleculeId: null, jobTypeId: null, areaId: Area1),
            Type(StArea2, "P009_AREA2", ShiftScope.Area, moleculeId: Molecule3, jobTypeId: Alhut, areaId: Area2),
            Type(StM6, "P009_M6", ShiftScope.Molecule, moleculeId: Molecule6, jobTypeId: Alhut),
            Type(StM5, "P009_M5", ShiftScope.Molecule, moleculeId: Molecule5, jobTypeId: Alhut));

        Db.SaveChanges();

        AddGrant(Admin, "AdminAccess", projectId: Project1);
        AddGrant(M1Admin, "AssignShifts", moleculeId: Molecule1);
        AddGrant(M1Admin, "ViewShifts", moleculeId: Molecule1);
        AddGrant(M2Admin, "AssignShifts", moleculeId: Molecule2);
        AddGrant(M2Admin, "ViewShifts", moleculeId: Molecule2);
        AddGrant(AreaAdmin, "AssignShifts", areaId: Area1);
        AddGrant(AreaAdmin, "ViewShifts", areaId: Area1);
        AddGrant(DeptLead, "AssignShifts", companyId: DeskA1, departmentId: 1);
        AddGrant(DeptLead, "ViewShifts", companyId: DeskA1, departmentId: 1);
        AddGrant(AlhutLead, "AssignShifts", moleculeId: Molecule1, jobTypeId: Alhut);
        AddGrant(OtherAreaAdmin, "AssignShifts", areaId: Area2);
        AddGrant(OtherAreaAdmin, "ViewShifts", areaId: Area2);
        AddGrant(ForeignProjectHolder, "AssignShifts", projectId: Project2);
        AddGrant(SelfHolder, "AssignShifts");
        AddGrant(MultiDesk, "AssignShifts", moleculeId: Molecule1);
        AddGrant(MultiDesk, "ViewShifts", moleculeId: Molecule1);
        AddGrant(Project1Holder, "AssignShifts", projectId: Project1);
        AddGrant(AlhutDeskLead, "AssignShifts", companyId: DeskA1, jobTypeId: Alhut);
        AddGrant(AreaViewerM1Assigner, "AssignShifts", moleculeId: Molecule1);
        AddGrant(AreaViewerM1Assigner, "ViewShifts", areaId: Area1);
        AddGrant(M2AdminB2, "AssignShifts", moleculeId: Molecule2);
        AddGrant(M2AdminB2, "ViewShifts", moleculeId: Molecule2);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    private static Company Desk(int id, string name, int moleculeId, bool hq = false) => new()
    {
        Id = id,
        Name = name,
        Slug = name.ToLowerInvariant(),
        DisplayName = name,
        MoleculeId = moleculeId,
        IsHeadquarters = hq
    };

    private static ShiftType Type(int id, string key, ShiftScope scope, int? moleculeId, int? jobTypeId,
        int? areaId = null, int? companyId = null) => new()
    {
        Id = id,
        Key = key,
        NameEn = key,
        Scope = scope,
        MoleculeId = moleculeId,
        AreaId = areaId,
        CompanyId = companyId,
        JobTypeId = jobTypeId,
        Start = new TimeOnly(8, 0),
        End = new TimeOnly(16, 0)
    };

    /// <summary>A shift type with neither a company, a molecule nor an area. The CK_ShiftType_*_Scope check
    /// constraints keep such a row out of the database, so it exists only as an object (defence in depth).</summary>
    public static ShiftType NoScopeType() => new()
    {
        Id = 999,
        Key = "P009_NOSCOPE",
        Scope = ShiftScope.Molecule,
        JobTypeId = Alhut,
        Start = new TimeOnly(8, 0),
        End = new TimeOnly(16, 0)
    };

    private static AppUser User(int id, int companyId) => new()
    {
        Id = id,
        CompanyId = companyId,
        Email = string.Create(CultureInfo.InvariantCulture, $"u{id}@p009.test"),
        DisplayName = string.Create(CultureInfo.InvariantCulture, $"User {id}"),
        IsActive = true,
        DoesShifts = true,
        JobTypeId = Alhut,
        Role = UserRole.Employee,
        Rank = MilitaryRank.Seren
    };

    private void AddGrant(int userId, string key, int? projectId = null, int? areaId = null,
        int? moleculeId = null, int? companyId = null, int? departmentId = null, int? jobTypeId = null)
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
            DepartmentId = departmentId,
            JobTypeId = jobTypeId,
            CanOwn = true
        });
    }

    // ---- data helpers ---------------------------------------------------------------------------------------------

    /// <summary>Slot list for <see cref="AddInstance"/>: (user id or null, slot desk or null = the instance desk).</summary>
    public static (int? UserId, int? SlotDesk)[] Slots(params (int? UserId, int? SlotDesk)[] slots) => slots;

    /// <summary>Adds a live instance stamped on <paramref name="companyId"/> with one slot per entry of
    /// <paramref name="slots"/> (user id or null; each slot's desk defaults to the instance desk).</summary>
    public (int InstanceId, int[] SlotIds) AddInstance(int shiftTypeId, DateOnly date, int companyId,
        (int? UserId, int? SlotDesk)[]? slots = null, bool isDetached = false, int? originalProgramId = null)
    {
        slots ??= Array.Empty<(int?, int?)>();
        var instance = new ShiftInstance
        {
            CompanyId = companyId,
            ShiftTypeId = shiftTypeId,
            WorkDate = date,
            Name = "P009",
            StaffingRequired = Math.Max(1, slots.Length),
            IsDetached = isDetached,
            OriginalProgramId = originalProgramId
        };
        Db.ShiftInstances.Add(instance);
        Db.SaveChanges();
        var slotRows = slots.Select(s => new ShiftAssignment
        {
            ShiftInstanceId = instance.Id,
            CompanyId = s.SlotDesk ?? companyId,
            UserId = s.UserId
        }).ToList();
        Db.ShiftAssignments.AddRange(slotRows);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
        return (instance.Id, slotRows.Select(r => r.Id).ToArray());
    }

    public Task<List<ShiftInstance>> InstancesOfAsync(int shiftTypeId)
        => Db.ShiftInstances.AsNoTracking().Where(i => i.ShiftTypeId == shiftTypeId).OrderBy(i => i.Id).ToListAsync();

    public Task<List<ShiftAssignment>> SlotsOfAsync(int instanceId)
        => Db.ShiftAssignments.AsNoTracking().Where(a => a.ShiftInstanceId == instanceId).OrderBy(a => a.Id).ToListAsync();

    public Task<ShiftAssignment?> SlotAsync(int slotId)
        => Db.ShiftAssignments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == slotId);

    /// <summary>A draft session for <paramref name="ownerUserId"/> written straight to the database — the shape a draft
    /// entered BEFORE the fix (or by any path) has; entry checks are tested separately.</summary>
    public async Task<int> AddDraftAsync(int ownerUserId, int moleculeId, int? jobTypeId)
    {
        var session = new DraftSession
        {
            OwnerUserId = ownerUserId,
            Surface = DraftSurface.Shifts,
            MoleculeId = moleculeId,
            JobTypeId = jobTypeId,
            WeekStart = D.AddDays(-(int)D.DayOfWeek),
            WeekEnd = D.AddDays(6 - (int)D.DayOfWeek),
            Status = DraftSessionStatus.Active
        };
        Db.DraftSessions.Add(session);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return session.Id;
    }

    /// <summary>A staged cell (baseline = empty live cell) so a commit has something to apply.</summary>
    public async Task AddStagedCellAsync(int draftSessionId, int shiftTypeId, DateOnly date, params int[] stagedUserIds)
    {
        Db.DraftCells.Add(new DraftCell
        {
            DraftSessionId = draftSessionId,
            ShiftTypeId = shiftTypeId,
            WorkDate = date,
            BaselineUserIds = string.Empty,
            StagedUserIds = DraftCell.Encode(stagedUserIds),
            BaselineTrainees = string.Empty,
            StagedTrainees = string.Empty
        });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
    }

    // ---- requests -------------------------------------------------------------------------------------------------

    /// <summary>One authenticated request by <paramref name="userId"/>. <paramref name="switchedDesk"/> simulates a
    /// multi-desk member who switched their active desk (member cookie validated against the MemberCompanyIds claim —
    /// the real <see cref="TenantResolver"/> rung).</summary>
    public RequestScope As(int userId, int? switchedDesk = null) => new(this, userId, switchedDesk);

    /// <summary>Registers the P0-09 scope service when the build contains it (see the class remarks).</summary>
    public static void RegisterShiftAssignScope(IServiceCollection services)
    {
        var assembly = typeof(GrantService).Assembly;
        var serviceType = assembly.GetType("ShiftManager.Services.IShiftAssignScope");
        var implementationType = assembly.GetType("ShiftManager.Services.ShiftAssignScope");
        if (serviceType != null && implementationType != null)
            services.AddScoped(serviceType, implementationType);
    }

    public sealed class RequestScope : IDisposable
    {
        private readonly ServiceProvider _root;
        private readonly IServiceScope _scope;

        public HttpContext Http { get; }
        /// <summary>The request's context: carries the tenant query filters for the request's active desk.</summary>
        public AppDbContext Db { get; }
        public Mock<IShiftAssignmentService> Assignment { get; } = CleanAssignmentService();
        public Mock<ITraineeService> Trainee { get; } = new();
        public Mock<IShiftProgramService> Programs { get; } = new();
        public IServiceProvider Services => _scope.ServiceProvider;

        internal RequestScope(ShiftAssignScopeWorld world, int userId, int? switchedDesk)
        {
            var home = HomeDeskOf(userId);
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)),
                new(ClaimTypes.Name, string.Create(CultureInfo.InvariantCulture, $"u{userId}@p009.test")),
                new(ClaimTypes.Role, nameof(UserRole.Employee)),
                new("CompanyId", home.ToString(CultureInfo.InvariantCulture))
            };
            Http = new DefaultHttpContext();
            if (switchedDesk is int desk)
            {
                claims.Add(new Claim("MemberCompanyIds", string.Create(CultureInfo.InvariantCulture, $"{home},{desk}")));
                Http.Request.Headers["Cookie"] = string.Create(CultureInfo.InvariantCulture, $"member_selected_company={desk}");
            }
            Http.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "p009-test"));

            var accessor = new HttpContextAccessor { HttpContext = Http };
            var tenantResolver = new TenantResolver(accessor);
            Db = new AppDbContext(world.Options, tenantResolver);

            Trainee.Setup(t => t.AssignTraineeToShiftAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
            Trainee.Setup(t => t.RemoveTraineeFromShiftAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(true);
            Trainee.Setup(t => t.GetMoleculeTraineesAsync(It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new List<AppUser>());

            var localizer = new Mock<IStringLocalizer<SharedResources>>();
            localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
            localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMemoryCache();
            services.AddSingleton<IHttpContextAccessor>(accessor);
            services.AddSingleton<ITenantResolver>(tenantResolver);
            services.AddSingleton<ICompanyContext>(new CompanyContext(accessor));
            services.AddSingleton(Db);
            services.AddScoped<IHierarchyService>(_ => new HierarchyService(Db));
            services.AddScoped<IGrantService>(sp => new GrantService(Db, sp.GetRequiredService<IHierarchyService>(), Mock.Of<IAuditLogService>()));
            services.AddScoped<IShiftTypeCacheService>(sp => new ShiftTypeCacheService(Db, sp.GetRequiredService<IMemoryCache>(), NullLogger<ShiftTypeCacheService>.Instance));
            services.AddScoped<IConcurrencyService, ConcurrencyService>();
            services.AddSingleton(Assignment.Object);
            services.AddSingleton(Trainee.Object);
            services.AddSingleton(Programs.Object);
            services.AddSingleton(localizer.Object);
            services.AddSingleton(Mock.Of<IBusyUserService>());
            services.AddSingleton(Mock.Of<ICalendarNotificationService>());
            services.AddSingleton(Mock.Of<IJobTypeService>());
            services.AddSingleton(Mock.Of<ICompanyLocalizationService>());
            services.AddSingleton(Mock.Of<IAuditLogService>());
            services.AddSingleton(Mock.Of<IShiftTabService>());
            services.AddSingleton(Mock.Of<IFailureRemediationService>());
            services.AddSingleton(Mock.Of<INotificationService>());
            services.AddSingleton(Mock.Of<IDirectorService>());
            services.AddScoped<DraftModeService>();
            services.AddScoped<IDraftModeService>(sp => sp.GetRequiredService<DraftModeService>());
            services.AddScoped<IDraftReconciler>(sp => sp.GetRequiredService<DraftModeService>());
            services.AddScoped<IDraftLifecycle, DraftLifecycle>();
            RegisterShiftAssignScope(services);

            _root = services.BuildServiceProvider();
            _scope = _root.CreateScope();
            Http.RequestServices = _scope.ServiceProvider;
        }

        public TableModel Table()
        {
            var model = ActivatorUtilities.CreateInstance<TableModel>(Services);
            model.PageContext = new PageContext { HttpContext = Http };
            return model;
        }

        public ManageModel Manage(int shiftTypeId, DateOnly date)
        {
            var model = ActivatorUtilities.CreateInstance<ManageModel>(Services);
            model.PageContext = new PageContext { HttpContext = Http };
            model.TempData = new TempDataDictionary(Http, Mock.Of<ITempDataProvider>());
            model.ShiftTypeId = shiftTypeId;
            model.Date = date;
            return model;
        }

        public void Dispose()
        {
            _scope.Dispose();
            _root.Dispose();
            Db.Dispose();
        }

        private static Mock<IShiftAssignmentService> CleanAssignmentService()
        {
            var clean = new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>());
            var m = new Mock<IShiftAssignmentService>();
            m.Setup(s => s.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(clean);
            m.Setup(s => s.ValidateTraineeAssignmentAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(clean);
            m.Setup(s => s.ValidateTraineeAssignmentAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(clean);
            m.Setup(s => s.AssignShiftAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>()))
                .ReturnsAsync(new ShiftAssignmentResult(true, 999, null, null));
            return m;
        }
    }

    // ---- result helpers -------------------------------------------------------------------------------------------

    /// <summary>The HTTP status a page handler's result carries (a JsonResult without a status is a 200).</summary>
    public static int StatusOf(IActionResult result) => result switch
    {
        JsonResult j => j.StatusCode ?? 200,
        ObjectResult o => o.StatusCode ?? 200,
        StatusCodeResult s => s.StatusCode,
        _ => 200
    };

    /// <summary>The JSON body of a page handler's JsonResult, parsed.</summary>
    public static JsonElement BodyOf(IActionResult result)
    {
        var json = result as JsonResult ?? throw new Xunit.Sdk.XunitException(
            string.Create(CultureInfo.InvariantCulture, $"expected a JsonResult, got {result.GetType().Name}"));
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        return doc.RootElement.Clone();
    }

    /// <summary>True when the handler reported success (<c>success: true</c> in its JSON body).</summary>
    public static bool Succeeded(IActionResult result)
        => BodyOf(result).TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
}
