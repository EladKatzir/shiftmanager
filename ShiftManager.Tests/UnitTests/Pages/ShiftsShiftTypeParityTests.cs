using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using W =ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FND-01: the Shifts grid and the annotation anchor validator must agree on which rows a Shifts calendar (molecule,
/// job type) shows, on the calendar level ("All", Tab = null) and on every active tab.
///
/// <para>The <c>Pinned</c> theories fix the rows the page renders for the <see cref="CalendarAnnotationWorld"/>
/// fixture (By Shift rows, the By Person shift-type list and the By Person roster incl. tab cross-over rows). They
/// were written against the page's own predicates BEFORE those moved into <c>ShiftCalendarQueries</c>, so they prove
/// the move behavior-preserving.</para>
///
/// <para>Real SQLite; the page model runs with the real <see cref="ShiftCalendarService"/> and
/// <see cref="ShiftTabService"/> over a context carrying the tenant query filters of Desk1.</para>
/// </summary>
public sealed class ShiftsShiftTypeParityTests : IDisposable
{
    private readonly CalendarAnnotationWorld _world = W.Create();
    private readonly AppDbContext _pageDb;

    public ShiftsShiftTypeParityTests()
    {
        _pageDb = _world.ContextFor(W.Desk1);
    }

    public void Dispose()
    {
        _pageDb.Dispose();
        _world.Dispose();
    }

    // ---- pinned page rows (characterization) -------------------------------------------------------------------

    public static TheoryData<int, int?, int?, int[]> PinnedShiftRows => new()
    {
        // calendar level: molecule + area overlay; job type or shared null job type
        { W.Molecule1, W.Alhut, null, new[] { W.AlhutMorning, W.AlhutEvening, W.SharedTactical, W.HomeShared, W.OfflineAlhut, W.HomePmAlhut, W.AreaAlhut, W.AreaShared } },
        // Geo = {AlhutMorning} + shared null-job-type rows + HOME/HOME_PM/OFFLINE
        { W.Molecule1, W.Alhut, W.TabGeo, new[] { W.AlhutMorning, W.SharedTactical, W.HomeShared, W.OfflineAlhut, W.HomePmAlhut, W.AreaShared } },
        // Tacti: empty selection = every row of the calendar
        { W.Molecule1, W.Alhut, W.TabTacti, new[] { W.AlhutMorning, W.AlhutEvening, W.SharedTactical, W.HomeShared, W.OfflineAlhut, W.HomePmAlhut, W.AreaAlhut, W.AreaShared } },
        { W.Molecule1, W.Text, null, new[] { W.TextOnly, W.TextEvening, W.SharedTactical, W.HomeShared, W.AreaShared } },
        { W.Molecule1, W.Text, W.TabText, new[] { W.TextOnly, W.SharedTactical, W.HomeShared, W.AreaShared } },
        // Tech: only null-job-type rows (incl. the same area's null-job-type area type); on a tab the explicit
        // selection governs, HOME/OFFLINE still everywhere
        { W.Molecule6Tech, null, null, new[] { W.TechA, W.TechB, W.TechHome, W.TechOffline, W.AreaShared } },
        { W.Molecule6Tech, null, W.TabTech, new[] { W.TechA, W.TechHome, W.TechOffline } },
        { W.Molecule2, W.Alhut, null, new[] { W.M2Alhut, W.AreaAlhut, W.AreaShared } },
    };

    [Theory]
    [MemberData(nameof(PinnedShiftRows))]
    public async Task Pinned_ByShiftRows(int moleculeId, int? jobTypeId, int? tab, int[] expected)
    {
        var model = Model(moleculeId, jobTypeId, tab);

        await model.BuildShiftBasedCalendarAsync(moleculeId, jobTypeId);

        ShiftTypeIdsOf(model.CalendarData.Rows).Should().BeEquivalentTo(expected);
        model.ShiftTypes.Select(st => st.Id).Should().BeEquivalentTo(expected);
    }

    [Theory]
    [MemberData(nameof(PinnedShiftRows))]
    public async Task Pinned_ByPersonShiftTypeList(int moleculeId, int? jobTypeId, int? tab, int[] expected)
    {
        var model = Model(moleculeId, jobTypeId, tab);

        await model.BuildUserBasedCalendarAsync(moleculeId, jobTypeId);

        model.ShiftTypes.Select(st => st.Id).Should().BeEquivalentTo(expected);
    }

    public static TheoryData<int, int?, int?, int[]> PinnedRosters => new()
    {
        // GetUsersForCalendarAsync: active, not GroupUser, home desk in the molecule, the calendar's job type
        { W.Molecule1, W.Alhut, null, new[] { W.Alice, W.Bob, W.Mila, W.Noa, W.Eve, W.Frank, W.Gil, W.Hana } },
        // Geo (desks {Desk1}): Desk1's people + cross-over rows of the week: Bob (AlhutMorning) and Hana (HOME_PM,
        // on every tab); not Frank (AlhutEvening is not on Geo), not Gil (an area type without molecule is not in
        // the page's assignments), not Eve (her assignment is outside the week)
        { W.Molecule1, W.Alhut, W.TabGeo, new[] { W.Alice, W.Mila, W.Noa, W.Bob, W.Hana } },
        // Tacti: no desk selected = the whole roster
        { W.Molecule1, W.Alhut, W.TabTacti, new[] { W.Alice, W.Bob, W.Mila, W.Noa, W.Eve, W.Frank, W.Gil, W.Hana } },
        { W.Molecule1, W.Text, null, new[] { W.Carol, W.Tali } },
        { W.Molecule1, W.Text, W.TabText, new[] { W.Tali } },
        // Tech: no job-type filter
        { W.Molecule6Tech, null, null, new[] { W.Tom } },
        { W.Molecule6Tech, null, W.TabTech, new[] { W.Tom } },
    };

    [Theory]
    [MemberData(nameof(PinnedRosters))]
    public async Task Pinned_ByPersonRoster(int moleculeId, int? jobTypeId, int? tab, int[] expected)
    {
        var model = Model(moleculeId, jobTypeId, tab);

        await model.BuildUserBasedCalendarAsync(moleculeId, jobTypeId);

        UserIdsOf(model.CalendarData.Rows).Should().BeEquivalentTo(expected);
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private ShiftsModel Model(int moleculeId, int? jobTypeId, int? tab)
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
                Mock.Of<ICompanyCacheService>(), names.Object),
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

    private static int[] ShiftTypeIdsOf(IEnumerable<ExcelCalendarRow> rows) => IdsOf(rows, "shift-");

    private static int[] UserIdsOf(IEnumerable<ExcelCalendarRow> rows) => IdsOf(rows, "user-");

    private static int[] IdsOf(IEnumerable<ExcelCalendarRow> rows, string prefix) => rows
        .Select(r => r.Id)
        .Where(id => id.StartsWith(prefix, StringComparison.Ordinal))
        .Select(id => int.Parse(id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture))
        .Distinct()
        .ToArray();
}
