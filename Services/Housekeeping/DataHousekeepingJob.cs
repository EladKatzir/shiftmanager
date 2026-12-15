using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Housekeeping;

/// <summary>
/// PT-27: the nightly storage housekeeping (Q25, Q26). At <c>Housekeeping:RunAt</c> (default 03:30, after the 03:00 backup):
/// on days 1 to 7 of a month it archives every month older than the previous one (catch-up for months a stopped server missed),
/// every night it runs the 30-day client-telemetry cleanup, and it writes one <c>HousekeepingRun</c> audit row.
/// </summary>
public sealed class DataHousekeepingJob : BackgroundService, IHousekeepingRunner
{
    public DataHousekeepingJob(
        IServiceScopeFactory scopes,
        IMonthlyArchiver archiver,
        HousekeepingSettings settings,
        ISystemAuditWriter audit,
        ILogger<DataHousekeepingJob> logger,
        TimeProvider? time = null)
    {
    }

    public HousekeepingRunReport? LastReport => null;

    /// <summary>The wait from <paramref name="localNow"/> until the next <paramref name="runAt"/> (today's if still ahead, else tomorrow's).</summary>
    public static TimeSpan DelayUntilNextRun(DateTime localNow, TimeOnly runAt) => throw new NotImplementedException();

    public Task<HousekeepingRunReport> RunAsync(HousekeepingRunKind kind, CancellationToken ct = default) =>
        throw new NotImplementedException();

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
}
