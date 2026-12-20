using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Models.ViewModels;
using ShiftManager.Pages.My;
using ShiftManager.Pages.Requests.Swaps;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Notifications;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using RequestsIndexModel = ShiftManager.Pages.Requests.IndexModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Shift swap requests are hidden from every user while the global FF_HIDE_SHIFT_SWAP_REQUESTS flag is ON (seeded ON), and come back when
/// the Owner switches it OFF. Pins: the seed, the one reader, the My Requests page (no swap data, no swap POST), the approver page
/// (no swap list, no approve/decline POST), the Propose Swap page gate and the decision ribbon count. Real SQLite, tenant filters ON.
/// </summary>
public sealed class ShiftSwapHiddenTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static IFeatureFlagService Flags(bool swapsHidden)
    {
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(FeatureFlagSeed.Flags.HideShiftSwapRequests, It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(swapsHidden);
        return flags.Object;
    }

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var l = new Mock<IStringLocalizer<SharedResources>>();
        l.Setup(x => x[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        l.Setup(x => x[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return l;
    }

    private static Mock<IGrantService> Grants(params string[] granted)
    {
        var g = new Mock<IGrantService>();
        g.Setup(x => x.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync((int _, string key) => granted.Contains(key));
        return g;
    }

    private static HttpContext Http(int userId)
        => new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)),
                new Claim("CompanyId", PersonShiftWorld.Own.ToString(CultureInfo.InvariantCulture))
            }, "test"))
        };

    private int SeedPendingSwap()
    {
        var slot = _world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own)).SlotIds[0];
        var swap = new SwapRequest
        {
            CompanyId = PersonShiftWorld.Own, FromAssignmentId = slot, FromUserId = PersonShiftWorld.Viewer,
            ToUserId = PersonShiftWorld.Other, Status = RequestStatus.Pending, CreatedAt = DateTime.UtcNow
        };
        _world.Db.SwapRequests.Add(swap);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return swap.Id;
    }

    private RequestsModel MyRequests(AppDbContext db, bool swapsHidden)
    {
        var vacation = new Mock<IVacationApprovalService>();
        vacation.Setup(v => v.GetGrantBasedApproverOptionsAsync(It.IsAny<int>())).ReturnsAsync(new List<ApproverOption>());
        var localization = new Mock<ICompanyLocalizationService>();
        localization.Setup(c => c.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        var model = new RequestsModel(Localizer().Object, db, NullLogger<RequestsModel>.Instance, vacation.Object,
            Flags(swapsHidden), localization.Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own), Mock.Of<ILeaveFanoutService>());
        var http = Http(PersonShiftWorld.Viewer);
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private RequestsIndexModel Approvals(AppDbContext db, bool swapsHidden, params string[] grants)
    {
        var assignment = new Mock<IShiftAssignmentService>();
        assignment.Setup(a => a.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
        var director = new Mock<IDirectorService>();
        director.Setup(d => d.GetDirectorCompanyIdsAsync(It.IsAny<int>())).ReturnsAsync(new List<int>());
        var localization = new Mock<ICompanyLocalizationService>();
        localization.Setup(c => c.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync("Shift");
        var model = new RequestsIndexModel(Localizer().Object, db, assignment.Object, Mock.Of<INotificationService>(),
            Mock.Of<ITraineeService>(), NullLogger<RequestsIndexModel>.Instance, director.Object,
            Grants(grants).Object, new ConcurrencyService(NullLogger<ConcurrencyService>.Instance),
            Mock.Of<IVacationApprovalService>(), Flags(swapsHidden), localization.Object,
            new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));
        var http = Http(ShiftAssignScopeWorld.Admin);
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    // ---- the flag --------------------------------------------------------------------------------------------------------

    [Fact]
    public void Seed_HidesShiftSwapsForEveryone_ByDefault()
    {
        var flag = FeatureFlagSeed.GetFeatureFlags().Single(f => f.Name == FeatureFlagSeed.Flags.HideShiftSwapRequests);

        FeatureFlagSeed.Flags.HideShiftSwapRequests.Should().Be("FF_HIDE_SHIFT_SWAP_REQUESTS");
        flag.IsEnabled.Should().BeTrue("hidden is the default: the owner switches it OFF to bring swaps back");
        flag.CompanyId.Should().BeNull("one global switch");
        flag.UserId.Should().BeNull();
        flag.Description.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IsHiddenAsync_IsTheGlobalFlagValue_ReadWithoutAUserOrDesk(bool value)
    {
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(FeatureFlagSeed.Flags.HideShiftSwapRequests, null, null)).ReturnsAsync(value);

        (await ShiftSwapVisibility.IsHiddenAsync(flags.Object)).Should().Be(value);

        flags.Verify(f => f.IsEnabledAsync(FeatureFlagSeed.Flags.HideShiftSwapRequests, null, null), Times.Once,
            "company and user override rows are ignored: the whole site shows or hides swaps together");
    }

    // ---- My Requests -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MyRequests_Hidden_LoadsNoSwapData_ButStillTheTimeOffRequests()
    {
        SeedPendingSwap();
        _world.Db.TimeOffRequests.Add(new TimeOffRequest
        {
            CompanyId = PersonShiftWorld.Own, UserId = PersonShiftWorld.Viewer, StartDate = Today.AddDays(10), EndDate = Today.AddDays(11),
            Status = RequestStatus.Pending, CreatedAt = DateTime.UtcNow
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = MyRequests(db, swapsHidden: true);

        await model.OnGetAsync();

        model.SwapRequestsHidden.Should().BeTrue();
        model.MySwapRequests.Should().BeEmpty();
        model.AvailableShifts.Should().BeEmpty();
        model.MyTimeOffRequests.Should().ContainSingle("time-off requests are untouched");
    }

    [Fact]
    public async Task MyRequests_SwitchedOff_BringsTheSwapDataBack()
    {
        SeedPendingSwap();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = MyRequests(db, swapsHidden: false);

        await model.OnGetAsync();

        model.SwapRequestsHidden.Should().BeFalse();
        model.MySwapRequests.Should().ContainSingle();
        model.AvailableShifts.Should().NotBeEmpty();
    }

    [Fact]
    public async Task MyRequests_PostSwap_WhenHidden_Answers404_AndFilesNothing()
    {
        var slot = _world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own)).SlotIds[0];
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = MyRequests(db, swapsHidden: true);
        model.SwapRequest = new RequestsModel.SwapRequestForm { ShiftId = slot, ToUserId = 0 };

        var result = await model.OnPostSwapAsync();

        result.Should().BeOfType<NotFoundResult>("a hand-made POST cannot reach a hidden feature");
        (await _world.Db.SwapRequests.IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    // ---- Approvals (/Requests) -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Approvals_Manager_ListsPendingSwaps_OnlyWhenNotHidden(bool swapsHidden, int expected)
    {
        SeedPendingSwap();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Approvals(db, swapsHidden, "ManagerHomeAccess");

        await model.OnGetAsync();

        model.SwapRequestsHidden.Should().Be(swapsHidden);
        model.Swaps.Should().HaveCount(expected);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Approvals_Employee_ListsOwnSwaps_OnlyWhenNotHidden(bool swapsHidden, int expected)
    {
        SeedPendingSwap();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Approvals(db, swapsHidden);
        model.PageContext.HttpContext = Http(PersonShiftWorld.Viewer);

        await model.OnGetAsync();

        model.IsManager.Should().BeFalse();
        model.Swaps.Should().HaveCount(expected);
    }

    [Fact]
    public async Task Approvals_ApproveAndDeclineSwap_WhenHidden_Answer404_AndLeaveTheRequestPending()
    {
        var swapId = SeedPendingSwap();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Approvals(db, swapsHidden: true, "ManagerHomeAccess");

        var approved = await model.OnPostApproveSwapAsync(swapId);
        var declined = await model.OnPostDeclineSwapAsync(swapId);

        approved.Should().BeOfType<NotFoundResult>();
        declined.Should().BeOfType<NotFoundResult>();
        (await _world.Db.SwapRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == swapId)).Status.Should().Be(RequestStatus.Pending);
    }

    // ---- Propose Swap page -----------------------------------------------------------------------------------------------

    [Fact]
    public void ProposeSwapPage_CarriesThePageGate()
    {
        typeof(CreateModel).GetCustomAttributes(typeof(HiddenWhenShiftSwapsHiddenAttribute), inherit: true)
            .Should().ContainSingle("every handler of the page is behind the gate");
    }

    private static PageHandlerExecutingContext GateContext(bool swapsHidden)
    {
        var services = new ServiceCollection().AddSingleton(Flags(swapsHidden)).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var pageContext = new PageContext(new ActionContext(http, new RouteData(), new CompiledPageActionDescriptor()));
        return new PageHandlerExecutingContext(pageContext, new List<IFilterMetadata>(), handlerMethod: null,
            new Dictionary<string, object?>(), handlerInstance: new object());
    }

    [Fact]
    public async Task PageGate_WhenHidden_Answers404_WithoutRunningTheHandler()
    {
        var context = GateContext(swapsHidden: true);
        var ran = false;

        await new HiddenWhenShiftSwapsHiddenAttribute().OnPageHandlerExecutionAsync(context, () =>
        {
            ran = true;
            return Task.FromResult<PageHandlerExecutedContext>(null!);
        });

        context.Result.Should().BeOfType<NotFoundResult>();
        ran.Should().BeFalse();
    }

    [Fact]
    public async Task PageGate_WhenSwitchedOff_LetsTheHandlerRun()
    {
        var context = GateContext(swapsHidden: false);
        var ran = false;

        await new HiddenWhenShiftSwapsHiddenAttribute().OnPageHandlerExecutionAsync(context, () =>
        {
            ran = true;
            return Task.FromResult<PageHandlerExecutedContext>(null!);
        });

        context.Result.Should().BeNull();
        ran.Should().BeTrue();
    }

    // ---- Decision ribbon -------------------------------------------------------------------------------------------------

    private async Task<IViewComponentResult> RibbonAsync(bool swapsHidden)
    {
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), "ApproveSwaps")).ReturnsAsync(true);
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), "ApproveVacations")).ReturnsAsync(false);
        grants.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(It.IsAny<int>(), "ApproveSwaps")).ReturnsAsync(new List<int> { PersonShiftWorld.Own });
        var component = new DecisionRibbonViewComponent(db, grants.Object, Flags(swapsHidden));
        var http = Http(ShiftAssignScopeWorld.Admin);
        var viewContext = new ViewContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), new NoView(),
            new ViewDataDictionary(new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary()),
            new TempDataDictionary(http, Mock.Of<ITempDataProvider>()), TextWriter.Null, new HtmlHelperOptions());
        component.ViewComponentContext = new ViewComponentContext { ViewContext = viewContext, ViewComponentDescriptor = new ViewComponentDescriptor() };
        return await component.InvokeAsync();
    }

    [Fact]
    public async Task Ribbon_Hidden_DoesNotCountSwaps_AndASwapApproverGetsNoRibbon()
    {
        SeedPendingSwap();

        var result = await RibbonAsync(swapsHidden: true);

        result.Should().BeOfType<ContentViewComponentResult>("a person who can only approve swaps has nothing to decide while swaps are hidden");
    }

    [Fact]
    public async Task Ribbon_SwitchedOff_CountsThePendingSwap()
    {
        SeedPendingSwap();

        var result = await RibbonAsync(swapsHidden: false);

        var view = result.Should().BeOfType<ViewViewComponentResult>().Subject;
        ((DecisionRibbonViewModel)view.ViewData!.Model!).PendingCount.Should().Be(1);
    }

    // ---- notification mute list ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task NotificationCenter_OffersTheSwapMuteSwitch_OnlyWhenSwapsAreNotHidden(bool swapsHidden, bool expected)
    {
        var preferences = new Mock<INotificationPreferenceService>();
        preferences.Setup(p => p.GetEngagementModeAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(EngagementMode.Engaged);
        preferences.Setup(p => p.GetMutedCategoriesAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((IReadOnlySet<NotificationCategory>)new HashSet<NotificationCategory>());
        var feed = new Mock<ICalendarFeedService>();
        feed.Setup(f => f.GetOrCreateTokenAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync("token");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = new NotificationCenterModel(db, NullLogger<NotificationCenterModel>.Instance, Localizer().Object, preferences.Object, feed.Object, Flags(swapsHidden));
        var http = Http(PersonShiftWorld.Viewer);
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());

        await model.OnGetAsync();

        model.Categories.Should().NotBeEmpty();
        model.Categories.Any(c => c.Category == (int)NotificationCategory.Swap).Should().Be(expected);
        model.Categories.Any(c => c.Category == (int)NotificationCategory.TimeOff).Should().BeTrue("the other switches are untouched");
    }

    // ---- wording ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ManageYourTimeOffRequests")]
    [InlineData("ReviewAndApproveTeamTimeOffRequests")]
    [InlineData("ViewYourTimeOffRequests")]
    [InlineData("Section_RequestsApprovalsTimeOffDesc")]
    [InlineData("Onboarding_Feature_RequestsDesc_NoSwaps")]
    [InlineData("Settings_IncludeRequests_Desc_NoSwaps")]
    [InlineData("Help_Roles_Employee_A_NoSwaps")]
    [InlineData("Help_Roles_Manager_A_NoSwaps")]
    [InlineData("HelpNav_PersonaDesc_Employee_NoSwaps")]
    [InlineData("Email_AccountApprovedNextSteps_NoSwaps")]
    public void TheNoSwapsWordings_ExistInBothLanguages_AndNeverMentionSwaps(string key)
    {
        var en = ResxStringLocalizer.Raw(key, "en-US");
        var he = ResxStringLocalizer.Raw(key, "he-IL");

        en.Should().NotBeNullOrWhiteSpace();
        he.Should().NotBeNullOrWhiteSpace();
        en!.Should().NotContainEquivalentOf("swap");
        he!.Should().NotContain("\u05D4\u05D7\u05DC\u05E4", "no \u05D4\u05D7\u05DC\u05E4\u05D4 / \u05D4\u05D7\u05DC\u05E4\u05EA in the hidden-swaps wording");
    }

    private sealed class NoView : Microsoft.AspNetCore.Mvc.ViewEngines.IView
    {
        public string Path => "none";
        public Task RenderAsync(ViewContext context) => Task.CompletedTask;
    }
}
