using System.Reflection;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Services.Justice;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5: builds the REAL <see cref="AnalyticsModel"/> for the page tests, with the real <see cref="IJusticeService"/> over a
/// <see cref="JusticeB3World"/> database or with a recording fake, a mocked <see cref="IGrantService"/> (everything the viewer may read is
/// declared per test), a fixed clock and the viewer's claims. <see cref="Bind"/> sets the bound GET properties from a query string the way
/// the model binder would (a value that does not parse leaves the property null; an empty value binds null, as MVC does), and also writes the
/// query string to the request, because the page tells an ABSENT <c>cmp</c> / <c>basis</c> from an empty one by reading it.
/// The localizer is <c>Mock.Of&lt;IStringLocalizer&lt;SharedResources&gt;&gt;()</c> on purpose (its indexer answers null): the success path of
/// the page must never dereference it (plan 10, section 0).
/// </summary>
internal sealed class AnalyticsPageKit : IDisposable
{
    public const int ViewerId = 7;

    /// <summary>The clock of the parity tests: UTC 2027-03-27 23:30 with +2 h, i.e. local Sunday 2027-03-28 01:30.</summary>
    public static readonly FixedClock EdgeClock = new(new DateTimeOffset(2027, 3, 27, 23, 30, 0, TimeSpan.Zero), TimeSpan.FromHours(2));

    public AnalyticsPageKit()
    {
        World = new JusticeB3World();
        Grants.Setup(g => g.GetUserGrantsAsync(It.IsAny<int>())).ReturnsAsync(new List<Grant>());
        Fake.Setup(s => s.GetFairnessViewAsync(It.IsAny<FairnessQuery>(), It.IsAny<FairnessAccess>(), It.IsAny<CancellationToken>()))
            .Callback((FairnessQuery q, FairnessAccess a, CancellationToken _) => Calls.Add((q, a)))
            .ReturnsAsync((FairnessQuery q, FairnessAccess a, CancellationToken _) => FairnessView.Empty(q) with { JobTypeOptions = JobTypeOptions });
        Fake.Setup(s => s.GetWhereToFocusAsync(It.IsAny<FairnessQuery>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Callback((FairnessQuery q, int? host, CancellationToken _) => FocusCalls.Add((q, host)))
            .ReturnsAsync(Array.Empty<FocusItem>());
    }

    public JusticeB3World World { get; }

    /// <summary>A context with the tenant filters live (pinned to <see cref="JusticeB3World.ViewedDesk"/>), created on first use.</summary>
    public AppDbContext Db
    {
        get => _db ??= World.NewDb();
        set => _db = value;
    }

    private AppDbContext? _db;

    public Mock<IGrantService> Grants { get; } = new();

    /// <summary>The recording fake: answers an empty view of the query it was given.</summary>
    public Mock<IJusticeService> Fake { get; } = new();

    public List<(FairnessQuery Query, FairnessAccess Access)> Calls { get; } = new();

    public List<(FairnessQuery Query, int? HostMolecule)> FocusCalls { get; } = new();

    public IReadOnlyList<FairnessOption> JobTypeOptions { get; set; } = Array.Empty<FairnessOption>();

    public void Dispose()
    {
        _db?.Dispose();
        World.Dispose();
    }

    /// <summary>Declares what the viewer may read for <c>ViewJusticeTable</c>: molecules, desks and areas (the areas derive from the molecules in the world).</summary>
    public void Allow(IEnumerable<int> molecules, IEnumerable<int>? companies = null, IEnumerable<int>? areas = null)
    {
        var moleculeIds = molecules.ToList();
        Grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(ViewerId, "ViewJusticeTable")).ReturnsAsync(moleculeIds);
        Grants.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(ViewerId, "ViewJusticeTable")).ReturnsAsync((companies ?? Array.Empty<int>()).ToList());
        Grants.Setup(g => g.GetAccessibleAreaIdsForGrantAsync(ViewerId, "ViewJusticeTable")).ReturnsAsync((areas ?? new[] { JusticeB3World.AreaId }).ToList());
    }

    /// <summary>The viewer holds no Justice grant at all.</summary>
    public void AllowNothing() => Allow(Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>());

    /// <summary>The model over the real service and builders on an explicit context (another world than <see cref="World"/>).</summary>
    public AnalyticsModel RealModelOn(AppDbContext db, string query = "", TimeProvider? clock = null)
    {
        Db = db;
        var time = clock ?? FixedClock.OnLocalDate(JusticeB3World.Today);
        var justice = new JusticeService(db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>(), time);
        return Model(justice, query, time);
    }

    /// <summary>The model over the recording fake (<see cref="Calls"/> / <see cref="FocusCalls"/> say what the page asked the service).</summary>
    public AnalyticsModel FakeModel(string query = "", TimeProvider? clock = null) => Model(Fake.Object, query, clock);

    /// <summary>The model over the real service and builders on <see cref="Db"/> (the clock is the world's "today", 2026-12-16, unless given).</summary>
    public AnalyticsModel RealModel(string query = "", TimeProvider? clock = null)
        => Model(World.Service(Db, clock ?? FixedClock.OnLocalDate(JusticeB3World.Today)), query, clock ?? FixedClock.OnLocalDate(JusticeB3World.Today));

    public AnalyticsModel Model(IJusticeService service, string query, TimeProvider? clock)
    {
        var model = new AnalyticsModel(Mock.Of<IStringLocalizer<SharedResources>>(), service, Grants.Object, Db, NullLogger<AnalyticsModel>.Instance,
            clock ?? FixedClock.OnLocalDate(JusticeB3World.Today));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, ViewerId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
        };
        model.PageContext = new PageContext(new ActionContext(http, new RouteData(), new PageActionDescriptor()))
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        Bind(model, query);
        return model;
    }

    /// <summary>Binds <paramref name="query"/> (<c>mol=1&amp;rows=desks</c>) onto the model's GET properties by their <c>Name</c> and writes it to the request.</summary>
    public static void Bind(AnalyticsModel model, string query)
    {
        var text = query.TrimStart('?');
        model.HttpContext.Request.QueryString = text.Length == 0 ? QueryString.Empty : new QueryString("?" + text);
        var parsed = QueryHelpers.ParseQuery(text);
        foreach (var property in typeof(AnalyticsModel).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var attribute = property.GetCustomAttribute<BindPropertyAttribute>();
            if (attribute?.Name is null || !parsed.TryGetValue(attribute.Name, out var values)) continue;
            var raw = values.ToString();
            if (raw.Length == 0) continue;      // MVC binds an empty value as null
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type == typeof(string)) property.SetValue(model, raw);
            else if (type == typeof(int) && int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number)) property.SetValue(model, number);
            else if (type == typeof(DateOnly) && DateOnly.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var date)) property.SetValue(model, date);
        }
    }

    /// <summary>The three handlers of the page, so one case can run all of them.</summary>
    public static readonly string[] Handlers = ["page", "fragment", "csv"];

    public static async Task<IActionResult> RunAsync(AnalyticsModel model, string handler) => handler switch
    {
        "fragment" => await model.OnGetFragmentAsync(CancellationToken.None),
        "csv" => await model.OnGetExportCsvAsync(CancellationToken.None),
        _ => await model.OnGetAsync(CancellationToken.None),
    };

    /// <summary>The text of a CSV result (the BOM stripped).</summary>
    public static string CsvOf(IActionResult result)
        => Encoding.UTF8.GetString(((FileContentResult)result).FileContents).TrimStart('﻿');

    /// <summary>The two line endings a CSV may carry (the builder writes CRLF).</summary>
    public static readonly string[] LineBreaks = { "\r\n", "\n" };

    public static string[] CsvLines(IActionResult result) => CsvOf(result).Split(LineBreaks, StringSplitOptions.None);

    /// <summary>The model of the page after its handler ran (<c>Tabs</c>), for the HTML assertions.</summary>
    public static ShiftManager.Pages.Shared.Justice.JusticeTabsViewModel TabsOf(AnalyticsModel model) => model.Tabs;
}
