namespace ShiftManager.Services.Housekeeping;

/// <summary>How a housekeeping run was started.</summary>
public enum HousekeepingRunKind
{
    /// <summary>The nightly run: the configured <c>Housekeeping:Mode</c>; archives only in the first week of a month (catch-up).</summary>
    Scheduled = 0,

    /// <summary>The Owner's "Run dry-run now" button: always a dry run, no day window, nothing is deleted.</summary>
    ManualDryRun = 1,
}

/// <summary>What one housekeeping run did (shown on the Owner page, summarised in the <c>HousekeepingRun</c> audit row).</summary>
public sealed class HousekeepingRunReport
{
    public HousekeepingMode Mode { get; init; }

    public HousekeepingRunKind Kind { get; init; }

    public DateTime StartedUtc { get; init; }

    public TimeSpan Duration { get; set; }

    /// <summary>False when nothing was done: the mode is Off, or another run was already in progress (<see cref="NotRunReason"/>).</summary>
    public bool Ran { get; set; }

    public string? NotRunReason { get; set; }

    /// <summary>One entry per (table, month) the archive pass looked at.</summary>
    public List<ArchiveMonthResult> Archives { get; } = new();

    /// <summary>Client telemetry removed by the 30-day cleanup (null when it did not run).</summary>
    public (int Events, int Errors, int Metrics)? Telemetry { get; set; }

    /// <summary>The notification cleanup (PT-28): null when it did not run.</summary>
    public NotificationCleanupResult? Notifications { get; set; }

    /// <summary>The monthly vacuum (PT-30): null when this run did not try one.</summary>
    public VacuumResult? Vacuum { get; set; }

    /// <summary>Problems that did not stop the run (a table that could not be archived, a cleanup that threw).</summary>
    public List<string> Errors { get; } = new();

    public int RowsDeleted => Archives.Sum(a => a.Deleted);
}
