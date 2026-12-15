namespace ShiftManager.Services.Housekeeping;

/// <summary>What archiving one month of one table did.</summary>
/// <param name="Table">The table.</param>
/// <param name="Month">The month, <c>yyyy-MM</c> (UTC).</param>
/// <param name="Rows">Rows of that month that were eligible in the database when the run started.</param>
/// <param name="ZipPath">The zip that holds them (<c>null</c> when there was nothing to archive or the zip failed).</param>
/// <param name="Verified">The zip was reopened and its row count, id range and SHA-256 matched.</param>
/// <param name="Deleted">Rows deleted from the database (always 0 in DryRun).</param>
/// <param name="Error">Why nothing (or not everything) was done; <c>null</c> on success.</param>
public sealed record ArchiveMonthResult(HousekeepingTable Table, string Month, int Rows, string? ZipPath, bool Verified, int Deleted, string? Error);

/// <summary>One zip in the archive folder, as listed on the Owner Housekeeping page (read from its <c>manifest.json</c>).</summary>
/// <param name="Table">The table.</param>
/// <param name="ArchiveId">The file name without <c>.zip</c>: <c>yyyy-MM</c>, or <c>yyyy-MM-N</c> for a supplement of a month that was already archived.</param>
/// <param name="Month">The month, <c>yyyy-MM</c>.</param>
/// <param name="Rows">Rows in the zip.</param>
/// <param name="SizeBytes">Size of the zip file.</param>
/// <param name="Sha256">SHA-256 of <c>rows.jsonl</c>.</param>
/// <param name="CreatedUtc">When the zip was written.</param>
public sealed record ArchiveInfo(HousekeepingTable Table, string ArchiveId, string Month, int Rows, long SizeBytes, string Sha256, DateTime CreatedUtc);

/// <summary>What is in a table right now.</summary>
public sealed record HousekeepingTableStats(HousekeepingTable Table, long RowsInDatabase, DateTime? OldestUtc);
