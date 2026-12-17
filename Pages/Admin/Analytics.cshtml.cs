using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Shared.Justice;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Pages.Admin;

/// <summary>
/// Justice: the fairness page (rewritten for the 2026-12 redesign, plan 10 sections 5.1 / 6.2). One page model, three handlers, ONE request
/// resolver: <see cref="OnGetAsync"/> (the full page), <see cref="OnGetFragmentAsync"/> (the calendar drawer's markup) and
/// <see cref="OnGetExportCsvAsync"/> (the file) read the same query string, apply the same read and drill gates, and hand the same
/// <see cref="FairnessQuery"/> to <see cref="IJusticeService.GetFairnessViewAsync"/>. The page draws nothing itself: it renders
/// <c>_JusticeTabs.cshtml</c> with <see cref="Tabs"/>.
/// </summary>
/// <remarks>
/// <para>Gates (every refusal is a 403 before a single figure is read): the molecule (Shifts) or the area (Chores / On-call) must be one the viewer
/// may read for <c>ViewJusticeTable</c>; a Shifts desk drill and a Chores path must stay inside what the viewer may DRILL
/// (<see cref="FairnessAccess"/>), which is also what decides which rows are links and which are locked.</para>
/// <para>The success path never dereferences the localizer (the page tests run with a mock whose indexer answers null): every lookup goes
/// through the null-safe <see cref="Loc"/>.</para>
/// </remarks>
[Authorize(Policy = "Grant:ViewJusticeTable")]
public class AnalyticsModel : LocalizedPageModel
{
    private const string GrantName = "ViewJusticeTable";
    private const string NoJobTypeLiteral = "No job type";

    private readonly IJusticeService _justiceService;
    private readonly IGrantService _grantService;
    private readonly AppDbContext _db;
    private readonly ILogger<AnalyticsModel> _logger;
    private readonly TimeProvider _time;

    // what the viewer may read, loaded once per request by PopulateScopeOptionsAsync
    private HashSet<int> _companyIds = new();
    private Dictionary<int, MoleculeInfo> _molecules = new();
    private List<MoleculeInfo> _moleculeOrder = new();

    public AnalyticsModel(
        IStringLocalizer<SharedResources> localizer,
        IJusticeService justiceService,
        IGrantService grantService,
        AppDbContext db,
        ILogger<AnalyticsModel> logger,
        TimeProvider? time = null)
        : base(localizer)
    {
        _time = time ?? TimeProvider.System;
        _justiceService = justiceService;
        _grantService = grantService;
        _db = db;
        _logger = logger;
    }

    // ----- query parameters (bound from the query string; every unknown token falls back to its default) -----------------

    /// <summary><c>shifts|chores|oncall</c>.</summary>
    [BindProperty(SupportsGet = true, Name = "tab")] public string? Tab { get; set; }

    /// <summary><c>week|2weeks|month|custom</c>.</summary>
    [BindProperty(SupportsGet = true, Name = "period")] public string? PeriodKind { get; set; }

    [BindProperty(SupportsGet = true, Name = "from")] public DateOnly? PeriodStart { get; set; }
    [BindProperty(SupportsGet = true, Name = "to")] public DateOnly? PeriodEnd { get; set; }

    /// <summary>Shifts: the molecule.</summary>
    [BindProperty(SupportsGet = true, Name = "mol")] public int? Mol { get; set; }

    /// <summary>Shifts: the job type (an unoffered one falls back to the viewer's own).</summary>
    [BindProperty(SupportsGet = true, Name = "jt")] public int? Jt { get; set; }

    /// <summary>Chores / On-call: the area. On Shifts it only carries a tab switch from another tab.</summary>
    [BindProperty(SupportsGet = true, Name = "area")] public int? Area { get; set; }

    /// <summary>Chores path: the job type (0 = "No job type", a real value; a negative one is absent).</summary>
    [BindProperty(SupportsGet = true, Name = "cjt")] public int? Cjt { get; set; }

    /// <summary>Chores path: the molecule.</summary>
    [BindProperty(SupportsGet = true, Name = "cmol")] public int? Cmol { get; set; }

    /// <summary>Chores path: the desk.</summary>
    [BindProperty(SupportsGet = true, Name = "cdesk")] public int? Cdesk { get; set; }

    /// <summary>The drawer's host calendar (<c>shifts|chores|onduty</c>).</summary>
    [BindProperty(SupportsGet = true, Name = "host")] public string? Host { get; set; }

    /// <summary>The drawer's host molecule (a start state and the focus list's molecule; never trusted before its own gate).</summary>
    [BindProperty(SupportsGet = true, Name = "fmol")] public int? Fmol { get; set; }

    /// <summary>Shifts: <c>people|desks</c>.</summary>
    [BindProperty(SupportsGet = true, Name = "rows")] public string? Rows { get; set; }

    /// <summary>Shifts: a Desks-mode drill, the people of one desk.</summary>
    [BindProperty(SupportsGet = true, Name = "desk")] public int? Desk { get; set; }

    /// <summary><c>bysize|equalshare</c> (either casing).</summary>
    [BindProperty(SupportsGet = true, Name = "basis")] public string? Basis { get; set; }

    /// <summary><c>prev|month|custom</c>; an explicit empty value means no comparison.</summary>
    [BindProperty(SupportsGet = true, Name = "cmp")] public string? Cmp { get; set; }

    [BindProperty(SupportsGet = true, Name = "cmpFrom")] public DateOnly? CompareFrom { get; set; }
    [BindProperty(SupportsGet = true, Name = "cmpTo")] public DateOnly? CompareTo { get; set; }

    // ----- what the view draws -------------------------------------------------------------------------------------

    /// <summary>The model of <c>_JusticeTabs.cshtml</c>; set by the page and fragment handlers.</summary>
    public JusticeTabsViewModel Tabs { get; private set; } = null!;

    /// <summary>The desks the viewer may read (a desk the viewer cannot drill is still listed as a locked row, by the view).</summary>
    public List<ScopeOption> CompanyOptions { get; private set; } = new();

    /// <summary>The molecules the viewer may read.</summary>
    public List<ScopeOption> MoleculeOptions { get; private set; } = new();

    /// <summary>The areas that contain a readable molecule.</summary>
    public List<ScopeOption> AreaOptions { get; private set; } = new();

    /// <summary>The first and last day the request resolved to (set before any scope check, so a refused request still reports its period).</summary>
    public DateOnly EffectivePeriodStart { get; private set; }
    public DateOnly EffectivePeriodEnd { get; private set; }

    public sealed record ScopeOption(int Id, string Name);

    private sealed record MoleculeInfo(int Id, int AreaId, MoleculeType Type, string Label);

    // ----- handlers ---------------------------------------------------------------------------------------------------

    /// <summary>The full page.</summary>
    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var resolved = await ResolveRequestAsync(ct);
        if (resolved.Refusal is not null) return resolved.Refusal;

        Tabs = await BuildTabsAsync(resolved, fragment: false, ct);
        return Page();
    }

    /// <summary>The drawer's markup: the same partial, compact, with fragment links and (on the host's own tab) the where-to-focus list.</summary>
    public async Task<IActionResult> OnGetFragmentAsync(CancellationToken ct)
    {
        var resolved = await ResolveRequestAsync(ct);
        if (resolved.Refusal is not null) return resolved.Refusal;

        Tabs = await BuildTabsAsync(resolved, fragment: true, ct);

        // A view that could not be built is a failed request, not an empty table: the drawer's script only reaches its error state on a non-2xx answer.
        if (!string.IsNullOrEmpty(Error))
            return StatusCode(StatusCodes.Status500InternalServerError);

        return new PartialViewResult
        {
            ViewName = "/Pages/Shared/Justice/_JusticeTabs.cshtml",
            ViewData = new ViewDataDictionary<JusticeTabsViewModel>(ViewData, Tabs),
        };
    }

    /// <summary>The CSV of the view the page shows (plan 10, section 9.2).</summary>
    public async Task<IActionResult> OnGetExportCsvAsync(CancellationToken ct)
    {
        var resolved = await ResolveRequestAsync(ct);
        if (resolved.Refusal is not null) return resolved.Refusal;
        if (resolved.NoScope) return Redirect(JusticeUrls.PagePath);

        var view = LocalizeNoJobType(await _justiceService.GetFairnessViewAsync(resolved.Query, resolved.Access, ct));
        var csv = AnalyticsCsv.Build(view, NameText, _time.GetUtcNow());

        // UTF-8 BOM for Hebrew Excel compatibility (the legacy page did the same).
        var preamble = Encoding.UTF8.GetPreamble();
        var bytes = Encoding.UTF8.GetBytes(csv);
        var output = new byte[preamble.Length + bytes.Length];
        preamble.CopyTo(output, 0);
        bytes.CopyTo(output, preamble.Length);
        return File(output, "text/csv", AnalyticsCsv.FileName(view));
    }

    // ----- clock helpers (the page's one clock) ------------------------------------------------------------------------

    /// <summary>The server's LOCAL date (PD-7), the one clock the page uses; never <c>DateTime.UtcNow</c>.</summary>
    public DateOnly LocalToday => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    /// <summary>First day of the month that contains <see cref="LocalToday"/>.</summary>
    public DateOnly ThisMonthStart => new(LocalToday.Year, LocalToday.Month, 1);

    /// <summary>Last day of the month that contains <see cref="LocalToday"/>.</summary>
    public DateOnly ThisMonthEnd => new(LocalToday.Year, LocalToday.Month, DateTime.DaysInMonth(LocalToday.Year, LocalToday.Month));

    /// <summary>
    /// A CSV text field: quoted, quotes doubled, and a leading formula character (= + - @ tab CR) neutralised with a
    /// quote prefix (OWASP CSV injection). PT-24: the guard itself is the shared <see cref="CsvSafe"/>.
    /// </summary>
    internal static string CsvText(string raw) => CsvSafe.Field(raw);

    // ----- the request resolver ---------------------------------------------------------------------------------------

    private sealed class Resolution
    {
        public IActionResult? Refusal { get; init; }
        public FairnessQuery Query { get; init; } = null!;
        public FairnessAccess Access { get; init; } = FairnessAccess.None;
        public bool NoScope { get; init; }
        public bool BasisInQuery { get; init; }

        /// <summary>The molecule the where-to-focus list is about (null: no list), and whether the viewer's own molecule is in another area (On-call).</summary>
        public int? FocusHostMolecule { get; init; }
        public bool FocusOwnAreaOnly { get; init; }

        public static Resolution Refused(IActionResult refusal) => new() { Refusal = refusal };
    }

    /// <summary>What the viewer's own record says: the home desk's molecule and the job type used for defaults.</summary>
    private sealed record ViewerInfo(int? JobTypeId, int? HomeMoleculeId);

    private async Task<Resolution> ResolveRequestAsync(CancellationToken ct)
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId))
            return Resolution.Refused(Forbid());

        // The period first: a refused request still reports it (EffectivePeriodStart / End), and the CSV, the fragment and the page share it.
        var period = FairnessPeriods.Resolve(FairnessTokens.ParsePeriod(PeriodKind), PeriodStart, PeriodEnd, LocalToday);
        EffectivePeriodStart = period.From;
        EffectivePeriodEnd = period.To;
        var compare = ResolveCompare(period);
        var tab = FairnessTokens.ParseTab(Tab);
        var basis = FairnessTokens.ParseBasis(Basis);
        var basisInQuery = Basis is not null || Request.Query.ContainsKey("basis");

        await PopulateScopeOptionsAsync(userId, ct);
        var viewer = await LoadViewerAsync(userId, ct);

        var common = new Common(userId, tab, period, compare, basis, basisInQuery, viewer);
        return tab switch
        {
            FairnessTab.Chores => await ResolveAreaTabAsync(common, ct),
            FairnessTab.OnCall => await ResolveAreaTabAsync(common, ct),
            _ => await ResolveShiftsAsync(common, ct),
        };
    }

    private sealed record Common(int UserId, FairnessTab Tab, FairnessPeriod Period, FairnessCompare? Compare, FairnessBasis Basis, bool BasisInQuery, ViewerInfo Viewer);

    /// <summary>
    /// The second period. An EXPLICIT <c>cmp</c> (even an empty one) decides alone: <c>prev|month</c> ignore the dates, <c>custom</c> needs both, anything else
    /// is no comparison. Only an ABSENT <c>cmp</c> with both dates is an old link's custom comparison.
    /// </summary>
    private FairnessCompare? ResolveCompare(FairnessPeriod period)
    {
        var explicitCmp = Cmp is not null || Request.Query.ContainsKey("cmp");
        if (!explicitCmp) return FairnessPeriods.ResolveCompare(null, CompareFrom, CompareTo, period);

        var kind = FairnessTokens.ParseCompare(Cmp);
        return kind is null ? null : FairnessPeriods.ResolveCompare(kind, CompareFrom, CompareTo, period);
    }

    // ---- Shifts

    private async Task<Resolution> ResolveShiftsAsync(Common c, CancellationToken ct)
    {
        int molecule;
        if (Mol is int requested)
        {
            if (!_molecules.ContainsKey(requested)) return Refuse(c.UserId, $"molecule {requested} is not readable");
            molecule = requested;
        }
        else
        {
            // no molecule named: the drawer's host molecule, the first readable molecule of the carried area, the viewer's home molecule, the first option
            int? pick = null;
            if (Fmol is int host && _molecules.ContainsKey(host)) pick = host;
            if (pick is null && Area is int area) pick = _moleculeOrder.FirstOrDefault(m => m.AreaId == area)?.Id;
            if (pick is null && c.Viewer.HomeMoleculeId is int home && _molecules.ContainsKey(home)) pick = home;
            pick ??= _moleculeOrder.FirstOrDefault()?.Id;
            if (pick is null) return NoScope(c);
            molecule = pick.Value;
        }

        var info = _molecules[molecule];
        int? jobType = null;
        if (info.Type != MoleculeType.Tech)
        {
            // SECURITY-AUDITED: SAFE — JobType is area configuration, not tenant data; the list is the one molecule the caller already passed the read gate for.
            var offered = await JobTypeService
                .JobTypesOfMolecule(_db.JobTypes.IgnoreQueryFilters(), new Molecule { Id = info.Id, AreaId = info.AreaId, Type = info.Type })
                .OrderBy(j => j.SortOrder).ThenBy(j => j.Name)
                .Select(j => j.Id)
                .ToListAsync(ct);
            if (Jt is int requestedJobType && offered.Contains(requestedJobType)) jobType = requestedJobType;
            else if (c.Viewer.JobTypeId is int own && offered.Contains(own)) jobType = own;
            else jobType = offered.Count > 0 ? offered[0] : null;
        }

        // SECURITY-AUDITED: SAFE — the counted desks of ONE molecule the caller passed the read gate for; only ids, intersected with the viewer's granted desks below.
        var desksOfMolecule = await JusticeScopeRules.DesksOfMolecule(_db.Companies.IgnoreQueryFilters(), molecule).Select(d => d.Id).ToListAsync(ct);
        var drillableDesks = desksOfMolecule.Where(_companyIds.Contains).ToHashSet();
        if (Desk is int desk && !drillableDesks.Contains(desk))
            return Refuse(c.UserId, $"desk {desk} is not a drillable desk of molecule {molecule}");

        var rows = Desk is not null ? FairnessRowsMode.People : FairnessTokens.ParseRows(Rows);
        var query = new FairnessQuery(
            FairnessTab.Shifts, c.Period, molecule, jobType, info.AreaId, Chores: null,
            PreferredMoleculeId: null, ViewerJobTypeId: c.Viewer.JobTypeId, Basis: c.Basis, Rows: rows, DeskId: Desk, Compare: c.Compare);
        return new Resolution
        {
            Query = query,
            Access = new FairnessAccess(new HashSet<int> { molecule }, drillableDesks, AllPeopleVisible: false),
            BasisInQuery = c.BasisInQuery,
            // the calendar's own molecule; an fmol that names another molecule is not the host
            FocusHostMolecule = Fmol is null || Fmol == molecule ? molecule : null,
        };
    }

    // ---- Chores and On-call (both scoped to an area)

    private async Task<Resolution> ResolveAreaTabAsync(Common c, CancellationToken ct)
    {
        var readableAreas = AreaOptions.Select(a => a.Id).ToHashSet();
        var fmolReadable = Fmol is int host && _molecules.ContainsKey(host) ? Fmol : null;

        int area;
        if (Area is int requested)
        {
            if (!readableAreas.Contains(requested)) return Refuse(c.UserId, $"area {requested} is not readable");
            area = requested;
        }
        else
        {
            int? pick = null;
            if (fmolReadable is int fmol) pick = _molecules[fmol].AreaId;
            if (pick is null && c.Viewer.HomeMoleculeId is int home)
            {
                if (_molecules.TryGetValue(home, out var homeInfo)) pick = homeInfo.AreaId;
                else
                {
                    // SECURITY-AUDITED: SAFE — reads one molecule's area id (the viewer's own home); the area must still be readable below.
                    pick = await _db.Molecules.IgnoreQueryFilters().Where(m => m.Id == home).Select(m => (int?)m.AreaId).FirstOrDefaultAsync(ct);
                }
                if (pick is int homeArea && !readableAreas.Contains(homeArea)) pick = null;
            }
            pick ??= AreaOptions.Count > 0 ? AreaOptions[0].Id : null;
            if (pick is null) return NoScope(c);
            area = pick.Value;
        }

        // SECURITY-AUDITED: SAFE — the molecule ids of ONE area the caller passed the read gate for; only ids, intersected with the viewer's readable molecules below.
        var areaMolecules = await _db.Molecules.IgnoreQueryFilters().Where(m => m.AreaId == area).Select(m => m.Id).ToListAsync(ct);
        var drillableMolecules = areaMolecules.Where(_molecules.ContainsKey).ToHashSet();

        if (c.Tab == FairnessTab.OnCall)
        {
            var viewable = await OnCallCalendarAccess.GetViewableAreaIdsAsync(_db, _grantService, c.UserId);
            // Plan 4.8: the helper's molecule is the caller's active-desk molecule; without a readable one, or one outside the viewed area, the list is
            // empty and the drawer says it is for the viewer's own area only (never "every day is covered").
            int? focusHost = null;
            var ownAreaOnly = true;
            if (fmolReadable is int fmol && drillableMolecules.Contains(fmol))
            {
                focusHost = fmol;
                ownAreaOnly = false;
            }

            var onCall = new FairnessQuery(
                FairnessTab.OnCall, c.Period, MoleculeId: null, JobTypeId: null, AreaId: area, Chores: null,
                PreferredMoleculeId: fmolReadable, ViewerJobTypeId: c.Viewer.JobTypeId, Basis: c.Basis, Rows: FairnessRowsMode.People, DeskId: null, Compare: c.Compare);
            return new Resolution
            {
                Query = onCall,
                Access = new FairnessAccess(drillableMolecules, new HashSet<int>(), viewable.Contains(area)),
                BasisInQuery = c.BasisInQuery,
                FocusHostMolecule = focusHost,
                FocusOwnAreaOnly = ownAreaOnly,
            };
        }

        // SECURITY-AUDITED: SAFE — the counted desks of the area's molecules; only ids, intersected with the viewer's granted desks.
        var desksOfArea = await JusticeScopeRules.DesksOfMolecules(_db.Companies.IgnoreQueryFilters(), areaMolecules).Select(d => d.Id).ToListAsync(ct);
        var drillableDesks = desksOfArea.Where(_companyIds.Contains).ToHashSet();

        int? jobType = Cjt is >= 0 ? Cjt : null;
        if (Cmol is int cmol && !drillableMolecules.Contains(cmol))
            return Refuse(c.UserId, $"molecule {cmol} is not drillable in area {area}");
        if (Cdesk is int cdesk)
        {
            if (Cmol is not int pathMolecule || !drillableDesks.Contains(cdesk))
                return Refuse(c.UserId, $"desk {cdesk} is not drillable in area {area}");

            // SECURITY-AUDITED: SAFE — a yes/no answer about one desk id against ONE molecule that already passed the drill gate.
            var inMolecule = await JusticeScopeRules.DesksOfMolecule(_db.Companies.IgnoreQueryFilters(), pathMolecule).AnyAsync(d => d.Id == cdesk, ct);
            if (!inMolecule)
                return Refuse(c.UserId, $"desk {cdesk} is not in molecule {pathMolecule}");
        }

        var path = jobType is null && Cmol is null && Cdesk is null ? null : new ChoresPath(jobType, Cmol, Cdesk);
        // The start molecule is a first-load / tab-switch state: a request that names its path is not one, and the molecule must be drillable here.
        int? preferred = path is null && fmolReadable is int start && drillableMolecules.Contains(start) ? start : null;
        var chores = new FairnessQuery(
            FairnessTab.Chores, c.Period, MoleculeId: null, JobTypeId: null, AreaId: area, Chores: path,
            PreferredMoleculeId: preferred, ViewerJobTypeId: c.Viewer.JobTypeId, Basis: c.Basis, Rows: FairnessRowsMode.People, DeskId: null, Compare: c.Compare);
        return new Resolution
        {
            Query = chores,
            Access = new FairnessAccess(drillableMolecules, drillableDesks, AllPeopleVisible: false),
            BasisInQuery = c.BasisInQuery,
            FocusHostMolecule = Fmol is int focus && drillableMolecules.Contains(focus) ? focus : null,
        };
    }

    /// <summary>A 403 for a request that names a scope the viewer may not read or drill; nothing has been read yet.</summary>
    private Resolution Refuse(int userId, string reason)
    {
        _logger.LogWarning("Justice access denied for user {UserId}: {Reason}", userId, reason);
        return Resolution.Refused(Forbid());
    }

    /// <summary>The viewer reads nothing here: the shell says so and draws nothing else (not a 403: a viewer with no molecule is a normal state).</summary>
    private static Resolution NoScope(Common c) => new()
    {
        NoScope = true,
        BasisInQuery = c.BasisInQuery,
        Query = new FairnessQuery(c.Tab, c.Period, MoleculeId: null, JobTypeId: null, AreaId: null, Chores: null, Basis: c.Basis, Compare: c.Compare),
    };

    private async Task<ViewerInfo> LoadViewerAsync(int userId, CancellationToken ct)
    {
        // SECURITY-AUDITED: SAFE — the caller's OWN record (userId is the authenticated claim): the job type for defaults and the home desk's molecule.
        var user = await _db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => new { u.JobTypeId, u.CompanyId }).FirstOrDefaultAsync(ct);
        if (user is null) return new ViewerInfo(null, null);

        // SECURITY-AUDITED: SAFE — the caller's own home desk, one scalar.
        var homeMolecule = await _db.Companies.IgnoreQueryFilters().Where(d => d.Id == user.CompanyId).Select(d => d.MoleculeId).FirstOrDefaultAsync(ct);
        return new ViewerInfo(user.JobTypeId, homeMolecule);
    }

    // ----- building the model of the partial -------------------------------------------------------------------------

    private async Task<JusticeTabsViewModel> BuildTabsAsync(Resolution r, bool fragment, CancellationToken ct)
    {
        var host = fragment && JusticeUrls.IsKnownHost(Host) ? Host!.Trim().ToLowerInvariant() : null;

        if (r.NoScope)
        {
            var emptyView = FairnessView.Empty(r.Query);
            return new JusticeTabsViewModel
            {
                View = emptyView,
                ForDrawer = fragment,
                HostKind = host,
                NoScope = true,
                Urls = new JusticeUrls(r.Query, fragment, host, emptyView.Breadcrumb, r.BasisInQuery),
            };
        }

        FairnessView view;
        try
        {
            view = await _justiceService.GetFairnessViewAsync(r.Query, r.Access, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Justice view failed for tab {Tab}", r.Query.Tab);
            Error = Loc("Justice_Error_LoadFailed", "Couldn't load Justice data - please try again or contact an administrator.");
            view = FairnessView.Empty(r.Query);
        }
        view = LocalizeNoJobType(view);

        IReadOnlyList<FocusItem> focus = [];
        var ownAreaOnly = false;
        if (fragment && host is not null && JusticeUrls.TabOfHost(host) == r.Query.Tab && Error is null)
        {
            ownAreaOnly = r.FocusOwnAreaOnly;
            if (r.FocusHostMolecule is int hostMolecule)
            {
                try
                {
                    focus = await _justiceService.GetWhereToFocusAsync(view.Query, hostMolecule, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Justice where-to-focus failed for tab {Tab}", r.Query.Tab);
                }
            }
        }

        return new JusticeTabsViewModel
        {
            View = view,
            ForDrawer = fragment,
            // The Chores drawer's host molecule lives as long as the drawer. A request that names its path carries no start molecule (PreferredMoleculeId is null),
            // yet every link and form of its answer must keep fmol, or the focus list vanishes after the first period / basis change.
            Urls = new JusticeUrls(fragment && view.Query.Tab == FairnessTab.Chores && r.FocusHostMolecule is int hostFmol && view.Query.PreferredMoleculeId is null
                ? view.Query with { PreferredMoleculeId = hostFmol }
                : view.Query, fragment, host, view.Breadcrumb, r.BasisInQuery),
            Focus = focus,
            FocusOwnAreaOnly = ownAreaOnly,
            HostKind = host,
            MoleculeOptions = fragment ? [] : MoleculeOptions.Select(o => new JusticeScopeOption(o.Id, o.Name, o.Id == r.Query.MoleculeId)).ToList(),
            AreaOptions = fragment ? [] : AreaOptions.Select(o => new JusticeScopeOption(o.Id, o.Name, o.Id == r.Query.AreaId)).ToList(),
        };
    }

    // ----- text -------------------------------------------------------------------------------------------------------

    /// <summary>A localized string, or <paramref name="fallback"/> when the localizer has none (or is a test double that answers null).</summary>
    private string Loc(string key, string fallback)
    {
        var text = _localizer[key];
        return text is null || text.ResourceNotFound || string.IsNullOrEmpty(text.Value) ? fallback : text.Value;
    }

    private static bool IsHebrew => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("he", StringComparison.OrdinalIgnoreCase);

    /// <summary>The display text of a <see cref="FairnessName"/>: the resource key wins; else the Hebrew text under a Hebrew UI; else the text.</summary>
    private string NameText(FairnessName? name)
    {
        if (name is null) return string.Empty;
        if (!string.IsNullOrEmpty(name.ResourceKey)) return Loc(name.ResourceKey, name.Text ?? name.ResourceKey);
        if (IsHebrew && !string.IsNullOrEmpty(name.TextHe)) return name.TextHe;
        return name.Text ?? string.Empty;
    }

    /// <summary>
    /// The Chores "No job type" row is named by an English literal in the data (the shared table partial prints a row name as it is), so the
    /// localized text is put in here: into the row, and into a summary sentence that mentions it. Nothing changes when the text is the literal.
    /// </summary>
    private FairnessView LocalizeNoJobType(FairnessView view)
    {
        var text = Loc("Justice_NoJobType", NoJobTypeLiteral);
        if (string.Equals(text, NoJobTypeLiteral, StringComparison.Ordinal) || view.Tables.Count == 0) return view;

        FairnessRow Row(FairnessRow row) => row.Kind == FairnessRowKind.JobType && row.Id == 0 ? row with { Name = text } : row;
        IReadOnlyList<FairnessMention> Mentions(IReadOnlyList<FairnessMention> list)
            => list.Select(m => string.Equals(m.Name, NoJobTypeLiteral, StringComparison.Ordinal) ? m with { Name = text } : m).ToList();

        var tables = view.Tables.Select(t => t with
        {
            Rows = t.Rows.Select(Row).ToList(),
            NotCounted = t.NotCounted.Select(Row).ToList(),
            Summary = t.Summary with { Over = Mentions(t.Summary.Over), Under = Mentions(t.Summary.Under) },
        }).ToList();
        return view with { Tables = tables };
    }

    // ----- scope options and the readable sets --------------------------------------------------------------------------

    private async Task PopulateScopeOptionsAsync(int userId, CancellationToken ct)
    {
        // Pull the IDs the user can read for the Justice grant. Cascade: companies > molecules > areas.
        var companyIds = await _grantService.GetAccessibleCompanyIdsForGrantAsync(userId, GrantName);
        var moleculeIds = await _grantService.GetAccessibleMoleculeIdsForGrantAsync(userId, GrantName);
        _companyIds = companyIds.ToHashSet();

        // SECURITY-AUDITED: SAFE — IgnoreQueryFilters is required because Owner / AreaAdmin may have accessible companies / molecules outside
        // their own tenant; the grant lookups above already gate which ids the user is authorized to see.
        // PT-12a: the option label is the name in the viewer's language (a desk: NameHe in Hebrew, else DisplayName ?? Name; a molecule / area:
        // DisplayName else Name) and the list is sorted by that label in the viewer's culture. The projection keeps the raw columns and the
        // label is resolved after materialising (the resolvers are not translatable).
        if (companyIds.Count > 0)
        {
            var companies = await _db.Companies
                .IgnoreQueryFilters()
                .Where(c => companyIds.Contains(c.Id))
                .Select(c => new { c.Id, c.Name, c.DisplayName, c.NameHe })
                .ToListAsync(ct);
            CompanyOptions = SortedByLabel(companies.Select(c =>
                new ScopeOption(c.Id, LabelOr(OrgNames.Desk(c.Name, c.DisplayName, c.NameHe), c.Id))));
        }

        _molecules = new Dictionary<int, MoleculeInfo>();
        _moleculeOrder = new List<MoleculeInfo>();
        if (moleculeIds.Count == 0) return;

        // SECURITY-AUDITED: SAFE — see above: the ids come from the grant lookup.
        var molecules = await _db.Molecules
            .IgnoreQueryFilters()
            .Where(m => moleculeIds.Contains(m.Id))
            .Select(m => new { m.Id, m.AreaId, m.Type, m.Name, m.DisplayName })
            .ToListAsync(ct);
        MoleculeOptions = SortedByLabel(molecules.Select(m =>
            new ScopeOption(m.Id, LabelOr(OrgNames.Display(m.Name, m.DisplayName), m.Id))));
        var typeOf = molecules.ToDictionary(m => m.Id);
        _moleculeOrder = MoleculeOptions.Select(o => new MoleculeInfo(o.Id, typeOf[o.Id].AreaId, typeOf[o.Id].Type, o.Name)).ToList();
        _molecules = _moleculeOrder.ToDictionary(m => m.Id);

        // Areas reachable via the user's readable molecules.
        var areaIds = molecules.Select(m => m.AreaId).Distinct().ToList();
        if (areaIds.Count > 0)
        {
            // SECURITY-AUDITED: SAFE — only the areas of molecules the viewer may read.
            var areas = await _db.Areas
                .IgnoreQueryFilters()
                .Where(a => areaIds.Contains(a.Id))
                .Select(a => new { a.Id, a.Name, a.DisplayName })
                .ToListAsync(ct);
            AreaOptions = SortedByLabel(areas.Select(a =>
                new ScopeOption(a.Id, LabelOr(OrgNames.Display(a.Name, a.DisplayName), a.Id))));
        }
    }

    private static string LabelOr(string label, int id) => string.IsNullOrWhiteSpace(label) ? $"#{id}" : label;

    /// <summary>Options sorted by their displayed label in the viewer's culture (case-insensitive), ties by id.</summary>
    private static List<ScopeOption> SortedByLabel(IEnumerable<ScopeOption> options) =>
        options
            .OrderBy(o => o.Name, StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true))
            .ThenBy(o => o.Id)
            .ToList();
}
