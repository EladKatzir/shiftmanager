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
