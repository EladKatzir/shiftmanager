using System.Reflection;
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
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// The Shifts calendar and a tab's categories. By Person: a tab that ticks categories draws accordions for those only; everybody else stays under
/// their desk (nobody is lost), and the roster is untouched. By Shift: a row whose category is not one of the molecule's (an area-wide type that
/// carries another molecule's category) used to render nowhere; it now sits in the trailing "Other" group.
/// </summary>
public sealed class TabCategoriesCalendarTests : IAsyncLifetime
{
    private const int MolId = 1;
    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "Area", DisplayName = "Area" });
        _db.Molecules.Add(new Molecule { Id = MolId, AreaId = 1, Name = "Mol", Type = MoleculeType.Workforce });
        _db.Companies.Add(new Company { Id = 1, MoleculeId = MolId, Name = "Co", Slug = "co", DisplayName = "Co" });
        await _db.SaveChangesAsync();
        _db.ShiftCategories.AddRange(
            new ShiftCategory { Id = 1, MoleculeId = MolId, Name = "Guard", DisplayName = "Guard", SortOrder = 0 },
            new ShiftCategory { Id = 2, MoleculeId = MolId, Name = "Night", DisplayName = "Night", SortOrder = 1 });
        await _db.SaveChangesAsync();
        _db.Users.AddRange(
            User(1, "UserA"), User(2, "UserB"), User(3, "UserC"));
        await _db.SaveChangesAsync();
        _db.UserShiftCategories.AddRange(
            new UserShiftCategory { UserId = 1, ShiftCategoryId = 1 },
            new UserShiftCategory { UserId = 2, ShiftCategoryId = 2 });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static AppUser User(int id, string name) => new()
    {
        Id = id, Email = $"{name}@test.com", DisplayName = name, CompanyId = 1, IsActive = true,
        AccountType = AccountType.Standard, Role = UserRole.Employee, DoesShifts = true
    };

    private ShiftsModel BuildModel()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var model = new ShiftsModel(
            db: _db,
            calendarService: Mock.Of<IShiftCalendarService>(),
            grantService: Mock.Of<IGrantService>(),
            localizer: localizer.Object,
            companyLocalizationService: Mock.Of<ICompanyLocalizationService>(),
            tenantResolver: Mock.Of<ITenantResolver>(),
            logger: NullLogger<ShiftsModel>.Instance,
            jobTypeService: Mock.Of<IJobTypeService>(),
            traineeService: Mock.Of<ITraineeService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(),
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            dayNoteService: Mock.Of<ICalendarDayNoteService>(),
            justiceService: Mock.Of<IJusticeService>(),
            distributionListService: Mock.Of<IDistributionListService>(),
            categoryService: new ShiftCategoryService(_db),
            tabService: Mock.Of<IShiftTabService>(),
            draftService: Mock.Of<IDraftModeService>(),
            featureFlags: Mock.Of<IFeatureFlagService>());
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "99") }, "test"))
            }
        };
        model.StartDate = new DateOnly(2026, 6, 15);
        model.EndDate = new DateOnly(2026, 6, 21);
        return model;
    }

    private async Task<(List<ExcelCalendarRow> rows, List<ExcelCalendarGroup> groups)> GroupAsync(IReadOnlySet<int>? onlyCategories)
    {
        var users = new List<AppUser>
        {
            new() { Id = 1, DisplayName = "UserA", CompanyId = 1, DoesShifts = true },
            new() { Id = 2, DisplayName = "UserB", CompanyId = 1, DoesShifts = true },
            new() { Id = 3, DisplayName = "UserC", CompanyId = 1, DoesShifts = true }
        };
        return await BuildModel().BuildCategoryGroupedRowsAsync(users, MolId, new(), new(), new(), new(), new(), new(), onlyCategories);
    }

    [Fact]
    public async Task ByPerson_NoTabCategories_DrawsEveryCategoryAsBefore()
    {
        var (rows, groups) = await GroupAsync(null);

        groups.Select(g => g.Id).Should().ContainInOrder("category-1", "category-2", "company-1");
        rows.Where(r => r.GroupId == "category-2").Select(r => r.Id).Should().Equal("user-2");
        rows.Where(r => r.GroupId == "company-1").Select(r => r.Id).Should().Equal("user-3");
    }

    [Fact]
    public async Task ByPerson_ATabThatTicksACategory_DrawsOnlyThatAccordion_AndNobodyIsLost()
    {
        var (rows, groups) = await GroupAsync(new HashSet<int> { 1 });

        groups.Select(g => g.Id).Should().Equal("category-1", "company-1");
        rows.Where(r => r.GroupId == "category-1").Select(r => r.Id).Should().Equal("user-1");
        rows.Where(r => r.GroupId == "company-1").Select(r => r.Id).Should().BeEquivalentTo(new[] { "user-2", "user-3" },
            "a person of a category the tab does not show falls to their desk, exactly like a person with no category");
        rows.Select(r => r.Id).Distinct().Should().BeEquivalentTo(new[] { "user-1", "user-2", "user-3" });
    }

    private async Task<(List<ExcelCalendarRow> rows, List<ExcelCalendarGroup>? groups)> ByShiftGroupsAsync(params string?[] groupIds)
        => await ByShiftGroupsWithOwnAsync(null, groupIds);

    private async Task<(List<ExcelCalendarRow> rows, List<ExcelCalendarGroup>? groups)> ByShiftGroupsWithOwnAsync(
        IReadOnlyList<TabOwnCategory>? own, params string?[] groupIds)
    {
        var rows = groupIds.Select((g, i) => new ExcelCalendarRow { Id = $"shift-{i}", GroupId = g }).ToList();
        ShiftsModel.ApplyTabOwnCategories(rows, own);
        var method = typeof(ShiftsModel).GetMethod("BuildShiftCategoryGroupsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var groups = await (Task<List<ExcelCalendarGroup>?>)method.Invoke(BuildModel(), new object?[] { MolId, rows, own })!;
        return (rows, groups);
    }

    [Fact]
    public async Task ByShift_OwnCategories_GroupTheirRows_AfterTheSharedOnes_AndBeforeOther()
    {
        // shift-0 and shift-1 are in shared categories; shift-2 is uncategorized; the tab puts shift-1 and shift-2 in its own category 7.
        var own = new[] { new TabOwnCategory(7, "Night ops", "#112233", 0, new[] { 1, 2 }), new TabOwnCategory(8, "Empty one", null, 1, new[] { 99 }) };

        var (rows, groups) = await ByShiftGroupsWithOwnAsync(own, "category-1", "category-2", null, null);

        groups!.Select(g => g.Id).Should().Equal("category-1", "tabgroup-7", "category-other");
        rows.Single(r => r.Id == "shift-1").GroupId.Should().Be("tabgroup-7", "on this tab the own category wins over the shift type's shared category");
        rows.Single(r => r.Id == "shift-2").GroupId.Should().Be("tabgroup-7");
        rows.Single(r => r.Id == "shift-3").GroupId.Should().Be("category-other");
        groups.Single(g => g.Id == "tabgroup-7").Should().BeEquivalentTo(new { Name = "Night ops", Color = "#112233", MemberCount = 2 },
            o => o.Including(g => g.Name).Including(g => g.Color).Including(g => g.MemberCount));
        groups.Should().NotContain(g => g.Id == "tabgroup-8", "an own category with no row on the calendar draws nothing");
    }

    [Fact]
    public async Task ByShift_OwnCategoriesAlone_GroupTheTab_EvenWhenTheMoleculeHasNoSharedCategoryInUse()
    {
        // The molecule's categories exist (category-1/2) but no row of this tab is in one: only the own category makes it grouped.
        var own = new[] { new TabOwnCategory(7, "Mine", null, 0, new[] { 0 }) };

        var (rows, groups) = await ByShiftGroupsWithOwnAsync(own, null, null);

        groups!.Select(g => g.Id).Should().Equal("tabgroup-7", "category-other");
        rows.Select(r => r.GroupId).Should().Equal("tabgroup-7", "category-other");
    }

    [Fact]
    public async Task ByShift_NoOwnCategories_IsExactlyTheSharedGrouping()
    {
        var (_, withNull) = await ByShiftGroupsWithOwnAsync(null, "category-1", null);
        var (_, withEmpty) = await ByShiftGroupsWithOwnAsync(Array.Empty<TabOwnCategory>(), "category-1", null);

        withNull!.Select(g => g.Id).Should().Equal("category-1", "category-other");
        withEmpty!.Select(g => g.Id).Should().Equal(withNull.Select(g => g.Id));
    }

    [Fact]
    public async Task ByShift_ARowWithAnotherMoleculesCategory_LandsInTheOtherGroup_NotNowhere()
    {
        // shift-1 carries category 99 (an area-wide type created in a sibling molecule): this molecule has no accordion for it.
        var (rows, groups) = await ByShiftGroupsAsync("category-1", "category-99", null);

        groups.Should().NotBeNull();
        groups!.Select(g => g.Id).Should().Equal("category-1", "category-other");
        rows.Single(r => r.Id == "shift-1").GroupId.Should().Be("category-other");
        rows.Single(r => r.Id == "shift-2").GroupId.Should().Be("category-other");
        groups.Single(g => g.Id == "category-other").MemberCount.Should().Be(2);
        rows.Should().OnlyContain(r => groups.Any(g => g.Id == r.GroupId), "every row has a group to render in");
    }

    [Fact]
    public async Task ByShift_RowsOfKnownCategoriesAndUncategorizedRows_AreGroupedAsBefore()
    {
        var (rows, groups) = await ByShiftGroupsAsync("category-2", "category-1", null);

        groups!.Select(g => g.Id).Should().Equal("category-1", "category-2", "category-other");
        rows.Single(r => r.Id == "shift-2").GroupId.Should().Be("category-other");
    }

    [Fact]
    public async Task ByShift_WhenNoRowHasAKnownCategory_TheLayoutIsFlat()
    {
        var (_, groups) = await ByShiftGroupsAsync("category-99", null);

        groups.Should().BeNull("with no accordion to draw the flat layout renders every row");
    }
}
