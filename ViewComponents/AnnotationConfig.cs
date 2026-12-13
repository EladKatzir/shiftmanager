using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;

namespace ShiftManager.ViewComponents;

/// <summary>
/// What a calendar page and its grid tell the annotation client about the calendar and the caller (05 §9, the ONE
/// configuration: EVT-04's identity and switch, UI-01's mode fields): which calendar level the grid shows, and — decided
/// by the grid component, never by a page — whether the annotation surface is on. The page names the level
/// (<see cref="ForShifts"/>, <see cref="ForChores"/>, <see cref="ForOnDuty"/>) or takes the richer config of
/// <see cref="ICalendarModeConfigBuilder"/> (same identity plus the mode fields); <see cref="Enabled"/> becomes true
/// for the GRID only in <see cref="ExcelCalendarTableViewComponent"/>, when the switch (<see cref="IAnnotationFeature"/>)
/// is on and a scope is named. Rendered into the grid root as <c>data-annotation-scope</c>,
/// <c>data-annotation-calendar</c>, <c>data-annotation-tab</c> and <c>data-annotations-enabled</c> — and only then: a
/// grid without an enabled config renders byte-identical to before; the mode fields feed
/// <c>_CalendarModeSelector</c> (<c>data-*</c> of <c>#calendarModeSelector</c>).
/// <para>
/// Mode availability is the SERVER half. The client computes the <b>effective mode</b> from <see cref="Mode"/> and the
/// device (Quick Entry also needs a fine pointer) without ever rewriting the stored value.
/// </para>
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

    /// <summary>The caller (UI-01; 0 when the page built the config without the mode builder).</summary>
    public int UserId { get; set; }

    /// <summary>The STORED mode (FND-06), as the user left it — never rewritten to match availability.</summary>
    public CalendarInteractionMode Mode { get; set; }

    /// <summary>The caller has at least one writable Free Text anchor in this calendar (the FND-04 authorizer's rules).</summary>
    public bool FreeTextModeAvailable { get; set; }

    /// <summary>Today's Quick Entry toggle would render on this page (the client adds "a fine pointer is present").</summary>
    public bool QuickEntryAvailable { get; set; }

    /// <summary>Exactly today's <c>data-can-assign</c>: gates the <c>/</c> palette and "Create chore" in Quick Entry.</summary>
    public bool CanAssign { get; set; }

    /// <summary>The Chores B note box on a plain cell click (today's behaviour with the toggle present). False while the
    /// switch is on: Chores Regular click becomes Free Text / Add note (CH-01, UI-05).</summary>
    public bool LegacyChoreNoteMode { get; set; }

    /// <summary>The caller's own active draft of this calendar (PDR-05, UI-06); null otherwise.</summary>
    public int? DraftSessionId { get; set; }

    /// <summary>The Team page (Regular and Quick Entry only).</summary>
    public bool IsTeam => CalendarModePreferenceService.IsTeamKey(CalendarKey);

    /// <summary>The mode checked on first paint (no flicker): the stored mode when the server offers it here, else
    /// Regular. The client narrows it further by device (a stored Quick Entry on a touch-only device → Regular).</summary>
    public CalendarInteractionMode InitialMode => Mode switch
    {
        CalendarInteractionMode.FreeText when FreeTextModeAvailable && !IsTeam => CalendarInteractionMode.FreeText,
        CalendarInteractionMode.QuickEntry when QuickEntryAvailable => CalendarInteractionMode.QuickEntry,
        _ => CalendarInteractionMode.Regular
    };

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

    /// <summary>
    /// TM-01: the configuration the Team page hands its GRID (the page's own <paramref name="modeConfig"/> keeps feeding the mode
    /// selector and the assets). A copy of the page's mode configuration whose scope is the Overview of the viewed desk
    /// (<c>overview:{desk}</c>: the projection the grid reads) while the calendar key stays <c>team:{desk}</c> — so the grid is
    /// <see cref="IsTeam"/> and read-only for every viewer, and the client keeps the Team mode key. The copy never carries a draft
    /// session: nothing is staged on Team. Null (the grid then renders as it does today) when the page has no mode configuration
    /// (the switch is off), when it is not the Team page's configuration, or when it names another desk than
    /// <paramref name="deskCompanyId"/>.
    /// </summary>
    public static AnnotationConfig? ForTeamGrid(AnnotationConfig? modeConfig, int? deskCompanyId)
    {
        if (modeConfig is null || deskCompanyId is not > 0)
            return null;
        if (!CalendarModePreferenceService.TryParseTeamKey(modeConfig.CalendarKey, out var keyDesk) || keyDesk != deskCompanyId.Value)
            return null;
        return new AnnotationConfig
        {
            ScopeKey = CalendarRef.Overview(deskCompanyId.Value).ScopeKey,
            CalendarKey = modeConfig.CalendarKey,
            TabId = null,
            Enabled = modeConfig.Enabled,
            UserId = modeConfig.UserId,
            Mode = modeConfig.Mode,
            FreeTextModeAvailable = modeConfig.FreeTextModeAvailable,
            QuickEntryAvailable = modeConfig.QuickEntryAvailable,
            CanAssign = modeConfig.CanAssign,
            LegacyChoreNoteMode = modeConfig.LegacyChoreNoteMode,
            DraftSessionId = null
        };
    }

    private static AnnotationConfig From(CalendarRef calendar) => new()
    {
        ScopeKey = calendar.ScopeKey,
        CalendarKey = calendar.CalendarKey,
        TabId = calendar.TabId
    };
}
