using System.Diagnostics;
using Microsoft.Data.Sqlite;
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

    private readonly IConfiguration _configuration;
    private readonly IDiskSpace _disk;
    private readonly ILogger<SqliteDatabaseVacuum> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteDatabaseVacuum(IConfiguration configuration, IDiskSpace disk, ILogger<SqliteDatabaseVacuum> logger)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _disk = disk ?? throw new ArgumentNullException(nameof(disk));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>A test seam: how long VACUUM waits for a lock.</summary>
    internal int BusyTimeoutMilliseconds { get; set; } = DefaultBusyTimeoutMilliseconds;

    public async Task<VacuumResult> VacuumAsync(CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
            return Skip(VacuumSkipReason.AlreadyRunning, 0, "Another vacuum is in progress.");
        try
        {
            return await RunAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<VacuumResult> RunAsync(CancellationToken ct)
    {
        var connectionString = _configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
            connectionString = "Data Source=app.db";

        string path;
        try
        {
            path = Path.GetFullPath(DatabaseBackupService.ExtractDbPath(connectionString));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Skip(VacuumSkipReason.NotAFile, 0, "The database path in the connection string is not a usable file path.");
        }

        if (!File.Exists(path))
            return Skip(VacuumSkipReason.NotAFile, 0, "The database is not a file on disk.");

        var before = new FileInfo(path).Length;
        var free = _disk.GetFreeBytes(path);
        if (free is null)
            return Skip(VacuumSkipReason.DiskSpaceUnknown, before, "The free disk space could not be read.");
        if (free.Value < before * RequiredFreeSpaceFactor)
            return Skip(VacuumSkipReason.NotEnoughDiskSpace, before,
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Free disk space ({free.Value} bytes) is less than {RequiredFreeSpaceFactor} x the database size ({before} bytes)."));

        var clock = Stopwatch.StartNew();
        try
        {
            // A private, unpooled connection: VACUUM needs the file to itself, and closing it leaves the application's pool alone. The
            // file exists, so it must never be created by a typo in the connection string.
            var builder = new SqliteConnectionStringBuilder(connectionString) { Pooling = false, Mode = SqliteOpenMode.ReadWrite };
            await using var conn = new SqliteConnection(builder.ToString());
            await conn.OpenAsync(ct).ConfigureAwait(false);

            var timeoutSeconds = Math.Max(1, (BusyTimeoutMilliseconds + 999) / 1000);
            await ExecuteAsync(conn, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};"), timeoutSeconds, ct).ConfigureAwait(false);
            await ExecuteAsync(conn, "VACUUM;", timeoutSeconds, ct).ConfigureAwait(false);
            // In WAL mode the rewritten pages are in the -wal file until a checkpoint folds them in and the main file is truncated.
            // Harmless in any other journal mode.
            await ExecuteAsync(conn, "PRAGMA wal_checkpoint(TRUNCATE);", timeoutSeconds, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            clock.Stop();
            HousekeepingLog.VacuumFailed(_logger, ex, before, clock.Elapsed.TotalSeconds);
            return VacuumResult.Failed(before, clock.Elapsed, ex.Message);
        }

        clock.Stop();
        var after = new FileInfo(path).Length;
        HousekeepingLog.VacuumFinished(_logger, before, after, clock.Elapsed.TotalSeconds);
        return VacuumResult.Done(before, after, clock.Elapsed);
    }

    private VacuumResult Skip(VacuumSkipReason reason, long before, string detail)
    {
        HousekeepingLog.VacuumSkipped(_logger, reason.ToString(), detail);
        return VacuumResult.Skipped(reason, before, detail);
    }

    private static async Task ExecuteAsync(SqliteConnection conn, string sql, int timeoutSeconds, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = timeoutSeconds;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
