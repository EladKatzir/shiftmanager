using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;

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

/// <summary>
/// See <see cref="INotificationCleanup"/>. A notification has no value once it was read and three months have passed, so it is deleted
/// without an archive (unlike the log tables). The delete runs in batches of 1,000 ids so a first run on a large table never holds the
/// database for long.
/// </summary>
public sealed class NotificationCleanup : INotificationCleanup
{
    private const int BatchSize = 1000;

    private readonly IServiceScopeFactory _scopes;
    private readonly HousekeepingSettings _settings;
    private readonly ILogger<NotificationCleanup> _logger;
    private readonly TimeProvider _time;

    public NotificationCleanup(IServiceScopeFactory scopes, HousekeepingSettings settings, ILogger<NotificationCleanup> logger, TimeProvider? time = null)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? TimeProvider.System;
    }

    public async Task<NotificationCleanupResult> RunAsync(HousekeepingMode mode, CancellationToken ct = default)
    {
        if (mode == HousekeepingMode.Off)
            return new NotificationCleanupResult(0, 0);

        var cutoff = _time.GetUtcNow().UtcDateTime.AddDays(-_settings.Current.NotificationRetentionDays);

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // SECURITY-AUDITED: housekeeping is not a request of one desk; it cleans every desk's notifications by one age rule. Nothing is
        // read or returned from the rows (only a count and ids), so no desk's data leaves this method.
        var eligible = db.UserNotifications.IgnoreQueryFilters()
            .Where(n => n.IsRead && (n.ReadAt ?? n.CreatedAt) < cutoff);

        var count = await eligible.CountAsync(ct).ConfigureAwait(false);
        if (mode != HousekeepingMode.Apply || count == 0)
        {
            HousekeepingLog.NotificationsChecked(_logger, mode.ToString(), count, 0);
            return new NotificationCleanupResult(count, 0);
        }

        var deleted = 0;
        while (true)
        {
            var ids = await eligible.OrderBy(n => n.Id).Select(n => n.Id).Take(BatchSize).ToListAsync(ct).ConfigureAwait(false);
            if (ids.Count == 0)
                break;
            // SECURITY-AUDITED: same rule as above; the ids were just read by that rule.
            deleted += await db.UserNotifications.IgnoreQueryFilters().Where(n => ids.Contains(n.Id)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            if (ids.Count < BatchSize)
                break;
        }

        HousekeepingLog.NotificationsChecked(_logger, mode.ToString(), count, deleted);
        return new NotificationCleanupResult(count, deleted);
    }
}
