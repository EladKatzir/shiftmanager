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
/// scope resolver, the authorizer, the anchor validator, the annotation service, the mode preference service. Mocked (no
/// annotation read can hide there — none of them is given the annotation tables): localisation, text entries, day notes,
/// trainees, chore types, distribution lists, categories, justice, drafts, feature flags, row order, column widths.</para>
/// </summary>
internal sealed class ShiftsPageKit : IDisposable
{
    private readonly W.Caller _caller;
    private readonly Mock<IAnnotationFeature> _feature = new();

    public ShiftsPageKit(W world, int userId, bool switchOn = true, IInterceptor? interceptor = null, int? switchedDesk = null)
    {
        _caller = world.As(userId, switchedDesk);
        _feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        var options = new DbContextOptionsBuilder<AppDbContext>(world.Options);
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        Db = new AppDbContext(options.Options, _caller.Tenant);
        Grants = new GrantService(Db, new HierarchyService(Db), Mock.Of<IAuditLogService>());
    }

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

    /// <summary>The page model of this request, not yet run.</summary>
    public ShiftsModel Model(int? moleculeId, int? jobTypeId, int? tab = null, string mode = "shift", string viewMode = "week",
        DateOnly? start = null)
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
            categoryService: categories.Object,
            tabService: new ShiftTabService(Db),
            draftService: Mock.Of<IDraftModeService>(),
            featureFlags: Mock.Of<IFeatureFlagService>());
        model.PageContext = new PageContext { HttpContext = _caller.Http };
        model.MoleculeId = moleculeId;
        model.JobTypeId = jobTypeId;
        model.Tab = tab;
        model.Mode = mode;
        model.ViewMode = viewMode;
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
                new CalendarModePreferenceService(Db, new W.FixedTime(W.D)), Db, new W.FixedTime(W.D))
            .ForShiftsAsync(_caller.Http.User, model.MoleculeId, model.JobTypeId, model.Tab, model.CanWriteNote, model.CanEdit,
                model.ActiveDraftId);

    /// <summary>The grid component's invocation on <paramref name="grid"/> (it loads the annotations; nothing is rendered).</summary>
    public async Task InvokeGridAsync(ExcelCalendarTableViewModel grid)
    {
        var builder = new CalendarAnnotationGridBuilder(Resolver(), Authorizer(),
            new CalendarAnnotationService(Db, new W.FixedTime(W.D)), new W.FixedTime(W.D));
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
    /// the grid takes that configuration → the grid component, when the page draws a grid at all (rows, or a row-less
    /// calendar with the switch on). Returns the page model, the configuration and whether a grid was drawn.
    /// </summary>
    public async Task<(ShiftsModel Model, AnnotationConfig? Config, bool GridDrawn)> RenderAsync(int? moleculeId, int? jobTypeId,
        int? tab = null, string mode = "shift", string viewMode = "week", DateOnly? start = null)
    {
        var model = Model(moleculeId, jobTypeId, tab, mode, viewMode, start);
        var result = await model.OnGetAsync();
        if (result is not PageResult)
            throw new InvalidOperationException($"The Shifts page did not render: {result.GetType().Name}");
        var config = await ModeConfigAsync(model);
        if (config is not null)
            model.CalendarData.AnnotationConfig = config;
        var drawn = model.CalendarData.Rows.Count > 0 || ShiftsModel.RendersRowlessGrid(model.CalendarData, config);
        if (drawn)
            await InvokeGridAsync(model.CalendarData);
        return (model, config, drawn);
    }
}
