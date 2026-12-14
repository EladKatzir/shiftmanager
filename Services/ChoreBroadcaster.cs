using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Services;

/// <inheritdoc cref="IChoreBroadcaster"/>
/// <remarks>
/// <para><b>Always on - for the Chores calendar.</b> These announcements fix a pre-existing bug (a chore write that never reached the
/// other open Chores calendars), so <c>chores-{m}</c> does not wait for FF_CALENDAR_ANNOTATIONS: the Chores page already listens for
/// <c>ChoreChanged</c> with the switch off, as it does with it on.</para>
/// <para><b>Overlays: switch on only (FX-2 round 3, ruling R159).</b> The Shifts calendars and the Overview / Team that merely draw
/// the chore are told only while the switch is on (with it off the Overview page answers any event with an unguarded full reload).</para>
/// <para><b>Which groups.</b> <c>chores-{moleculeId}</c> of the chore's own <see cref="Chore.MoleculeId"/> - the column the Chores
/// calendar reads by (a chore without one is on no calendar and nobody is waiting for it) - and, because a chore also renders on the
/// Shifts calendars the person is a row of and on their desk's Overview / Team (FX-2 round 2, F1), <c>shifts-{m}-{jobType}</c>,
/// <c>shifts-{m}-0</c> and <c>overview-{company}</c> of the person's HOME (one read: the person's desk and job type). One event per
/// distinct group, never outside the person's own molecule and desk.</para>
/// <para><b>Best effort.</b> The row is stored before this runs; a throwing hub is logged and swallowed, so a notification can never
/// turn a stored write into an error. The event carries ids, the date, the chore type id and the change type - never the title or
/// notes (the page ignores the payload and refreshes).</para>
/// </remarks>
public sealed partial class ChoreBroadcaster : IChoreBroadcaster
{
    private readonly ICalendarNotificationService _notifications;
    private readonly IAnnotationFeature _feature;
    private readonly AppDbContext _db;
    private readonly ILogger<ChoreBroadcaster> _logger;

    public ChoreBroadcaster(ICalendarNotificationService notifications, IAnnotationFeature feature, AppDbContext db, ILogger<ChoreBroadcaster> logger)
    {
        _feature = feature ?? throw new ArgumentNullException(nameof(feature));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public async Task NotifyAsync(int moleculeId, CalendarChoreChangedEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (moleculeId <= 0)
            return;
        await SendMoleculeAsync(moleculeId, evt);
        if (evt.UserId is > 0)
            await SendOverlaysAsync(new[] { evt.UserId.Value }, evt);
    }

    /// <inheritdoc/>
    public Task NotifyChoreAsync(Chore chore, string changeType)
    {
        ArgumentNullException.ThrowIfNull(chore);
        return chore.MoleculeId is int moleculeId
            ? NotifyAsync(moleculeId, EventFor(chore, chore.Id, chore.Date, changeType))
            : Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task NotifyChoresAsync(IReadOnlyCollection<Chore> chores, string changeType)
    {
        ArgumentNullException.ThrowIfNull(chores);
        // One event per molecule: the page does one refresh per event, so a stamp of 200 chores must not be 200 events.
        var people = new HashSet<int>();
        CalendarChoreChangedEvent? overlayEvent = null;
        foreach (var byMolecule in chores.Where(c => c.MoleculeId is > 0).GroupBy(c => c.MoleculeId!.Value))
        {
            var rows = byMolecule.ToList();
            var first = rows.OrderBy(c => c.Date).First();
            var single = rows.Count == 1;
            var evt = EventFor(first, single ? first.Id : 0, first.Date, changeType, single);
            await SendMoleculeAsync(byMolecule.Key, evt);
            overlayEvent ??= evt with { ChoreId = 0, UserId = null };
            foreach (var chore in rows.Where(c => c.UserId > 0))
                people.Add(chore.UserId);
        }
        // F1: once for the whole batch, so a person's Shifts calendars and desk Overview get one event, not one per molecule group.
        if (overlayEvent is not null && people.Count > 0)
            await SendOverlaysAsync(people, overlayEvent, chores.Count == 1 ? chores.First().Id : 0);
    }

    private async Task SendMoleculeAsync(int moleculeId, CalendarChoreChangedEvent evt)
    {
        try
        {
            await _notifications.NotifyChoreChangedAsync(CalendarGroups.Chores(moleculeId), evt);
        }
        catch (Exception ex)
        {
            LogSendFailed(_logger, ex, moleculeId);
        }
    }

    /// <summary>
    /// F1: a chore also renders on the Shifts calendars of the person's job type and molecule (the overlay on their row) and on their
    /// desk's Overview / Team. One <c>ChoreChanged</c> per distinct group - those pages answer it with their normal refresh - and
    /// never a group outside the person's own molecule and desk. A person without a desk of a molecule adds nothing.
    /// </summary>
    private async Task SendOverlaysAsync(IReadOnlyCollection<int> userIds, CalendarChoreChangedEvent template, int choreId = -1)
    {
        try
        {
            if (!await _feature.IsEnabledAsync())   // R159: an overlay, switch on only
                return;
            var homes = await CalendarHomes.ResolveAsync(_db, userIds);
            var byGroup = new Dictionary<string, List<int>>();
            void Add(string group, int userId)
            {
                if (!byGroup.TryGetValue(group, out var list))
                    byGroup[group] = list = new List<int>();
                list.Add(userId);
            }
            foreach (var home in homes)
            {
                if (home.JobTypeId.HasValue)
                    Add(CalendarGroups.Shifts(home.MoleculeId, home.JobTypeId), home.UserId);
                Add(CalendarGroups.Shifts(home.MoleculeId, null), home.UserId);
                Add(CalendarGroups.Overview(home.CompanyId), home.UserId);
            }
            foreach (var (group, inGroup) in byGroup)
            {
                var people = inGroup.Distinct().ToList();
                var evt = template with { ChoreId = choreId >= 0 ? choreId : template.ChoreId, UserId = people.Count == 1 ? people[0] : null };
                try
                {
                    await _notifications.NotifyChoreChangedAsync(group, evt);
                }
                catch (Exception ex)
                {
                    LogOverlayFailed(_logger, ex, group);
                }
            }
        }
        catch (Exception ex)
        {
            LogOverlayLookupFailed(_logger, ex);
        }
    }

    private static CalendarChoreChangedEvent EventFor(Chore chore, int choreId, DateOnly date, string changeType, bool single = true)
        // Ids, the date, the type id and the change type only. The person is named only when the event is about one chore.
        => new(choreId, single ? (int?)chore.UserId : null, date, chore.ChoreTypeId ?? 0, string.Empty, changeType);

    [LoggerMessage(EventId = 19410, Level = LogLevel.Warning,
        Message = "ChoreChanged broadcast to molecule {MoleculeId} failed; the write is stored and peers recover through the page refresh")]
    private static partial void LogSendFailed(ILogger logger, Exception ex, int moleculeId);

    [LoggerMessage(EventId = 19411, Level = LogLevel.Warning,
        Message = "ChoreChanged broadcast to {Group} (an overlay of the chore) failed; the write is stored and peers recover through the page refresh")]
    private static partial void LogOverlayFailed(ILogger logger, Exception ex, string group);

    [LoggerMessage(EventId = 19412, Level = LogLevel.Warning,
        Message = "Resolving the calendars that overlay a chore failed; no overlay event is sent for it")]
    private static partial void LogOverlayLookupFailed(ILogger logger, Exception ex);
}
