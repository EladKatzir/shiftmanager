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
/// SH-01: ONE request of the Shifts page as the application runs it, without Razor — the real <see cref="ShiftsModel"/>
/// (<c>OnGetAsync</c>), the real <see cref="CalendarModeConfigBuilder"/> (what <c>Shifts.cshtml</c> calls first) and the real
/// <see cref="ExcelCalendarTableViewComponent"/> with the real <see cref="CalendarAnnotationGridBuilder"/> — all over ONE
/// <see cref="AppDbContext"/> of a <see cref="CalendarAnnotationWorld"/> (real SQLite), which is the request's context: an
/// interceptor given here sees every command the page render sends.
/// <para>Real: the context, the tenant resolver, the grant service, the job-type, tab and shift-calendar services, the
/// scope resolver, the authorizer, the anchor validator, the annotation service, the mode preference service, and — since
/// UI-06 — the Draft path of a render: the real <see cref="DraftModeService"/> (the page's active draft and its overlay),
/// the real <see cref="DraftAnnotationStaging"/> (given to the grid builder AND registered in the request's services, where
/// <see cref="DraftCommitClientHook"/> looks it up) and the real <see cref="DraftCommitClientHook.BuildAsync"/>, called with
/// the page's own arguments. FX-5: one <see cref="DraftSessionRequestCache"/> per request, handed to the draft service, the
/// mode configuration builder and the staging service, as the scoped registration does in the application. Mocked (no annotation or draft read can hide there — none of them is given the context):
/// localisation, text entries, day notes, trainees, chore types, distribution lists, categories, justice, feature flags,
/// row order, column widths; of the staging service only what a read never calls (realtime publisher, audit), and of the
/// draft service only the assignment service (staging a scheduling cell — not part of a render).</para>
/// </summary>
internal sealed class ShiftsPageKit : IDisposable
{
    private readonly W.Caller _caller;
    private readonly Mock<IAnnotationFeature> _feature = new();

    private readonly bool _deskHide;
    private readonly IDeskShiftVisibilityService? _deskVisibility;

    /// <param name="deskHide">PT-07: gives the page the REAL <see cref="DeskShiftVisibilityService"/> (on this request's context and
    /// tenant) and the switch; false = the page is built without either, as every test that predates PT-07 builds it.</param>
    /// <param name="deskVisibility">PT-07: a fake visibility service instead of the real one (used with the switch).</param>
    public ShiftsPageKit(W world, int userId, bool switchOn = true, IInterceptor? interceptor = null, int? switchedDesk = null,
        bool deskHide = false, IDeskShiftVisibilityService? deskVisibility = null)
    {
        _deskHide = deskHide || deskVisibility is not null;
        _caller = world.As(userId, switchedDesk);
        _feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        var options = new DbContextOptionsBuilder<AppDbContext>(world.Options);
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        Db = new AppDbContext(options.Options, _caller.Tenant);
        Grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<IAuditLogService>());
        _deskVisibility = deskVisibility ?? (deskHide ? new DeskShiftVisibilityService(Db, _caller.Tenant) : null);
        // FX-5 (R143): the request's ONE draft-session cache, shared as the application's scoped registration shares it by the
        // page's draft lookup, the mode configuration, the grid builder (through the staging service) and the hook.
        Sessions = new DraftSessionRequestCache(Db);
        // UI-06: the hook resolves the staging service from the request's services, as in the application.
        Staging = new DraftAnnotationStaging(Db, Resolver(), Authorizer(),
            new CalendarAnnotationService(Db, new W.FixedTime(W.D)), Mock.Of<ShiftManager.Hubs.ICalendarNotificationService>(),
            Mock.Of<IAuditLogService>(), new TeamProjectionRoster(Db, W.JobTypes(Db)), new W.FixedTime(W.D),
            NullLogger<DraftAnnotationStaging>.Instance, Sessions);
        _caller.Http.RequestServices = new WithStaging(_caller.Http.RequestServices, Staging);
    }

    /// <summary>The request's services plus the request's staging service (on the counted context).</summary>
    private sealed class WithStaging : IServiceProvider
    {
        private readonly IServiceProvider _inner;
        private readonly IDraftAnnotationStaging _staging;

        public WithStaging(IServiceProvider inner, IDraftAnnotationStaging staging)
        {
            _inner = inner;
            _staging = staging;
        }

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IDraftAnnotationStaging) ? _staging : _inner.GetService(serviceType);
    }

    /// <summary>The request's REAL staging service (what the grid builder overlays from and the hook asks).</summary>
    public DraftAnnotationStaging Staging { get; }

    /// <summary>FX-5: the request's draft-session cache, the one the page's lookup, the mode configuration and the staging
    /// service share.</summary>
    public DraftSessionRequestCache Sessions { get; }

    /// <summary>The request's context (counted when an interceptor was given).</summary>
    public AppDbContext Db { get; }

    public GrantService Grants { get; }

    public HttpContext Http => _caller.Http;

    public IAnnotationFeature Feature => _feature.Object;

    public void Dispose()
    {
        Db.Dispose();
        _caller.Dispose();
    }

    /// <summary>The page model of this request, not yet run. <paramref name="justMine"/> / <paramref name="capacityMode"/> are the
    /// page's <c>?JustMine=</c> / <c>?CapacityMode=</c>; <paramref name="categories"/> replaces the (empty) category list of the
    /// kit, for a molecule whose shift types are grouped (PT-04).</summary>
    public ShiftsModel Model(int? moleculeId, int? jobTypeId, int? tab = null, string mode = "shift", string viewMode = "week",
        DateOnly? start = null, bool draftMode = false, bool justMine = false, bool capacityMode = false,
        IReadOnlyList<ShiftCategory>? categories = null)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        var textEntries = new Mock<ICalendarTextEntryService>();
        textEntries.Setup(t => t.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>());
        var categoryService = new Mock<IShiftCategoryService>();
        categoryService.Setup(c => c.GetCategoriesForMoleculeAsync(It.IsAny<int>(), It.IsAny<bool>()))
            .ReturnsAsync((categories ?? new List<ShiftCategory>()).ToList());
        var dayNotes = new Mock<ICalendarDayNoteService>();
        dayNotes.Setup(d => d.GetDayNotesForCalendarAsync(It.IsAny<CalendarScope>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<DateOnly, List<DayNoteView>>());
        var trainees = new Mock<ITraineeService>();
        trainees.Setup(t => t.GetMoleculeTraineesAsync(It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new List<AppUser>());
        var choreTypes = new Mock<IChoreTypeService>();
        choreTypes.Setup(c => c.GetChoreTypesForMoleculeAsync(It.IsAny<int>())).ReturnsAsync(new List<ChoreType>());
        var lists = new Mock<IDistributionListService>();
        lists.Setup(l => l.GetListsForMoleculeAsync(It.IsAny<int>())).ReturnsAsync(new List<DistributionListSummary>());

        var model = new ShiftsModel(
            db: Db,
            calendarService: new ShiftCalendarService(Db, NullLogger<ShiftCalendarService>.Instance,
                Mock.Of<ICompanyCacheService>(), names.Object, _feature.Object),
            grantService: Grants,
            localizer: localizer.Object,
            companyLocalizationService: names.Object,
            tenantResolver: _caller.Tenant,
            logger: NullLogger<ShiftsModel>.Instance,
            jobTypeService: W.JobTypes(Db),
            traineeService: trainees.Object,
            choreTypeService: choreTypes.Object,
            textEntryService: textEntries.Object,
            dayNoteService: dayNotes.Object,
            justiceService: Mock.Of<IJusticeService>(),
            distributionListService: lists.Object,
            categoryService: categoryService.Object,
            tabService: new ShiftTabService(Db),
            draftService: new DraftModeService(Db, Mock.Of<IShiftAssignmentService>(),
                new ShiftAssignScope(Db, Grants, _caller.Tenant, new HttpContextAccessor { HttpContext = _caller.Http }),
                sessionCache: Sessions),
            featureFlags: Mock.Of<IFeatureFlagService>(),
            deskVisibility: _deskVisibility,
            annotationFeature: _deskHide ? _feature.Object : null);
        model.PageContext = new PageContext { HttpContext = _caller.Http };
        model.MoleculeId = moleculeId;
        model.JobTypeId = jobTypeId;
        model.Tab = tab;
        model.Mode = mode;
        model.ViewMode = viewMode;
        model.DraftMode = draftMode;
        model.JustMine = justMine;
        model.CapacityMode = capacityMode;
        model.Start = (start ?? W.D).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        // The page reads ?Tab= from the query to tell an explicit choice from a remembered one.
        if (tab.HasValue)
            _caller.Http.Request.QueryString = new QueryString($"?Tab={tab.Value}");
        return model;
    }

    private CalendarScopeResolver Resolver() => new(Db, _caller.Tenant, Grants, W.JobTypes(Db));

    private CalendarAnnotationAuthorizer Authorizer()
    {
        var accessor = new HttpContextAccessor { HttpContext = _caller.Http };
        var assignScope = new ShiftAssignScope(Db, Grants, _caller.Tenant, accessor);
        var onDuty = new OnDutyService(Db, accessor, Mock.Of<IDirectorService>(), Grants,
            NullLogger<OnDutyService>.Instance, Mock.Of<IFeatureFlagService>(), Mock.Of<IBusyService>());
        return new CalendarAnnotationAuthorizer(Db, Grants, W.JobTypes(Db), Resolver(), W.Validator(Db), assignScope, onDuty);
    }

    /// <summary>What <c>Shifts.cshtml</c> does first: the mode configuration of the page (null with the switch off).</summary>
    public Task<AnnotationConfig?> ModeConfigAsync(ShiftsModel model) =>
        new CalendarModeConfigBuilder(_feature.Object, Resolver(), Authorizer(), W.Validator(Db),
                new CalendarModePreferenceService(Db, new W.FixedTime(W.D)), Db, new W.FixedTime(W.D), Sessions)
            .ForShiftsAsync(_caller.Http.User, model.MoleculeId, model.JobTypeId, model.Tab, model.CanWriteNote, model.CanEdit,
                model.ActiveDraftId);

    /// <summary>What the last <see cref="RenderAsync"/> got from <see cref="DraftCommitClientHook.BuildAsync"/>.</summary>
    public DraftCommitClientHook? Hook { get; private set; }

    /// <summary>The grid component's invocation on <paramref name="grid"/> (it loads the annotations; nothing is rendered).</summary>
    public async Task InvokeGridAsync(ExcelCalendarTableViewModel grid)
    {
        var builder = new CalendarAnnotationGridBuilder(Resolver(), Authorizer(),
            new CalendarAnnotationService(Db, new W.FixedTime(W.D)), new W.FixedTime(W.D), Staging);
        var rowOrder = new Mock<ICalendarRowOrderService>();
        rowOrder.Setup(r => r.GetOrderMapAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new Dictionary<(string GroupId, string RowId), int>());
        var widths = new Mock<ICalendarColumnWidthService>();
        widths.Setup(w => w.GetWidthMapAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(new Dictionary<string, int>());
        var component = new ExcelCalendarTableViewComponent(rowOrder.Object, widths.Object, _feature.Object, builder, Grants,
            Mock.Of<ICalendarTextEntryService>(), Db)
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
    /// The whole render, in the page's order: <c>OnGetAsync</c> → the mode configuration → (as <c>Shifts.cshtml</c> does)
    /// the grid takes that configuration → the Draft-commit hook (UI-06; kept in <see cref="Hook"/>) → the grid component,
    /// when the page draws a grid at all (rows, or a row-less calendar with the switch on). Returns the page model, the
    /// configuration and whether a grid was drawn. <paramref name="draftMode"/> is the page's <c>?DraftMode=true</c>.
    /// </summary>
    public async Task<(ShiftsModel Model, AnnotationConfig? Config, bool GridDrawn)> RenderAsync(int? moleculeId, int? jobTypeId,
        int? tab = null, string mode = "shift", string viewMode = "week", DateOnly? start = null, bool draftMode = false)
    {
        var model = Model(moleculeId, jobTypeId, tab, mode, viewMode, start, draftMode);
        var result = await model.OnGetAsync();
        if (result is not PageResult)
            throw new InvalidOperationException($"The Shifts page did not render: {result.GetType().Name}");
        var config = await ModeConfigAsync(model);
        if (config is not null)
            model.CalendarData.AnnotationConfig = config;
        // Shifts.cshtml, right after the configuration: the same call with the same arguments (the two texts are the
        // page's localized strings; their content does not change what is read).
        Hook = await DraftCommitClientHook.BuildAsync(_caller.Http, config, model.DraftMode ? model.ActiveDraftId : null,
            "/Calendar/Table?handler=CommitDraft", "DraftCommit_NotPublished {0}", "Draft_ReturnToLive");
        var drawn = model.CalendarData.Rows.Count > 0 || ShiftsModel.RendersRowlessGrid(model.CalendarData, config);
        if (drawn)
            await InvokeGridAsync(model.CalendarData);
        return (model, config, drawn);
    }
}
