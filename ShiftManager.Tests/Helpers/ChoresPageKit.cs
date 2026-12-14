using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.ViewComponents;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// CH-02: ONE request of the Chores page as the application runs it, without Razor - the real <see cref="ChoresModel"/>
/// (<c>OnGetAsync</c>), the real <see cref="CalendarModeConfigBuilder"/> (the call <c>Chores.cshtml</c> makes first) and the
/// real <see cref="ExcelCalendarTableViewComponent"/> with the real <see cref="CalendarAnnotationGridBuilder"/> - all over
/// ONE <see cref="AppDbContext"/> of a <see cref="CalendarAnnotationWorld"/> (real SQLite), which is the request's context:
/// the interceptor given here sees every command the render sends. The twin of <see cref="ShiftsPageKit"/> (mocked: chores,
/// chore types, overlays, justice, drafts - none of them is given the context, so no annotation read can hide there).
/// </summary>
internal sealed class ChoresPageKit : IDisposable
{
    private readonly W.Caller _caller;

    /// <param name="renderCache">ANN-PERF: give the mode configuration and the grid builder the request's
    /// <see cref="CalendarRenderAccessCache"/>, as the application's DI does (default). False builds them without it (the
    /// pre-ANN-PERF read path), for the before/after comparison.</param>
    public ChoresPageKit(W world, int userId, bool switchOn = true, IInterceptor? interceptor = null, int? switchedDesk = null,
        bool renderCache = true)
    {
        SwitchOn = switchOn;
        _caller = world.As(userId, switchedDesk);
        var options = new DbContextOptionsBuilder<AppDbContext>(world.Options);
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        Db = new AppDbContext(options.Options, _caller.Tenant);
        Grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<ShiftManager.Services.IAuditLogService>());
        Access = renderCache ? new CalendarRenderAccessCache(Resolver(), Authorizer()) : null;
    }

    /// <summary>ANN-PERF: the request's scope-and-permission cache shared by the mode configuration and the grid builder
    /// (null when built with <c>renderCache: false</c>).</summary>
    public CalendarRenderAccessCache? Access { get; }

    public bool SwitchOn { get; }

    /// <summary>FX-7: whether the last <see cref="RenderAsync"/> drew the grid, as <c>Chores.cshtml</c> decides it: a calendar with
    /// rows always, a calendar without rows only through <see cref="ChoresModel.RendersRowlessGrid"/>.</summary>
    public bool GridDrawn { get; private set; }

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

    /// <summary>The page model of this request (not yet run). <paramref name="start"/> / <paramref name="viewMode"/> as the
    /// query string would bind them (unset: the page's defaults).</summary>
    public ChoresModel Model(int? moleculeId = null, DateOnly? start = null, string? viewMode = null)
    {
        var model = ChoresPageHarness.Model(_caller, SwitchOn, Db, Grants);
        model.MoleculeId = moleculeId;
        if (start is { } day)
            model.Start = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (viewMode is not null)
            model.ViewMode = viewMode;
        return model;
    }

    /// <summary>What <c>Chores.cshtml</c> does first: the mode configuration of the page (null with the switch off).</summary>
    public Task<AnnotationConfig?> ModeConfigAsync(ChoresModel model) =>
        new CalendarModeConfigBuilder(new ChoresPageHarness.FixedSwitch(SwitchOn), Resolver(), Authorizer(), W.Validator(Db),
                new CalendarModePreferenceService(Db, new W.FixedTime(W.D)), Db, new W.FixedTime(W.D), access: Access)
            .ForChoresAsync(_caller.Http.User, model.MoleculeId, model.CanWriteNote, model.CanEdit, model.ActiveDraftId);

    /// <summary>The grid component's invocation on the page's grid (it loads the annotations; nothing is rendered).</summary>
    public async Task InvokeGridAsync(ExcelCalendarTableViewModel grid)
    {
        var builder = new CalendarAnnotationGridBuilder(Resolver(), Authorizer(),
            new CalendarAnnotationService(Db, new W.FixedTime(W.D)), new W.FixedTime(W.D), access: Access);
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
    /// The whole render, in the page's order: <c>OnGetAsync</c> -> the mode configuration -> (as <c>Chores.cshtml</c> does) the
    /// grid takes that configuration -> the grid component, when the page draws one (<see cref="GridDrawn"/>). Returns the page model
    /// and the configuration.
    /// </summary>
    public async Task<(ChoresModel Model, AnnotationConfig? Config)> RenderAsync(int? moleculeId = null)
    {
        var model = Model(moleculeId);
        var result = await model.OnGetAsync();
        if (result is not PageResult)
            throw new InvalidOperationException($"The Chores page did not render: {result.GetType().Name}");
        var config = await ModeConfigAsync(model);
        if (config is not null)
            model.CalendarData.AnnotationConfig = config;
        GridDrawn = model.CalendarData.Rows.Count > 0 || ChoresModel.RendersRowlessGrid(model.CalendarData, config);
        if (GridDrawn)
            await InvokeGridAsync(model.CalendarData);
        return (model, config);
    }
}
