namespace ShiftManager.Services.Housekeeping;

/// <summary>PT-27: runs the storage housekeeping now (the nightly job and the Owner page's "Run dry-run now" button share it).</summary>
public interface IHousekeepingRunner
{
    /// <summary>
    /// Runs one housekeeping pass. Only one pass runs at a time: while one is in progress another call returns a report with
    /// <see cref="HousekeepingRunReport.Ran"/> false. Never throws for data problems (they are in the report).
    /// </summary>
    Task<HousekeepingRunReport> RunAsync(HousekeepingRunKind kind, CancellationToken ct = default);

    /// <summary>
    /// PT-30: vacuums the database now (the Owner page's "Compact now" button). Ignores the mode, the window and whether anything was
    /// deleted; the free-space rule still applies. Waits for nothing: while a housekeeping pass runs it returns a skipped result.
    /// </summary>
    Task<VacuumResult> VacuumNowAsync(CancellationToken ct = default);

    /// <summary>The report of the last pass this process ran (null before the first).</summary>
    HousekeepingRunReport? LastReport { get; }
}
