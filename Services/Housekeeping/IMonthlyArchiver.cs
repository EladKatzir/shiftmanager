namespace ShiftManager.Services.Housekeeping;

/// <summary>
/// PT-27 (R170, R171, PD-9): archives one month of one table into <c>&lt;root&gt;\&lt;Table&gt;\&lt;yyyy-MM&gt;.zip</c> (<c>rows.jsonl</c> +
/// <c>manifest.json</c>), verifies the zip, and only then (Apply) deletes exactly the archived rows. All-or-nothing: a row leaves the
/// database only when a verified zip holds it.
/// </summary>
public interface IMonthlyArchiver
{
    /// <summary>
    /// Archives <paramref name="year"/>-<paramref name="month"/> (UTC) of <paramref name="table"/>. <see cref="HousekeepingMode.Off"/> does
    /// nothing; DryRun writes and verifies the zip but deletes nothing; Apply deletes the archived rows after the zip verified. A month that is
    /// still inside the live window (the current and the previous month) is refused and nothing is touched. Never throws for data problems:
    /// they come back in <see cref="ArchiveMonthResult.Error"/>.
    /// </summary>
    Task<ArchiveMonthResult> ArchiveMonthAsync(HousekeepingTable table, int year, int month, HousekeepingMode mode, CancellationToken ct = default);

    /// <summary>The months (<c>yyyy-MM</c>, ascending) of <paramref name="table"/> that have rows eligible for archiving right now.</summary>
    Task<IReadOnlyList<string>> GetArchivableMonthsAsync(HousekeepingTable table, CancellationToken ct = default);

    /// <summary>Every zip in the archive folder, read from its manifest (a zip that cannot be read is left out).</summary>
    Task<IReadOnlyList<ArchiveInfo>> ListArchivesAsync(CancellationToken ct = default);

    /// <summary>Row count and oldest row of each archived table.</summary>
    Task<IReadOnlyList<HousekeepingTableStats>> GetStatsAsync(CancellationToken ct = default);

    /// <summary>
    /// The path of one archive for a download: built server-side from the enum and a validated id (<c>yyyy-MM</c> or <c>yyyy-MM-N</c>), never
    /// from a request string. <c>null</c> when the id is malformed or the file does not exist.
    /// </summary>
    string? TryGetArchivePath(HousekeepingTable table, string archiveId);

    /// <summary>Whether any zip of <paramref name="table"/> exists (a cheap folder check).</summary>
    bool HasArchives(HousekeepingTable table);
}
