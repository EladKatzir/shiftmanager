using System.Globalization;
using System.Security.Claims;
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
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Every "By User" calendar row carries the person's hometype (the grey sub-label) and qualifications (the chip) - Shifts (category-grouped and
/// list-grouped), Chores, Overview and Team (one builder). A person with neither carries nothing, so their row is exactly what it was.
/// Real SQLite; the page builders are invoked directly (InternalsVisibleTo), like the other row-builder tests.
/// </summary>
public sealed class UserRowExtrasWiringTests : IAsyncLifetime
{
    private const int MolId = 1;
    private const int CompanyId = 1;
    private const string Certs = "[\"First Aid\",\"Medic\",\"Driver\"]";

    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;
    private readonly CultureInfo _savedUi = CultureInfo.CurrentUICulture;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await _connection.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "Area", DisplayName = "Area" });
        _db.Molecules.Add(new Molecule { Id = MolId, AreaId = 1, Name = "Mol", Type = MoleculeType.Workforce });
        _db.Companies.Add(new Company { Id = CompanyId, MoleculeId = MolId, Name = "Co", Slug = "co", DisplayName = "Co" });
        _db.HomeTypes.Add(new HomeType { Id = 7, CompanyId = CompanyId, MoleculeId = MolId, Name = "Round A", NameHe = "סבב א", IsActive = true });
        _db.ShiftCategories.Add(new ShiftCategory { Id = 1, MoleculeId = MolId, Name = "Guard", DisplayName = "Guard", SortOrder = 0, IsActive = true });
        _db.ShiftCategories.Add(new ShiftCategory { Id = 2, MoleculeId = MolId, Name = "Gate", DisplayName = "Gate", SortOrder = 1, IsActive = true });
        _db.ChoreCategories.Add(new ChoreCategory { Id = 1, MoleculeId = MolId, Name = "Physical", DisplayName = "Physical", SortOrder = 0, IsActive = true });
        await _db.SaveChangesAsync();

        // 1 = hometype + three qualifications; 2 = nothing at all.
        _db.Users.AddRange(
            new AppUser { Id = 1, Email = "a@test.com", DisplayName = "UserA", CompanyId = CompanyId, IsActive = true, AccountType = AccountType.Standard, Role = UserRole.Employee, DoesShifts = true, DoesChores = true, HomeTypeId = 7, Certifications = Certs },
            new AppUser { Id = 2, Email = "b@test.com", DisplayName = "UserB", CompanyId = CompanyId, IsActive = true, AccountType = AccountType.Standard, Role = UserRole.Employee, DoesShifts = true, DoesChores = true });
        await _db.SaveChangesAsync();
        _db.UserShiftCategories.AddRange(new UserShiftCategory { UserId = 1, ShiftCategoryId = 1 }, new UserShiftCategory { UserId = 1, ShiftCategoryId = 2 }, new UserShiftCategory { UserId = 2, ShiftCategoryId = 1 });
        _db.UserChoreCategories.AddRange(new UserChoreCategory { UserId = 1, ChoreCategoryId = 1 }, new UserChoreCategory { UserId = 2, ChoreCategoryId = 1 });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        CultureInfo.CurrentUICulture = _savedUi;
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static Mock<IStringLocalizer<SharedResources>> Loc()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer;
    }

    private static PageContext Ctx() => new()
    {
        HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "99") }, "test")) }
    };

    private ShiftsModel ShiftsPage(IDistributionListService? lists = null)
    {
        var model = new ShiftsModel(
            db: _db, calendarService: Mock.Of<IShiftCalendarService>(), grantService: Mock.Of<IGrantService>(), localizer: Loc().Object,
            companyLocalizationService: Mock.Of<ICompanyLocalizationService>(), tenantResolver: Mock.Of<ITenantResolver>(),
            logger: NullLogger<ShiftsModel>.Instance, jobTypeService: Mock.Of<IJobTypeService>(), traineeService: Mock.Of<ITraineeService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(), textEntryService: Mock.Of<ICalendarTextEntryService>(),
            dayNoteService: Mock.Of<ICalendarDayNoteService>(), justiceService: Mock.Of<IJusticeService>(),
            distributionListService: lists ?? Mock.Of<IDistributionListService>(), categoryService: new ShiftCategoryService(_db),
            tabService: Mock.Of<IShiftTabService>(), draftService: Mock.Of<IDraftModeService>(), featureFlags: Mock.Of<IFeatureFlagService>());
        model.PageContext = Ctx();
        model.StartDate = new DateOnly(2026, 6, 15);
        model.EndDate = new DateOnly(2026, 6, 21);
        return model;
    }

    private ChoresModel ChoresPage()
    {
        var model = new ChoresModel(
            db: _db, choreService: Mock.Of<IChoreService>(), choreTypeService: Mock.Of<IChoreTypeService>(),
            choreCategoryService: new ChoreCategoryService(_db), grantService: Mock.Of<IGrantService>(), companyContext: Mock.Of<ICompanyContext>(),
            localizer: Loc().Object, logger: NullLogger<ChoresModel>.Instance, textEntryService: Mock.Of<ICalendarTextEntryService>(),
            calendarService: Mock.Of<IShiftCalendarService>(), justiceService: Mock.Of<IJusticeService>(),
            draftChoreService: Mock.Of<IDraftChoreService>(), draftLifecycle: Mock.Of<IDraftLifecycle>());
        model.PageContext = Ctx();
        model.StartDate = new DateOnly(2026, 6, 15);
        model.EndDate = new DateOnly(2026, 6, 21);
        return model;
    }

    private OverviewCalendarBuilder OverviewBuilder()
    {
        var companyLocalization = new Mock<ICompanyLocalizationService>();
        companyLocalization.Setup(s => s.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync((ShiftType st, int _, string __) => st.Key);
        var textEntries = new Mock<ICalendarTextEntryService>();
        textEntries.Setup(s => s.GetOverviewNotesForCompanyAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>())).ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), string>());
        textEntries.Setup(s => s.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>());
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(false);
        return new OverviewCalendarBuilder(_db, textEntries.Object, companyLocalization.Object, Loc().Object, feature.Object);
    }

    private static List<AppUser> FullUsers(AppDbContext db) => db.Users.AsNoTracking().OrderBy(u => u.Id).ToList();

    private static readonly Dictionary<(int UserId, DateOnly Date), FyiOverlayData> NoOverlays = new();
    private static readonly Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> NoText = new();
    private static readonly Dictionary<(int UserId, DateOnly Date), string> NoNotes = new();

    private static void AssertCarried(ExcelCalendarRow row)
    {
        row.SubLabel.Should().Be("Round A", "the hometype is the grey sub-label");
        row.Qualification.Should().NotBeNull();
        row.Qualification!.Text.Should().Be("First Aid+");
        row.Qualification.All.Should().Be("First Aid, Medic, Driver");
    }

    private static void AssertEmpty(ExcelCalendarRow row)
    {
        row.SubLabel.Should().BeNull();
        row.Qualification.Should().BeNull();
    }

    // ---------------------------------------------------------------- Shifts

    [Fact]
    public async Task Shifts_CategoryGrouped_EveryRowOfThePerson_CarriesTheSubLabelAndTheChip()
    {
        var (rows, _) = await ShiftsPage().BuildCategoryGroupedRowsAsync(FullUsers(_db), MolId, new(), new(), NoOverlays, new(), NoText, NoNotes);

        var mine = rows.Where(r => r.Id == "user-1").ToList();
        mine.Should().HaveCount(2, "the person is mirrored under both of their categories");
        mine.ForEach(AssertCarried);
        AssertEmpty(rows.Single(r => r.Id == "user-2"));
    }

    [Fact]
    public async Task Shifts_CategoryGrouped_InHebrew_TheSubLabelIsTheHebrewName()
    {
        CultureInfo.CurrentUICulture = new CultureInfo("he-IL");

        var (rows, _) = await ShiftsPage().BuildCategoryGroupedRowsAsync(FullUsers(_db), MolId, new(), new(), NoOverlays, new(), NoText, NoNotes);

        rows.First(r => r.Id == "user-1").SubLabel.Should().Be("סבב א");
    }

    [Fact]
    public async Task Shifts_CategoryGrouped_ARotationThatIsSwitchedOff_NoLongerLabelsAnyone()
    {
        _db.HomeTypes.Single(h => h.Id == 7).IsActive = false;
        await _db.SaveChangesAsync();

        var (rows, _) = await ShiftsPage().BuildCategoryGroupedRowsAsync(FullUsers(_db), MolId, new(), new(), NoOverlays, new(), NoText, NoNotes);

        rows.First(r => r.Id == "user-1").SubLabel.Should().BeNull();
        rows.First(r => r.Id == "user-1").Qualification.Should().NotBeNull("the qualifications do not depend on the rotation");
    }

    [Fact]
    public async Task Shifts_ListGrouped_BothTheListSectionAndTheOtherSection_CarryTheExtras()
    {
        var lists = new Mock<IDistributionListService>();
        lists.Setup(s => s.GetListsWithMembersAsync(It.IsAny<IEnumerable<int>>(), MolId))
            .ReturnsAsync(new List<DistributionListWithMembers> { new(5, "List", new List<int> { 1 }) });

        var (rows, _) = await ShiftsPage(lists.Object).BuildListGroupedRowsAsync(FullUsers(_db), new List<int> { 5 }, MolId, new(), new(), NoOverlays, new(), NoText, NoNotes);

        AssertCarried(rows.Single(r => r.Id == "user-1" && r.GroupId == "dl-5"));
        AssertEmpty(rows.Single(r => r.Id == "user-2" && r.GroupId == "dl-other"));
    }

    [Fact]
    public void Shifts_BuildUserRow_TakesTheExtras_AndKeepsAnExplicitSubLabel()
    {
        var page = ShiftsPage();
        var extras = new UserRowExtras("Round A", new QualificationChip("First Aid", 2, "First Aid, Medic, Driver"));

        var carried = page.BuildUserRow(_db.Users.First(u => u.Id == 1), null, null, null, new(), new(), NoOverlays, new(), NoText, NoNotes, extras);
        var explicitLabel = page.BuildUserRow(_db.Users.First(u => u.Id == 1), null, null, "kept", new(), new(), NoOverlays, new(), NoText, NoNotes, extras);
        var plain = page.BuildUserRow(_db.Users.First(u => u.Id == 2), null, null, null, new(), new(), NoOverlays, new(), NoText, NoNotes);

        AssertCarried(carried);
        explicitLabel.SubLabel.Should().Be("kept");
        AssertEmpty(plain);
    }

    // ---------------------------------------------------------------- Chores

    [Fact]
    public async Task Chores_TheRosterQuery_LoadsTheFieldsTheExtrasNeed()
    {
        var users = await ChoresPage().GetUsersForMoleculeAsync(MolId);

        users.Single(u => u.Id == 1).HomeTypeId.Should().Be(7);
        users.Single(u => u.Id == 1).Certifications.Should().Be(Certs);
    }

    [Fact]
    public async Task Chores_CategoryGrouped_EveryRowOfThePerson_CarriesTheSubLabelAndTheChip()
    {
        var page = ChoresPage();
        var users = await page.GetUsersForMoleculeAsync(MolId);

        var (rows, _) = await page.BuildChoreCategoryGroupedRowsAsync(users, MolId, new List<Chore>(), NoOverlays, NoText, NoNotes,
            new Dictionary<(int UserId, DateOnly Date), List<ChoresModel.HomeShiftItem>>(), isHebrew: false);

        AssertCarried(rows.Single(r => r.Id == "user-1"));
        AssertEmpty(rows.Single(r => r.Id == "user-2"));
    }

    // ---------------------------------------------------------------- Overview / Team

    [Fact]
    public async Task Overview_EveryRow_CarriesTheSubLabelAndTheChip()
    {
        var start = new DateOnly(2026, 7, 5);

        var vm = await OverviewBuilder().BuildAsync(CompanyId, FullUsers(_db), start, start.AddDays(6), "week", canEditNotes: false);

        AssertCarried(vm.Rows.Single(r => r.Id == "user-1"));
        AssertEmpty(vm.Rows.Single(r => r.Id == "user-2"));
    }
}
