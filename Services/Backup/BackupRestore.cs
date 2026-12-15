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

    public void Dispose() => throw new NotImplementedException();
}

/// <summary>PT-29: turns any backup file the Backups folder can hold (<c>.zip</c>, <c>.enc</c>, <c>.db</c> or the bare nightly name) into a plain SQLite file.</summary>
public static class BackupRestoreSource
{
    /// <param name="backupPath">The backup file.</param>
    /// <param name="tempDirectory">Where a scratch copy goes (the Backups folder).</param>
    /// <param name="passphrase"><c>Backup:EncryptionPassphrase</c>, needed only for encrypted backups.</param>
    /// <exception cref="BackupRestoreException">The file cannot be used; nothing was changed.</exception>
    public static Task<PreparedRestoreSource> PrepareAsync(
        string backupPath, string tempDirectory, string? passphrase, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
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
        throw new NotImplementedException();
}
