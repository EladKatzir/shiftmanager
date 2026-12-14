using ShiftManager.Hubs;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <inheritdoc cref="IChoreBroadcaster"/>
/// <remarks>RED STUB (FX-2): sends nothing yet.</remarks>
public sealed class ChoreBroadcaster : IChoreBroadcaster
{
    public ChoreBroadcaster(ICalendarNotificationService notifications, Annotations.IAnnotationFeature feature,
        ILogger<ChoreBroadcaster> logger)
    {
    }

    public Task NotifyAsync(int moleculeId, CalendarChoreChangedEvent evt) => Task.CompletedTask;

    public Task NotifyChoreAsync(Chore chore, string changeType) => Task.CompletedTask;

    public Task NotifyChoresAsync(IReadOnlyCollection<Chore> chores, string changeType) => Task.CompletedTask;
}
