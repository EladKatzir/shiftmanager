using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Housekeeping;

/// <summary>How a vacuum attempt ended.</summary>
public enum VacuumOutcome
{
    /// <summary>The database file was rewritten.</summary>
    Done = 0,

    /// <summary>Nothing was done for a known reason (<see cref="VacuumResult.Skip"/>); the database is unchanged.</summary>
    Skipped = 1,

    /// <summary>SQLite refused or the file could not be rewritten; the database is unchanged (VACUUM is atomic).</summary>
    Failed = 2,
}

/// <summary>Why a vacuum was skipped.</summary>
public enum VacuumSkipReason
{
    None = 0,

    /// <summary>The connection string does not name a file that exists (an in-memory database, a wrong path).</summary>
    NotAFile = 1,

    /// <summary>The free space of the drive could not be read, so the 2 x rule cannot be checked.</summary>
    DiskSpaceUnknown = 2,

    /// <summary>Free space is less than twice the database size (Q28): VACUUM writes a full copy.</summary>
    NotEnoughDiskSpace = 3,

    /// <summary>A housekeeping run, or another vacuum, is in progress.</summary>
    AlreadyRunning = 4,
}

/// <summary>What one vacuum attempt did. Sizes are the main database file in bytes.</summary>
public sealed record VacuumResult(VacuumOutcome Outcome, VacuumSkipReason Skip, long BytesBefore, long BytesAfter, TimeSpan Duration, string? Detail)
{
    public static VacuumResult Done(long before, long after, TimeSpan duration) => new(VacuumOutcome.Done, VacuumSkipReason.None, before, after, duration, null);

    public static VacuumResult Skipped(VacuumSkipReason reason, long before, string detail) => new(VacuumOutcome.Skipped, reason, before, before, TimeSpan.Zero, detail);

    public static VacuumResult Failed(long before, TimeSpan duration, string detail) => new(VacuumOutcome.Failed, VacuumSkipReason.None, before, before, duration, detail);
}

/// <summary>PT-30 (Q28): rewrites the database file so the space freed by deleted rows goes back to the disk.</summary>
public interface IDatabaseVacuum
{
    /// <summary>
    /// Runs <c>VACUUM</c> when the database is a file and the drive has at least twice its size free. Never throws for a database problem
    /// (it is in the result); the database is unchanged unless the outcome is <see cref="VacuumOutcome.Done"/>.
    /// </summary>
    Task<VacuumResult> VacuumAsync(CancellationToken ct = default);
}

/// <summary>See <see cref="IDatabaseVacuum"/>.</summary>
public sealed class SqliteDatabaseVacuum : IDatabaseVacuum
{
    /// <summary>The longest VACUUM waits for another connection to let go of the database (Q28): 30 seconds.</summary>
    public const int DefaultBusyTimeoutMilliseconds = 30_000;

    /// <summary>Free space must be at least this many times the database size.</summary>
    public const int RequiredFreeSpaceFactor = 2;

    public SqliteDatabaseVacuum(IConfiguration configuration, IDiskSpace disk, ILogger<SqliteDatabaseVacuum> logger)
    {
    }

    /// <summary>A test seam: how long VACUUM waits for a lock.</summary>
    internal int BusyTimeoutMilliseconds { get; set; } = DefaultBusyTimeoutMilliseconds;

    public Task<VacuumResult> VacuumAsync(CancellationToken ct = default) => throw new NotImplementedException();
}
