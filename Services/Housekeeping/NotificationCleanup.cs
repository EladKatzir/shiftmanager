using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Housekeeping;

/// <summary>What the notification cleanup found and did.</summary>
/// <param name="Eligible">Read notifications older than the retention (the rows Apply deletes).</param>
/// <param name="Deleted">Rows deleted (always 0 in DryRun).</param>
public sealed record NotificationCleanupResult(int Eligible, int Deleted);

/// <summary>PT-28: read notifications are deleted after <c>Housekeeping:NotificationRetentionDays</c> (90); unread ones are never deleted.</summary>
public interface INotificationCleanup
{
    /// <summary>Counts (DryRun) or deletes (Apply) the read notifications whose read time (or creation time, if none) is older than the retention.</summary>
    Task<NotificationCleanupResult> RunAsync(HousekeepingMode mode, CancellationToken ct = default);
}

/// <summary>See <see cref="INotificationCleanup"/>.</summary>
public sealed class NotificationCleanup : INotificationCleanup
{
    public NotificationCleanup(IServiceScopeFactory scopes, HousekeepingSettings settings, ILogger<NotificationCleanup> logger, TimeProvider? time = null)
    {
    }

    public Task<NotificationCleanupResult> RunAsync(HousekeepingMode mode, CancellationToken ct = default) =>
        throw new NotImplementedException();
}
