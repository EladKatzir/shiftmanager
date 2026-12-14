using ShiftManager.Hubs;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// FX-2 (C37): tells the peers who have a Chores calendar open that a chore changed. Every chore writer calls it once per
/// successful write, after the write is committed; the event (<c>ChoreChanged</c>) goes to <c>chores-{moleculeId}</c> through
/// <see cref="ICalendarNotificationService"/>, the group the Chores page joins and the one the Draft commit already notifies.
/// <para>Same shape as <see cref="IOnCallBroadcaster"/> (OD-02): behind the single switch FF_CALENDAR_ANNOTATIONS
/// (<see cref="Annotations.IAnnotationFeature"/>) - with it OFF nothing is sent and nothing is read from the database (today's
/// behaviour: the quick add / delete of a chore never published an event). Best effort: an implementation never throws - the write
/// has already happened, and a peer that missed the event recovers through the focus / visibility / reconnect refresh of the page
/// (a failed send is logged). The event carries ids, the date, the chore type and the change type, never the title or notes.</para>
/// </summary>
public interface IChoreBroadcaster
{
    /// <summary>
    /// Sends <paramref name="evt"/> to <c>chores-{moleculeId}</c>: one event, nothing else. No-op with the switch off or for a
    /// <paramref name="moleculeId"/> that is not positive. Never throws.
    /// </summary>
    Task NotifyAsync(int moleculeId, CalendarChoreChangedEvent evt);

    /// <summary>
    /// One chore row was created ("assigned"), canceled ("unassigned") or edited ("updated"): sends the event for it to the group
    /// of the molecule the chore belongs to (<see cref="Chore.MoleculeId"/> - the one its calendar reads by). A chore without a
    /// molecule is on no Chores calendar and nobody is waiting for it. With the switch off nothing is read or sent. Never throws.
    /// </summary>
    Task NotifyChoreAsync(Chore chore, string changeType);

    /// <summary>
    /// Several chores of one write (a stamp, a clean-up of a person's future chores): ONE event per distinct molecule, never one
    /// per chore (the id is the chore's when the molecule has exactly one, otherwise 0; the date is the earliest). Never throws.
    /// </summary>
    Task NotifyChoresAsync(IReadOnlyCollection<Chore> chores, string changeType);
}

/// <summary>The change types of <see cref="CalendarChoreChangedEvent.ChangeType"/> (the wire values).</summary>
public static class ChoreChange
{
    public const string Assigned = "assigned";
    public const string Unassigned = "unassigned";
    public const string Updated = "updated";
}
