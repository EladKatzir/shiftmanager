using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// EVT-04 (R109), page level: the Shifts, Chores and On-Call builders say what each chip they draw IS
/// (<see cref="ExcelCalendarAssignment.DetailsType"/>) — only where they know it: a chip with a real id of its own
/// (a live shift assignment, a live chore, a live duty) is "shift" / "chore" / "duty"; note chips, "busy elsewhere"
/// ghosts and staged draft chips carry none. The overlay chips (Id 0: a chore or a duty on By Person, the HOME row, the
/// commitment and the duty on Chores) carry their kind but no id (EVT-02 gave them their identity; their own tests are
/// <c>ContextBadgeIdentityTests</c>) — and name the calendar level the grid shows
/// (<see cref="ExcelCalendarTableViewModel.AnnotationConfig"/>, 05 §9). Whether any of it is RENDERED is the switch's:
/// see <c>CalendarDetailsEmitterRenderTests</c>.
/// </summary>
public sealed class CalendarDetailsEmitterBuilderTests : IDisposable
{
    private readonly W _world = W.Create();
    private readonly AppDbContext _pageDb;

    public CalendarDetailsEmitterBuilderTests() => _pageDb = _world.ContextFor(W.Desk1);

    public void Dispose()
    {
        _pageDb.Dispose();
        _world.Dispose();
    }

    // ---- AnnotationConfig ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1, 1, null, "shifts:1:1", "shifts:1:1")]
    [InlineData(1, 1, 2, "shifts:1:1:tab2", "shifts:1:1")]
    [InlineData(6, null, null, "shifts:6:tech", "shifts:6:tech")]
    [InlineData(6, null, 5, "shifts:6:tech:tab5", "shifts:6:tech")]
    public void ForShifts_NamesTheLevel_AndItsCalendar(int molecule, int? jobType, int? tab, string scope, string calendar)
    {
        var config = AnnotationConfig.ForShifts(molecule, jobType, tab);

        config.Should().NotBeNull();
        config!.ScopeKey.Should().Be(scope);
        config.CalendarKey.Should().Be(calendar);
        config.TabId.Should().Be(tab);
        config.Enabled.Should().BeFalse("only the view component, with the switch on, enables a config");
    }

    [Theory]
    [InlineData(0, 1, null)]
    [InlineData(-1, 1, null)]
    [InlineData(1, 0, null)]
    [InlineData(1, -4, null)]
    [InlineData(1, 1, 0)]
    [InlineData(1, 1, -2)]
    public void ForShifts_ForIdsNoCalendarHas_IsNull(int molecule, int? jobType, int? tab)
    {
        AnnotationConfig.ForShifts(molecule, jobType, tab).Should().BeNull();
    }

    [Fact]
    public void ForChores_AndForOnDuty_NameTheirCalendars()
    {
        var chores = AnnotationConfig.ForChores(3)!;
        chores.ScopeKey.Should().Be("chores:3");
        chores.CalendarKey.Should().Be("chores:3");
        chores.TabId.Should().BeNull();

        var onDuty = AnnotationConfig.ForOnDuty(2)!;
        onDuty.ScopeKey.Should().Be("onduty:2");
        onDuty.CalendarKey.Should().Be("onduty:2");

        AnnotationConfig.ForChores(0).Should().BeNull();
        AnnotationConfig.ForOnDuty(null).Should().BeNull("On-Call without an area (\"all\") has no annotation calendar");
        AnnotationConfig.ForOnDuty(0).Should().BeNull();
    }

    // ---- Shifts ----------------------------------------------------------------------------------------------------

    private ShiftsModel ShiftsPage(int moleculeId, int? jobTypeId, int? tab)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        var textEntries = new Mock<ICalendarTextEntryService>();
        textEntries.Setup(t => t.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>());
        var categories = new Mock<IShiftCategoryService>();
        categories.Setup(c => c.GetCategoriesForMoleculeAsync(It.IsAny<int>(), It.IsAny<bool>()))
            .ReturnsAsync(new List<ShiftCategory>());

        var model = new ShiftsModel(
            db: _pageDb,
            calendarService: new ShiftCalendarService(_pageDb, NullLogger<ShiftCalendarService>.Instance,
                Mock.Of<ICompanyCacheService>(), names.Object, Mock.Of<IAnnotationFeature>(f => f.IsEnabledAsync() == Task.FromResult(false))),
            grantService: Mock.Of<IGrantService>(),
            localizer: localizer.Object,
            companyLocalizationService: names.Object,
            tenantResolver: new W.FixedTenant(W.Desk1),
            logger: NullLogger<ShiftsModel>.Instance,
            jobTypeService: Mock.Of<IJobTypeService>(),
            traineeService: Mock.Of<ITraineeService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(),
            textEntryService: textEntries.Object,
            dayNoteService: Mock.Of<ICalendarDayNoteService>(),
            justiceService: Mock.Of<IJusticeService>(),
            distributionListService: Mock.Of<IDistributionListService>(),
            categoryService: categories.Object,
            tabService: new ShiftTabService(_pageDb),
            draftService: Mock.Of<IDraftModeService>(),
            featureFlags: Mock.Of<IFeatureFlagService>());
        model.PageContext = new PageContext { HttpContext = new DefaultHttpContext() };
        model.MoleculeId = moleculeId;
        model.JobTypeId = jobTypeId;
        model.Tab = tab;
        model.ViewMode = "week";
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        return model;
    }

    private static IEnumerable<ExcelCalendarAssignment> ChipsOf(ExcelCalendarTableViewModel grid) =>
        grid.Rows.SelectMany(r => r.Cells.Values).SelectMany(c => c.Assignments);

    /// <summary>The rule, over every chip a page drew: "shift" exactly on a live, un-ghosted shift chip. A chore or duty
    /// overlay (Id 0, no shift type; EVT-02) is typed "chore" / "duty" when the page has them
    /// (<paramref name="overlaysAreTyped"/>); every other chip — notes, ghosts — carries none.</summary>
    private static void EveryShiftChipIsTypedOnlyWhenItIsALiveShiftAssignment(ExcelCalendarTableViewModel grid,
        bool overlaysAreTyped = false)
    {
        var chips = ChipsOf(grid).ToList();
        chips.Should().NotBeEmpty();
        foreach (var chip in chips)
        {
            var live = chip.Id > 0 && chip.ShiftTypeId.HasValue && !chip.IsBusyElsewhere
                && chip.Role != "text-entry" && chip.Role != "overview-note";
            if (live)
            {
                chip.DetailsType.Should().Be("shift", "chip '{0}' is a live shift assignment", chip.Name);
                continue;
            }
            var overlay = overlaysAreTyped && chip.Id == 0 && !chip.ShiftTypeId.HasValue && !chip.IsBusyElsewhere
                && chip.Role != "text-entry" && chip.Role != "overview-note";
            if (overlay)
                chip.DetailsType.Should().BeOneOf("chore", "duty").And.NotBe("shift", "chip '{0}' is a context badge", chip.Name);
            else
                chip.DetailsType.Should().BeNull(
                    "chip '{0}' (Id {1}, ShiftTypeId {2}, Role {3}, ghost {4}) is not a live shift or a context badge",
                    chip.Name, chip.Id, chip.ShiftTypeId, chip.Role, chip.IsBusyElsewhere);
        }
    }

    [Fact]
    public async Task Shifts_ByShift_LiveAssignmentsAreShiftChips_AndTheGridNamesItsLevel()
    {
        var page = ShiftsPage(W.Molecule1, W.Alhut, tab: null);

        await page.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);

        EveryShiftChipIsTypedOnlyWhenItIsALiveShiftAssignment(page.CalendarData);
        ChipsOf(page.CalendarData).Should().Contain(c => c.Name == "User 21" && c.DetailsType == "shift" && c.Id > 0);
        page.CalendarData.AnnotationConfig.Should().BeEquivalentTo(new AnnotationConfig
        {
            ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", TabId = null, Enabled = false
        });
    }

    [Fact]
    public async Task Shifts_ByPerson_LiveShiftChipsAreShifts_TheChoreAndDutyOverlaysAreTyped_GhostsAreNot()
    {
        // Alice (Desk1, a Geo desk) works AlhutEvening, which Geo does not show: a "busy elsewhere" ghost on Geo.
        _world.AddAssignment(W.AlhutEvening, W.D, W.Desk1, W.Alice);
        _world.Db.Chores.Add(new Chore
        {
            CompanyId = W.Desk1, MoleculeId = W.Molecule1, UserId = W.Alice, Date = W.D, Title = "Mop",
            CreatedBy = W.Owner, CreatedAt = DateTime.UtcNow
        });
        _world.Db.OnDuties.Add(new OnDuty { UserId = W.Alice, Date = W.D, Type = OnDutyType.Hakam, CreatedBy = W.Owner });
        _world.Db.SaveChanges();
        var page = ShiftsPage(W.Molecule1, W.Alhut, tab: W.TabGeo);

        await page.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);

        EveryShiftChipIsTypedOnlyWhenItIsALiveShiftAssignment(page.CalendarData, overlaysAreTyped: true);
        var chips = ChipsOf(page.CalendarData).ToList();
        chips.Should().Contain(c => c.IsBusyElsewhere, "the fixture must hold a ghost for the rule to mean something");
        chips.Should().Contain(c => c.Id == 0 && c.DetailsType == "chore", "the chore overlay says what it is (EVT-02)");
        chips.Should().Contain(c => c.Id == 0 && c.DetailsType == "duty", "the duty overlay says what it is (EVT-02)");
        chips.Should().Contain(c => c.DetailsType == "shift");
        page.CalendarData.AnnotationConfig.Should().BeEquivalentTo(new AnnotationConfig
        {
            ScopeKey = "shifts:1:1:tab1", CalendarKey = "shifts:1:1", TabId = W.TabGeo, Enabled = false
        });
    }

    [Fact]
    public async Task Shifts_OnATechMolecule_NamesTheTechCalendar()
    {
        var page = ShiftsPage(W.Molecule6Tech, jobTypeId: null, tab: null);

        await page.BuildShiftBasedCalendarAsync(W.Molecule6Tech, null);

        page.CalendarData.AnnotationConfig!.ScopeKey.Should().Be("shifts:6:tech");
    }

    // ---- Chores ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Chores_ALiveChoreIsAChoreChip_TheHomeOverlayAndTheCommitmentAreShiftChips()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "Area", DisplayName = "Area" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "Mol", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = 1, MoleculeId = 1, Name = "Co", DisplayName = "Co" });
        db.Users.Add(new AppUser { Id = 1, Email = "a@test.com", DisplayName = "UserA", CompanyId = 1, IsActive = true,
            AccountType = AccountType.Standard, Role = UserRole.Employee, DoesChores = true });
        await db.SaveChangesAsync();

        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var page = new ChoresModel(
            db: db,
            choreService: Mock.Of<IChoreService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(),
            choreCategoryService: new ChoreCategoryService(db),
            grantService: Mock.Of<IGrantService>(),
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            logger: NullLogger<ChoresModel>.Instance,
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            calendarService: Mock.Of<IShiftCalendarService>(),
            justiceService: Mock.Of<IJusticeService>(),
            draftChoreService: Mock.Of<IDraftChoreService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>())
        {
            StartDate = W.D,
            EndDate = W.D
        };
        page.PageContext = new PageContext { HttpContext = new DefaultHttpContext() };
        var users = new List<AppUser> { new() { Id = 1, DisplayName = "UserA", CompanyId = 1 } };
        var chores = new List<Chore>
        {
            new() { Id = 7, UserId = 1, Date = W.D, Title = "Mop", CompanyId = 1, MoleculeId = 1 }
        };
        var overlays = new Dictionary<(int UserId, DateOnly Date), FyiOverlayData>
        {
            [(1, W.D)] = new(false, new List<FyiOverlayItem>(), new List<FyiOverlayItem>(), new List<string> { "party" }, null,
                new List<OverlayShiftItem> { new("party", "20:00", "02:00", false) })
        };
        var homeShifts = new Dictionary<(int UserId, DateOnly Date), List<ChoresModel.HomeShiftItem>>
        {
            [(1, W.D)] = new() { new ChoresModel.HomeShiftItem("Home", "00:00", "23:59", null, null) }
        };

        var (rows, _) = await page.BuildChoreCategoryGroupedRowsAsync(
            users, 1, chores, overlays,
            new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>>(),
            new Dictionary<(int UserId, DateOnly Date), string>(),
            homeShifts,
            isHebrew: false);

        var cell = rows.Single(r => r.Id == "user-1").Cells[W.D].Assignments;
        cell.Should().Contain(c => c.Id == 7 && c.DetailsType == "chore");
        cell.Where(c => c.Id == 0).Should().HaveCount(2, "the HOME overlay and the commitment are drawn").And
            .OnlyContain(c => c.DetailsType == "shift", "EVT-02: a context badge says what it is, and has no id of its own");
        cell.Count(c => c.DetailsType != null).Should().Be(3);
    }

    // ---- On-Call ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnCall_ALiveDutyIsADutyChip_AStagedOneIsNot()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var page = new OnCallModel(
            db: f.Db,
            onDutyService: Mock.Of<IOnDutyService>(),
            grantService: Mock.Of<IGrantService>(),
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            logger: NullLogger<OnCallModel>.Instance,
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            justiceService: Mock.Of<IJusticeService>(),
            draftDutyService: Mock.Of<IDraftDutyService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>())
        {
            StartDate = W.D,
            EndDate = W.D
        };
        var onDuties = new List<OnDuty>
        {
            new() { Id = 501, UserId = 7, Type = OnDutyType.Hakam, Date = W.D, User = new AppUser { Id = 7, DisplayName = "Live" } },
            // a staged draft row is synthetic: Id 0, no row of its own to open
            new() { Id = 0, UserId = 8, Type = OnDutyType.Hakam, Date = W.D, User = new AppUser { Id = 8, DisplayName = "Staged" } },
        };

        var cells = page.BuildCellsForDutyType((int)OnDutyType.Hakam, onDuties,
            new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>>(),
            new Dictionary<(int UserId, DateOnly Date), string>());

        var chips = cells[W.D].Assignments;
        chips.Single(c => c.Id == 501).DetailsType.Should().Be("duty");
        chips.Single(c => c.Id == 0).DetailsType.Should().BeNull();
    }
}
