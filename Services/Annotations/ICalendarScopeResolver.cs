using System.Diagnostics.CodeAnalysis;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// Turns a client ScopeKey into the calendar a caller may read (05 §3). Resolution order: parse → the Project bound
/// (the calendar's Project must be the Project of the caller's ACTIVE, switcher-aware desk — even for an Owner or a
/// Project-scoped grant: annotations stay Project-isolated, PDR-09/DEF-PRJ) → the per-kind viewability of the page
/// that renders the calendar. Anything that fails is <see cref="CalendarContext.CanView"/> = false and must surface as
/// 404: a caller cannot tell "does not exist" from "not yours".
/// <para>Viewing is not writing: a viewable context can still be read-only
/// (<see cref="CalendarContext.ReadOnlyReason"/>), and every write also runs <see cref="ICalendarAnchorValidator"/>
/// and the authorizer.</para>
/// </summary>
public interface ICalendarScopeResolver
{
    /// <summary>Resolves <paramref name="scopeKey"/> for <paramref name="userId"/>, whose request supplies the active
    /// desk (<see cref="ITenantResolver.GetCurrentTenantId"/>). Never throws for a malformed key.</summary>
    Task<CalendarContext> ResolveAsync(string scopeKey, int userId);
}

/// <summary>Why a viewable calendar level takes no writes.</summary>
public enum CalendarReadOnlyReason
{
    /// <summary>An Overview of a desk the caller can open on Team but which is not their active desk (PDR-04).</summary>
    TeamProjection = 1,

    /// <summary>A tab level of an inactive tab: its rows stay readable, writes are refused (PDR-12).</summary>
    InactiveTab = 2
}

/// <summary>The outcome of <see cref="ICalendarScopeResolver.ResolveAsync"/>. <see cref="Ref"/> and
/// <see cref="ProjectId"/> are set exactly when <see cref="CanView"/> is true.</summary>
public sealed class CalendarContext
{
    private static readonly CalendarContext NotFoundInstance = new(null, false, null, null);

    private CalendarContext(CalendarRef? calendar, bool canView, CalendarReadOnlyReason? readOnlyReason, int? projectId)
    {
        Ref = calendar;
        CanView = canView;
        ReadOnlyReason = readOnlyReason;
        ProjectId = projectId;
    }

    /// <summary>The resolved calendar level; null when not viewable.</summary>
    public CalendarRef? Ref { get; }

    /// <summary>True when the caller may read this calendar level.</summary>
    [MemberNotNullWhen(true, nameof(Ref))]
    public bool CanView { get; }

    /// <summary>Null = readable and writable (subject to anchor validation and the authorizer).</summary>
    public CalendarReadOnlyReason? ReadOnlyReason { get; }

    /// <summary>The calendar's Project (= the caller's active desk's Project); null when not viewable.</summary>
    public int? ProjectId { get; }

    /// <summary>Not viewable — malformed, nonexistent, another Project, or not offered to the caller (404).</summary>
    public static CalendarContext NotFound => NotFoundInstance;

    /// <summary>A viewable calendar level in <paramref name="projectId"/>.</summary>
    public static CalendarContext Viewable(CalendarRef calendar, int projectId,
        CalendarReadOnlyReason? readOnlyReason = null)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        return new CalendarContext(calendar, true, readOnlyReason, projectId);
    }
}
