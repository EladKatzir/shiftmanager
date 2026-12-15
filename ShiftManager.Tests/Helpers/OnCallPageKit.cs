using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.ViewComponents;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// OD-01: ONE request of the On-Call page as the application runs it, without Razor - the real <see cref="OnCallModel"/>
/// (<c>OnGetAsync</c>, built by constructor injection like the framework does), the real <see cref="CalendarModeConfigBuilder"/>
/// (the call <c>OnCall.cshtml</c> makes first) and the real <see cref="ExcelCalendarTableViewComponent"/> with the real
/// <see cref="CalendarAnnotationGridBuilder"/> - all over ONE <see cref="AppDbContext"/> of a <see cref="CalendarAnnotationWorld"/>
/// (real SQLite), the request's context: the interceptor given here sees every command the render sends. Twin of
/// <see cref="ChoresPageKit"/> / <see cref="ShiftsPageKit"/>. Real: the on-duty service (the page's own grant rules), the grant
/// service, the tenant resolver, the claim-reading company context, the text-entry service, the scope resolver. Mocked
/// (no annotation read can hide there): justice, the draft services.
/// </summary>
internal sealed class OnCallPageKit : IDisposable
{
    private readonly W.Caller _caller;

    /// <param name="renderCache">ANN-PERF: give the mode configuration and the grid builder the request's
    /// <see cref="CalendarRenderAccessCache"/>, as the application's DI does (default). False builds them without it (the
    /// pre-ANN-PERF read path), for the before/after comparison.</param>
    public OnCallPageKit(W world, int userId, bool switchOn = true, IInterceptor? interceptor = null, int? switchedDesk = null,
        bool renderCache = true)
    {
        SwitchOn = switchOn;
        _caller = world.As(userId, switchedDesk);
        var options = new DbContextOptionsBuilder<AppDbContext>(world.Options);
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        Db = new AppDbContext(options.Options, _caller.Tenant);
        Grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<IAuditLogService>());
        Staging = new DraftAnnotationStaging(Db, Resolver(), Authorizer(), new CalendarAnnotationService(Db, new W.FixedTime(W.D)),
            Mock.Of<ShiftManager.Hubs.ICalendarNotificationService>(), Mock.Of<IAuditLogService>(),
            new TeamProjectionRoster(Db, W.JobTypes(Db)), new W.FixedTime(W.D), NullLogger<DraftAnnotationStaging>.Instance);
        Access = renderCache ? new CalendarRenderAccessCache(Resolver(), Authorizer()) : null;
    }

    /// <summary>ANN-PERF: the request's scope-and-permission cache shared by the mode configuration and the grid builder
    /// (null when built with <c>renderCache: false</c>).</summary>
    public CalendarRenderAccessCache? Access { get; }

    /// <summary>The request's real staging service (what the grid builder overlays from).</summary>
    public DraftAnnotationStaging Staging { get; }

    public bool SwitchOn { get; }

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

    private OnDutyService OnDuty()
    {
        var accessor = new ChoresPageHarness.FixedAccessor { HttpContext = _caller.Http };
        return new OnDutyService(Db, accessor, Mock.Of<IDirectorService>(), Grants,
            NullLogger<OnDutyService>.Instance, Mock.Of<IFeatureFlagService>(), Mock.Of<IBusyService>());
    }

    private CalendarAnnotationAuthorizer Authorizer()
    {
        var accessor = new ChoresPageHarness.FixedAccessor { HttpContext = _caller.Http };
        var assignScope = new ShiftAssignScope(Db, Grants, _caller.Tenant, accessor);
        return new CalendarAnnotationAuthorizer(Db, Grants, W.JobTypes(Db), Resolver(), W.Validator(Db), assignScope, OnDuty());
    }

    /// <summary>The page model, built by constructor injection from a small provider. <paramref name="draftMode"/> /
    /// <paramref name="justMine"/> are the page's <c>?DraftMode=</c> / <c>?JustMine=</c>; <paramref name="draftDutyService"/>
    /// replaces the (empty) draft-duty service of the kit, for a render over a viewer's open Draft (PT-04).</summary>
    public OnCallModel Model(int? areaId = null, DateOnly? start = null, string viewMode = "week", bool draftMode = false,
        bool justMine = false, IDraftDutyService? draftDutyService = null)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var services = new ServiceCollection();
        services.AddSingleton(Db);
        services.AddSingleton<IHttpContextAccessor>(new ChoresPageHarness.FixedAccessor { HttpContext = _caller.Http });
        services.AddSingleton<ITenantResolver>(_caller.Tenant);
        services.AddSingleton<IGrantService>(Grants);
        services.AddSingleton<ICompanyContext, CompanyContext>();
        services.AddSingleton<IOnDutyService>(OnDuty());
        services.AddSingleton(localizer.Object);
        services.AddSingleton<ILogger<OnCallModel>>(NullLogger<OnCallModel>.Instance);
        services.AddSingleton<ICalendarTextEntryService>(new CalendarTextEntryService(Db));
        services.AddSingleton(Mock.Of<IJusticeService>());
        services.AddSingleton(draftDutyService ?? Mock.Of<IDraftDutyService>());
        services.AddSingleton(Mock.Of<IDraftLifecycle>());
        services.AddSingleton<IAnnotationFeature>(new ChoresPageHarness.FixedSwitch(SwitchOn));
        services.AddSingleton<ICalendarScopeResolver>(Resolver());
        var model = ActivatorUtilities.CreateInstance<OnCallModel>(services.BuildServiceProvider());
        model.PageContext = new PageContext { HttpContext = _caller.Http };
        model.Start = (start ?? W.D).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        model.ViewMode = viewMode;
        model.AreaId = areaId;
        model.DraftMode = draftMode;
        model.JustMine = justMine;
        return model;
    }

    /// <summary>What <c>OnCall.cshtml</c> does first: the mode configuration of the page (null with the switch off).</summary>
    public Task<AnnotationConfig?> ModeConfigAsync(OnCallModel model) =>
        new CalendarModeConfigBuilder(new ChoresPageHarness.FixedSwitch(SwitchOn), Resolver(), Authorizer(), W.Validator(Db),
                new CalendarModePreferenceService(Db, new W.FixedTime(W.D)), Db, new W.FixedTime(W.D), access: Access)
            .ForOnDutyAsync(_caller.Http.User, model.AreaId, model.CanWriteNote, model.CanEdit, model.ActiveDraftId);

    /// <summary>The grid component's invocation on the page's grid (it loads the annotations; nothing is rendered).</summary>
    public async Task InvokeGridAsync(ExcelCalendarTableViewModel grid)
    {
        var builder = new CalendarAnnotationGridBuilder(Resolver(), Authorizer(),
            new CalendarAnnotationService(Db, new W.FixedTime(W.D)), new W.FixedTime(W.D), Staging, access: Access);
        var rowOrder = new Mock<ICalendarRowOrderService>();
        rowOrder.Setup(r => r.GetOrderMapAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new Dictionary<(string GroupId, string RowId), int>());
        var widths = new Mock<ICalendarColumnWidthService>();
        widths.Setup(w => w.GetWidthMapAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(new Dictionary<string, int>());
        var component = new ExcelCalendarTableViewComponent(rowOrder.Object, widths.Object,
            new ChoresPageHarness.FixedSwitch(SwitchOn), builder, Grants, Mock.Of<ICalendarTextEntryService>(), Db)
        {
            ViewEngine = Mock.Of<Microsoft.AspNetCore.Mvc.ViewEngines.ICompositeViewEngine>(),
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new Microsoft.AspNetCore.Mvc.Rendering.ViewContext
                {
                    HttpContext = _caller.Http,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                }
            }
        };
        await component.InvokeAsync(grid);
    }

    /// <summary>
    /// The whole render, in the page's order: <c>OnGetAsync</c> -> the mode configuration -> (as <c>OnCall.cshtml</c> does) the
    /// grid takes that configuration while the switch is on -> the grid component.
    /// </summary>
    public async Task<(OnCallModel Model, AnnotationConfig? Config)> RenderAsync(int? areaId = null, DateOnly? start = null)
    {
        var model = Model(areaId, start);
        var result = await model.OnGetAsync();
        if (result is not PageResult)
            throw new InvalidOperationException($"The On-Call page did not render: {result.GetType().Name}");
        var config = await ModeConfigAsync(model);
        if (config is not null)
            model.CalendarData.AnnotationConfig = config;
        await InvokeGridAsync(model.CalendarData);
        return (model, config);
    }
}
