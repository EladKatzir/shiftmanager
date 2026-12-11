using ShiftManager.Models.Annotations;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// UI-01: the mode part of the page configuration of 05 §9 (<c>AnnotationConfig { ScopeKey, CalendarKey, TabId, Enabled,
/// UserId, Mode, FreeTextModeAvailable, QuickEntryAvailable, CanAssign, LegacyChoreNoteMode, DraftSessionId? }</c>) — what
/// one calendar page tells the three-mode selector and Quick Entry about the caller. Built only while the switch is on
/// (<see cref="ICalendarModeConfigBuilder"/> answers null when it is off, and the page then renders exactly as before);
/// rendered by <c>Pages/Shared/_CalendarModeSelector.cshtml</c> as <c>data-*</c> attributes of
/// <c>#calendarModeSelector</c>.
/// <para>
/// Named apart from EVT-04's grid-level <c>ShiftManager.ViewComponents.AnnotationConfig</c> (identity and switch of the
/// grid root), which UI-02 extends with these fields; the two carry the same ScopeKey / CalendarKey / TabId for a page.
/// </para>
/// <para>
/// Availability here is the SERVER half. The client computes the <b>effective mode</b> from <see cref="Mode"/> and the
/// device (Quick Entry also needs a fine pointer) without ever rewriting the stored value.
/// </para>
/// </summary>
public sealed class CalendarModeConfig
{
    /// <summary>The key the Mode endpoint stores the mode under: the level's ScopeKey (a <c>:tab{id}</c> scope is stored
    /// under its calendar, PDR-13) or <c>team:{desk}</c>. Empty when the page names no storable calendar (On-Call "all
    /// areas", a calendar the resolver does not let the caller view): the mode then changes on this page only.</summary>
    public string ScopeKey { get; init; } = string.Empty;

    /// <summary>The calendar (<see cref="CalendarRef.CalendarKey"/>, or the Team key); empty with <see cref="ScopeKey"/>.</summary>
    public string CalendarKey { get; init; } = string.Empty;

    /// <summary>Shifts only: the tab the page shows; null = the calendar level ("All").</summary>
    public int? TabId { get; init; }

    /// <summary>The switch is on (a config exists only then).</summary>
    public bool Enabled { get; init; }

    /// <summary>The caller.</summary>
    public int UserId { get; init; }

    /// <summary>The STORED mode (FND-06), as the user left it — never rewritten to match availability.</summary>
    public CalendarInteractionMode Mode { get; init; }

    /// <summary>The caller has at least one writable Free Text anchor in this calendar (the FND-04 authorizer's rules).</summary>
    public bool FreeTextModeAvailable { get; init; }

    /// <summary>Today's Quick Entry toggle would render on this page (the client adds "a fine pointer is present").</summary>
    public bool QuickEntryAvailable { get; init; }

    /// <summary>Exactly today's <c>data-can-assign</c>: gates the <c>/</c> palette and "Create chore" in Quick Entry.</summary>
    public bool CanAssign { get; init; }

    /// <summary>The Chores B note box on a plain cell click (today's behaviour with the toggle present). False while the
    /// switch is on: Chores Regular click becomes Free Text / Add note (CH-01, UI-05).</summary>
    public bool LegacyChoreNoteMode { get; init; }

    /// <summary>The caller's own active draft of this calendar (PDR-05, UI-06); null otherwise.</summary>
    public int? DraftSessionId { get; init; }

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
}
