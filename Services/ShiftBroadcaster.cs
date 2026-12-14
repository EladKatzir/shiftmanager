using ShiftManager.Hubs;

namespace ShiftManager.Services;

/// <inheritdoc cref="IShiftBroadcaster"/>
/// <remarks>RED STUB (FX-2): sends nothing yet.</remarks>
public sealed class ShiftBroadcaster : IShiftBroadcaster
{
    public ShiftBroadcaster(ICalendarNotificationService notifications, Annotations.IAnnotationFeature feature,
        ShiftManager.Data.AppDbContext db, ILogger<ShiftBroadcaster> logger)
    {
    }

    public Task NotifyInstancesAsync(IReadOnlyCollection<int> shiftInstanceIds, int? userId, string changeType) => Task.CompletedTask;

    public Task NotifyShiftTypeAsync(int shiftTypeId, string changeType) => Task.CompletedTask;

    public Task NotifyPersonAsync(int userId, DateOnly date, string changeType) => Task.CompletedTask;

    public Task NotifyPersonAtAsync(int userId, int moleculeId, int? jobTypeId, DateOnly date, string changeType) => Task.CompletedTask;
}
