using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.ViewComponents;

namespace ShiftManager.Pages.Calendar;

/// <summary>
/// UI-04: the full-screen Cell Notes page of a narrow screen — <c>/Calendar/Notes?scope=…&amp;kind=…&amp;date=…&amp;target=…[&amp;add=1]</c>.
/// The page is only a shell (title, the cell's labels, back link); the notes themselves are the same panel the desktop
/// pins, rendered by <c>calendar-cell-notes.js</c> from <c>GET /Api/Calendar/Annotations/Cell</c>.
/// <para>Every refusal is the same 404 page with no hint: the switch off, a malformed or repeated query value, a
/// calendar the caller cannot view (another molecule, another desk, another Project — never a 403, never a title or
/// count), a cell the caller may not read. The scope goes through <see cref="ICalendarScopeResolver"/> BEFORE any grant
/// is consulted, and the labels are derived on the server from that scope only after the viewer is allowed to read the
/// cell (<see cref="ICellLabelService"/> names a person only when the roster validator accepts them). A GET writes nothing
/// and the answer is <c>no-store</c>.</para>
/// <para>TM-01: an optional <c>surface=team</c> (once, no other value; anything else is the same 404) marks the cell as opened from
/// the Team grid: the page is read-only for everyone (<c>data-read-only</c>, <c>data-surface="team"</c>), and its back link is the
/// Team page of the cell's desk (with the job type, view mode and period the Team page passed along, validated and re-written by the
/// server). It only narrows: the "Open in Overview" rule is unchanged.</para>
/// </summary>
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class NotesModel : PageModel
{
    private readonly IAnnotationFeature _feature;
    private readonly ICalendarScopeResolver _resolver;
    private readonly ICalendarAnnotationAuthorizer _authorizer;
    private readonly ICellLabelService _labels;

    public NotesModel(IAnnotationFeature feature, ICalendarScopeResolver resolver, ICalendarAnnotationAuthorizer authorizer,
        ICellLabelService labels)
    {
        _feature = feature;
        _resolver = resolver;
        _authorizer = authorizer;
        _labels = labels;
    }

    /// <summary>The cell this page is about (set by a successful GET only).</summary>
    public CellAnchor Anchor { get; private set; } = null!;

    public CellLabels Labels { get; private set; } = null!;

    /// <summary>The calendar is read-only for the viewer (a Team-visible desk, an inactive tab): a banner says so.</summary>
    public bool ReadOnly { get; private set; }

    /// <summary>"Open in Overview": only for an Overview scope that is not a Team projection (<c>canOpenSource</c>).</summary>
    public string? SourceHref { get; private set; }

    public string BackHref { get; private set; } = "/Calendar/Overview";

    public bool AddRequested { get; private set; }

    /// <summary>TM-01: opened from the Team grid (<c>surface=team</c>): read-only, and back goes to the Team page.</summary>
    public bool TeamSurface { get; private set; }

    /// <summary>The configuration <c>_CalendarModeAssets</c> needs to link the annotation scripts (the page is only reachable
    /// with the switch on, so it is always enabled here).</summary>
    public AnnotationConfig AssetsConfig { get; private set; } = null!;

    /// <summary>Wire spelling of the anchor kind (<c>header|person|slot|duty</c>).</summary>
    public string KindText => AnnotationWire.AnchorKindName(Anchor.Kind);

    public string DateText => Anchor.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The optional <c>data-*</c> attributes of the page root, each encoded; written only when they have a value
    /// (Razor would write <c>data-x=""</c> for a null).</summary>
    public IHtmlContent OptionalAttributes { get; private set; } = HtmlString.Empty;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await _feature.IsEnabledAsync())
            return NotFound();
        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            || userId <= 0)
            return NotFound();

        if (!TryParseAnchor(out var anchor))
            return NotFound();
        // "add" is optional, but when present it is exactly add=1 once: anything else is as malformed as a bad date.
        if (Request.Query.ContainsKey("add") && Query("add") != "1")
            return NotFound();
        // TM-01: "surface" is optional too; when present it is exactly surface=team once (the Team page's read-only surface).
        if (Request.Query.ContainsKey("surface") && Query("surface") != "team")
            return NotFound();

        var context = await _resolver.ResolveAsync(anchor.Calendar.ScopeKey, userId);
        if (!context.CanView)
            return NotFound();
        var permissions = await _authorizer.GetPermissionsAsync(context, userId);
        if (!permissions.CanRead(anchor))
            return NotFound();

        Anchor = anchor;
        Labels = await _labels.GetLabelsAsync(anchor, context);
        TeamSurface = Query("surface") == "team";
        // A Team surface has no write path: its notes are read-only even on the viewer's own desk (where the scope is writable
        // for them on their Overview). The panel's flags come from GET Cell with the same surface=team.
        ReadOnly = context.ReadOnlyReason is not null || TeamSurface;
        AddRequested = Request.Query.ContainsKey("add");
        BackHref = TeamSurface ? TeamBackHref(anchor) : anchor.Calendar.Kind switch
        {
            AnnotationCalendarKind.Shifts => "/Calendar/Shifts",
            AnnotationCalendarKind.Chores => "/Calendar/Chores",
            AnnotationCalendarKind.OnDuty => "/Calendar/OnCall",
            _ => "/Calendar/Overview"
        };
        if (anchor.Calendar.Kind == AnnotationCalendarKind.Overview && context.ReadOnlyReason != CalendarReadOnlyReason.TeamProjection)
            SourceHref = "/Calendar/Overview";
        AssetsConfig = new AnnotationConfig
        {
            ScopeKey = anchor.Calendar.ScopeKey,
            CalendarKey = anchor.Calendar.CalendarKey,
            TabId = anchor.Calendar.TabId,
            Enabled = true,
            UserId = userId
        };
        OptionalAttributes = BuildOptionalAttributes(anchor);
        return Page();
    }

    /// <summary>
    /// TM-01 (fix round 1, review M-3): back from a Team cell's notes goes to the Team page of the desk the cell belongs to, in the
    /// job type, view mode and period the viewer was looking at. The desk is the scope's (the calendar the resolver already let the
    /// viewer read); the optional <c>teamJobType</c>, <c>teamView</c> and <c>teamStart</c> are what the Team page passed along from its own
    /// address. They carry no authority (the Team page re-checks everything on arrival) and are cosmetic: each is parsed and written
    /// back by the server (a positive id, one of the four view modes, a <c>yyyy-MM-dd</c> date); a value that is not of that shape,
    /// or given twice, is dropped, never echoed and never an error.
    /// </summary>
    private string TeamBackHref(CellAnchor anchor)
    {
        var parts = new List<string>();
        if (anchor.Calendar.DeskCompanyId is int desk && desk > 0)
            parts.Add("SelectedCompanyId=" + desk.ToString(CultureInfo.InvariantCulture));
        if (int.TryParse(Query("teamJobType"), NumberStyles.None, CultureInfo.InvariantCulture, out var jobType) && jobType > 0)
            parts.Add("SelectedJobTypeId=" + jobType.ToString(CultureInfo.InvariantCulture));
        if (Query("teamView") is "week" or "next7" or "2weeks" or "month")
            parts.Add("ViewMode=" + Query("teamView"));
        if (DateOnly.TryParseExact(Query("teamStart"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
            parts.Add("Start=" + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return parts.Count == 0 ? "/Calendar/Team" : "/Calendar/Team?" + string.Join('&', parts);
    }

    private IHtmlContent BuildOptionalAttributes(CellAnchor anchor)
    {
        var builder = new HtmlContentBuilder();
        void Add(string name, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return;
            builder.AppendHtml(" " + name + "=\"").Append(value).AppendHtml("\"");
        }

        Add("data-add", AddRequested ? "1" : null);
        Add("data-read-only", ReadOnly ? "1" : null);
        Add("data-surface", TeamSurface ? "team" : null);
        Add("data-source-href", SourceHref);
        var calendar = anchor.Calendar;
        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
                Add("data-rt-type", "shifts");
                Add("data-rt-molecule", calendar.MoleculeId?.ToString(CultureInfo.InvariantCulture));
                Add("data-rt-jobtype", calendar.JobTypeId?.ToString(CultureInfo.InvariantCulture));
                break;
            case AnnotationCalendarKind.Chores:
                Add("data-rt-type", "chores");
                Add("data-rt-molecule", calendar.MoleculeId?.ToString(CultureInfo.InvariantCulture));
                break;
            case AnnotationCalendarKind.OnDuty:
                Add("data-rt-type", "oncall");
                Add("data-rt-area", calendar.AreaId?.ToString(CultureInfo.InvariantCulture));
                break;
            default:
                Add("data-rt-type", "overview");
                Add("data-rt-company", calendar.DeskCompanyId?.ToString(CultureInfo.InvariantCulture));
                break;
        }
        return builder;
    }

    /// <summary>A query value as given exactly once (a repeated parameter is not one value).</summary>
    private string? Query(string name)
    {
        var values = Request.Query[name];
        return values.Count == 1 ? values[0] : null;
    }

    /// <summary>The same strict parse as the annotation endpoints (<c>AnnotationEndpointModel.TryParseAnchor</c>): the scope
    /// spelling, the anchor kind and whether the calendar kind has it, the target's shape for that kind, the date as
    /// <c>yyyy-MM-dd</c>. Nothing here reads stored data.</summary>
    private bool TryParseAnchor(out CellAnchor anchor)
    {
        anchor = null!;
        if (!CalendarRef.TryParse(Query("scope"), out var calendar))
            return false;
        if (!AnnotationWire.TryParseAnchorKind(Query("kind"), out var kind) || !CalendarAnchorValidator.IsAnchorKindOf(calendar.Kind, kind))
            return false;
        if (!DateOnly.TryParseExact(Query("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;
        if (!int.TryParse(Query("target"), NumberStyles.None, CultureInfo.InvariantCulture, out var target))
            return false;
        var targetOk = kind switch
        {
            AnnotationAnchorKind.DateHeader => target == 0,
            AnnotationAnchorKind.DutySlot => target >= 0,
            _ => target > 0
        };
        if (!targetOk)
            return false;
        anchor = new CellAnchor(calendar, kind, date, target);
        return true;
    }
}
