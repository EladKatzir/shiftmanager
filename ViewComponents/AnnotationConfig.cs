using ShiftManager.Services.Annotations;

namespace ShiftManager.ViewComponents;

/// <summary>
/// What a calendar grid tells the annotation client about itself (05 §9): which calendar level it shows, and — decided
/// by the grid component, never by a page — whether the annotation surface is on. The page names the level
/// (<see cref="ForShifts"/>, <see cref="ForChores"/>, <see cref="ForOnDuty"/>); <see cref="Enabled"/> becomes true only
/// in <see cref="ExcelCalendarTableViewComponent"/>, when the switch (<see cref="IAnnotationFeature"/>) is on and a
/// scope is named. Rendered into the grid root as <c>data-annotation-scope</c>, <c>data-annotation-calendar</c>,
/// <c>data-annotation-tab</c> and <c>data-annotations-enabled</c> — and only then: a grid without an enabled config
/// renders byte-identical to before.
/// <para>Later tasks (UI-02) add the mode and permission fields of 05 §9 here; EVT-04 needs the identity and the
/// switch only.</para>
/// </summary>
public sealed class AnnotationConfig
{
    /// <summary>The level's ScopeKey (<see cref="CalendarRef.ScopeKey"/>): "shifts:1:2:tab3", "chores:1", "onduty:4".</summary>
    public string ScopeKey { get; set; } = string.Empty;

    /// <summary>The calendar's key without its tab (<see cref="CalendarRef.CalendarKey"/>).</summary>
    public string CalendarKey { get; set; } = string.Empty;

    /// <summary>Shifts only: the tab the grid shows; null = the calendar level ("All").</summary>
    public int? TabId { get; set; }

    /// <summary>The switch is on for this render. Set by the grid component, not by pages.</summary>
    public bool Enabled { get; set; }

    /// <summary>A Shifts level. Null when an id is not a positive id (no such calendar can be named).</summary>
    public static AnnotationConfig? ForShifts(int moleculeId, int? jobTypeId, int? tabId) =>
        moleculeId > 0 && jobTypeId is null or > 0 && tabId is null or > 0
            ? From(CalendarRef.Shifts(moleculeId, jobTypeId, tabId))
            : null;

    /// <summary>A Chores calendar. Null when the molecule id is not positive.</summary>
    public static AnnotationConfig? ForChores(int moleculeId) =>
        moleculeId > 0 ? From(CalendarRef.Chores(moleculeId)) : null;

    /// <summary>An On-Duty calendar. Null without an area ("all areas" has no annotation calendar).</summary>
    public static AnnotationConfig? ForOnDuty(int? areaId) =>
        areaId is > 0 ? From(CalendarRef.OnDuty(areaId.Value)) : null;

    private static AnnotationConfig From(CalendarRef calendar) => new()
    {
        ScopeKey = calendar.ScopeKey,
        CalendarKey = calendar.CalendarKey,
        TabId = calendar.TabId
    };
}
