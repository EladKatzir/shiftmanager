using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ShiftManager.Data;

/// <summary>
/// Applies EF Core migrations at application start so that a start which dies part-way never blocks the next one
/// (P0-08 ruling R20).
///
/// <para><b>The problem.</b> EF Core 9's SQLite migration lock is a row in <c>__EFMigrationsLock</c>
/// (<c>LockReleaseBehavior.Explicit</c>). <c>MigrateAsync</c> commits that row in autocommit before it applies
/// anything and deletes it only in a <c>finally</c>. A process killed while migrating — IIS's startupTimeLimit
/// during a long VACUUM, a full disk, a power cut — never runs that <c>finally</c>, and every later
/// <c>MigrateAsync</c> waits forever ("Acquiring an exclusive lock for migration application"), because EF retries
/// <c>INSERT OR IGNORE</c> once a second with no staleness check and no timeout. On site there is no tool to delete
/// the row, so the application would never start again. (Verified against the EF Core 9.0.9 and 9.0.17 binaries.)</para>
///
/// <para><b>The fix.</b> Every process that migrates this database first takes an OS-level exclusive lock: the
/// file <c>&lt;database&gt;.migrate.lock</c>, opened with <see cref="FileShare.None"/>. The operating system
/// releases it when the owning process ends, however it ends. While a process holds it, no other live process can
/// be inside its own migration — so any <c>__EFMigrationsLock</c> row it finds was left by a dead process and is
/// removed (and logged) before <c>MigrateAsync</c> runs. A second process that starts while a live one is
/// migrating waits for the file lock; it never touches the live process's row.</para>
///
/// <para><b>Why a lock file, not a named Mutex.</b> File sharing modes are enforced by the file system on the file
/// itself, across sessions and accounts: an IIS worker in session 0 under an app-pool identity and an administrator
/// running the app interactively exclude each other without any naming or ACL decisions. A named mutex is
/// session-local unless named <c>Global\…</c>; a mutex created by one account gets a default DACL that can deny a
/// different account (UnauthorizedAccessException); and its name would have to be derived from a canonical path,
/// which relative paths, case, 8.3 names, junctions and SUBST drives make unreliable — two spellings of one
/// database would get two mutexes and no exclusion. The lock file is identified by the file system the same way the
/// database is. The process already needs to create files in the database folder (SQLite's -wal/-shm, the
/// first-install database itself). The empty lock file stays next to the database after use; it is harmless.</para>
///
/// <para><b>In-memory databases</b> (<c>:memory:</c>, <c>Mode=Memory</c>, <c>file:…?mode=memory</c>,
/// <c>vfs=memdb</c>) and SQLite's private temporary database (empty data source) cannot be opened by another
/// process, and they cannot outlive the process that created them, so no cross-process lock exists to take and no
/// stale row can survive a crash. They migrate directly. This is decided from the data source, never from the
/// environment.</para>
///
/// <para><b>Constraint.</b> Every process that migrates a database file must go through this class. Applying
/// migrations with <c>dotnet ef database update</c> to a database that a starting application also migrates is not
/// supported: the tool does not take the file lock, so the application would treat the tool's live EF row as
/// stale.</para>
/// </summary>
public static partial class StartupMigrator
{
    /// <summary>Suffix of the OS lock file created next to the database file.</summary>
    public const string LockFileSuffix = ".migrate.lock";

    /// <summary>
    /// EF Core's SQLite migration lock table (<c>SqliteHistoryRepository.LockTableName</c>). Pinned by
    /// ApiKeyOwnerMigrationTests, which find EF's live row under this name in a database snapshot taken mid-migration
    /// — if EF renames the table, that test fails instead of this recovery silently doing nothing.
    /// </summary>
    internal const string EfMigrationsLockTable = "__EFMigrationsLock";

    /// <summary>How long a waiting process sleeps between attempts to take the lock file.</summary>
    internal static readonly TimeSpan LockRetryDelay = TimeSpan.FromSeconds(1);

    // Win32 ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION: the lock file is open in another process (or handle).
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;

    /// <summary>
    /// Applies all pending migrations to <paramref name="db"/>'s database, under the startup migration lock when the
    /// database is a file.
    /// </summary>
    public static async Task MigrateAsync(AppDbContext db, ILogger logger, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(logger);

        var connectionString = db.Database.GetConnectionString()
            ?? throw new InvalidOperationException("The AppDbContext has no connection string to migrate.");

        var databaseFile = GetDatabaseFilePath(connectionString);
        if (databaseFile == null)
        {
            LogMigratingWithoutLock(logger);
            await db.Database.MigrateAsync(cancellationToken);
            return;
        }

        var lockFile = databaseFile + LockFileSuffix;
        await using var fileLock = await AcquireLockFileAsync(lockFile, logger, cancellationToken);
        LogLockAcquired(logger, lockFile);

        // A database that does not exist yet (first install) cannot hold a stale row. Not opening it here also leaves
        // EF's own "create the database" path exactly as it was.
        if (File.Exists(databaseFile))
        {
            await RemoveStaleEfMigrationsLockAsync(db, logger, cancellationToken);
        }

        await db.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>
    /// The full path of the database file <paramref name="connectionString"/> opens, or null when it opens a
    /// database that exists only inside this process (in-memory, or SQLite's private temporary database). Mirrors
    /// how Microsoft.Data.Sqlite interprets the data source: plain paths (relative to the current directory),
    /// <c>|DataDirectory|</c>, and SQLite <c>file:</c> URIs.
    /// <para>FX-FINAL (final server review M-13, DEF-DBPATH): <c>DatabaseBackupService.ExtractDbPath</c> also reads the file from a
    /// connection string but answers differently on purpose (the raw data source, "app.db" when there is none, never null for an
    /// in-memory database). They are not merged here; a change to how a connection string is read belongs in both.</para>
    /// </summary>
    internal static string? GetDatabaseFilePath(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (builder.Mode == SqliteOpenMode.Memory)
            return null;

        var dataSource = builder.DataSource;
        if (string.IsNullOrEmpty(dataSource) || string.Equals(dataSource, ":memory:", StringComparison.Ordinal))
            return null;

        if (dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return GetUriDatabaseFilePath(dataSource);

        const string dataDirectoryToken = "|DataDirectory|";
        if (dataSource.StartsWith(dataDirectoryToken, StringComparison.OrdinalIgnoreCase))
        {
            var dataDirectory = AppDomain.CurrentDomain.GetData("DataDirectory") as string;
            if (string.IsNullOrEmpty(dataDirectory))
                dataDirectory = AppContext.BaseDirectory;
            dataSource = Path.Combine(dataDirectory, dataSource[dataDirectoryToken.Length..].TrimStart('\\', '/'));
        }

        return Path.GetFullPath(dataSource);
    }

    private static string? GetUriDatabaseFilePath(string uri)
    {
        var rest = uri["file:".Length..];
        var fragment = rest.IndexOf('#', StringComparison.Ordinal);
        if (fragment >= 0)
            rest = rest[..fragment];

        var queryStart = rest.IndexOf('?', StringComparison.Ordinal);
        var path = queryStart >= 0 ? rest[..queryStart] : rest;
        var query = queryStart >= 0 ? rest[(queryStart + 1)..] : string.Empty;

        foreach (var parameter in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(parameter, "mode=memory", StringComparison.OrdinalIgnoreCase)
                || string.Equals(parameter, "vfs=memdb", StringComparison.OrdinalIgnoreCase))
                return null;
        }

        // file://authority/path — SQLite accepts only an empty authority or "localhost".
        if (path.StartsWith("//", StringComparison.Ordinal))
        {
            var pathStart = path.IndexOf('/', 2);
            path = pathStart >= 0 ? path[pathStart..] : string.Empty;
        }

        path = Uri.UnescapeDataString(path);
        if (path.Length == 0 || string.Equals(path, ":memory:", StringComparison.Ordinal))
            return null;

        // file:///C:/data/app.db → "/C:/data/app.db": SQLite drops the slash before a Windows drive letter.
        if (OperatingSystem.IsWindows() && path.Length >= 3 && path[0] == '/' && char.IsAsciiLetter(path[1]) && path[2] == ':')
            path = path[1..];

        return Path.GetFullPath(path);
    }

    /// <summary>
    /// Opens <paramref name="lockFile"/> exclusively, waiting while another process (or handle) holds it. The
    /// returned stream IS the lock: disposing it — or the process ending in any way — releases it.
    /// </summary>
    internal static async Task<FileStream> AcquireLockFileAsync(string lockFile, ILogger logger, CancellationToken cancellationToken)
    {
        var waitLogged = false;
        while (true)
        {
            try
            {
                return new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (IsHeldElsewhere(ex))
            {
                if (!waitLogged)
                {
                    LogWaitingForLock(logger, lockFile);
                    waitLogged = true;
                }

                await Task.Delay(LockRetryDelay, cancellationToken);
            }
        }
    }

    private static bool IsHeldElsewhere(IOException ex)
    {
        var win32Error = ex.HResult & 0xFFFF;
        return win32Error is ErrorSharingViolation or ErrorLockViolation;
    }

    /// <summary>
    /// Deletes EF Core's migration lock row. Only called while holding the lock file, which proves that no live
    /// process is applying migrations, so any row present was left by a process that ended mid-migration.
    /// </summary>
    private static async Task RemoveStaleEfMigrationsLockAsync(AppDbContext db, ILogger logger, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using (var exists = connection.CreateCommand())
            {
                exists.CommandText =
                    $"SELECT COUNT(*) FROM \"sqlite_master\" WHERE \"type\" = 'table' AND \"name\" = '{EfMigrationsLockTable}';";
                if (Convert.ToInt64(await exists.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture) == 0)
                    return;
            }

            string? lockedAt;
            await using (var read = connection.CreateCommand())
            {
                read.CommandText = $"SELECT \"Timestamp\" FROM \"{EfMigrationsLockTable}\" ORDER BY \"Id\" LIMIT 1;";
                lockedAt = await read.ExecuteScalarAsync(cancellationToken) as string;
            }

            await using var delete = connection.CreateCommand();
            delete.CommandText = $"DELETE FROM \"{EfMigrationsLockTable}\";";
            var removed = await delete.ExecuteNonQueryAsync(cancellationToken);
            if (removed > 0)
            {
                LogStaleEfLockRemoved(logger, removed, lockedAt ?? "(unknown)");
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    // EventIds 19000-19099: Data/StartupMigrator.cs (docs/reference/LOGGING-CONVENTIONS.md).

    [LoggerMessage(EventId = 19000, Level = LogLevel.Information,
        Message = "Startup migration lock acquired: {LockFile}")]
    private static partial void LogLockAcquired(ILogger logger, string lockFile);

    [LoggerMessage(EventId = 19001, Level = LogLevel.Warning,
        Message = "Another process holds the startup migration lock {LockFile}; waiting until it finishes applying migrations")]
    private static partial void LogWaitingForLock(ILogger logger, string lockFile);

    [LoggerMessage(EventId = 19002, Level = LogLevel.Warning,
        Message = "Removed a stale EF Core migration lock ({Rows} row(s), taken at {LockedAt}) left by a process that ended while applying migrations; applying migrations now")]
    private static partial void LogStaleEfLockRemoved(ILogger logger, int rows, string lockedAt);

    [LoggerMessage(EventId = 19003, Level = LogLevel.Information,
        Message = "In-memory database: applying migrations without the startup migration lock")]
    private static partial void LogMigratingWithoutLock(ILogger logger);
}
