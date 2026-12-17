using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Pages.Shared.Justice;

/// <summary>
/// The ONLY place a Justice link is built (plan 10, section 5.1). One instance per request holds the RESOLVED state of the view
/// (tab, period, scope, Chores path, rows mode, basis, comparison) and every method returns the address of a changed copy of that
/// state, so switching a tab, a period or a level never drops <c>basis</c> or the comparison.
///
/// Every value written is an int, a fixed token from <see cref="FairnessTokens"/> (<c>period=2weeks</c>, <c>cmp=prev</c>, never an enum
/// name) or an invariant <c>yyyy-MM-dd</c> date, and is still passed through <see cref="Uri.EscapeDataString"/>; no displayed text
/// ever reaches an address. <c>cjt=0</c> ("No job type") is a real value, distinct from no <c>cjt</c>: every test is on
/// <c>HasValue</c>, never on <c>&gt; 0</c>.
///
/// Full page: <c>/Admin/Analytics?...</c>. Drawer: <c>/Admin/Analytics?handler=Fragment&amp;host=...&amp;fmol=...&amp;...</c> (the host is
/// written only when it is one of <c>shifts|chores|onduty</c>, and <c>fmol</c> only when the query carries one). The CSV and the full-view
/// links never carry <c>handler=Fragment</c>, <c>host</c> or <c>fmol</c>.
///
/// Leaving the Shifts tab drops what belongs to it (<c>mol</c>, <c>jt</c>, <c>rows</c>, <c>desk</c>) and leaving the Chores tab drops the
/// path; the period, the basis and the comparison always travel. A link to Shifts carries no <c>mol</c>: the handler resolves it from
/// <c>fmol</c> or the viewer's home molecule behind its own read gate (plan 5.2, "Tab switch inside the drawer").
/// </summary>
public sealed class JusticeUrls
{
    /// <summary>The page every link points at.</summary>
    public const string PagePath = "/Admin/Analytics";

    private const string DateFormat = "yyyy-MM-dd";

    private readonly State _state;
    private readonly int? _fmol;
    private readonly string? _host;
    private readonly IReadOnlyList<FairnessCrumb> _breadcrumb;

    /// <summary>The state the links change: one value per URL parameter.</summary>
    private sealed record State(
        FairnessTab Tab, FairnessPeriodKind PeriodKind, DateOnly From, DateOnly To,
        int? Mol, int? Jt, int? Area, int? Cjt, int? Cmol, int? Cdesk,
        FairnessRowsMode Rows, bool RowsExplicit, int? Desk,
        FairnessBasis Basis, bool BasisExplicit,
        FairnessCompareKind? Cmp, DateOnly? CmpFrom, DateOnly? CmpTo);

    /// <param name="query">The resolved query of the view being drawn.</param>
    /// <param name="forDrawer">True for the drawer (links are fragment links with <c>handler=Fragment</c>).</param>
    /// <param name="host">The drawer's host calendar (<c>shifts|chores|onduty</c>); null on the full page. An unknown value is not written.</param>
    /// <param name="breadcrumb">The Chores breadcrumb of the view (auto-skipped levels included): the RESOLVED path, which a link keeps.</param>
    /// <param name="basisInQuery">True when the request carried a <c>basis</c> parameter: it is then written back even when it is the default.</param>
    public JusticeUrls(FairnessQuery query, bool forDrawer, string? host = null, IReadOnlyList<FairnessCrumb>? breadcrumb = null, bool basisInQuery = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        ForDrawer = forDrawer;
        BasisInQuery = basisInQuery;
        _host = IsKnownHost(host) ? Normalize(host) : null;
        _fmol = query.PreferredMoleculeId;
        _breadcrumb = breadcrumb ?? [];

        var (cjt, cmol, cdesk) = ResolvedPath(query.Chores, _breadcrumb);
        var compare = query.Compare;
        _state = new State(
            query.Tab, query.Period.Kind, query.Period.From, query.Period.To,
            query.MoleculeId, query.JobTypeId, query.AreaId, cjt, cmol, cdesk,
            query.Rows, RowsExplicit: query.Rows == FairnessRowsMode.Desks || query.DeskId.HasValue, query.DeskId,
            query.Basis, BasisExplicit: basisInQuery,
            compare?.Kind, compare?.Kind == FairnessCompareKind.Custom ? compare.From : null, compare?.Kind == FairnessCompareKind.Custom ? compare.To : null);
    }

    /// <summary>True for the drawer.</summary>
    public bool ForDrawer { get; }

    /// <summary>True when the request carried <c>basis</c>: a person table then explains why the choice has no effect there.</summary>
    public bool BasisInQuery { get; }

    // ---- host <-> tab ---------------------------------------------------------------------------------------------------

    /// <summary>The tab of a drawer host: <c>shifts</c> is Shifts, <c>chores</c> is Chores, <c>onduty</c> (the calendar kind) is On-call. Anything else is Shifts.</summary>
    public static FairnessTab TabOfHost(string? host) => Normalize(host) switch
    {
        "chores" => FairnessTab.Chores,
        "onduty" => FairnessTab.OnCall,
        _ => FairnessTab.Shifts,
    };

    /// <summary>True for <c>shifts</c>, <c>chores</c> and <c>onduty</c> (case-insensitive). <c>oncall</c> is a tab token, not a host.</summary>
    public static bool IsKnownHost(string? host) => Normalize(host) is "shifts" or "chores" or "onduty";

    private static string Normalize(string? host) => (host ?? string.Empty).Trim().ToLowerInvariant();

    // ---- links ----------------------------------------------------------------------------------------------------------

    /// <summary>The base the period, job-type and scope <c>&lt;form method="get"&gt;</c>s submit to (hidden inputs carry the rest).</summary>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Plan 10 section 5.1 lists FormAction as an instance method of the per-request URL builder; the views call it beside the other builders.")]
    public string FormAction() => PagePath;

    /// <summary>The hidden inputs of a form: the current state as name / value pairs, minus the form's own controls.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> FormFields(params string[] without)
    {
        var skip = new HashSet<string>(without ?? [], StringComparer.Ordinal);
        return Fields(_state, Mode.Page).Where(f => !skip.Contains(f.Key)).ToList();
    }

    /// <summary>The address of the view as it is now (what a form's reset or an unchanged link points at).</summary>
    public string Self() => Link(Fields(_state, Mode.Page));

    /// <summary>The tab switch link. The same tab changes nothing; another tab keeps the period, the basis and the comparison.</summary>
    public string Tab(FairnessTab tab)
    {
        if (tab == _state.Tab) return Self();
        var next = _state with
        {
            Tab = tab, Mol = null, Jt = null, Cjt = null, Cmol = null, Cdesk = null,
            Rows = FairnessRowsMode.People, RowsExplicit = false, Desk = null,
        };
        return Link(Fields(next, Mode.Page));
    }

    /// <summary>The same state with another period kind and the same <c>from</c> (a custom range also keeps its <c>to</c>).</summary>
    public string Period(FairnessPeriodKind kind) => Link(Fields(_state with { PeriodKind = kind }, Mode.Page));

    /// <summary>The range one step back (the page's own Previous arrow), or null when it would leave the supported dates.</summary>
    public string? Prev() => Step(FairnessPeriods.Previous(new FairnessPeriod(_state.PeriodKind, _state.From, _state.To, false)));

    /// <summary>The range one step forward, or null when it would leave the supported dates.</summary>
    public string? Next() => Step(FairnessPeriods.Next(new FairnessPeriod(_state.PeriodKind, _state.From, _state.To, false)));

    private string? Step(FairnessPeriod? period)
        => period is null ? null : Link(Fields(_state with { From = period.From, To = period.To }, Mode.Page));

    /// <summary>Shifts: the same state with <c>rows=people|desks</c>; the desk filter is dropped.</summary>
    public string Rows(FairnessRowsMode mode) => Link(Fields(_state with { Rows = mode, RowsExplicit = true, Desk = null }, Mode.Page));

    /// <summary>The same state with an explicit <c>basis=bysize|equalshare</c>.</summary>
    public string Basis(FairnessBasis basis) => Link(Fields(_state with { Basis = basis, BasisExplicit = true }, Mode.Page));

    /// <summary>The same state with <c>cmp=prev|month</c> (custom dates come through the form), or no comparison for null.</summary>
    public string Compare(FairnessCompareKind? kind)
    {
        var keepDates = kind == FairnessCompareKind.Custom && _state.Cmp == FairnessCompareKind.Custom;
        return Link(Fields(_state with { Cmp = kind, CmpFrom = keepDates ? _state.CmpFrom : null, CmpTo = keepDates ? _state.CmpTo : null }, Mode.Page));
    }

    /// <summary>
    /// The link behind a drillable group row: Chores goes one level down (<c>cjt</c> / <c>cmol</c> / <c>cdesk</c>, keeping the levels above),
    /// a Shifts desk goes to the people of that desk (<c>rows=people&amp;desk={id}</c>). Null for a row that has no drill (a person, anything on On-call).
    /// </summary>
    public string? Drill(FairnessRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        switch (_state.Tab)
        {
            case FairnessTab.Shifts when row.Kind == FairnessRowKind.Desk:
                return Link(Fields(_state with { Rows = FairnessRowsMode.People, RowsExplicit = true, Desk = row.Id }, Mode.Page));
            case FairnessTab.Chores:
                return row.Kind switch
                {
                    FairnessRowKind.JobType => Link(Fields(_state with { Cjt = row.Id, Cmol = null, Cdesk = null }, Mode.Page)),
                    FairnessRowKind.Molecule => Link(Fields(_state with { Cmol = row.Id, Cdesk = null }, Mode.Page)),
                    FairnessRowKind.Desk => Link(Fields(_state with { Cdesk = row.Id }, Mode.Page)),
                    _ => null,
                };
            default:
                return null;
        }
    }

    /// <summary>The Chores level of a crumb: the path cut at that crumb (the first crumb is the area level, no <c>cjt</c>).</summary>
    public string Crumb(FairnessCrumb crumb)
    {
        ArgumentNullException.ThrowIfNull(crumb);
        var index = ListIndexOf(_breadcrumb, crumb);
        if (index < 0)
        {
            // not one of this view's crumbs: build it on top of the path that is on screen
            var level = crumb.Level switch
            {
                FairnessRowKind.JobType => _state with { Cjt = crumb.Id, Cmol = null, Cdesk = null },
                FairnessRowKind.Molecule => _state with { Cmol = crumb.Id, Cdesk = null },
                _ => _state with { Cdesk = crumb.Id },
            };
            return Link(Fields(level with { Tab = FairnessTab.Chores }, Mode.Page));
        }

        var (cjt, cmol, cdesk) = Walk(_breadcrumb.Take(index + 1));
        return Link(Fields(_state with { Tab = FairnessTab.Chores, Cjt = cjt, Cmol = cmol, Cdesk = cdesk }, Mode.Page));
    }

    /// <summary>The resolved state as a full-page address: no <c>handler</c>, <c>host</c> or <c>fmol</c> (the drawer's "Open full view").</summary>
    public string FullView() => Link(Fields(_state, Mode.FullView));

    /// <summary>The CSV export of this view (full page only): <c>handler=ExportCsv</c>, no <c>host</c> / <c>fmol</c>.</summary>
    public string Csv() => Link(Fields(_state, Mode.Csv));

    // ---- building ---------------------------------------------------------------------------------------------------------

    private enum Mode { Page, FullView, Csv }

    private static string Link(IEnumerable<KeyValuePair<string, string>> fields)
        => PagePath + "?" + string.Join('&', fields.Select(f => f.Key + "=" + Uri.EscapeDataString(f.Value)));

    private static string Iso(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The canonical parameter order: handler, host, fmol, tab, mol, jt, area, cjt, cmol, cdesk, rows, desk, period, from, to, basis, cmp, cmpFrom, cmpTo.</summary>
    private List<KeyValuePair<string, string>> Fields(State s, Mode mode)
    {
        var fields = new List<KeyValuePair<string, string>>(14);
        void Add(string name, string value) => fields.Add(new KeyValuePair<string, string>(name, value));

        if (mode == Mode.Csv)
        {
            Add("handler", "ExportCsv");
        }
        else if (mode == Mode.Page && ForDrawer)
        {
            Add("handler", "Fragment");
            if (_host is not null) Add("host", _host);
            if (_fmol.HasValue) Add("fmol", Num(_fmol.Value));
        }

        Add("tab", FairnessTokens.Token(s.Tab));
        switch (s.Tab)
        {
            case FairnessTab.Shifts:
                if (s.Mol.HasValue) Add("mol", Num(s.Mol.Value));
                if (s.Jt.HasValue) Add("jt", Num(s.Jt.Value));
                // no molecule yet (a tab switch from Chores / On-call): the area is the fallback the handler resolves the first
                // accessible molecule from (plan 5.2); with a molecule the area is redundant and is not written
                if (!s.Mol.HasValue && s.Area.HasValue) Add("area", Num(s.Area.Value));
                if (s.Desk.HasValue)
                {
                    Add("rows", FairnessTokens.Token(FairnessRowsMode.People));
                    Add("desk", Num(s.Desk.Value));
                }
                else if (s.Rows == FairnessRowsMode.Desks || s.RowsExplicit)
                {
                    Add("rows", FairnessTokens.Token(s.Rows));
                }
                break;
            case FairnessTab.Chores:
                if (s.Area.HasValue) Add("area", Num(s.Area.Value));
                if (s.Cjt.HasValue) Add("cjt", Num(s.Cjt.Value));
                if (s.Cmol.HasValue) Add("cmol", Num(s.Cmol.Value));
                if (s.Cdesk.HasValue) Add("cdesk", Num(s.Cdesk.Value));
                break;
            default:
                if (s.Area.HasValue) Add("area", Num(s.Area.Value));
                break;
        }

        Add("period", FairnessTokens.Token(s.PeriodKind));
        Add("from", Iso(s.From));
        if (s.PeriodKind == FairnessPeriodKind.Custom) Add("to", Iso(s.To));

        if (s.Basis != FairnessBasis.BySize || s.BasisExplicit) Add("basis", FairnessTokens.Token(s.Basis));

        if (s.Cmp is { } cmp)
        {
            Add("cmp", FairnessTokens.Token(cmp));
            if (cmp == FairnessCompareKind.Custom && s.CmpFrom is { } cmpFrom && s.CmpTo is { } cmpTo)
            {
                Add("cmpFrom", Iso(cmpFrom));
                Add("cmpTo", Iso(cmpTo));
            }
        }

        return fields;
    }

    // ---- the Chores path --------------------------------------------------------------------------------------------------

    /// <summary>The path on screen: the breadcrumb wins (it holds the levels that were skipped automatically); else the request's own path.</summary>
    private static (int? Cjt, int? Cmol, int? Cdesk) ResolvedPath(ChoresPath? path, IReadOnlyList<FairnessCrumb> breadcrumb)
    {
        if (breadcrumb.Count > 0) return Walk(breadcrumb);
        return path is null ? (null, null, null) : (path.JobType, path.MoleculeId, path.CompanyId);
    }

    private static (int? Cjt, int? Cmol, int? Cdesk) Walk(IEnumerable<FairnessCrumb> crumbs)
    {
        int? cjt = null, cmol = null, cdesk = null;
        foreach (var crumb in crumbs)
        {
            switch (crumb.Level)
            {
                case FairnessRowKind.JobType:
                    if (crumb.Id.HasValue) cjt = crumb.Id;
                    break;
                case FairnessRowKind.Molecule:
                    cmol = crumb.Id;
                    break;
                case FairnessRowKind.Desk:
                    cdesk = crumb.Id;
                    break;
                default:
                    break;
            }
        }
        return (cjt, cmol, cdesk);
    }

    private static int ListIndexOf(IReadOnlyList<FairnessCrumb> list, FairnessCrumb crumb)
    {
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], crumb)) return i;
        for (var i = 0; i < list.Count; i++)
            if (list[i].Level == crumb.Level && list[i].Id == crumb.Id) return i;
        return -1;
    }
}
