using System.Globalization;
using System.Text.RegularExpressions;

namespace ShiftManager.Services.Backup;

/// <summary>
/// PT-29 (R171): the kinds of backup file the application writes into the Backups folder. Each kind has its own
/// retention rule (<see cref="BackupRetentionPolicy"/>) and its own counter: nothing a nightly run keeps can push a
/// manual copy out, and the other way round.
/// </summary>
public enum BackupClass
{
    /// <summary><c>app.db.backup-{yyyyMMdd-HHmmss}-{reason}</c>: written by <c>DatabaseBackupService</c> (startup and nightly).</summary>
    Nightly,

    /// <summary><c>backup_{yyyyMMdd_HHmmss}.db</c>: the Owner Backup page's "Create new backup".</summary>
    Manual,

    /// <summary><c>pre_restore_{yyyyMMdd_HHmmss}.db</c>: the copy of the live database taken just before a restore.</summary>
    PreRestore,

    /// <summary><c>pre_purge_{yyyyMMdd_HHmmss}.db</c>: the copy taken by the data purge.</summary>
    PrePurge,

    /// <summary><c>app.db.pre-migration-{yyyyMMdd-HHmmss}</c>: taken on application start before a migration (Q27 = B: never zipped).</summary>
    PreMigration,
}

/// <summary>One backup file as the retention policy sees it (no directory: the policy is pure).</summary>
/// <param name="Name">File name including any extension (<c>.zip</c>, <c>.enc</c>, <c>.db</c>).</param>
/// <param name="Class">The kind of backup.</param>
/// <param name="TimestampLocal">Local time the backup was taken: parsed from the name, the file's write time if the name carries none.</param>
/// <param name="SizeBytes">File size.</param>
public sealed record BackupFileEntry(string Name, BackupClass Class, DateTime TimestampLocal, long SizeBytes);

/// <summary>Names of the files in the Backups folder: which kind they are and when they were taken.</summary>
public static class BackupFileNames
{
    public const string NightlyPrefix = "app.db.backup-";
    public const string PreMigrationPrefix = "app.db.pre-migration-";
    public const string ManualPrefix = "backup_";
    public const string PreRestorePrefix = "pre_restore_";
    public const string PrePurgePrefix = "pre_purge_";

    public const string ZipExtension = ".zip";

    /// <summary>Scratch file of a restore (an extracted or decrypted backup); never listed, swept when stale.</summary>
    public const string RestoreTempExtension = ".restoretmp";

    /// <summary>A zip that is still being written; renamed to <c>.zip</c> only after it verified.</summary>
    public const string ZipTempExtension = ".zip.tmp";

    private static readonly Regex TimestampPattern = new(
        @"(?<d>\d{8})[-_](?<t>\d{6})", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));

    /// <summary>The kind of backup a file name is, or <c>null</c> for anything the application does not write as a backup
    /// (those files are never touched by retention). WAL/SHM side files and scratch files are not backups either.</summary>
    public static BackupClass? ClassOf(string fileName)
    {
        if (string.IsNullOrEmpty(fileName) || IsSidecar(fileName) || IsTemporary(fileName))
            return null;
        if (fileName.StartsWith(NightlyPrefix, StringComparison.OrdinalIgnoreCase)) return BackupClass.Nightly;
        if (fileName.StartsWith(PreMigrationPrefix, StringComparison.OrdinalIgnoreCase)) return BackupClass.PreMigration;
        if (fileName.StartsWith(ManualPrefix, StringComparison.OrdinalIgnoreCase)) return BackupClass.Manual;
        if (fileName.StartsWith(PreRestorePrefix, StringComparison.OrdinalIgnoreCase)) return BackupClass.PreRestore;
        if (fileName.StartsWith(PrePurgePrefix, StringComparison.OrdinalIgnoreCase)) return BackupClass.PrePurge;
        return null;
    }

    /// <summary>The local time embedded in a backup file name (<c>yyyyMMdd-HHmmss</c> or <c>yyyyMMdd_HHmmss</c>), or <c>null</c>.</summary>
    public static DateTime? TimestampOf(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        try
        {
            var m = TimestampPattern.Match(fileName);
            if (!m.Success) return null;
            return DateTime.TryParseExact(m.Groups["d"].Value + m.Groups["t"].Value, "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var ts)
                ? ts
                : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>A <c>-wal</c> / <c>-shm</c> side file written next to a copied (not <c>VACUUM INTO</c>) backup.</summary>
    public static bool IsSidecar(string fileName) =>
        fileName.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);

    /// <summary>A scratch file this feature creates and removes itself.</summary>
    public static bool IsTemporary(string fileName) =>
        fileName.EndsWith(RestoreTempExtension, StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(ZipTempExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The zip a backup file is compressed into: the file's own name plus <c>.zip</c>, one entry named like the file.</summary>
    public static string ZipNameFor(string fileName) => fileName + ZipExtension;
}
