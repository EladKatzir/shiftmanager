using ShiftManager.Hubs;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// OD-02 (RD-01, DEF-OCRT): tells the peers who have an On-Call calendar open that a duty changed. Every duty writer of the P0-07
/// inventory calls it once per successful write, after the write is committed; the event goes to <c>oncall-{areaId}</c> through
/// <see cref="ICalendarNotificationService"/>.
/// <para>Behind the single switch FF_CALENDAR_ANNOTATIONS (<see cref="Annotations.IAnnotationFeature"/>): with it OFF nothing is sent
/// and nothing is read from the database. Best effort: an implementation never throws - the write has already happened, and a
/// peer that missed the event recovers through the reconnect / focus refresh of the page (a failed send is logged).</para>
/// <para>The event (<see cref="CalendarOnCallChangedEvent"/>) carries ids, the date, the duty type and the change type only, never
/// the duty's notes.</para>
/// </summary>
public interface IOnCallBroadcaster
{
    /// <summary>
    /// Sends <paramref name="evt"/> to <c>oncall-{areaId}</c>: one event, nothing else. No-op with the switch off or for an
    /// <paramref name="areaId"/> that is not positive. Never throws.
    /// </summary>
    Task NotifyAsync(int areaId, CalendarOnCallChangedEvent evt);

    /// <summary>
    /// One duty row was created ("assigned"), canceled ("unassigned") or edited ("updated"): sends the event for it to the group of
    /// the area whose On-Call calendar lists the duty's person (the person's HOME desk, its molecule, its area - the page's own
    /// area filter). Nothing is sent for a person without an area. With the switch off nothing is read or sent. Never throws.
    /// </summary>
    Task NotifyDutyAsync(OnDuty duty, string changeType);

    /// <summary>
    /// The area whose On-Call calendar lists <paramref name="userId"/>, or null: the switch is off, or the person has no home desk,
    /// no molecule or does not exist. For a writer that sends one event for a whole batch (the draft commit) and so has to know the
    /// areas it touched. Never throws.
    /// </summary>
    Task<int?> ResolveAreaAsync(int userId);
}

/// <summary>The change types of <see cref="CalendarOnCallChangedEvent.ChangeType"/> (the wire values).</summary>
public static class OnCallChange
{
    public const string Assigned = "assigned";
    public const string Unassigned = "unassigned";
    public const string Updated = "updated";
}
