using Microsoft.AspNetCore.Mvc;

namespace ShiftManager.ViewComponents;

public class ExcelCalendarTableViewModel
{
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string ViewMode { get; set; } = "week"; // week, 2weeks, month
    public bool IsReadOnly { get; set; }

    /// <summary>When true, calendar-editors may enter time-off (Vacation/DayAt/After) on people
    /// rows even on an otherwise read-only grid (e.g. Team). Independent of IsReadOnly, which stays
    /// the gate for shift-chip editing.</summary>
    public bool CanEnterTimeOff { get; set; }

    public string CalendarType { get; set; } = "shifts"; // shifts, chores, oncall, overview

    /// <summary>
    /// When true, each day cell that has a legacy overview note (<see cref="ExcelCalendarCell.Note"/>)
    /// also carries it as <c>data-legacy-overview-note</c>. Only /Calendar/Overview sets it: its note editor
    /// reads the stored text from that server-rendered attribute instead of from the cell's displayed text,
    /// which is clamped to two lines. Every other calendar (Team included) leaves it false, so their markup
    /// is unchanged.
    /// </summary>
    public bool RenderNoteAttribute { get; set; }

    /// <summary>
    /// EVT-04 / 05 §9: the calendar level this grid shows, for the annotation client. The page names the level; the grid
    /// component turns <see cref="AnnotationConfig.Enabled"/> on when the switch is on. Null (Overview, Team, On-Call
    /// without an area) or not enabled: the grid renders exactly as before the feature.
    /// </summary>
    public AnnotationConfig? AnnotationConfig { get; set; }

    /// <summary>
    /// UI-02 / 05 §9: the annotations this grid draws (Free Text previews, note counts, inherited levels, which rows the
    /// caller may write). Filled by <see cref="ExcelCalendarTableViewComponent"/> — two annotation queries per render —
    /// only when <see cref="AnnotationConfig"/> is enabled and the caller may view the level; a page may also set it
    /// (tests do). Null renders no annotation markup at all.
    /// </summary>
    public CalendarAnnotationGrid? Annotations { get; set; }

    /// <summary>
    /// LEG-03: the scope (<c>CalendarRef.ScopeKey</c>) a legacy person note (type B) is opened under, for the calendars
    /// whose grid carries no <see cref="AnnotationConfig"/> of its own: Overview and Team name the desk
    /// (<c>overview:{companyId}</c>). When the grid has an enabled <see cref="AnnotationConfig"/> its scope wins and this
    /// stays unused. Only a page or builder sets it; the grid component decides (switch on AND a scope) whether it takes effect.
    /// </summary>
    public string? LegacyNoteScopeKey { get; set; }

    /// <summary>
    /// LEG-03: decided ONCE per render by <see cref="ExcelCalendarTableViewComponent"/> — the switch is on and the grid has
    /// a scope to open legacy person notes under. True → the grid root carries <c>data-legacy-note-scope</c> and every
    /// text-entry chip / badge that knows its entry id carries <c>data-legacy-note="B"</c> + <c>data-legacy-id</c>. Not
    /// something a page sets: false renders exactly the markup of before the feature.
    /// </summary>
    public bool LegacyNotesEnabled { get; set; }

    public List<ExcelCalendarRow> Rows { get; set; } = new();
    public List<ExcelCalendarGroup>? Groups { get; set; }

    /// <summary>
    /// Plan 11 (A2, A.3.7): the colour key of this page, one entry per custom shift type that carries a colour and is drawn here
    /// (Shifts: the drawn types; My Desk and Team: the types of the period). The page's toolbar draws it through
    /// <c>_ShiftTypeLegend.cshtml</c>; the grid itself does not read it. Empty (the default) = no key, today's page.
    /// </summary>
    public List<ShiftTypeLegendEntry> TypeColorLegend { get; set; } = new();

    /// <summary>Active Draft Mode session id (Epic 4). When set, the grid renders the sandbox overlay and
    /// the remove (×) on shift chips stages a draft-clear instead of a live delete.</summary>
    public int? DraftSessionId { get; set; }

    /// <summary>
    /// Localization NameKeys of the grant(s) that would unlock editing this calendar. Populated only
    /// when <see cref="IsReadOnly"/> is true AND an obtainable grant exists (empty for genuinely
    /// view-only calendars such as Overview). Drives the read-only banner's "?" help button, which
    /// tells the user exactly which permission to request.
    /// </summary>
    public List<string> RequiredGrantNameKeys { get; set; } = new();

    /// <summary>
    /// What each row represents. PascalCase ("Shifts" | "Users" | "Duty" | "Chores")
    /// so it appends directly to the resx key "Calendar_RowMode_" + RowMode.
    /// Used by the sticky corner-cell mode token (spec §5.6).
    /// </summary>
    public string RowMode { get; set; } = "Shifts";

    /// <summary>
    /// Total row count INCLUDING the &lt;thead&gt; column-header row AND group-header rows.
    /// Per ARIA 1.2 §6.6.4, aria-rowcount represents the total &lt;tr&gt; count in the
    /// logical table; the column header is row 1, the first data row is row 2 (the
    /// aria-rowindex tracking in Task 13 starts at 2 inside &lt;tbody&gt; for that reason).
    /// Caller PageModels must set this as Rows.Count + (Groups?.Count ?? 0) + 1.
    /// </summary>
    public int TotalRows { get; set; }

    /// <summary>
    /// resx key for the mode label, computed from RowMode.
    /// Defaults to "Calendar_RowMode_Shifts" for unset instances (RowMode initializer = "Shifts").
    /// </summary>
    public string RowModeLabelKey => $"Calendar_RowMode_{RowMode}";

    /// <summary>Per-user reorder context key, e.g. "shifts:9:2:user". Null disables reordering for this render.</summary>
    public string? RowOrderContextKey { get; set; }

    /// <summary>
    /// F-A (D23): the FULL default order of every namespace the user can reorder - group id to row ids, "" = the category order (or the
    /// rows of a grid without groups) - set by a page whose view is narrower than its calendar (Just mine, a tab, a hidden shift type), so
    /// the first reorder with nothing stored keeps the hidden rows in their default slots. Null on a full view: nothing is written.
    /// </summary>
    public Dictionary<string, List<string>>? RowOrderDefaults { get; set; }

    /// <summary>
    /// Per-user column-width context key, e.g. "shifts:9:2:user". Null disables drag-to-resize for
    /// this render, and the table keeps `table-layout: auto` — which is why a calendar that has not
    /// opted in renders exactly as it did before the feature existed.
    /// Deliberately separate from <see cref="RowOrderContextKey"/> so resizing can be enabled one
    /// calendar at a time even though both features share the same context-key shapes.
    /// </summary>
    public string? ColumnWidthContextKey { get; set; }

    /// <summary>Saved widths for <see cref="ColumnWidthContextKey"/> as ColumnKey → px.
    /// Populated by the view component; empty when resizing is not enabled.</summary>
    public Dictionary<string, int> ColumnWidths { get; set; } = new();

    /// <summary>
    /// Day-scoped free-text notes (<see cref="ShiftManager.Models.CalendarDayNote"/>) keyed by date —
    /// MANY per day — rendered in the date-column headers with the author's name on hover. Scoped to
    /// the calendar (molecule + job type + tab) and view-independent, so they show in both shift-mode
    /// and user-mode. Populated only by calendars that support day notes (Shifts); empty elsewhere.
    /// </summary>
    public Dictionary<DateOnly, List<ShiftManager.Services.DayNoteView>> DayNotes { get; set; } = new();

    /// <summary>
    /// Whether the viewer may write day notes at all (WriteOverviewNotes OR any calendar-edit grant).
    /// Deliberately NOT <see cref="IsReadOnly"/>: that is <c>!CanEdit</c>, i.e. the assignment grant,
    /// so gating the note controls on it hid the delete × from the very people allowed to add notes.
    /// </summary>
    public bool CanWriteNote { get; set; }

    /// <summary>
    /// True when the viewer is on the synthetic "All" tab, which shows notes from every tab of this
    /// calendar — so each note needs a badge naming the tab it belongs to. On a real tab every note
    /// shown belongs to that tab, and a badge would be noise.
    /// </summary>
    public bool DayNotesScopeIsAllTab { get; set; }

    /// <summary>
    /// The viewer's own user id, needed to decide per note whether to render its delete ×: a note is
    /// deletable by its author, or by a holder of the assignment grant for this calendar.
    /// </summary>
    public int CurrentUserId { get; set; }

    /// <summary>
    /// Whether this viewer may delete a given day note — i.e. whether its × renders.
    ///
    /// <para><b>This MUST stay equivalent to DeleteDayNote's 403.</b> A × that 403s is a broken
    /// button; a hidden × where the server would allow is a lie about what the user can do. The rule
    /// is: you may delete a note you WROTE, or any note on a calendar you can assign shifts for.</para>
    ///
    /// <para><see cref="IsReadOnly"/> is <c>!CanEdit</c>, i.e. the scoped AssignShifts grant — the same
    /// question the endpoint asks. <see cref="CanWriteNote"/> gates note-writing at all and is the
    /// broader grant; gating the × on IsReadOnly alone hid it from the very people allowed to add
    /// notes, so they could create a note they had no way to remove.</para>
    ///
    /// <para>Lives here rather than inline in the .cshtml so it can be unit-tested across every
    /// persona — a rule embedded in a Razor expression can only be checked by eye.</para>
    /// </summary>
    /// <param name="noteAuthorId">The note's author, or null once that user has been deleted. A null
    /// author satisfies nobody's ownership claim, so an orphaned note is removable only by an
    /// assigner — which is the intended outcome.</param>
    public static bool CanDeleteDayNote(bool canWriteNote, bool isReadOnly, int currentUserId, int? noteAuthorId)
        => canWriteNote && (noteAuthorId == currentUserId || !isReadOnly);

    /// <summary>Instance convenience over <see cref="CanDeleteDayNote(bool, bool, int, int?)"/>.</summary>
    public bool CanDeleteDayNote(ShiftManager.Services.DayNoteView note)
        => CanDeleteDayNote(CanWriteNote, IsReadOnly, CurrentUserId, note?.CreatedByUserId);
}

public class ExcelCalendarRow
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string? Icon { get; set; }  // Lucide icon name (e.g. "shield", "star"). Rendered via <icon> tag helper when set.
    public string? SubLabel { get; set; }  // Secondary info line (rotation group, emergency tier)
    /// <summary>The qualification chip next to a By User row's name (first qualification, "+" when there are more, the full list as its tooltip); null = no chip. Set by the By User row builders only.</summary>
    public ShiftManager.Services.QualificationChip? Qualification { get; set; }
    public string? Color { get; set; }

    /// <summary>
    /// Plan 11 (A2): the solid fill of this By Shift row's name cell, set ONLY for a custom shift type that carries a colour
    /// (<c>ShiftTypeColors.CustomColor</c>, an upper-case strict <c>#RRGGBB</c>); null on every other row, whatever <see cref="Color"/> holds.
    /// The row partial marks the row (<c>data-type-colored</c>) and writes <c>--row-color</c> / <c>--row-text</c> only when this AND
    /// <see cref="TypeText"/> are strict colours, so an uncoloured row renders byte for byte as before.
    /// </summary>
    public string? TypeColor { get; set; }

    /// <summary>Plan 11 (A2): the text colour on <see cref="TypeColor"/> (<c>#000000</c> or <c>#FFFFFF</c>, <c>ShiftTypeColors.TextOn</c>).</summary>
    public string? TypeText { get; set; }
    public string? GroupId { get; set; }
    public string? CompanyName { get; set; }
    public double? WeeklyHours { get; set; }
    /// <summary>Count of real (non-home/non-offline) shifts assigned to this row's user within the
    /// visible date range (#8). Drives the by-user week-view "Total" column; WeeklyHours is retained
    /// but no longer rendered there.</summary>
    public int? ShiftCount { get; set; }
    public Dictionary<DateOnly, ExcelCalendarCell> Cells { get; set; } = new();

    /// <summary>
    /// SH-01 (PDR-10): a Shifts By Shift row whose shift type another Shifts calendar draws too (no job type on a job-typed
    /// calendar, or an area-wide type). Annotations on it are separate per calendar and per tab. Set by the Shifts page
    /// only; rendered as <c>data-annot-shared</c> on the row ONLY when the row is an annotation anchor (the switch is on
    /// and annotations are loaded) — the Free Text editor then names the level "this calendar" / "this tab". False, or the
    /// switch off: not one byte.
    /// </summary>
    public bool SharedAcrossCalendars { get; set; }
}

public class ExcelCalendarGroup
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsCollapsed { get; set; }
    public int SortOrder { get; set; }
    public string? Color { get; set; }
    public int MemberCount { get; set; }
}

public class ExcelCalendarCell
{
    public List<ExcelCalendarAssignment> Assignments { get; set; } = new();
    public ExcelCalendarOverlay? Overlay { get; set; }
    public string? Note { get; set; }

    /// <summary>
    /// LEG-02: the id of the legacy overview note ("C") behind <see cref="Note"/>. Set by a page builder ONLY with the annotation
    /// switch on; the row partial then marks the note's text as a legacy note so a click opens its details. 0 (the default) = the
    /// note has no id here: it stays plain text. Never rendered with the switch off.
    /// </summary>
    public int NoteId { get; set; }
    public int? Capacity { get; set; }
    public int? DefaultCapacity { get; set; }
}

public class ExcelCalendarAssignment
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? SubLabel { get; set; }  // Note or annotation for this assignment
    public string? Role { get; set; }
    public bool IsTrainee { get; set; }
    public bool IsTraineeShift { get; set; }  // Shikma: trainee takes shift directly
    public int? UserId { get; set; }
    public int? TraineeUserId { get; set; }
    public string? TraineeName { get; set; }
    /// <summary>Owning shift type — set ONLY for real shift assignments (not text/chore/overlay chips).
    /// Drives Draft Mode removal (× → stage-clear by shiftType+date+user) and is null elsewhere.</summary>
    public int? ShiftTypeId { get; set; }

    /// <summary>
    /// Plan 11 (A2): the solid fill of this chip, set ONLY for a shift of a custom type that carries a colour (an upper-case strict
    /// <c>#RRGGBB</c>); null on every other chip. The row partial adds <c>chip-type-colored</c> and the <c>--type-fill</c> /
    /// <c>--type-text</c> pair only when this AND <see cref="TypeText"/> are strict colours and the chip is neither a HOME chip nor a
    /// commitment; <see cref="Role"/> is untouched (By Person still draws its 3px edge from it).
    /// </summary>
    public string? TypeFill { get; set; }

    /// <summary>Plan 11 (A2): the text colour on <see cref="TypeFill"/> (<c>#000000</c> or <c>#FFFFFF</c>).</summary>
    public string? TypeText { get; set; }

    /// <summary>Chores Draft Mode (Spec C): the staged chore descriptor's stable key. Set ONLY on chore chips
    /// while a chores draft is active; the × then stages a draft-clear by (user, date, descriptorKey) since a
    /// staged chore has no <c>Chore.Id</c>. Null on live/non-draft chips.</summary>
    public string? DraftChoreKey { get; set; }

    /// <summary>
    /// EVT-04: what this chip IS, set by a page builder only where it knows — <c>"shift"</c> (a live shift assignment),
    /// <c>"chore"</c> (a live chore) or <c>"duty"</c> (a live on-duty assignment) — see
    /// <see cref="ShiftManager.Services.Annotations.AssignmentDetailsTypes"/>. A read-only context badge (EVT-02: a chore
    /// or duty on Shifts By Person; a shift commitment, a HOME row or a duty on Chores) carries its kind but has no
    /// <see cref="Id"/>: the details are then resolved by (type, person, day). Null on every other chip: notes, "busy
    /// elsewhere" ghosts and staged draft chips. Rendered as <c>data-details-type</c> (and <c>data-details-id</c> when
    /// <see cref="Id"/> is positive) ONLY with the annotation switch on; the chip body then opens its read-only details.
    /// </summary>
    public string? DetailsType { get; set; }
    public string? AssignmentTooltip { get; set; }  // e.g. "Assigned by X on Y" — set by oncall calendar

    /// <summary>
    /// LEG-02: for the By Person chip of a legacy overview note ("C", <c>Role == "overview-note"</c>): the id of the note it shows
    /// (its <see cref="Id"/> stays 0, so the chip is never removable). Set by a page builder that knows it; the row partial then
    /// marks the chip as a legacy note (switch on only) so a click opens the note's details. 0 = plain read-only chip.
    /// </summary>
    public int OverviewNoteId { get; set; }

    // HOME unification (Task 22) — let the renderer compose chips with source-icon prefix.
    // IsHome is true for ShiftType.IsHome assignments; the chip then renders source/house icons + time range.
    public bool IsHome { get; set; }
    public string? ShiftStart { get; set; }  // pre-formatted "HH:mm" for chip time label
    public string? ShiftEnd { get; set; }    // pre-formatted "HH:mm" for chip time label
    // Tab (לשונית) ghosting: true when this shift belongs to a DIFFERENT tab than the one being viewed.
    // Rendered greyed + non-interactive ("busy elsewhere") in by-user mode so the tab reads as a separate
    // calendar while the person's cross-tab commitments stay visible (and conflict/hours still count them).
    public bool IsBusyElsewhere { get; set; }

    /// <summary>True for a read-only "this person is already committed to X" chip (e.g. a shift shown on the
    /// Chores calendar). Rendered with the .chip-commitment style; never removable from the grid.</summary>
    public bool IsCommitment { get; set; }

    /// <summary>For note (text-entry) chips on calendars that compute it: whether THIS viewer may delete the
    /// note — kept equal to DeleteTextEntry's rules, including its note-permission gate (the viewer needs note
    /// permission, then must own the row, have authored the note, or be an assigner for the row user's
    /// company). On-call duty chips (P0-07): whether THIS viewer may remove that person's duty under the
    /// per-target rule (IOnDutyService.CanManageDutyForUserAsync). Null = use the grid's legacy "!IsReadOnly" rule.</summary>
    public bool? IsRemovableByViewer { get; set; }

    // Source-of-truth for HOME chip's source icon (Task 22):
    //   null → rotation HOME (icon = repeat)
    //   set + Type=Vacation (0) → vacation HOME (icon = plane)
    //   set + Type=After    (1) → after HOME    (icon = sunrise)
    public int? SourceTimeOffRequestId { get; set; }
    public int? SourceTimeOffRequestType { get; set; }  // (int?)TimeOffType — 0=Vacation, 1=After
}

public class ExcelCalendarOverlay
{
    public bool HasVacation { get; set; }
    // "Day at [X]" time-off label (TimeOffType.DayAt). Non-null → render as a "יום {Label}" badge
    // instead of the vacation palm-tree. (Issue: day-X rendered as vacation symbol)
    public string? DayAtLabel { get; set; }
    public bool HasChore { get; set; }
    public bool HasOnDuty { get; set; }
    public bool HasTextEntry { get; set; }
    public bool HasOverviewNote { get; set; }
    public string? OverviewNoteText { get; set; }

    /// <summary>
    /// LEG-02: the legacy overview notes ("C") behind <see cref="OverviewNoteText"/> one by one, in the SAME order as its lines:
    /// <c>OverviewNoteTexts[i]</c> is the text of the note <c>OverviewNoteIds[i]</c>. A By Shift or On-Call cell can hold the notes
    /// of several people; with the annotation switch on and every id known the row partial draws one 📋 badge per note (each opens
    /// its own details), with the switch off it draws the single aggregated badge it always drew. Empty (or of another length than
    /// the texts) = the aggregated badge, plain.
    /// </summary>
    public List<string> OverviewNoteTexts { get; set; } = new();

    /// <summary>LEG-02: the ids of the notes behind <see cref="OverviewNoteTexts"/> (parallel; a non-positive id = no details).</summary>
    public List<int> OverviewNoteIds { get; set; } = new();

    /// <summary>LEG-02 (R126b): the scope a badge's note opens under when it is not the grid's own (On-Call "all areas"); parallel to
    /// <see cref="OverviewNoteTexts"/>, null entry or empty list = the grid's scope.</summary>
    public List<string?> OverviewNoteScopeKeys { get; set; } = new();
    public List<string> OtherItems { get; set; } = new();
    public List<string> TextEntryTexts { get; set; } = new();

    /// <summary>
    /// LEG-03: the ids of the entries behind <see cref="TextEntryTexts"/>, in the SAME order (<c>TextEntryIds[i]</c> is the
    /// <c>CalendarTextEntry</c> that <c>TextEntryTexts[i]</c> shows). A page builder that knows the ids fills it; with the
    /// annotation switch on, a badge whose id is known opens the legacy note's details. Empty (or shorter than the texts)
    /// = those badges stay plain text. Never rendered while the switch is off.
    /// </summary>
    public List<int> TextEntryIds { get; set; } = new();

    /// <summary>
    /// LEG-03 (R126b): the scope a badge's note opens under when it is NOT the grid's own — On-Call "all areas" names no
    /// calendar, so each holder's note opens under the holder's own area (<c>onduty:{area}</c>). Parallel to
    /// <see cref="TextEntryTexts"/>; a null entry (or an empty list) = the grid's scope.
    /// </summary>
    public List<string?> TextEntryScopeKeys { get; set; } = new();
}

/// <summary>
/// F-A (D23): the DEFAULT order of every namespace a grid lets the user reorder, computed from the rows and groups of the FULL view - the
/// order the grid draws with nothing saved. A page whose view is narrower than its calendar (Just mine, a tab, a hidden shift type)
/// publishes it on the grid (<see cref="ExcelCalendarTableViewModel.RowOrderDefaults"/>); the first reorder from that view sends it back with
/// the save, and the service seeds the merge with it while nothing is stored, so the rows the view hides keep their default slots.
/// </summary>
public static class CalendarRowOrderDefaults
{
    /// <summary>
    /// Namespace to ids: "" = the group ids in the order the grid draws them (SortOrder, as Default.cshtml sorts them) - or, for a grid with
    /// no groups, the row ids; a group id = that group's row ids in the list's order. An empty namespace is left out.
    /// </summary>
    public static Dictionary<string, List<string>> From(IReadOnlyList<ExcelCalendarRow> rows, IReadOnlyList<ExcelCalendarGroup>? groups)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (groups is { Count: > 0 })
        {
            var ordered = groups.OrderBy(g => g.SortOrder).ToList(); // stable, like the view's OrderBy(g => g.SortOrder)
            result[""] = ordered.Select(g => g.Id).ToList();
            foreach (var group in ordered)
            {
                var ids = rows.Where(r => (r.GroupId ?? "") == group.Id).Select(r => r.Id).ToList();
                if (ids.Count > 0)
                    result[group.Id] = ids;
            }
        }
        else if (rows.Count > 0)
        {
            result[""] = rows.Select(r => r.Id).ToList();
        }
        return result;
    }

    /// <summary>
    /// The full default order of the calendar (<paramref name="allRows"/>/<paramref name="allGroups"/>) when the view that is shown
    /// (<paramref name="shownRows"/>/<paramref name="shownGroups"/>) leaves any of its rows or groups out; null when the view shows
    /// everything, so a full view writes nothing extra.
    /// </summary>
    public static Dictionary<string, List<string>>? WhenPartial(
        IReadOnlyList<ExcelCalendarRow> allRows, IReadOnlyList<ExcelCalendarGroup>? allGroups,
        IReadOnlyList<ExcelCalendarRow> shownRows, IReadOnlyList<ExcelCalendarGroup>? shownGroups)
    {
        var full = From(allRows, allGroups);
        var shown = From(shownRows, shownGroups);
        foreach (var (key, fullIds) in full)
        {
            if (!shown.TryGetValue(key, out var shownIds))
                return full;
            var present = new HashSet<string>(shownIds, StringComparer.Ordinal);
            if (fullIds.Any(id => !present.Contains(id)))
                return full;
        }
        return null;
    }
}

public static class CalendarOrderApplier
{
    /// <summary>In-place stable reorder of groups (by "" namespace) and rows (by their group namespace).
    /// Positioned items first in saved SortOrder; un-positioned keep default order after them.</summary>
    public static void Apply(
        List<ExcelCalendarRow> rows,
        List<ExcelCalendarGroup>? groups,
        Dictionary<(string GroupId, string RowId), int> order)
    {
        if (order.Count == 0) return;

        if (groups != null && groups.Count > 0)
        {
            var idx = 0;
            var ordered = groups
                .Select(g => new { g, i = idx++ })
                .OrderBy(x => order.TryGetValue(("", x.g.Id), out var so) ? 0 : 1)
                .ThenBy(x => order.TryGetValue(("", x.g.Id), out var so) ? so : x.g.SortOrder)
                .Select(x => x.g)
                .ToList();
            // Default.cshtml renders groups via `Model.Groups.OrderBy(g => g.SortOrder)`, so reordering
            // the list alone is ignored — we must REWRITE SortOrder to the computed position. (Reassigning
            // for every group keeps the relative order stable for un-positioned groups too.)
            for (var k = 0; k < ordered.Count; k++) ordered[k].SortOrder = k;
            groups.Clear();
            groups.AddRange(ordered);
        }

        var ri = 0;
        var orderedRows = rows
            .Select(r => new { r, i = ri++ })
            .OrderBy(x => order.TryGetValue((x.r.GroupId ?? "", x.r.Id), out _) ? 0 : 1)
            .ThenBy(x => order.TryGetValue((x.r.GroupId ?? "", x.r.Id), out var so) ? so : x.i)
            .Select(x => x.r)
            .ToList();
        // NOTE: Default.cshtml filters rows by group, so cross-group relative order is irrelevant;
        // within each group the stable sort above yields positioned-then-default. Group BLOCK order
        // is driven by `groups` above.
        rows.Clear();
        rows.AddRange(orderedRows);
    }
}

public class ExcelCalendarTableViewComponent : ViewComponent
{
    private readonly ShiftManager.Services.ICalendarRowOrderService _rowOrder;
    private readonly ShiftManager.Services.ICalendarColumnWidthService _columnWidths;
    private readonly ShiftManager.Services.Annotations.IAnnotationFeature _annotationFeature;
    private readonly ShiftManager.Services.Annotations.ICalendarAnnotationGridBuilder? _annotationGrid;
    private readonly ShiftManager.Services.IGrantService? _grantService;
    private readonly ShiftManager.Services.ICalendarTextEntryService? _textEntryService;
    private readonly ShiftManager.Data.AppDbContext? _db;

    /// <param name="rowOrder">Per-user row order.</param>
    /// <param name="columnWidths">Per-user column widths.</param>
    /// <param name="annotationFeature">The annotation switch (FF_CALENDAR_ANNOTATIONS).</param>
    /// <param name="annotationGrid">UI-02: loads the grid's annotations (always injected in the app; optional so the
    /// EVT-04 constructions that predate it stay valid — without it the grid draws no previews or markers).</param>
    /// <param name="grantService">LEG-03: the viewer's grants, for the removability of person notes (always injected in the
    /// app; optional like <paramref name="annotationGrid"/> — without the three the grid computes no verdict).</param>
    /// <param name="textEntryService">LEG-03: the authors of the person notes the grid draws.</param>
    /// <param name="db">LEG-03: the desks of the people the notes are about.</param>
    public ExcelCalendarTableViewComponent(
        ShiftManager.Services.ICalendarRowOrderService rowOrder,
        ShiftManager.Services.ICalendarColumnWidthService columnWidths,
        ShiftManager.Services.Annotations.IAnnotationFeature annotationFeature,
        ShiftManager.Services.Annotations.ICalendarAnnotationGridBuilder? annotationGrid = null,
        ShiftManager.Services.IGrantService? grantService = null,
        ShiftManager.Services.ICalendarTextEntryService? textEntryService = null,
        ShiftManager.Data.AppDbContext? db = null)
    {
        _rowOrder = rowOrder;
        _columnWidths = columnWidths;
        _annotationFeature = annotationFeature;
        _annotationGrid = annotationGrid;
        _grantService = grantService;
        _textEntryService = textEntryService;
        _db = db;
    }

    public async Task<IViewComponentResult> InvokeAsync(ExcelCalendarTableViewModel model)
    {
        var idClaim = UserClaimsPrincipal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var hasUserId = int.TryParse(idClaim, out var userId);

        if (!string.IsNullOrEmpty(model.RowOrderContextKey) && hasUserId)
        {
            var map = await _rowOrder.GetOrderMapAsync(userId, model.RowOrderContextKey);
            CalendarOrderApplier.Apply(model.Rows, model.Groups, map);
        }

        if (!string.IsNullOrEmpty(model.ColumnWidthContextKey) && hasUserId)
        {
            model.ColumnWidths = await _columnWidths.GetWidthMapAsync(userId, model.ColumnWidthContextKey);
        }

        // EVT-04: decided ONCE per render, here, for the grid root and every chip below it. The page only names the
        // level; the switch (and a named scope) turns it on. Off: nothing about annotations reaches the markup.
        if (model.AnnotationConfig is { } annotations)
        {
            annotations.Enabled = !string.IsNullOrEmpty(annotations.ScopeKey)
                && !string.IsNullOrEmpty(annotations.CalendarKey)
                && await _annotationFeature.IsEnabledAsync();

            // UI-02: load the previews, counts and write rights ONCE for the whole grid (two annotation queries). A
            // calendar the caller may not view comes back null: the surface is switched off for this render, so a grid
            // never leaks the existence of a level the resolver would 404.
            if (annotations.Enabled && model.Annotations is null && _annotationGrid is not null && hasUserId)
            {
                model.Annotations = await _annotationGrid.BuildAsync(annotations, userId, model.StartDate, model.EndDate,
                    model.Rows.Select(r => r.Id));
                if (model.Annotations is null)
                    annotations.Enabled = false;
            }
        }

        // LEG-03 (D13, D40; AC 20): person notes (type B) open their details — decided ONCE per render, here, like the
        // annotation config above. The switch must be on AND the grid must have a scope to open them under: the enabled
        // annotation config's scope when the page has one (so a grid the caller may not view stays plain), else the one
        // the page or its builder named (Overview and Team have no config of their own yet). The page can name the scope
        // and set nothing else: the flag is the component's, so a page cannot turn the surface on with the switch off.
        var switchOn = await _annotationFeature.IsEnabledAsync();
        string? legacyScope = null;
        if (switchOn)
        {
            // An annotation config that the component could enable names its own scope and wins over the page's key. One it could
            // not enable (On-Call "all areas": no calendar to annotate, an empty scope) leaves the page's own key standing, so
            // the notes there open under the scope each badge carries (R126b); a page that names none keeps them plain.
            legacyScope = model.AnnotationConfig is { Enabled: true } config
                ? config.ScopeKey
                : model.LegacyNoteScopeKey;
        }
        model.LegacyNotesEnabled = !string.IsNullOrEmpty(legacyScope);
        if (model.LegacyNotesEnabled)
            model.LegacyNoteScopeKey = legacyScope;

        // With the switch on, a note chip no page has judged yet (the Shifts By Person grid; Chores computes its own) gets
        // the viewer's verdict from the shared rule, so the × is drawn exactly when DeleteTextEntry would allow it. With
        // the switch off the page's legacy rule stands, byte for byte.
        if (switchOn && hasUserId)
            await ApplyPersonNoteRemovabilityAsync(model, userId);

        return View(model);
    }

    /// <summary>
    /// LEG-03: sets <see cref="ExcelCalendarAssignment.IsRemovableByViewer"/> on the note chips of a person's row that
    /// carry no verdict yet, from <see cref="LegacyTextEntryRemovability"/> (the one copy of DeleteTextEntry's rule). A
    /// chip that already has a verdict (Chores) is left alone, and so is everything that is not a saved note chip.
    /// </summary>
    private async Task ApplyPersonNoteRemovabilityAsync(ExcelCalendarTableViewModel model, int viewerId)
    {
        if (_grantService is null || _textEntryService is null)
            return;

        var chips = model.Rows
            .SelectMany(r => r.Cells.Values
                .SelectMany(c => c.Assignments)
                .Where(a => a.Role == "text-entry" && a.Id > 0 && !a.IsRemovableByViewer.HasValue)
                .Select(a => (Row: r, Chip: a)))
            .ToList();
        if (chips.Count == 0)
            return;

        var facts = chips.Select(c => new ShiftManager.Services.LegacyTextEntryFact(c.Chip.Id, PersonOfRow(c.Row.Id))).ToList();
        var companies = _db is null
            ? new Dictionary<int, int>()
            : await ShiftManager.Services.LegacyTextEntryRemovability.LoadRowCompaniesAsync(
                _db, facts.Where(f => f.RowUserId.HasValue).Select(f => f.RowUserId!.Value));

        var verdicts = await ShiftManager.Services.LegacyTextEntryRemovability.ComputeAsync(
            _grantService, _textEntryService, viewerId, facts, companies);
        for (var i = 0; i < chips.Count; i++)
            chips[i].Chip.IsRemovableByViewer = verdicts[i];
    }

    /// <summary>The user of a By Person / Chores row id ("user-42"); null for any other row.</summary>
    private static int? PersonOfRow(string? rowId) =>
        rowId is not null && rowId.StartsWith("user-", StringComparison.Ordinal)
        && int.TryParse(rowId.AsSpan("user-".Length), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : null;
}
