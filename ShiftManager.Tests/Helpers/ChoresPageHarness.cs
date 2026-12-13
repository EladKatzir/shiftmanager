using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// CH-01: the Chores page model for one request of the <see cref="CalendarAnnotationWorld"/>, built the way the
/// framework builds a page model: by constructor injection from a service provider (<see cref="ActivatorUtilities"/>),
/// so a constructor parameter the page declares is filled exactly when the service is registered. The request's own
/// pieces are real (its SQLite context with the tenant query filters of the active desk, the real
/// <see cref="TenantResolver"/> over its claims and cookies, the real <see cref="GrantService"/>, the claim-reading
/// <see cref="CompanyContext"/>, the real roster / chore-category / text-entry services); chores, chore types, overlays,
/// justice and drafts are empty stubs (not what these tests look at).
/// </summary>
public static class ChoresPageHarness
{
    /// <summary>
    /// The request's HttpContext, held in a field. NOT <see cref="HttpContextAccessor"/>: that one keeps the context in a
    /// process-wide AsyncLocal, and setting it for a second accessor clears the holder the caller's own tenant resolver
    /// reads - after the method that built the page returns, the caller's active desk would read 0.
    /// </summary>
    public sealed class FixedAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    /// <summary>A switch that is always in one state.</summary>
    public sealed class FixedSwitch : IAnnotationFeature
    {
        private readonly bool _on;

        public FixedSwitch(bool on) => _on = on;

        public Task<bool> IsEnabledAsync() => Task.FromResult(_on);
    }

    public static ChoresModel Model(W.Caller caller, bool switchOn = false, AppDbContext? db = null, IGrantService? grants = null)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var chores = new Mock<IChoreService>();
        chores.Setup(s => s.GetChoresForMoleculeAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<bool>()))
            .ReturnsAsync(new List<Chore>());
        var choreTypes = new Mock<IChoreTypeService>();
        choreTypes.Setup(s => s.GetChoreTypesForMoleculeAsync(It.IsAny<int>())).ReturnsAsync(new List<ChoreType>());
        var calendar = new Mock<IShiftCalendarService>();
        calendar.Setup(s => s.GetOverlaysAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), FyiOverlayData>());

        var services = new ServiceCollection();
        services.AddSingleton(db ?? caller.Db);
        services.AddSingleton<IHttpContextAccessor>(new FixedAccessor { HttpContext = caller.Http });
        services.AddSingleton<ITenantResolver>(caller.Tenant);
        services.AddSingleton<IGrantService>(grants ?? caller.Grants);
        services.AddSingleton<ICompanyContext, CompanyContext>();
        services.AddSingleton(chores.Object);
        services.AddSingleton(choreTypes.Object);
        services.AddSingleton<IChoreCategoryService>(new ChoreCategoryService(db ?? caller.Db));
        services.AddSingleton(localizer.Object);
        services.AddSingleton<ILogger<ChoresModel>>(NullLogger<ChoresModel>.Instance);
        services.AddSingleton<ICalendarTextEntryService>(new CalendarTextEntryService(db ?? caller.Db));
        services.AddSingleton(calendar.Object);
        services.AddSingleton(Mock.Of<IJusticeService>());
        services.AddSingleton(Mock.Of<IDraftChoreService>());
        services.AddSingleton(Mock.Of<IDraftLifecycle>());
        services.AddSingleton<IAnnotationFeature>(new FixedSwitch(switchOn));
        // The provider is small and lives as long as the test process; the page model takes plain references from it.
        var provider = services.BuildServiceProvider();

        var model = ActivatorUtilities.CreateInstance<ChoresModel>(provider);
        model.PageContext = new PageContext { HttpContext = caller.Http };
        // The week of the fixture's anchor date, so no test depends on the machine's clock.
        model.Start = W.D.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return model;
    }
}
