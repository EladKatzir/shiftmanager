using ShiftManager.Hubs;

namespace ShiftManager.Services;

/// <summary>
/// FX-2: tells the peers who have a Shifts calendar open that something it renders changed, for the writers that are not the
/// Shifts calendar's own handlers (those in <c>Pages/Calendar/Table.cshtml.cs</c> already publish <c>AssignmentChanged</c> /
/// <c>CapacityChanged</c> to <c>shifts-{molecule}-{jobType}</c>): a chore that replaces a shift, a trainee, a swap approval, the
/// clean-up of a person's future shifts, approved time off. The event is <c>AssignmentChanged</c>: every Shifts page answers it
/// with one in-place grid refresh whatever the payload, so no client changes.
/// <para>Same shape as <see cref="IOnCallBroadcaster"/> (OD-02) but ALWAYS ON (FX-2 round 2, R1): these writes never reached the
/// peers' open calendars, which is a bug, not a feature to switch. Best effort:
/// an implementation never throws; the write has already happened and a peer that missed the event recovers through the
/// focus / visibility / reconnect refresh (a failed send is logged). One event per distinct group, never one per row. The event
/// carries ids, the date, the shift type and the change type only.</para>
/// <para><b>Which groups.</b> The Shifts page of (molecule m, job type j) reads the instances whose shift type belongs to m and
/// has job type j or none, and the rows of the people of m's desks whose job type is j; the page without a job type (Tech) reads
/// the instances of job-type-less shift types and every person of m. So a shift type WITH a job type goes to its own calendar,
/// a SHARED one (no job type: HOME, OFFLINE, ...) to <c>shifts-{m}-0</c> and to every job-type calendar of m that has people, and a
/// person goes to the calendar of their home molecule and job type plus <c>shifts-{m}-0</c>. Never outside the molecule.</para>
/// <para><b>Overlays (F1).</b> A shift or leave write also changes what two other calendars render for the people concerned: the Chores
/// calendar of their home molecule (<c>chores-{m}</c>) and the Overview / Team of their home desk (<c>overview-{c}</c>). They get the same
/// <c>AssignmentChanged</c> (those pages answer it with their normal refresh), one per distinct group, inside the people's own
/// molecule and desk only. <b>Switch on only (round 3, R159):</b> with FF_CALENDAR_ANNOTATIONS off those pages answer any event with an
/// unguarded reload, so the overlays wait for the switch; the Shifts calendars a write changes are announced either way.</para>
/// </summary>
public interface IShiftBroadcaster
{
    /// <summary>
    /// Shift instances changed (a slot filled, vacated, a trainee set): one event per distinct calendar group of their shift types.
    /// <paramref name="userId"/> is the person concerned (null for several or none). Instances that do not exist send nothing.
    /// Never throws.
    /// </summary>
    Task NotifyInstancesAsync(IReadOnlyCollection<int> shiftInstanceIds, int? userId, string changeType);

    /// <summary>
    /// A shift type itself changed (its name or times): one event per group of the calendars that render it. Never throws.
    /// </summary>
    Task NotifyShiftTypeAsync(int shiftTypeId, string changeType);

    /// <summary>
    /// What a person's row renders changed (time off, ...): one event to each Shifts calendar the person is a row of
    /// (home molecule + job type, and the job-type-less calendar of that molecule). A person without a home molecule sends
    /// nothing. Never throws.
    /// </summary>
    Task NotifyPersonAsync(int userId, DateOnly date, string changeType);

    /// <summary>
    /// As <see cref="NotifyPersonAsync(int, DateOnly, string)"/> for a home the caller already knows (the OLD home of a person who
    /// was just moved to another desk or job type, which the database no longer says). Never throws.
    /// </summary>
    Task NotifyPersonAtAsync(int userId, int moleculeId, int? jobTypeId, DateOnly date, string changeType);

    /// <summary>
    /// The calendar tabs of the Shifts calendar (<paramref name="moleculeId"/>, <paramref name="jobTypeId"/>) changed: one
    /// <c>TabsChanged</c> event to that calendar's own group <c>shifts-{molecule}-{jobType ?? 0}</c> and no other (a tab belongs
    /// to exactly one calendar). Never throws.
    /// </summary>
    Task NotifyTabsAsync(int moleculeId, int? jobTypeId, int? tabId, string changeType);

    /// <summary>
    /// A tab's admin write is COMMITTED: reads the tab's calendar (molecule, job type) and sends <see cref="NotifyTabsAsync"/> for it.
    /// The tab writer runs inside the page's transaction and stays silent there; the page calls this once after its commit. A tab that
    /// no longer exists sends nothing. The read is inside the best-effort guard: never throws.
    /// </summary>
    Task NotifyTabChangedAsync(int tabId, string changeType);

    /// <summary>
    /// For a write that takes people or data OUT of a molecule's Shifts calendars wholesale (a desk moved to another molecule): the
    /// calendars of <paramref name="moleculeId"/> as they are NOW - the job-type-less one and every job-type calendar that has people.
    /// Call it BEFORE the write (afterwards a calendar whose only people left no longer exists in the roster rule) and hand the result to
    /// <see cref="NotifyCalendarGroupsAsync"/> after the commit. The group names are an opaque handle. Never throws (empty on failure).
    /// </summary>
    Task<IReadOnlyList<string>> CaptureMoleculeCalendarsAsync(int moleculeId);

    /// <summary>
    /// Announces the Shifts calendars captured by <see cref="CaptureMoleculeCalendarsAsync"/>: one event each, today's date. Never throws.
    /// </summary>
    Task NotifyCalendarGroupsAsync(IReadOnlyCollection<string> groups, string changeType);

    /// <summary>
    /// As <see cref="NotifyInstancesAsync"/> (own calendars included) for a write that REPLACED or REMOVED a person on the instances, so
    /// the person who gave the slot up can no longer be read off it: <paramref name="people"/> (the previous holders) get their desks'
    /// Overview and molecules' Chores calendars refreshed too (the people still on the slots always are). Never throws.
    /// </summary>
    Task NotifyInstancesAndPeopleAsync(IReadOnlyCollection<int> shiftInstanceIds, int? userId, IReadOnlyCollection<int> people, string changeType);

    /// <summary>
    /// For a writer that has ALREADY announced the shift type's own calendar group itself (the old <c>Table</c> handlers send to
    /// <c>shifts-{molecule}-{jobType ?? 0}</c> directly): announces everything else the instances change - the other Shifts calendars a
    /// SHARED shift type (HOME, OFFLINE, ...) appears on (every job-type calendar of the molecule that has people, which the direct
    /// send never reached) and the overlays (see <see cref="NotifyInstancesAsync"/>) - without sending the own group a second time.
    /// One event per distinct group. Never throws.
    /// </summary>
    /// <param name="shiftInstanceIds">The instances that changed.</param>
    /// <param name="people">People who are no longer (or not only) read off the instances' slots - the one just removed or replaced, a
    /// cleared trainee: their desks' Overview and molecule's Chores calendar are refreshed too. May be empty; the people still on
    /// the slots are always included.</param>
    /// <param name="changeType">The wire change type.</param>
    Task NotifyOtherCalendarsOfInstancesAsync(IReadOnlyCollection<int> shiftInstanceIds, IReadOnlyCollection<int> people, string changeType);

    /// <summary>
    /// As <see cref="NotifyOtherCalendarsOfInstancesAsync"/> for a change the instances no longer show (a deleted instance) or that is
    /// about the shift type itself (a new custom type): the calendars the SHARED type appears on other than its own group, plus the
    /// overlays of <paramref name="people"/>. A typed shift type has no other calendar, so only the overlays are sent. Never throws.
    /// </summary>
    Task NotifyOtherCalendarsOfShiftTypeAsync(int shiftTypeId, DateOnly date, IReadOnlyCollection<int> people, string changeType);

    /// <summary>
    /// What one desk's Overview / Team renders changed for a person who is no longer (or not yet) found by their home (a person just
    /// moved away from, or hard-deleted from, <paramref name="companyId"/>): one <c>AssignmentChanged</c> to <c>overview-{companyId}</c>
    /// and no other group. Never throws.
    /// </summary>
    Task NotifyDeskAsync(int companyId, DateOnly date, string changeType);

    /// <summary>
    /// A bulk write changed a desk's data in many places at once (an archive import, a purge): ONE <c>AssignmentChanged</c> to each
    /// group that renders that desk's data - the job-type-less Shifts calendar and every job-type calendar of the desk's molecule that
    /// has people, the molecule's Chores calendar and the desk's own Overview / Team - and nothing outside the desk's molecule. Never
    /// one event per row. Never throws.
    /// </summary>
    Task NotifyCompanyCalendarsAsync(int companyId, string changeType);

    /// <summary>
    /// <see cref="NotifyCompanyCalendarsAsync(int, string)"/> for a change that moved the desk's PEOPLE into the molecule (a desk moved to
    /// another molecule): the molecule's Chores calendar then gains roster rows - its own data, not an overlay - so it is announced
    /// even with FF_CALENDAR_ANNOTATIONS off (review rr1 m-1). Still one event per group; the desk's Overview stays an overlay (switch on only).
    /// </summary>
    Task NotifyCompanyCalendarsAsync(int companyId, string changeType, bool choresRosterChanged);

    /// <summary>
    /// A person's job type changed (a roster change: they moved from one job-type calendar to another): one event to each Shifts calendar
    /// they are a row of NOW (home molecule + new job type, and the job-type-less calendar), to the calendar of their
    /// <paramref name="previousJobTypeId"/> they just left, and to the overlays (Chores calendar, desk Overview). One per distinct
    /// group. A person without a home molecule sends nothing. Never throws.
    /// </summary>
    Task NotifyPersonRosterAsync(int userId, int? previousJobTypeId, DateOnly date, string changeType);
}

/// <summary>The change types of <see cref="CalendarAssignmentChangedEvent.ChangeType"/> (the wire values).</summary>
public static class ShiftChange
{
    public const string Assigned = "assigned";
    public const string Unassigned = "unassigned";
    public const string Updated = "updated";
    public const string Created = "created";
    public const string Deleted = "deleted";
}
