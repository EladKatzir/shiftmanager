using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using TabsIndexModel = ShiftManager.Pages.Admin.Organization.Tabs.IndexModel;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Plan 11, batch C1: the Calendar Tabs admin page (<see cref="TabsIndexModel"/>) over a real SQLite world, with the real
/// <see cref="ShiftTabService"/>, a recording hub, and a recording audit double. One world for the C1 tests so a gap is
/// exercised against the same fixture the plan's §5.5.4 describes.
///
/// <para>World: Project 1; Area 1 = {M1, M2, M4 (Tech)}, Area 2 = {M3}; job types 10 and 11 (Area 1). Desks D1, D2 (M1),
/// D3 (M2), D4 (M3), DTech (M4). Shift types: M1's Morning / Evening (job type 10), the always-on rows Home / Offline /
/// Shared (no job type), and the area-wide and look-alike types of the plan's gap 1 and gap 6 fixtures.</para>
/// </summary>
internal sealed class TabsEditorKit : IAsyncDisposable
{
    public const int Area1 = 1, Area2 = 2;
    public const int M1 = 1, M2 = 2, M3 = 3, MTech = 4;
    public const int J10 = 10, J11 = 11;
    public const int D1 = 1, D2 = 2, D3 = 3, D4 = 4, DTech = 5;

    // M1's own types.
    public const int Morning = 100, Evening = 101, Home = 102, Offline = 103, Shared = 104;
    // Area-wide types, other molecules (the gap 1 fixture): T1 of Area 1 created in M2, T2 of Area 2, T1 with another job type.
    public const int AreaT1 = 110, AreaT2OtherArea = 111, AreaT1OtherJobType = 112;
    // A DESK-scoped type of M2 that carries Area 1 (the predicate must test Scope == Area).
    public const int DeskTypeOfM2 = 113;
    // M2's own molecule-scoped type.
    public const int M2Own = 200;
    // Tech molecule rows (job type none): a regular row and its Home.
    public const int TechA = 300, TechHome = 301;

    /// <summary>The signed-in manager's user id.</summary>
    public const int Admin = 7;

    private readonly SqliteDbContextFixture _fixture;

    public AppDbContext Db => _fixture.Db;
    public Mock<IAuditLogService> Audit { get; } = new();
    public Mock<IShiftBroadcaster> Hub { get; } = new();

    private TabsEditorKit(SqliteDbContextFixture fixture) => _fixture = fixture;

    public static async Task<TabsEditorKit> CreateAsync()
    {
        var kit = new TabsEditorKit(await SqliteDbContextFixture.CreateAsync());
        await kit.SeedAsync();
        return kit;
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private async Task SeedAsync()
    {
        var db = Db;
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.AddRange(
            new Area { Id = Area1, ProjectId = 1, Name = "A1", DisplayName = "A1" },
            new Area { Id = Area2, ProjectId = 1, Name = "A2", DisplayName = "A2" });
        db.Molecules.AddRange(
            new Molecule { Id = M1, AreaId = Area1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = M2, AreaId = Area1, Name = "M2", DisplayName = "M2" },
            new Molecule { Id = M3, AreaId = Area2, Name = "M3", DisplayName = "M3" },
            new Molecule { Id = MTech, AreaId = Area1, Name = "MT", DisplayName = "MT", Type = MoleculeType.Tech });
        db.JobTypes.AddRange(
            new JobType { Id = J10, AreaId = Area1, Name = "Alhut" },
            new JobType { Id = J11, AreaId = Area1, Name = "Text" });
        db.Companies.AddRange(
            new Company { Id = D1, Name = "DeskOne", Slug = "d1", MoleculeId = M1 },
            new Company { Id = D2, Name = "DeskTwo", Slug = "d2", MoleculeId = M1 },
            new Company { Id = D3, Name = "DeskThree", Slug = "d3", MoleculeId = M2 },
            new Company { Id = D4, Name = "DeskFour", Slug = "d4", MoleculeId = M3 },
            new Company { Id = DTech, Name = "DeskTech", Slug = "dt", MoleculeId = MTech });
        db.ShiftTypes.AddRange(
            Type(Morning, "MORNING", M1, J10, "Morning", "בוקר"),
            Type(Evening, "EVENING", M1, J10, "Evening", "ערב"),
            Type(Home, "HOME", M1, null, "Home", "בית"),
            Type(Offline, "OFFLINE", M1, null, "Offline", "אופליין"),
            Type(Shared, "SHARED", M1, null, "Shared", "משותף"),
            Type(AreaT1, "AREA_T1", M2, J10, "Area T1", "אזור א", ShiftScope.Area, areaId: Area1),
            Type(AreaT2OtherArea, "AREA_T2", M3, J10, "Area T2", "אזור ב", ShiftScope.Area, areaId: Area2),
            Type(AreaT1OtherJobType, "AREA_T1_J11", M2, J11, "Area T1 J11", "אזור ג", ShiftScope.Area, areaId: Area1),
            Type(DeskTypeOfM2, "CUSTOM_DESK_M2", M2, J10, "Desk of M2", "דסק של M2", ShiftScope.Company, areaId: Area1, companyId: D3),
            Type(M2Own, "M2_OWN", M2, J10, "M2 own", "של M2"),
            Type(TechA, "TECH_A", MTech, null, "Tech A", "טכני א"),
            Type(TechHome, "HOME", MTech, null, "Tech Home", "טכני בית"));
        await db.SaveChangesAsync();
    }

    public static ShiftType Type(int id, string key, int? moleculeId, int? jobTypeId, string nameEn, string nameHe,
        ShiftScope scope = ShiftScope.Molecule, int? areaId = null, int? companyId = null) => new()
    {
        Id = id,
        Key = key,
        Scope = scope,
        MoleculeId = moleculeId,
        JobTypeId = jobTypeId,
        AreaId = areaId,
        CompanyId = companyId,
        NameEn = nameEn,
        NameHe = nameHe
    };

    /// <summary>A fresh service over the shared context, announcing to <see cref="Hub"/>.</summary>
    public ShiftTabService Service() => new(Db, Hub.Object);

    /// <summary>Adds a tab straight to the table (no service rules), for exact SortOrder / IsActive fixtures.</summary>
    public async Task<ShiftTab> AddTabAsync(int moleculeId, int? jobTypeId, string nameEn, int sortOrder, bool active = true)
    {
        var tab = new ShiftTab
        {
            MoleculeId = moleculeId,
            JobTypeId = jobTypeId,
            NameEn = nameEn,
            NameHe = nameEn + "-he",
            SortOrder = sortOrder,
            IsActive = active
        };
        Db.ShiftTabs.Add(tab);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return tab;
    }

    /// <summary>The (id, SortOrder, IsActive) of every tab of the scope, in table order (strip order, hidden ones included).</summary>
    public async Task<List<(int Id, int SortOrder, bool IsActive)>> TabsAsync(int moleculeId, int? jobTypeId)
    {
        Db.ChangeTracker.Clear();
        var tabs = await Service().GetTabsForMoleculeAsync(moleculeId, jobTypeId, includeInactive: true);
        Db.ChangeTracker.Clear();
        return tabs.Select(t => (t.Id, t.SortOrder, t.IsActive)).ToList();
    }

    public async Task<HashSet<int>> ShiftTypeIdsOfTabAsync(int tabId)
    {
        Db.ChangeTracker.Clear();
        var ids = await Service().GetShiftTypeIdsForTabAsync(tabId);
        Db.ChangeTracker.Clear();
        return ids;
    }

    /// <summary>
    /// The page model for a manager. <paramref name="managedMolecules"/> is what the ManageCalendarTabs grant covers;
    /// <paramref name="ownDesk"/> is the desk of the signed-in user (its molecule is always manageable, gap 6).
    /// The localizer echoes keys unless a real one is given; the shift-type resolver follows NameHe / NameEn.
    /// </summary>
    public TabsIndexModel Page(IEnumerable<int> managedMolecules, int? ownDesk = null, IStringLocalizer<SharedResources>? localizer = null,
        ICompanyLocalizationService? names = null, int userId = Admin, IEnumerable<JobType>? jobTypes = null, bool authenticated = true,
        bool canManageCategories = false)
    {
        var grants = new Mock<IGrantService>();
        // ManageShiftCategories on a molecule (the Tabs page's "shared with all tabs" choice); off unless a test asks for it.
        grants.Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), "ManageShiftCategories", It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(canManageCategories);
        grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(It.IsAny<int>(), "ManageCalendarTabs"))
            .ReturnsAsync(managedMolecules.ToList());

        var companyContext = new Mock<ICompanyContext>();
        companyContext.SetupGet(c => c.CompanyId).Returns(ownDesk);

        var jobTypeService = new Mock<IJobTypeService>();
        var jobTypeList = (jobTypes ?? Db.JobTypes.AsNoTracking().ToList()).ToList();
        jobTypeService.Setup(j => j.GetJobTypesForMoleculeAsync(It.IsAny<int>())).ReturnsAsync(jobTypeList);

        if (localizer is null)
        {
            var echo = new Mock<IStringLocalizer<SharedResources>>();
            echo.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
            echo.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
            localizer = echo.Object;
        }

        var page = new TabsIndexModel(localizer, Db, NullLogger<TabsIndexModel>.Instance, Service(), jobTypeService.Object,
            grants.Object, companyContext.Object, Audit.Object, names ?? new ShiftNameResolverDouble().Object, Mock.Of<ITenantResolver>());

        var claims = authenticated
            ? new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }
            : Array.Empty<Claim>();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "c1-test")) };
        page.PageContext = new PageContext { HttpContext = http };
        page.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return page;
    }

    /// <summary>The recorded audit calls (action, entity type, entity id) in order.</summary>
    public List<(string Action, string EntityType, int? EntityId, string? Description)> AuditCalls() =>
        Audit.Invocations
            .Where(i => i.Method.Name == nameof(IAuditLogService.LogAsync) && i.Arguments.Count == 5)
            .Select(i => ((string)i.Arguments[0], (string)i.Arguments[1], (int?)i.Arguments[2], i.Arguments[3] as string))
            .ToList();
}
