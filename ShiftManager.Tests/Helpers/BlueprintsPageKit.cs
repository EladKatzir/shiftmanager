using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Owner;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-05 / PT-06 / PT-07 / PT-37: the Blueprints page (<see cref="BlueprintsModel"/>) over a REAL SQLite database with the REAL
/// <see cref="GrantService"/>, <see cref="HierarchyService"/>, <see cref="AuditLogService"/> and <see cref="ConcurrencyService"/>, the real
/// resx localizer, and a page-model <see cref="AppDbContext"/> that carries the tenant query filters of the viewer's current desk (so a
/// count made without <c>IgnoreQueryFilters</c> sees one desk only, exactly as in the app).
///
/// <para>Hierarchy: Project 1 / Area 1 = { Molecule 1 = { DeskA (1), DeskB (2) }, Molecule 2 = { DeskM2 (3) } }.
/// Job types: Alhut (1), Text (3). People: <see cref="EditorAlhut"/> holds EditShiftTypes at Molecule 1 for the Alhut job type only,
/// <see cref="EditorAll"/> at Molecule 1 for every job type (plus CreateShiftTypes and ManageShiftCategories), <see cref="NoEdit"/> holds
/// no grant; <see cref="Assignee"/> is a person of DeskB.</para>
///
/// <para>Shift types (all Molecule 1): MORNING of Alhut (10) and of Text (11) with the same names, the shared system types HOME (12),
/// OFFLINE (13), HOME_AM (14), HOME_PM (15) and the custom, unused CUSTOM_EXTRA of Alhut (16).</para>
/// </summary>
public sealed class BlueprintsPageKit : IDisposable
{
    public const int Project1 = 1, Area1 = 1, Molecule1 = 1, Molecule2 = 2;
    public const int DeskA = 1, DeskB = 2, DeskM2 = 3;
    public const int Alhut = 1, Text = 3;

    public const int EditorAlhut = 42, EditorAll = 43, NoEdit = 44, Assignee = 50, AssigneeA = 51;

    public const int StMorningAlhut = 10, StMorningText = 11, StHome = 12, StOffline = 13, StHomeAm = 14, StHomePm = 15, StCustomAlhut = 16;

    public static readonly DateOnly Day = new(2026, 12, 13);

    private readonly List<IDisposable> _disposables = new();
    private readonly CultureInfo _previousUiCulture = CultureInfo.CurrentUICulture;

    public SqliteConnection Connection { get; }
    public DbContextOptions<AppDbContext> Options { get; }

    /// <summary>Unfiltered context for seeding and assertions.</summary>
    public AppDbContext Db { get; }

    /// <summary>The name resolver the page uses: the Hebrew name in a Hebrew UI culture, the English name otherwise.</summary>
    public Mock<ICompanyLocalizationService> Localization { get; } = new();

    public Mock<IShiftTypeCacheService> Cache { get; } = new();

    private BlueprintsPageKit()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        Connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=True");
        Connection.Open();
        Options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(Connection).Options;
        Db = new AppDbContext(Options);
        SchemaTemplate.EnsureCreated(Db);

        Localization
            .Setup(l => l.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string culture) =>
                culture.StartsWith("he", StringComparison.OrdinalIgnoreCase)
                    ? (!string.IsNullOrWhiteSpace(st.NameHe) ? st.NameHe! : st.Key)
                    : (!string.IsNullOrWhiteSpace(st.NameEn) ? st.NameEn! : st.Key));
    }

    public static BlueprintsPageKit Create()
    {
        var kit = new BlueprintsPageKit();
        kit.Seed();
        return kit;
    }

    public void Dispose()
    {
        foreach (var d in _disposables)
            d.Dispose();
        Db.Dispose();
        Connection.Dispose();
        CultureInfo.CurrentUICulture = _previousUiCulture;
    }

    /// <summary>Switches the UI culture for the rest of the test (restored by <see cref="Dispose"/>).</summary>
    public static void UseCulture(string name) => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);

    /// <summary>The real resx localizer for the UI culture current when it is called.</summary>
    public static IStringLocalizer<SharedResources> RealLocalizer() =>
        new StringLocalizer<SharedResources>(
            new ResourceManagerStringLocalizerFactory(Options2(), NullLoggerFactory.Instance));

    private static IOptions<LocalizationOptions> Options2() => Microsoft.Extensions.Options.Options.Create(new LocalizationOptions());

    // ---- seed ----------------------------------------------------------------------------------------------------

    private void Seed()
    {
        var wanted = new[] { "EditShiftTypes", "CreateShiftTypes", "ManageShiftCategories" };
        Db.GrantTypes.AddRange(GrantTypeSeed.GetGrantTypes().Where(g => wanted.Contains(g.Key)));

        Db.Projects.Add(new Project { Id = Project1, Name = "P1", DisplayName = "P1" });
        Db.Areas.Add(new Area { Id = Area1, ProjectId = Project1, Name = "A1", DisplayName = "Area 1" });
        Db.Molecules.AddRange(
            new Molecule { Id = Molecule1, AreaId = Area1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce },
            new Molecule { Id = Molecule2, AreaId = Area1, Name = "M2", DisplayName = "M2", Type = MoleculeType.Workforce });
        Db.Companies.AddRange(
            Desk(DeskA, "DeskA", Molecule1),
            Desk(DeskB, "DeskB", Molecule1),
            Desk(DeskM2, "DeskM2", Molecule2));
        Db.JobTypes.AddRange(
            new JobType { Id = Alhut, AreaId = Area1, Name = "Alhut", DisplayName = "Alhut" },
            new JobType { Id = Text, AreaId = Area1, Name = "Text", DisplayName = "Text" });
        Db.SaveChanges();

        foreach (var (id, desk) in new[] { (EditorAlhut, DeskA), (EditorAll, DeskA), (NoEdit, DeskA), (Assignee, DeskB), (AssigneeA, DeskA) })
        {
            Db.Users.Add(new AppUser
            {
                Id = id,
                CompanyId = desk,
                Email = string.Create(CultureInfo.InvariantCulture, $"u{id}@bp.test"),
                DisplayName = string.Create(CultureInfo.InvariantCulture, $"User {id}"),
                IsActive = true,
                DoesShifts = true,
                JobTypeId = Alhut,
                Role = UserRole.Employee,
                Rank = MilitaryRank.Seren
            });
        }

        Db.ShiftTypes.AddRange(
            Type(StMorningAlhut, "MORNING", Alhut, "Morning", "בוקר", nameKey: "ShiftType_MORNING_Name"),
            Type(StMorningText, "MORNING", Text, "Morning", "בוקר", nameKey: "ShiftType_MORNING_Name"),
            Type(StHome, "HOME", null, "Home", "בבית"),
            Type(StOffline, "OFFLINE", null, "Offline", "מנותק"),
            Type(StHomeAm, "HOME_AM", null, "Home (morning)", "בבית (בוקר)"),
            Type(StHomePm, "HOME_PM", null, "Home (evening)", "בבית (ערב)"),
            Type(StCustomAlhut, "CUSTOM_EXTRA", Alhut, "Extra", "תוספת"));
        Db.SaveChanges();

        AddGrant(EditorAlhut, "EditShiftTypes", Molecule1, Alhut);
        AddGrant(EditorAll, "EditShiftTypes", Molecule1, null);
        AddGrant(EditorAll, "CreateShiftTypes", Molecule1, null);
        AddGrant(EditorAll, "ManageShiftCategories", Molecule1, null);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    private static Company Desk(int id, string name, int moleculeId) => new()
    {
        Id = id,
        Name = name,
        Slug = name.ToLowerInvariant(),
        DisplayName = name,
        MoleculeId = moleculeId
    };

    private static ShiftType Type(int id, string key, int? jobTypeId, string nameEn, string nameHe, string? nameKey = null) => new()
    {
        Id = id,
        Key = key,
        Scope = ShiftScope.Molecule,
        MoleculeId = Molecule1,
        JobTypeId = jobTypeId,
        NameEn = nameEn,
        NameHe = nameHe,
        NameKey = nameKey,
        Start = new TimeOnly(8, 0),
        End = new TimeOnly(16, 0)
    };

    private void AddGrant(int userId, string key, int moleculeId, int? jobTypeId)
    {
        var typeId = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == key).Id;
        Db.Grants.Add(new Grant { UserId = userId, GrantTypeId = typeId, MoleculeId = moleculeId, JobTypeId = jobTypeId, CanOwn = true });
    }

    // ---- data helpers --------------------------------------------------------------------------------------------

    /// <summary>
    /// A live instance of <paramref name="shiftTypeId"/> stamped on <paramref name="instanceDesk"/>, with one slot per entry of
    /// <paramref name="slots"/> (the person, or null for an empty slot; <c>Desk</c> = the desk stamped on the slot).
    /// </summary>
    public int AddInstance(int shiftTypeId, int instanceDesk, params (int? UserId, int Desk)[] slots)
    {
        var instance = new ShiftInstance
        {
            CompanyId = instanceDesk,
            ShiftTypeId = shiftTypeId,
            WorkDate = Day,
            Name = "BP",
            StaffingRequired = Math.Max(1, slots.Length)
        };
        Db.ShiftInstances.Add(instance);
        Db.SaveChanges();
        Db.ShiftAssignments.AddRange(slots.Select(s => new ShiftAssignment
        {
            ShiftInstanceId = instance.Id,
            CompanyId = s.Desk,
            UserId = s.UserId
        }));
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
        return instance.Id;
    }

    /// <summary>One more slot on an existing instance (a person, a trainee, or both null for an empty slot).</summary>
    public void AddSlot(int instanceId, int desk, int? userId, int? traineeUserId = null)
    {
        Db.ShiftAssignments.Add(new ShiftAssignment
        {
            ShiftInstanceId = instanceId,
            CompanyId = desk,
            UserId = userId,
            TraineeUserId = traineeUserId,
            IsTraineeShift = traineeUserId != null
        });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    public int AddProgram(int shiftTypeId, int desk)
    {
        var program = new ShiftProgram
        {
            CompanyId = desk,
            ShiftTypeId = shiftTypeId,
            Name = "BP program",
            CreatedBy = EditorAll,
            UpdatedBy = EditorAll
        };
        Db.ShiftPrograms.Add(program);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
        return program.Id;
    }

    /// <summary>A shift type of another molecule (or job type) added by one test, so the shared world keeps its seven rows.</summary>
    public int AddShiftType(int id, string key, int moleculeId, int? jobTypeId, string nameEn)
    {
        Db.ShiftTypes.Add(new ShiftType
        {
            Id = id,
            Key = key,
            Scope = ShiftScope.Molecule,
            MoleculeId = moleculeId,
            JobTypeId = jobTypeId,
            NameEn = nameEn,
            NameHe = nameEn,
            Start = new TimeOnly(8, 0),
            End = new TimeOnly(16, 0)
        });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
        return id;
    }

    private int _draftWeek;

    /// <summary>A draft session (own week, so the single-active index never collides) with one cell staging <paramref name="shiftTypeId"/>.</summary>
    public void AddDraftCell(int shiftTypeId, DraftSessionStatus status = DraftSessionStatus.Active)
    {
        var week = Day.AddDays(7 * ++_draftWeek);
        var session = new DraftSession
        {
            OwnerUserId = EditorAll,
            Surface = DraftSurface.Shifts,
            MoleculeId = Molecule1,
            JobTypeId = Alhut,
            WeekStart = week,
            WeekEnd = week.AddDays(6),
            Status = status
        };
        Db.DraftSessions.Add(session);
        Db.SaveChanges();
        Db.DraftCells.Add(new DraftCell
        {
            DraftSessionId = session.Id,
            ShiftTypeId = shiftTypeId,
            WorkDate = week,
            BaselineUserIds = string.Empty,
            StagedUserIds = DraftCell.Encode(new[] { Assignee }),
            BaselineTrainees = string.Empty,
            StagedTrainees = string.Empty
        });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    /// <summary>A cell note on the shift-slot cell of <paramref name="shiftTypeId"/> (live, or a deleted tombstone).</summary>
    public void AddCellNote(int shiftTypeId, bool deleted = false)
    {
        Db.CalendarCellNotes.Add(new CalendarCellNote
        {
            ScopeKey = "shifts:1:1",
            CalendarKey = "shifts:1:1",
            CalendarKind = AnnotationCalendarKind.Shifts,
            MoleculeId = Molecule1,
            JobTypeId = Alhut,
            AnchorKind = AnnotationAnchorKind.ShiftSlot,
            Date = Day,
            TargetId = shiftTypeId,
            ShiftTypeId = shiftTypeId,
            AuthorUserId = EditorAll,
            Text = "a note",
            Version = 1,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            DeletedAt = deleted ? DateTime.UtcNow : null,
            DeletionKind = deleted ? NoteDeletionKind.Author : null
        });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    /// <summary>A free-text entry on the shift-slot cell of <paramref name="shiftTypeId"/> (empty text = a cleared entry, row kept).</summary>
    public void AddFreeText(int shiftTypeId, string text, int dayOffset = 0)
    {
        Db.CalendarFreeTexts.Add(new CalendarFreeText
        {
            ScopeKey = "shifts:1:1",
            CalendarKey = "shifts:1:1",
            CalendarKind = AnnotationCalendarKind.Shifts,
            MoleculeId = Molecule1,
            JobTypeId = Alhut,
            AnchorKind = AnnotationAnchorKind.ShiftSlot,
            Date = Day.AddDays(dayOffset),
            TargetId = shiftTypeId,
            ShiftTypeId = shiftTypeId,
            Text = text,
            Version = 1,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    public void AddCapacityOverride(int shiftTypeId)
    {
        Db.ShiftCapacityOverrides.Add(new ShiftCapacityOverride
        {
            ShiftTypeId = shiftTypeId,
            MoleculeId = Molecule1,
            Date = Day,
            Capacity = 3,
            CreatedByUserId = EditorAll
        });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    /// <summary>The state a delete must not change: rows of the tables a shift-type delete can cascade through (no tenant filter).</summary>
    public async Task<TableCounts> CountsAsync()
    {
        Db.ChangeTracker.Clear();
        return new TableCounts(
            await Db.ShiftTypes.CountAsync(),
            await Db.ShiftInstances.IgnoreQueryFilters().CountAsync(),
            await Db.ShiftAssignments.IgnoreQueryFilters().CountAsync(),
            await Db.ShiftPrograms.IgnoreQueryFilters().CountAsync(),
            await Db.ShiftCapacityOverrides.CountAsync(),
            await Db.DraftCells.CountAsync(),
            await Db.CalendarCellNotes.CountAsync(),
            await Db.CalendarFreeTexts.CountAsync());
    }

    public sealed record TableCounts(int ShiftTypes, int Instances, int Assignments, int Programs, int CapacityOverrides,
        int DraftCells, int CellNotes, int FreeTexts);

    public Task<List<AuditLog>> AuditRowsAsync()
        => Db.AuditLogs.IgnoreQueryFilters().AsNoTracking().OrderBy(a => a.Id).ToListAsync();

    // ---- the page ------------------------------------------------------------------------------------------------

    /// <summary>The page-model context for one request of <paramref name="userId"/> viewing <paramref name="tenantDesk"/>.</summary>
    public AppDbContext RequestDb(int tenantDesk)
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(tenantDesk);
        var db = new AppDbContext(Options, tenant.Object);
        _disposables.Add(db);
        return db;
    }

    /// <summary>A real <see cref="BlueprintsModel"/> for one request. Everything but the page's own collaborators is real.</summary>
    public BlueprintsModel Model(int userId, int tenantDesk = DeskA, Action<BlueprintsConstruction>? configure = null)
    {
        var db = RequestDb(tenantDesk);
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(tenantDesk);

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)) }, "bp-test"))
        };
        var accessor = new HttpContextAccessor { HttpContext = httpContext };

        var parts = new BlueprintsConstruction
        {
            Db = db,
            Tenant = tenant.Object,
            Grants = new GrantService(db, new HierarchyService(db), Mock.Of<IAuditLogService>()),
            Audit = new AuditLogService(db, tenant.Object, accessor, NullLogger<AuditLogService>.Instance),
            Concurrency = new ConcurrencyService(NullLogger<ConcurrencyService>.Instance),
            Cache = Cache.Object,
            Categories = new ShiftCategoryService(db),
            Usage = new ShiftTypeUsageService(db),
            JobTypes = JobTypesService()
        };
        configure?.Invoke(parts);
        // PT-37: the edit policy sits on whatever grant service / context the test ended up with, unless a test supplies its own
        parts.EditPolicy ??= new ShiftTypeEditPolicy(parts.Grants, parts.Db, parts.Tenant);

        var model = Construct(parts);
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        return model;
    }

    /// <summary>The ONE place that calls the page's constructor (a task that adds a collaborator changes only this method).</summary>
    private BlueprintsModel Construct(BlueprintsConstruction p) => new(
        p.Db,
        p.Names ?? Localization.Object,
        p.Audit,
        NullLogger<BlueprintsModel>.Instance,
        p.Tenant,
        p.Concurrency,
        p.JobTypes,
        p.Cache,
        p.Grants,
        p.Categories,
        p.Usage,
        RealLocalizer(),
        p.EditPolicy!,
        p.DeskVisibility,
        p.Feature);

    private IJobTypeService JobTypesService()
    {
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetJobTypesForMoleculeAsync(It.IsAny<int>()))
            .ReturnsAsync(() => Db.JobTypes.AsNoTracking().OrderBy(j => j.Id).ToList());
        return jobTypes.Object;
    }

    /// <summary>The collaborators of a <see cref="BlueprintsModel"/>; a test may replace one before the model is built.</summary>
    public sealed class BlueprintsConstruction
    {
        public AppDbContext Db { get; set; } = null!;
        public ITenantResolver Tenant { get; set; } = null!;
        public IGrantService Grants { get; set; } = null!;
        public IAuditLogService Audit { get; set; } = null!;
        public IConcurrencyService Concurrency { get; set; } = null!;
        public IShiftTypeCacheService Cache { get; set; } = null!;
        public IShiftCategoryService Categories { get; set; } = null!;
        public IShiftTypeUsageService Usage { get; set; } = null!;
        public IShiftTypeEditPolicy? EditPolicy { get; set; }
        public IJobTypeService JobTypes { get; set; } = null!;

        /// <summary>F-3: a REAL (or other) name resolver instead of the kit's culture-aware mock (null = the mock).</summary>
        public ICompanyLocalizationService? Names { get; set; }

        /// <summary>PT-07: the per-desk hide service (null = not wired, as in a test that predates it).</summary>
        public IDeskShiftVisibilityService? DeskVisibility { get; set; }

        /// <summary>PT-07: the annotations switch (null = not wired = off).</summary>
        public IAnnotationFeature? Feature { get; set; }

        /// <summary>PT-07: wires the REAL <see cref="DeskShiftVisibilityService"/> on this request's context and tenant and the switch to <paramref name="switchOn"/>.</summary>
        public BlueprintsConstruction WithDeskHide(bool switchOn = true)
        {
            DeskVisibility = new DeskShiftVisibilityService(Db, Tenant);
            Feature = Switch(switchOn);
            return this;
        }
    }

    /// <summary>PT-07: a fixed answer of the annotations switch (<see cref="IAnnotationFeature"/>).</summary>
    public static IAnnotationFeature Switch(bool on)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(on);
        return feature.Object;
    }

    // ---- PT-07: the per-desk hide rows ----------------------------------------------------------------------------

    /// <summary>Stores a hide row of <paramref name="desk"/> for <paramref name="shiftTypeId"/> (unfiltered seeding).</summary>
    public void AddHidden(int desk, int shiftTypeId, int hiddenBy = EditorAll)
    {
        Db.DeskHiddenShiftTypes.Add(new DeskHiddenShiftType
        {
            CompanyId = desk,
            ShiftTypeId = shiftTypeId,
            HiddenByUserId = hiddenBy,
            HiddenAt = DateTime.UtcNow
        });
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
    }

    /// <summary>Every hide row of every desk (what is stored, whatever the tenant filter says).</summary>
    public Task<List<DeskHiddenShiftType>> HiddenRowsAsync()
    {
        Db.ChangeTracker.Clear();
        return Db.DeskHiddenShiftTypes.IgnoreQueryFilters().AsNoTracking().OrderBy(h => h.Id).ToListAsync();
    }

    /// <summary>The real visibility service for one request of <paramref name="tenantDesk"/>.</summary>
    public DeskShiftVisibilityService VisibilityFor(int tenantDesk)
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(tenantDesk);
        return new DeskShiftVisibilityService(RequestDb(tenantDesk), tenant.Object);
    }
}
