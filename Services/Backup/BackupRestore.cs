using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Backup;

/// <summary>Why a backup file cannot be used as a restore source. Nothing has been changed when one of these is thrown.</summary>
public enum BackupRestoreFailure
{
    /// <summary>The (extracted or decrypted) file is not a SQLite database.</summary>
    NotASqliteDatabase,

    /// <summary>A zip entry's name is a path (zip-slip), rooted, or contains <c>..</c>.</summary>
    UnsafeZipEntry,

    /// <summary>The zip does not hold exactly one file.</summary>
    UnexpectedZipContent,

    /// <summary>The backup is encrypted and <c>Backup:EncryptionPassphrase</c> is not configured.</summary>
    PassphraseMissing,

    /// <summary>The configured passphrase does not decrypt the backup.</summary>
    WrongPassphrase,

    /// <summary>SQLite's integrity check of the extracted database failed.</summary>
    IntegrityCheckFailed,
}

public sealed class BackupRestoreException : Exception
{
    public BackupRestoreException(BackupRestoreFailure reason, string message) : base(message) => Reason = reason;

    public BackupRestoreFailure Reason { get; }
}

/// <summary>A plain SQLite file ready to overwrite the live database. Disposing deletes it when it is a scratch copy.</summary>
public sealed class PreparedRestoreSource : IDisposable
{
    public PreparedRestoreSource(string plainPath, bool isTemporary)
    {
        PlainPath = plainPath;
        IsTemporary = isTemporary;
    }

    public string PlainPath { get; }

    /// <summary>True when <see cref="PlainPath"/> is a scratch file extracted/decrypted for this restore (deleted on dispose);
    /// false when it is the backup file itself.</summary>
    public bool IsTemporary { get; }

    public void Dispose()
    {
        if (IsTemporary)
            BackupRestoreSource.DeleteScratch(PlainPath, logger: null);
    }
}

/// <summary>
/// Size limits for extracting a restore zip (a planted zip must not fill the Backups volume). A deflate bomb compresses by
/// up to ~1000:1, so a compression-ratio limit would also refuse a legitimate, mostly-zeroed database: the limits are an
/// absolute cap, the free space of the volume, and the rule that the entry is exactly as large as it declares.
/// </summary>
/// <param name="MaxEntryBytes">Largest uncompressed entry accepted (default 20 GiB, far above any database this application holds).</param>
/// <param name="FreeSpaceOf">Free bytes on the volume of a folder, or <c>null</c> if unknown; default reads the drive. The entry must fit twice (the extracted copy and the safety copy of the live database).</param>
public sealed record BackupRestoreLimits(
    long MaxEntryBytes = 20L * 1024 * 1024 * 1024,
    Func<string, long?>? FreeSpaceOf = null);

/// <summary>PT-29: turns any backup file the Backups folder can hold (<c>.zip</c>, <c>.enc</c>, <c>.db</c> or the bare nightly name) into a plain SQLite file.</summary>
public static class BackupRestoreSource
{
    private static readonly System.Buffers.SearchValues<char> NotAPlainFileName = System.Buffers.SearchValues.Create("/\\:\0");

    private static readonly byte[] SqliteHeader = System.Text.Encoding.ASCII.GetBytes("SQLite format 3\0");

    /// <param name="backupPath">The backup file.</param>
    /// <param name="tempDirectory">Where a scratch copy goes (the Backups folder).</param>
    /// <param name="passphrase"><c>Backup:EncryptionPassphrase</c>, needed only for encrypted backups.</param>
    /// <param name="limits">Extraction size limits; <c>null</c> = the defaults.</param>
    /// <param name="cancellationToken">Cancels the extraction / decryption.</param>
    /// <exception cref="BackupRestoreException">The file cannot be used; nothing was changed.</exception>
    public static async Task<PreparedRestoreSource> PrepareAsync(
        string backupPath, string tempDirectory, string? passphrase, BackupRestoreLimits? limits = null, CancellationToken cancellationToken = default)
    {
        var name = Path.GetFileName(backupPath);
        var scratch = new List<string>();
        limits ??= new BackupRestoreLimits();
        try
        {
            string plain;
            var temporary = true;
            var decrypted = false;

            if (name.EndsWith(BackupFileNames.ZipExtension, StringComparison.OrdinalIgnoreCase))
            {
                var (extracted, entryName) = await ExtractOnlyEntryAsync(backupPath, tempDirectory, limits, scratch, cancellationToken).ConfigureAwait(false);
                if (entryName.EndsWith(".enc", StringComparison.OrdinalIgnoreCase))
                {
                    plain = await DecryptAsync(extracted, tempDirectory, passphrase, scratch, cancellationToken).ConfigureAwait(false);
                    DeleteScratch(extracted, logger: null);
                    scratch.Remove(extracted);
                    decrypted = true;
                }
                else
                {
                    plain = extracted;
                }
            }
            else if (name.EndsWith(".enc", StringComparison.OrdinalIgnoreCase))
            {
                plain = await DecryptAsync(backupPath, tempDirectory, passphrase, scratch, cancellationToken).ConfigureAwait(false);
                decrypted = true;
            }
            else
            {
                plain = backupPath;
                temporary = false;
            }

            CheckHeader(plain, decrypted);
            CheckIntegrity(plain, deleteNewSideFiles: !temporary);

            return new PreparedRestoreSource(plain, temporary);
        }
        catch
        {
            foreach (var path in scratch)
                DeleteScratch(path, logger: null);
            throw;
        }
    }

    /// <summary>Deletes a scratch file and the side files SQLite may have made next to it. Never throws.</summary>
    internal static void DeleteScratch(string path, ILogger? logger)
    {
        foreach (var candidate in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
        {
            try
            {
                if (File.Exists(candidate))
                    File.Delete(candidate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (logger != null)
                    BackupLog.RestoreScratchNotDeleted(logger, ex, Path.GetFileName(candidate));
                // otherwise: a stale scratch file is swept by the next retention pass
            }
        }
    }

    private static string NewScratchPath(string tempDirectory) =>
        Path.Combine(tempDirectory, "restore_" + Guid.NewGuid().ToString("N") + BackupFileNames.RestoreTempExtension);

    private static async Task<(string Path, string EntryName)> ExtractOnlyEntryAsync(
        string zipPath, string tempDirectory, BackupRestoreLimits limits, List<string> scratch, CancellationToken ct)
    {
        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(zipPath);
        }
        catch (InvalidDataException ex)
        {
            throw new BackupRestoreException(BackupRestoreFailure.UnexpectedZipContent, "The file is not a valid zip archive: " + ex.Message);
        }

        using (zip)
        {
            if (zip.Entries.Count != 1)
                throw new BackupRestoreException(BackupRestoreFailure.UnexpectedZipContent,
                    $"A backup zip must hold exactly one file; this one holds {zip.Entries.Count}.");

            var entry = zip.Entries[0];
            var full = entry.FullName;
            if (string.IsNullOrEmpty(entry.Name))
                throw new BackupRestoreException(BackupRestoreFailure.UnexpectedZipContent, "The zip holds a folder, not a backup file.");

            // Zip-slip: the entry name is only ever compared and inspected, never used to build a path (the scratch file
            // gets a name of our own), but a name that is a path is a sign of a hostile or foreign archive: refuse it.
            if (!string.Equals(full, entry.Name, StringComparison.Ordinal)
                || full.Contains("..", StringComparison.Ordinal)
                || full.AsSpan().IndexOfAny(NotAPlainFileName) >= 0
                || Path.IsPathRooted(full))
                throw new BackupRestoreException(BackupRestoreFailure.UnsafeZipEntry, "The zip entry name is not a plain file name.");

            // Size limits (PT-29 fix round 1, M-1): a planted zip must not fill the Backups volume, which may also hold the database.
            // The copy below is bounded by the declared size as well: .NET's inflater already stops there, this keeps the bound
            // independent of that runtime detail.
            var declared = entry.Length;
            if (declared > limits.MaxEntryBytes)
                throw new BackupRestoreException(BackupRestoreFailure.UnexpectedZipContent,
                    $"The backup inside the zip is {declared / (1024 * 1024)} MB, more than the {limits.MaxEntryBytes / (1024 * 1024)} MB limit.");
            var free = FreeSpace(limits, tempDirectory);
            if (free is long freeBytes && declared > freeBytes / 2)
                throw new BackupRestoreException(BackupRestoreFailure.UnexpectedZipContent,
                    $"There is not enough free space to restore it: the backup is {declared / (1024 * 1024)} MB and needs room for itself and for a copy of the current database, {freeBytes / (1024 * 1024)} MB is free.");

            var target = NewScratchPath(tempDirectory);
            scratch.Add(target);
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                await using var input = entry.Open();
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                long copied = 0;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    copied += read;
                    if (copied > declared)
                        throw new BackupRestoreException(BackupRestoreFailure.UnexpectedZipContent, "The zip entry is larger than it declares.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }
            catch (InvalidDataException ex)
            {
                throw new BackupRestoreException(BackupRestoreFailure.UnexpectedZipContent, "The zip entry is damaged: " + ex.Message);
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }

            return (target, full);
        }
    }

    private static long? FreeSpace(BackupRestoreLimits limits, string directory)
    {
        try
        {
            if (limits.FreeSpaceOf is { } reader)
                return reader(directory);
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;   // unknown (a network share, say): the cap and the declared-size rule still apply
        }
    }

    private static async Task<string> DecryptAsync(
        string encryptedPath, string tempDirectory, string? passphrase, List<string> scratch, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(passphrase))
            throw new BackupRestoreException(BackupRestoreFailure.PassphraseMissing,
                "This backup is encrypted and Backup:EncryptionPassphrase is not configured.");

        var target = NewScratchPath(tempDirectory);
        scratch.Add(target);
        try
        {
            await BackupCrypto.DecryptFileAsync(encryptedPath, target, passphrase, ct).ConfigureAwait(false);
        }
        catch (CryptographicException)
        {
            throw new BackupRestoreException(BackupRestoreFailure.WrongPassphrase,
                "The backup could not be decrypted: wrong passphrase or damaged file.");
        }

        return target;
    }

    private static void CheckHeader(string path, bool decrypted)
    {
        var header = new byte[SqliteHeader.Length];
        int read;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            read = stream.Read(header, 0, header.Length);

        if (read == header.Length && header.AsSpan().SequenceEqual(SqliteHeader))
            return;

        throw decrypted
            ? new BackupRestoreException(BackupRestoreFailure.WrongPassphrase, "The backup decrypted to something that is not a database: wrong passphrase or damaged file.")
            : new BackupRestoreException(BackupRestoreFailure.NotASqliteDatabase, "The file is not a SQLite database.");
    }

    /// <summary>
    /// <c>PRAGMA integrity_check</c> on the source, read-only so a backup file is never modified (PT-29 fix round 1, M-2: a
    /// plain <c>.db</c> is checked too). Opening a WAL-mode file can make SQLite create <c>-wal</c>/<c>-shm</c> files next to it;
    /// when <paramref name="deleteNewSideFiles"/> is set, the ones this check created are removed again.
    /// </summary>
    private static void CheckIntegrity(string path, bool deleteNewSideFiles)
    {
        var sideFiles = new[] { path + "-wal", path + "-shm" };
        var existedBefore = sideFiles.Select(File.Exists).ToArray();
        string? result;
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            using var conn = new SqliteConnection(cs);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            result = cmd.ExecuteScalar()?.ToString();
        }
        catch (SqliteException ex)
        {
            throw new BackupRestoreException(BackupRestoreFailure.IntegrityCheckFailed, "The database in the backup is damaged: " + ex.Message);
        }
        finally
        {
            if (deleteNewSideFiles)
            {
                for (var i = 0; i < sideFiles.Length; i++)
                {
                    try
                    {
                        if (!existedBefore[i] && File.Exists(sideFiles[i]))
                            File.Delete(sideFiles[i]);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // an empty side file the check made; harmless, and never mistaken for a backup
                    }
                }
            }
        }

        if (!string.Equals(result, "ok", StringComparison.Ordinal))
            throw new BackupRestoreException(BackupRestoreFailure.IntegrityCheckFailed, "The database in the backup failed SQLite's integrity check.");
    }
}

/// <summary>What a database restore did.</summary>
/// <param name="PreRestoreBackupPath">The copy of the database as it was before the restore (a zip unless zipping failed).</param>
/// <param name="PreRestoreZipped">Whether that copy was zipped.</param>
public sealed record DatabaseRestoreResult(string PreRestoreBackupPath, bool PreRestoreZipped);

/// <summary>PT-29: the restore itself: prepare the source, copy the live database aside, overwrite it, zip the copy and prune.</summary>
public static class DatabaseRestorer
{
    /// <exception cref="BackupRestoreException">The backup cannot be used: raised before anything is touched.</exception>
    public static Task<DatabaseRestoreResult> RestoreAsync(
        string dbPath,
        string connectionString,
        string backupFilePath,
        string backupsFolder,
        string? passphrase,
        BackupRetentionOptions retention,
        ILogger logger,
        CancellationToken cancellationToken = default) =>
        RestoreCoreAsync(dbPath, connectionString, backupFilePath, backupsFolder, passphrase, retention, logger, copyAside: null, cancellationToken);

    /// <summary><see cref="RestoreAsync"/> with a test seam: <c>copyAside</c> copies the live database to the safety-copy file (null = a plain stream copy).</summary>
    internal static async Task<DatabaseRestoreResult> RestoreCoreAsync(
        string dbPath,
        string connectionString,
        string backupFilePath,
        string backupsFolder,
        string? passphrase,
        BackupRetentionOptions retention,
        ILogger logger,
        Func<string, FileStream, Task>? copyAside,
        CancellationToken cancellationToken)
    {
        // Step 0: make a plain, verified SQLite file out of whatever the backup is. A bad backup stops here, with the
        // live database and the Backups folder exactly as they were.
        using var source = await BackupRestoreSource.PrepareAsync(backupFilePath, backupsFolder, passphrase, cancellationToken: cancellationToken).ConfigureAwait(false);

        // Step 1: checkpoint the WAL so pending writes are in the main file.
        try
        {
            using var checkpointConn = new SqliteConnection(connectionString);
            checkpointConn.Open();
            using var checkpointCmd = checkpointConn.CreateCommand();
            checkpointCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            checkpointCmd.ExecuteNonQuery();
            BackupLog.RestoreCheckpointed(logger);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            BackupLog.RestoreCheckpointFailed(logger, ex);
        }

        // Step 2: release ALL pooled SQLite file handles (critical on Windows).
        SqliteConnection.ClearAllPools();

        // Steps 3-4 are not cancellable: a restore stopped half-way through the overwrite would leave a torn database.
        // Step 3: copy the current database aside before restoring.
        var preRestorePath = string.Empty;
        if (File.Exists(dbPath))
        {
            preRestorePath = Path.Combine(backupsFolder, $"pre_restore_{DateTime.Now:yyyyMMdd_HHmmss}.db");
            var createdCopy = false;
            try
            {
                using var live = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
                using var copy = new FileStream(preRestorePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
                createdCopy = true;
                if (copyAside is null)
                    await live.CopyToAsync(copy, CancellationToken.None).ConfigureAwait(false);
                else
                    await copyAside(dbPath, copy).ConfigureAwait(false);
            }
            catch
            {
                // A half-written safety copy must not stay: as the newest of its kind it would be kept (and zipped) in place
                // of a good one. Only a file this call created is deleted (CreateNew refuses to touch an existing one).
                // The streams are closed here: the using scope above has ended.
                if (createdCopy)
                    BackupRestoreSource.DeleteScratch(preRestorePath, logger);
                throw;
            }
        }

        // Step 4: overwrite the live database file with the restored one.
        using (var from = new FileStream(source.PlainPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true))
        using (var to = new FileStream(dbPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        {
            await from.CopyToAsync(to, CancellationToken.None).ConfigureAwait(false);
        }

        // Step 5: stale WAL/SHM files of the old database must go.
        foreach (var (suffix, kind) in new[] { ("-wal", "WAL"), ("-shm", "SHM") })
        {
            var side = dbPath + suffix;
            try
            {
                if (File.Exists(side))
                    File.Delete(side);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                BackupLog.RestoreSideFileNotDeleted(logger, ex, kind);
            }
        }

        // Step 6: zip the safety copy and prune the Backups folder; the file just restored from is never pruned.
        if (preRestorePath.Length == 0)
            return new DatabaseRestoreResult(string.Empty, false);

        var finalized = await BackupFinalizer.ZipAndPruneAsync(
            preRestorePath, retention, logger, new[] { Path.GetFileName(backupFilePath) }, cancellationToken: cancellationToken).ConfigureAwait(false);
        return new DatabaseRestoreResult(finalized.FinalPath, finalized.Zipped);
    }
}
