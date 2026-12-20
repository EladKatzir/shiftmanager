using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Api.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-1: the shadow-refresh data endpoints over the REAL SQLite <see cref="CalendarAnnotationWorld"/> with the REAL
/// <see cref="ScopeFilterService"/>, grant, hierarchy and tenant services — the requests QA-01 observed, end to end.
/// <list type="bullet">
/// <item>C41 (QA-01 D-1): GetShiftsData / GetChoresData / GetOnCallData answer exactly for the calendars the page offers
/// the caller, inside the caller's Project. 403 + "Access denied" otherwise.</item>
/// <item>C35: a switched member's own molecule is the ACTIVE desk's (GetChoresData's own-molecule fallback).</item>
/// <item>C34: GetOverviewData answers only for the caller's ACTIVE desk; any other desk is the unauthorized answer.</item>
/// </list>
/// Always on: none of these endpoints reads the annotation switch.
/// </summary>
public sealed class DataEndpointBoundTests : IAsyncLifetime
{
    private const int AreaAdmin = 90;
    private const string Start = "2026-12-13", End = "2026-12-19";

    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
        _world.Db.Users.Add(new AppUser
        {
            Id = AreaAdmin,
            CompanyId = W.Desk1,
            Email = "u90@fx1.test",
            DisplayName = "Area Admin",
            IsActive = true,
            DoesShifts = true,
            DoesChores = true,
            AccountType = AccountType.Standard,
            JobTypeId = W.Alhut,
            Role = UserRole.AreaAdmin,
            Rank = MilitaryRank.Seren,
            RoleTemplateId = 10
        });
        await _world.Db.SaveChangesAsync();
        var grants = new GrantService(_world.Db, new HierarchyService(_world.Db), Mock.Of<IAuditLogService>());
        await grants.ApplyAutoGrantsAsync(AreaAdmin, 10, new GrantScope(
            ProjectId: W.Project1, AreaId: W.Area1, MoleculeId: W.Molecule1, CompanyId: W.Desk1, JobTypeId: W.Alhut));
        _world.Db.ChangeTracker.Clear();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    // ---- model factories ------------------------------------------------------------------------------------------

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string key) => new LocalizedString(key, key));
        return localizer.Object;
    }

    private static PageContext PageFor(W.Caller caller) => new() { HttpContext = caller.Http };

    private static GetShiftsDataModel ShiftsModel(W.Caller caller)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(false);
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync("shift");
        var calendar = new ShiftCalendarService(caller.Db, NullLogger<ShiftCalendarService>.Instance,
            Mock.Of<ICompanyCacheService>(), names.Object, feature.Object);
        return new GetShiftsDataModel(calendar, FxScopeHelpers.ScopeFilter(caller), caller.Db,
            NullLogger<GetShiftsDataModel>.Instance, names.Object, caller.Tenant, Localizer(), new ShiftTabService(caller.Db))
        {
            PageContext = PageFor(caller)
        };
    }

    private static GetChoresDataModel ChoresModel(W.Caller caller) =>
        new(new ChoreTypeService(caller.Db), FxScopeHelpers.ScopeFilter(caller), caller.Db,
            NullLogger<GetChoresDataModel>.Instance, Localizer())
        {
            PageContext = PageFor(caller)
        };

    private static GetOnCallDataModel OnCallModel(W.Caller caller) =>
        new(FxScopeHelpers.ScopeFilter(caller), caller.Db, NullLogger<GetOnCallDataModel>.Instance, Localizer())
        {
            PageContext = PageFor(caller)
        };

    private static GetOverviewDataModel OverviewModel(W.Caller caller)
    {
        var textEntry = new Mock<ICalendarTextEntryService>();
        textEntry.Setup(s => s.GetOverviewNotesForCompanyAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), string>());
        textEntry.Setup(s => s.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>());
        return new GetOverviewDataModel(textEntry.Object, caller.Tenant, caller.Db,
            NullLogger<GetOverviewDataModel>.Instance, Localizer())
        {
            PageContext = PageFor(caller)
        };
    }

    private static int StatusOf(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        return json.StatusCode ?? 200;
    }

    private static string BodyOf(IActionResult result) => JsonSerializer.Serialize(((JsonResult)result).Value);

    private static void ShouldBeDenied(IActionResult result)
    {
        StatusOf(result).Should().Be(403);
        BodyOf(result).Should().Contain("\"success\":false").And.Contain("\"message\":\"Access denied\"");
    }

    private static void ShouldBeAnswered(IActionResult result)
    {
        StatusOf(result).Should().Be(200, BodyOf(result));
        BodyOf(result).Should().Contain("\"success\":true");
    }

    // ---- C41: GetShiftsData -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Owner, null, W.Molecule4, W.P2Job)]                  // the Project-1 Owner -> Project 2
    [InlineData(W.PMoleculeAdmin, null, W.Molecule4, W.P2Job)]        // moladmin_oren
    [InlineData(W.POtherMoleculeAdmin, null, W.Molecule4, W.P2Job)]   // moladmin_ella
    [InlineData(AreaAdmin, "AreaAdmin", W.Molecule4, W.P2Job)]        // areaadmin
    [InlineData(W.Employee, "Director", W.Molecule4, W.P2Job)]        // dir_alhut
    [InlineData(W.PMoleculeAdmin, null, W.Molecule2, W.Alhut)]        // same Project, not on the page's selector
    [InlineData(W.Employee, "Director", W.Molecule6Tech, null)]
    public async Task GetShiftsData_RefusesAMoleculeTheShiftsPageDoesNotOffer(int userId, string? role, int moleculeId, int? jobTypeId)
    {
        using var caller = _world.As(userId);
        if (role is not null)
            caller.WithRole(role);

        ShouldBeDenied(await ShiftsModel(caller).OnGetAsync(moleculeId, jobTypeId, Start, End, null));
    }

    [Theory]
    [InlineData(W.Employee, null, W.Molecule1, W.Alhut)]
    [InlineData(W.PMoleculeAdmin, null, W.Molecule1, W.Alhut)]
    [InlineData(W.Owner, null, W.Molecule2, W.Alhut)]                  // the Owner inside its Project (DEF-PRJ stays within it)
    [InlineData(W.P2User, null, W.Molecule4, W.P2Job)]
    [InlineData(AreaAdmin, "AreaAdmin", W.Molecule2, W.Alhut)]         // an area-wide role inside its area
    [InlineData(W.M2ShiftViewer, null, W.Molecule2, W.Alhut)]
    public async Task GetShiftsData_AnswersAMoleculeTheShiftsPageOffers(int userId, string? role, int moleculeId, int jobTypeId)
    {
        using var caller = _world.As(userId);
        if (role is not null)
            caller.WithRole(role);

        ShouldBeAnswered(await ShiftsModel(caller).OnGetAsync(moleculeId, jobTypeId, Start, End, null));
    }

    [Fact]
    public async Task GetShiftsData_AHiddenTab_AnswersLikeAll_NotWithTheHiddenTabsSelection()
    {
        // The world's "Old" tab (TabOldInactive) is hidden and selects only AlhutEvening; Bob works AlhutMorning on the day asked for.
        // L9: the page shows no hidden tab (it falls back to All), so the data call must not filter by its selection either.
        using var caller = _world.As(W.Employee);

        // The answer carries the time it was made ("timestamp"); everything else must be equal.
        static string WithoutTimestamp(string body) => System.Text.RegularExpressions.Regex.Replace(body, "\"timestamp\":\"[^\"]*\"", "\"timestamp\":\"-\"");
        var all = WithoutTimestamp(BodyOf(await ShiftsModel(caller).OnGetAsync(W.Molecule1, W.Alhut, Start, End, null)));
        var hidden = WithoutTimestamp(BodyOf(await ShiftsModel(caller).OnGetAsync(W.Molecule1, W.Alhut, Start, End, W.TabOldInactive)));

        hidden.Should().Be(all, "a hidden tab is an unknown tab: the answer is the data of All");
        all.Should().Contain($"\"shiftTypeId\":{W.AlhutMorning},", "the control: the day has a morning shift that the hidden tab's selection would have dropped");
    }

    [Fact]
    public async Task GetShiftsData_ATabThatTicksOnlyACategory_NarrowsToThatCategorysShiftTypes()
    {
        // A tab that ticks only a category has NO explicit shift types; the endpoint used to read that as "no restriction" and answer with
        // everything. It must answer what the page draws for the tab: the category's shift types (plus the rows on every tab).
        var db = _world.Db;
        db.ShiftCategories.AddRange(
            new ShiftCategory { Id = 9001, MoleculeId = W.Molecule1, Name = "Mornings", DisplayName = "Mornings" },
            new ShiftCategory { Id = 9002, MoleculeId = W.Molecule1, Name = "Evenings", DisplayName = "Evenings" });
        await db.SaveChangesAsync();
        (await db.ShiftTypes.FindAsync(W.AlhutMorning))!.CategoryId = 9001;
        (await db.ShiftTypes.FindAsync(W.AlhutEvening))!.CategoryId = 9002;
        var eveningTab = new ShiftTab { MoleculeId = W.Molecule1, JobTypeId = W.Alhut, NameEn = "Ev", NameHe = "ערב", SortOrder = 90 };
        var morningTab = new ShiftTab { MoleculeId = W.Molecule1, JobTypeId = W.Alhut, NameEn = "Mo", NameHe = "בוקר", SortOrder = 91 };
        db.ShiftTabs.AddRange(eveningTab, morningTab);
        await db.SaveChangesAsync();
        db.ShiftTabCategories.AddRange(
            new ShiftTabCategory { ShiftTabId = eveningTab.Id, ShiftCategoryId = 9002 },
            new ShiftTabCategory { ShiftTabId = morningTab.Id, ShiftCategoryId = 9001 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var caller = _world.As(W.Employee);
        var evening = BodyOf(await ShiftsModel(caller).OnGetAsync(W.Molecule1, W.Alhut, Start, End, eveningTab.Id));
        var morning = BodyOf(await ShiftsModel(caller).OnGetAsync(W.Molecule1, W.Alhut, Start, End, morningTab.Id));
        var all = BodyOf(await ShiftsModel(caller).OnGetAsync(W.Molecule1, W.Alhut, Start, End, null));

        all.Should().Contain($"\"shiftTypeId\":{W.AlhutMorning},", "the control: the day has a morning shift");
        morning.Should().Contain($"\"shiftTypeId\":{W.AlhutMorning},", "the morning tab ticks the category that holds it");
        evening.Should().NotContain($"\"shiftTypeId\":{W.AlhutMorning},", "the evening tab ticks another category: the morning shift is not on it");
    }

    [Fact]
    public async Task GetShiftsData_ASwitchedOwner_AnswersTheSelectedProject2Desk_AndNoLongerProject1()
    {
        using var caller = _world.As(W.Owner, switchedDesk: W.Desk4);
        ShouldBeAnswered(await ShiftsModel(caller).OnGetAsync(W.Molecule4, W.P2Job, Start, End, null));
        ShouldBeDenied(await ShiftsModel(caller).OnGetAsync(W.Molecule1, W.Alhut, Start, End, null));
    }

    // ---- C41 + C35: GetChoresData -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Owner, null, W.Molecule4)]
    [InlineData(W.Employee, "Director", W.Molecule4)]                  // dir_alhut GetChoresData?moleculeId=<Project 2>
    [InlineData(AreaAdmin, "AreaAdmin", W.Molecule4)]
    [InlineData(W.PMoleculeAdmin, null, W.Molecule4)]
    [InlineData(W.Employee, "Director", W.Molecule2)]                  // in-Project, not offered by the Chores page
    [InlineData(W.ChoreAssigner, null, W.Molecule6Tech)]
    public async Task GetChoresData_RefusesAMoleculeTheChoresPageDoesNotOffer(int userId, string? role, int moleculeId)
    {
        using var caller = _world.As(userId);
        if (role is not null)
            caller.WithRole(role);

        ShouldBeDenied(await ChoresModel(caller).OnGetAsync(moleculeId, Start, End));
    }

    [Theory]
    [InlineData(W.Employee, W.Molecule1)]
    [InlineData(W.ChoreAssigner, W.Molecule2)]                         // AssignChores at Molecule 2
    [InlineData(W.AreaChoreViewer, W.Molecule2)]                       // ViewChores at Area 1 (home Area 2)
    [InlineData(W.Owner, W.Molecule1)]
    [InlineData(W.P2User, W.Molecule4)]
    public async Task GetChoresData_AnswersAMoleculeTheChoresPageOffers(int userId, int moleculeId)
    {
        using var caller = _world.As(userId);
        ShouldBeAnswered(await ChoresModel(caller).OnGetAsync(moleculeId, Start, End));
    }

    [Fact]
    public async Task GetChoresData_ASwitchedMember_RefreshesTheActiveDesksMolecule_NotTheHomeDesks()
    {
        // C35: the page (R93) shows the switched member the ACTIVE desk's molecule (Desk7 -> Molecule 7); the refresh used
        // the home desk's (Molecule 1), got a 403 and the page stayed stale.
        using var caller = _world.As(W.MultiDesk, switchedDesk: W.Desk7);
        ShouldBeAnswered(await ChoresModel(caller).OnGetAsync(W.Molecule7NoJobTypes, Start, End));
        ShouldBeDenied(await ChoresModel(caller).OnGetAsync(W.Molecule1, Start, End));
        ShouldBeDenied(await ChoresModel(caller).OnGetAsync(W.Molecule2, Start, End)); // nobody gains a molecule the page does not show
    }

    // ---- C41: GetOnCallData -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Owner, null, W.Area3)]                               // the Owner reads Project 2's On-Call data today
    [InlineData(W.Employee, "Director", W.Area3)]
    [InlineData(W.Employee, "Director", W.Area2)]                      // in-Project, not offered
    [InlineData(W.AreaViewer, null, W.Area3)]
    public async Task GetOnCallData_RefusesAnAreaTheOnCallPageDoesNotOffer_InTheCallersProject(int userId, string? role, int areaId)
    {
        using var caller = _world.As(userId);
        if (role is not null)
            caller.WithRole(role);

        ShouldBeDenied(await OnCallModel(caller).OnGetAsync(areaId, Start, End));
    }

    [Theory]
    [InlineData(W.Employee, W.Area1)]                                  // the home desk's area
    [InlineData(W.Owner, W.Area2)]
    [InlineData(W.AreaViewer, W.Area2)]                                // ViewAllAreas, inside its Project
    [InlineData(W.AreaChoreViewer, W.Area1)]                           // the page offers the area of any grant row
    [InlineData(W.P2User, W.Area3)]
    public async Task GetOnCallData_AnswersAnAreaTheOnCallPageOffers(int userId, int areaId)
    {
        using var caller = _world.As(userId);
        ShouldBeAnswered(await OnCallModel(caller).OnGetAsync(areaId, Start, End));
    }

    // ---- C34: GetOverviewData answers only for the ACTIVE desk -------------------------------------------------------

    [Theory]
    [InlineData(W.Employee, null, null, W.Desk2)]                      // a sibling desk of the same molecule
    [InlineData(W.Employee, null, null, W.Desk3)]
    [InlineData(W.POtherDeskDirector, null, "Director", W.Desk1)]      // a Director: Desk1 is a Team projection, not their Overview
    [InlineData(W.Owner, null, null, W.Desk4)]                         // the Owner, another Project's desk
    [InlineData(W.Owner, W.Desk4, null, W.Desk1)]                      // a switched Owner: the home desk is not the active one
    [InlineData(W.MultiDesk, W.Desk7, null, W.Desk1)]                  // a switched member: the home desk is not the active one
    [InlineData(W.Employee, null, null, 99999)]
    public async Task GetOverviewData_AnyDeskButTheActiveOne_IsTheUnauthorizedAnswer(int userId, int? switchedDesk, string? role, int companyId)
    {
        using var caller = _world.As(userId, switchedDesk);
        if (role is not null)
            caller.WithRole(role);

        ShouldBeDenied(await OverviewModel(caller).OnGetAsync(companyId, Start, End));
    }

    [Theory]
    [InlineData(W.Employee, null, W.Desk1)]
    [InlineData(W.Owner, null, W.Desk1)]
    [InlineData(W.Owner, W.Desk4, W.Desk4)]
    [InlineData(W.MultiDesk, W.Desk7, W.Desk7)]                        // today's check compares with the HOME desk: this was a 403
    [InlineData(W.P2User, null, W.Desk4)]
    public async Task GetOverviewData_TheActiveDesk_IsAnswered(int userId, int? switchedDesk, int companyId)
    {
        using var caller = _world.As(userId, switchedDesk);
        ShouldBeAnswered(await OverviewModel(caller).OnGetAsync(companyId, Start, End));
    }

    // M-5: a member_selected_company cookie for a desk the caller is NOT a member of (no MemberCompanyIds entry) is ignored:
    // the active desk stays the login desk, so the forged desk is the unauthorized answer and the login desk still answers.
    [Theory]
    [InlineData(W.Employee, W.Desk4)]
    [InlineData(W.Employee, W.Desk3)]
    public async Task GetOverviewData_AForgedSwitcherCookie_IsIgnored(int userId, int forgedDesk)
    {
        using var caller = _world.As(userId);
        caller.Http.Request.Headers["Cookie"] = $"member_selected_company={forgedDesk}";

        ShouldBeDenied(await OverviewModel(caller).OnGetAsync(forgedDesk, Start, End));
        ShouldBeAnswered(await OverviewModel(caller).OnGetAsync(W.HomeDeskOf(userId), Start, End));
    }

    [Theory]
    [InlineData(W.Employee, null, W.Desk1)]
    [InlineData(W.Owner, W.Desk4, W.Desk4)]
    [InlineData(W.MultiDesk, W.Desk7, W.Desk7)]
    public async Task GetOverviewData_WithoutACompanyId_IsTheActiveDesk(int userId, int? switchedDesk, int activeDesk)
    {
        using var caller = _world.As(userId, switchedDesk);
        var result = await OverviewModel(caller).OnGetAsync(null, Start, End);

        ShouldBeAnswered(result);
        using var body = JsonDocument.Parse(BodyOf(result));
        var ids = body.RootElement.GetProperty("data").GetProperty("users").EnumerateArray()
            .Select(u => u.GetProperty("id").GetInt32()).ToList();
        ids.Should().NotBeEmpty();
        // SECURITY-AUDITED: SAFE - test oracle; reads the fixture's users whatever the caller's tenant filter.
        var desks = _world.Db.Users.IgnoreQueryFilters().Where(u => ids.Contains(u.Id)).Select(u => u.CompanyId).Distinct().ToList();
        desks.Should().Equal(activeDesk);
    }
}
