using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.ViewComponents;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// TM-01: ONE request of the Team page as the application runs it, without Razor - the real <see cref="TeamModel"/>
/// (<c>OnGetAsync</c>), the real <see cref="OverviewCalendarBuilder"/> (Team shares it with the Overview), the real
/// <see cref="CalendarModeConfigBuilder"/> (the call <c>Team.cshtml</c> makes first), <see cref="AnnotationConfig.ForTeamGrid"/>
/// (what the page hands the grid) and the real <see cref="ExcelCalendarTableViewComponent"/> with the real
/// <see cref="CalendarAnnotationGridBuilder"/> - all over ONE <see cref="AppDbContext"/> of a <see cref="CalendarAnnotationWorld"/>
/// (real SQLite), which is the request's context: the interceptor given here sees every command the render sends. The twin of
/// <see cref="OverviewPageKit"/>, <see cref="ChoresPageKit"/> and <see cref="ShiftsPageKit"/>.
/// </summary>
internal sealed class TeamPageKit : IDisposable
{
    private readonly W.Caller _caller;
    private readonly IAnnotationFeature _feature;

    public TeamPageKit(W world, int userId, bool switchOn = true, IInterceptor? interceptor = null, int? switchedDesk = null,
        int deskCompanyId = W.Desk1, int jobTypeId = W.Alhut)
    {
        SwitchOn = switchOn;
        DeskCompanyId = deskCompanyId;
        JobTypeId = jobTypeId;
        _feature = new ChoresPageHarness.FixedSwitch(switchOn);
        _caller = world.As(userId, switchedDesk);
        var options = new DbContextOptionsBuilder<AppDbContext>(world.Options);
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        Db = new AppDbContext(options.Options, _caller.Tenant);
        Grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<IAuditLogService>());
    }

    public bool SwitchOn { get; }

    public int DeskCompanyId { get; }

    public int JobTypeId { get; }

    /// <summary>The request's context (counted when an interceptor was given).</summary>
    public AppDbContext Db { get; }

    public GrantService Grants { get; }

    public HttpContext Http => _caller.Http;

    public void Dispose()
    {
        Db.Dispose();
        _caller.Dispose();
    }

    private CalendarScopeResolver Resolver() => new(Db, _caller.Tenant, Grants, W.JobTypes(Db));

    private CalendarAnnotationAuthorizer Authorizer()
    {
        var accessor = new ChoresPageHarness.FixedAccessor { HttpContext = _caller.Http };
        var assignScope = new ShiftAssignScope(Db, Grants, _caller.Tenant, accessor);
        var onDuty = new OnDutyService(Db, accessor, Mock.Of<IDirectorService>(), Grants,
            NullLogger<OnDutyService>.Instance, Mock.Of<IFeatureFlagService>(), Mock.Of<IBusyService>());
        return new CalendarAnnotationAuthorizer(Db, Grants, W.JobTypes(Db), Resolver(), W.Validator(Db), assignScope, onDuty);
    }

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer;
    }

    private static ICompanyLocalizationService Names()
    {
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        return names.Object;
    }

    /// <summary>The page model, built over the request's context (every collaborator that reads the database gets it).</summary>
    public TeamModel Model()
    {
        var localizer = Localizer();
        var builder = new OverviewCalendarBuilder(Db, new CalendarTextEntryService(Db), Names(), localizer.Object, _feature);
        var desks = new DeskTeamViewService(Db, _caller.Tenant, new HttpContextAccessor { HttpContext = _caller.Http });
        return new TeamModel(Db, Grants, W.JobTypes(Db), _caller.Tenant, builder, desks, localizer.Object,
            NullLogger<TeamModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = _caller.Http },
            SelectedCompanyId = DeskCompanyId,
            SelectedJobTypeId = JobTypeId,
            Start = W.D.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ViewMode = "week"
        };
    }

    /// <summary>What <c>Team.cshtml</c> does first: the mode configuration of the page (null with the switch off).</summary>
    public Task<AnnotationConfig?> ModeConfigAsync(TeamModel model) =>
        new CalendarModeConfigBuilder(_feature, Resolver(), Authorizer(), W.Validator(Db),
                new CalendarModePreferenceService(Db, new W.FixedTime(W.D)), Db, new W.FixedTime(W.D))
            .ForTeamAsync(_caller.Http.User, model.SelectedCompanyId, model.CanEnterTimeOff);

    /// <summary>The grid component's invocation on the page's grid (it loads the annotations; nothing is rendered).</summary>
    public async Task InvokeGridAsync(ExcelCalendarTableViewModel grid)
    {
        var time = new W.FixedTime(W.D);
        var builder = new CalendarAnnotationGridBuilder(Resolver(), Authorizer(), new CalendarAnnotationService(Db, time), time,
            teamRoster: new TeamProjectionRoster(Db, W.JobTypes(Db)), db: Db);
        var rowOrder = new Mock<ICalendarRowOrderService>();
        rowOrder.Setup(r => r.GetOrderMapAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new Dictionary<(string GroupId, string RowId), int>());
        var widths = new Mock<ICalendarColumnWidthService>();
        widths.Setup(w => w.GetWidthMapAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(new Dictionary<string, int>());
        var component = new ExcelCalendarTableViewComponent(rowOrder.Object, widths.Object, _feature, builder)
        {
            ViewEngine = Mock.Of<Microsoft.AspNetCore.Mvc.ViewEngines.ICompositeViewEngine>(),
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = _caller.Http,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                }
            }
        };
        await component.InvokeAsync(grid);
    }

    /// <summary>
    /// The whole render, in the page's order: <c>OnGetAsync</c> -> the mode configuration -> (as <c>Team.cshtml</c> does) the grid
    /// takes the Team grid configuration derived from it -> the grid component. Returns the page result, the page model and the
    /// selector's configuration. A page that does not render (a refusal) is returned as it is, nothing else is run.
    /// </summary>
    public async Task<(IActionResult Result, TeamModel Model, AnnotationConfig? Config)> RenderAsync()
    {
        var model = Model();
        var result = await model.OnGetAsync();
        if (result is not PageResult)
            return (result, model, null);
        var config = await ModeConfigAsync(model);
        if (AnnotationConfig.ForTeamGrid(config, model.SelectedCompanyId) is { } gridConfig)
            model.CalendarData.AnnotationConfig = gridConfig;
        await InvokeGridAsync(model.CalendarData);
        return (result, model, config);
    }
}
