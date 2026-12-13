using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.ViewComponents;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// UI-02 / 05 §9: loads what a calendar grid draws as annotations, once per render. The grid component calls it with the
/// page's <see cref="AnnotationConfig"/>; the answer fills <see cref="ExcelCalendarTableViewModel.Annotations"/>.
/// </summary>
public interface ICalendarAnnotationGridBuilder
{
    /// <summary>
    /// The annotations of the level <paramref name="config"/> names for <paramref name="firstDay"/>–<paramref name="lastDay"/>,
    /// as <paramref name="userId"/> may see and write them; <c>null</c> when the config names no calendar or the caller
    /// may not view it (the grid then renders no annotation surface — the resolver's 404, never a 403). Exactly two
    /// annotation queries (<see cref="ICalendarAnnotationService.GetRangeAsync"/>), whatever the grid's size.
    /// </summary>
    /// <param name="config">The level (calendar identity) the grid shows.</param>
    /// <param name="userId">The viewer.</param>
    /// <param name="firstDay">First displayed day.</param>
    /// <param name="lastDay">Last displayed day.</param>
    /// <param name="rowIds">The ids of the grid's rows (<c>shift-12</c>, <c>user-5</c>, <c>dutytype-0</c>): what each row
    /// is as an anchor, and whether the caller may write it, is decided here, once.</param>
    Task<CalendarAnnotationGrid?> BuildAsync(AnnotationConfig config, int userId, DateOnly firstDay, DateOnly lastDay,
        IEnumerable<string> rowIds);
}

/// <inheritdoc cref="ICalendarAnnotationGridBuilder"/>
/// <remarks>
/// Order: scope → resolver (Project-bounded; not viewable → null) → the authorizer's permissions (once) → the range
/// read → the rows' anchors → the cells. Write flags are the authorizer's PURE members (no per-cell query): the rows of a
/// grid are the calendar's own slots and roster (FND-01 parity), so the anchor validator's roster and slot checks hold
/// by construction; the endpoints re-validate on every write. The date window of the validator applies per cell.
/// </remarks>
public sealed class CalendarAnnotationGridBuilder : ICalendarAnnotationGridBuilder
{
    private readonly ICalendarScopeResolver _resolver;
    private readonly ICalendarAnnotationAuthorizer _authorizer;
    private readonly ICalendarAnnotationService _annotations;
    private readonly TimeProvider _time;
    private readonly ITeamProjectionRoster? _teamRoster;
    private readonly AppDbContext? _db;

    public CalendarAnnotationGridBuilder(
        ICalendarScopeResolver resolver,
        ICalendarAnnotationAuthorizer authorizer,
        ICalendarAnnotationService annotations,
        TimeProvider time,
        ITeamProjectionRoster? teamRoster = null,
        AppDbContext? db = null)
    {
        _resolver = resolver;
        _authorizer = authorizer;
        _annotations = annotations;
        _time = time;
        _teamRoster = teamRoster;
        _db = db;
    }

    /// <inheritdoc/>
    public async Task<CalendarAnnotationGrid?> BuildAsync(AnnotationConfig config, int userId, DateOnly firstDay, DateOnly lastDay,
        IEnumerable<string> rowIds)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(rowIds);
        if (userId <= 0 || lastDay < firstDay || !CalendarRef.TryParse(config.ScopeKey, out var calendar))
            return null;

        var context = await _resolver.ResolveAsync(calendar.ScopeKey, userId);
        if (!context.CanView)
            return null;
        var permissions = await _authorizer.GetPermissionsAsync(context, userId);
        if (!permissions.CanView)
            return null;

        // OV-01 (+ SEC-1): an Overview grid's rows are people. Which of them are anchors is decided HERE, never taken from the
        // page: the desk's own Overview draws the people of the desk (its roster, inactive people included); a Team projection
        // draws only the people the Team page lists (the roster gate). Without both collaborators there is no Overview surface.
        IReadOnlySet<int>? overviewPeople = null;
        var rowIdList = rowIds as IReadOnlyCollection<string> ?? rowIds.ToList();
        if (calendar.Kind == AnnotationCalendarKind.Overview)
        {
            overviewPeople = await OverviewPeopleAsync(context, calendar, rowIdList);
            if (overviewPeople is null)
                return null;
        }

        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        // The validator's date window (the same constants and the same TimeProvider): the per-cell write flags use it below,
        // and the grid root carries it for the shared pencil (UI-02 fix round 2, N3).
        var window = new AnnotationWriteWindow(CalendarAnchorValidator.MinDate, today.AddYears(CalendarAnchorValidator.MaxYearsAhead));

        // What each row is as an anchor, and whether the caller writes it (decided once per row, not per cell).
        var rows = new Dictionary<string, AnnotationRowAnchor>(StringComparer.Ordinal);
        var shown = new HashSet<(AnnotationAnchorKind Kind, int TargetId)> { (AnnotationAnchorKind.DateHeader, 0) };
        foreach (var rowId in rowIdList)
        {
            if (rowId is null || !TryRowAnchor(calendar.Kind, rowId, out var kind, out var target))
                continue;
            if (overviewPeople is not null && !overviewPeople.Contains(target))
                continue;
            var anchor = new CellAnchor(calendar, kind, today, target);
            rows[rowId] = new AnnotationRowAnchor(kind, target, permissions.CanWriteFreeText(anchor, FactsFor(calendar, kind, target)));
            shown.Add((kind, target));
        }

        var headerWritable = permissions.CanWriteFreeText(
            new CellAnchor(calendar, AnnotationAnchorKind.DateHeader, today, 0), SubjectFacts.None);

        var range = await _annotations.GetRangeAsync(calendar, firstDay, lastDay);
        var culture = CultureInfo.CurrentUICulture;
        var cells = new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>();
        // UI-02 fix round 1 (I-1): what a Shifts chip LINKS to — a person's day (from a By Shift chip) or a shift slot (from a
        // By Person chip) — is not one of this grid's own rows (a Shifts page draws shift rows or person rows, never both),
        // so it has no layer; it only lights the chip's contextual indicator. The range read above already returns these
        // cells: keeping the annotated ones (own content on the viewed level, readable by the caller) costs no query and no markup.
        var linkedAnnotated = new HashSet<(AnnotationAnchorKind, DateOnly, int)>();
        var chipsLink = calendar.Kind == AnnotationCalendarKind.Shifts;
        foreach (var ((kind, date, target), summary) in range.Cells)
        {
            if (date < firstDay || date > lastDay)
                continue;
            var displayed = shown.Contains((kind, target));
            var linked = chipsLink && !displayed && (kind is AnnotationAnchorKind.PersonDay or AnnotationAnchorKind.ShiftSlot);
            if (!displayed && !linked)
                continue;
            var anchor = new CellAnchor(calendar, kind, date, target);
            if (!permissions.CanRead(anchor))
                continue;
            if (linked)
            {
                if (!string.IsNullOrEmpty(summary.FreeTextPreview) || summary.NoteCount > 0)
                    linkedAnnotated.Add((kind, date, target));
                continue;
            }
            var inWindow = date >= window.From && date <= window.To;
            var view = From(summary,
                canWrite: inWindow && permissions.CanWriteFreeText(anchor, FactsFor(calendar, kind, target)),
                canAddNote: inWindow && permissions.CanCreateNote(anchor),
                culture);
            if (view.HasAnything)
                cells[(kind, date, target)] = view;
        }

        // UI-02 fix round 2 (N1): a writer's date header is always drawn, so a header whose only content is a CLEARED Free Text
        // (no cell: nothing to show) still needs the stored version of that cleared row, exactly as GET Cell and
        // GET CellFragment answer it. It comes from the range read above (the viewed level's cleared rows): no query. Only for
        // a writer: a reader's header draws nothing.
        var headerClearedVersions = new Dictionary<DateOnly, int>();
        if (headerWritable && range.ClearedFreeTextVersions is { } clearedVersions)
        {
            foreach (var ((kind, date, target), version) in clearedVersions)
            {
                if (kind == AnnotationAnchorKind.DateHeader && target == 0 && date >= firstDay && date <= lastDay)
                    headerClearedVersions[date] = version;
            }
        }

        return new CalendarAnnotationGrid(cells, rows, headerWritable, linkedAnnotated, headerClearedVersions, window);
    }

    /// <summary>
    /// The view of one cell from the range read (also used by <c>GET CellFragment</c>, so the fragment and the grid are
    /// built by the same code). Inherited tab names are picked by <paramref name="culture"/> (Hebrew, else English), the
    /// other language when the preferred one is empty.
    /// </summary>
    public static CellAnnotationView From(CellAnnotationSummary summary, bool canWrite, bool canAddNote,
        CultureInfo culture, StagedFreeTextView? staged = null)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(culture);
        var hebrew = string.Equals(culture.TwoLetterISOLanguageName, "he", StringComparison.OrdinalIgnoreCase);
        return new CellAnnotationView
        {
            Preview = summary.FreeTextPreview,
            HasMore = summary.FreeTextHasMore,
            Version = summary.FreeTextVersion,
            NoteCount = summary.NoteCount,
            CanWrite = canWrite,
            CanAddNote = canAddNote,
            Staged = staged,
            Inherited = summary.Inherited
                .Select(i => new InheritedAnnotationView(i.Level, i.TabId, Pick(hebrew, i.TabNameHe, i.TabNameEn), i.Removed,
                    i.Preview, i.HasMore, i.NoteCount, i.TabColor))
                .ToList()
        };
    }

    /// <summary>A cell the range read has nothing for, as the view the partial draws (a writer's empty anchor, or a
    /// staged value on an otherwise empty cell). <paramref name="version"/> is the stored version of the level's CLEARED
    /// Free Text (<see cref="AnnotationRange.ClearedVersion"/>), 0 when the cell never had one.</summary>
    public static CellAnnotationView Blank(bool canWrite, bool canAddNote, StagedFreeTextView? staged = null, int version = 0) =>
        new() { CanWrite = canWrite, CanAddNote = canAddNote, Staged = staged, Version = version };

    private static string? Pick(bool hebrew, string? he, string? en) =>
        hebrew
            ? (string.IsNullOrWhiteSpace(he) ? en : he)
            : (string.IsNullOrWhiteSpace(en) ? he : en);

    /// <summary>The subject facts a displayed person row stands for: that user, on the roster (the displayed rows ARE the
    /// roster of the level); the home desk is not needed by the Shifts / Chores / On-Duty rules. On an Overview calendar
    /// the row was checked against the desk's roster (<see cref="OverviewPeopleAsync"/>), so the person's home desk IS the
    /// calendar's desk (D21 asks for it).</summary>
    private static SubjectFacts FactsFor(CalendarRef calendar, AnnotationAnchorKind kind, int target) =>
        kind != AnnotationAnchorKind.PersonDay
            ? SubjectFacts.None
            : new SubjectFacts(target, calendar.Kind == AnnotationCalendarKind.Overview ? calendar.DeskCompanyId : null, true);

    /// <summary>
    /// OV-01: the people of an Overview grid whose rows are anchors, among <paramref name="rowIds"/>; null = no surface.
    /// <list type="bullet">
    /// <item>The desk's own Overview: the desk's roster (<see cref="CalendarRosterQueries.UsersForOverview"/>, the anchor
    /// validator's own predicate: Standard accounts of the desk, active or not).</item>
    /// <item>SEC-1: a Team projection (decided by the resolver, asked through <see cref="ITeamProjectionRoster"/>): only the
    /// people the Team page lists. The predicate is the gate's, not a copy.</item>
    /// </list>
    /// Fail closed: without the gate or the context nothing is an anchor (a builder constructed without them never falls
    /// back to "every row").
    /// </summary>
    private async Task<IReadOnlySet<int>?> OverviewPeopleAsync(CalendarContext context, CalendarRef calendar,
        IReadOnlyCollection<string> rowIds)
    {
        if (_teamRoster is null || _db is null || calendar.DeskCompanyId is not int deskId)
            return null;
        if (_teamRoster.IsTeamProjection(context, calendar))
            return await _teamRoster.ListedPeopleAsync(context, calendar) ?? new HashSet<int>();

        var asked = new List<int>();
        foreach (var rowId in rowIds)
        {
            if (rowId is not null && TryId(rowId, "user-", out var id) && id > 0)
                asked.Add(id);
        }
        if (asked.Count == 0)
            return new HashSet<int>();
        // SECURITY-AUDITED: SAFE — IgnoreQueryFilters only lifts the tenant filter so the roster of the RESOLVED desk can be
        // read; the desk is the calendar the resolver already let this caller view, the predicate pins CompanyId to it, and
        // only ids are selected.
        var ids = await CalendarRosterQueries.UsersForOverview(_db.Users.IgnoreQueryFilters().AsNoTracking(), deskId)
            .Where(u => asked.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync();
        return ids.ToHashSet();
    }

    /// <summary>Row id → anchor, by calendar kind: Shifts By Shift <c>shift-{shiftTypeId}</c> (a ShiftSlot) and By Person
    /// <c>user-{userId}</c> (a PersonDay); Chores and Overview <c>user-{userId}</c>; On-Duty <c>dutytype-{typeValue}</c>.
    /// An Overview row is an anchor only for a person <see cref="OverviewPeopleAsync"/> returned. Team loads its annotations
    /// in its own task (TM-01).</summary>
    private static bool TryRowAnchor(AnnotationCalendarKind calendarKind, string rowId,
        out AnnotationAnchorKind kind, out int target)
    {
        kind = default;
        target = 0;
        switch (calendarKind)
        {
            case AnnotationCalendarKind.Shifts when TryId(rowId, "shift-", out target):
                kind = AnnotationAnchorKind.ShiftSlot;
                return target > 0;
            case AnnotationCalendarKind.Shifts or AnnotationCalendarKind.Chores or AnnotationCalendarKind.Overview
                when TryId(rowId, "user-", out target):
                kind = AnnotationAnchorKind.PersonDay;
                return target > 0;
            case AnnotationCalendarKind.OnDuty when TryId(rowId, "dutytype-", out target):
                kind = AnnotationAnchorKind.DutySlot;
                return target >= 0;
            default:
                return false;
        }
    }

    private static bool TryId(string rowId, string prefix, out int id)
    {
        id = 0;
        return rowId.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(rowId.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }
}
