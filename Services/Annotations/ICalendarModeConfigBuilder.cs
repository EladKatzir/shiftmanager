using System.Security.Claims;
using ShiftManager.ViewComponents;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// UI-01: builds the <see cref="AnnotationConfig"/> a calendar page renders into its three-mode selector. Every method
/// answers <b>null while the switch is off</b> (<see cref="IAnnotationFeature"/>) or when the principal carries no usable
/// user id — the page then keeps today's Quick Entry toggle, byte for byte.
/// <para>
/// Inputs the page already computed for today's toggle are passed through unchanged, so Quick Entry behaves exactly as
/// before: <c>quickEntryToggleRendered</c> is the toggle's own <c>@if</c> (CanWriteNote on Shifts / Chores / On-Call,
/// CanEnterTimeOff on Overview / Team) and <c>canAssign</c> its <c>data-can-assign</c> (CanEdit; always false on Overview
/// and Team). Free Text availability is NOT a page boolean: it comes from <see cref="ICalendarScopeResolver"/> and
/// <see cref="ICalendarAnnotationAuthorizer"/> (one rule set with the endpoints). The stored mode comes from
/// <see cref="ICalendarModePreferenceService"/> (FND-06, R105).
/// </para>
/// </summary>
public interface ICalendarModeConfigBuilder
{
    /// <summary>A Shifts level: <c>shifts:{m}:{jt|tech}[:tab{id}]</c>. <paramref name="jobTypeId"/> null ⇔ a Tech
    /// molecule (the resolver enforces the two-sided rule); <paramref name="tabId"/> null = "All".</summary>
    Task<AnnotationConfig?> ForShiftsAsync(ClaimsPrincipal user, int? moleculeId, int? jobTypeId, int? tabId,
        bool quickEntryToggleRendered, bool canAssign, int? activeDraftId);

    /// <summary>A Chores calendar: <c>chores:{m}</c>. Quick Entry only for a CanEdit caller (R112).</summary>
    Task<AnnotationConfig?> ForChoresAsync(ClaimsPrincipal user, int? moleculeId, bool quickEntryToggleRendered,
        bool canAssign, int? activeDraftId);

    /// <summary>An On-Duty calendar: <c>onduty:{a}</c>; no area ("all areas") names no annotation calendar.</summary>
    Task<AnnotationConfig?> ForOnDutyAsync(ClaimsPrincipal user, int? areaId, bool quickEntryToggleRendered,
        bool canAssign, int? activeDraftId);

    /// <summary>The Overview of the caller's ACTIVE desk: <c>overview:{desk}</c> (Overview has no Draft Mode and its
    /// toggle never assigns).</summary>
    Task<AnnotationConfig?> ForOverviewAsync(ClaimsPrincipal user, int deskCompanyId, bool quickEntryToggleRendered);

    /// <summary>The Team page of the desk it shows: the mode-only key <c>team:{desk}</c> (Regular / Quick Entry; the
    /// page has already validated the desk against its picker).</summary>
    Task<AnnotationConfig?> ForTeamAsync(ClaimsPrincipal user, int? deskCompanyId, bool quickEntryToggleRendered);
}
