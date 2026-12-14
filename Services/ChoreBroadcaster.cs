using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Services;

/// <inheritdoc cref="IChoreBroadcaster"/>
/// <remarks>
/// <para><b>One reader of the switch, first.</b> Every entry point asks <see cref="IAnnotationFeature"/> before it touches the hub, so
/// with FF_CALENDAR_ANNOTATIONS off a chore writer pays nothing and the hub sees nothing (today's behaviour). The Chores page
/// answers <c>ChoreChanged</c> with a full <c>location.reload()</c> while the switch is off, so an event sent with it off would
/// only make every open Chores page of the molecule flash.</para>
/// <para><b>Which group.</b> <c>chores-{moleculeId}</c> of the chore's own <see cref="Chore.MoleculeId"/> - the column the Chores
/// calendar reads by (a chore without one is on no calendar and nobody is waiting for it). No database read is needed: the writers
/// hold the row.</para>
/// <para><b>Best effort.</b> The row is stored before this runs; a throwing hub is logged and swallowed, so a notification can never
/// turn a stored write into an error. The event carries ids, the date, the chore type id and the change type - never the title or
/// notes (the page ignores the payload and refreshes).</para>
/// </remarks>
public sealed partial class ChoreBroadcaster : IChoreBroadcaster
{
    private readonly ICalendarNotificationService _notifications;
    private readonly IAnnotationFeature _feature;
    private readonly ILogger<ChoreBroadcaster> _logger;

    public ChoreBroadcaster(ICalendarNotificationService notifications, IAnnotationFeature feature, ILogger<ChoreBroadcaster> logger)
    {
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _feature = feature ?? throw new ArgumentNullException(nameof(feature));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public async Task NotifyAsync(int moleculeId, CalendarChoreChangedEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (moleculeId <= 0)
            return;
        try
        {
            if (!await _feature.IsEnabledAsync())
                return;
            await _notifications.NotifyChoreChangedAsync(CalendarGroups.Chores(moleculeId), evt);
        }
        catch (Exception ex)
        {
            LogSendFailed(_logger, ex, moleculeId);
        }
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
        foreach (var byMolecule in chores.Where(c => c.MoleculeId is > 0).GroupBy(c => c.MoleculeId!.Value))
        {
            var rows = byMolecule.ToList();
            var first = rows.OrderBy(c => c.Date).First();
            var single = rows.Count == 1;
            await NotifyAsync(byMolecule.Key, EventFor(first, single ? first.Id : 0, first.Date, changeType, single));
        }
    }

    private static CalendarChoreChangedEvent EventFor(Chore chore, int choreId, DateOnly date, string changeType, bool single = true)
        // Ids, the date, the type id and the change type only. The person is named only when the event is about one chore.
        => new(choreId, single ? (int?)chore.UserId : null, date, chore.ChoreTypeId ?? 0, string.Empty, changeType);

    [LoggerMessage(EventId = 19410, Level = LogLevel.Warning,
        Message = "ChoreChanged broadcast to molecule {MoleculeId} failed; the write is stored and peers recover through the page refresh")]
    private static partial void LogSendFailed(ILogger logger, Exception ex, int moleculeId);
}
