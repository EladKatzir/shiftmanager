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

    // PT-29 fix round 1 (I-3): the EXACT names the application writes, anchored. A file somebody put in the folder by hand
    // (backup_old.db, backup_notes.txt, pre_purge_x.db) is not one of ours and is never counted, zipped or deleted.
    private const RegexOptions NamePatternOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly TimeSpan NamePatternTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary><c>app.db.backup-{yyyyMMdd-HHmmss}-{reason}[.enc][.zip]</c>; the reason is what <c>DatabaseBackupService</c> keeps (letters, digits, hyphens).</summary>
    private static readonly Regex NightlyPattern = new(
        @"^app\.db\.backup-\d{8}-\d{6}-[\p{L}\p{N}-]+(\.enc)?(\.zip)?$", NamePatternOptions, NamePatternTimeout);

    /// <summary><c>app.db.pre-migration-{yyyyMMdd-HHmmss}</c>, never zipped (Q27 = B).</summary>
    private static readonly Regex PreMigrationPattern = new(
        @"^app\.db\.pre-migration-\d{8}-\d{6}$", NamePatternOptions, NamePatternTimeout);

    /// <summary><c>backup_</c> / <c>pre_restore_</c> / <c>pre_purge_</c> + <c>{yyyyMMdd_HHmmss}.db[.zip]</c>.</summary>
    private static readonly Regex StampedDbPattern = new(
        @"^(?<kind>backup|pre_restore|pre_purge)_\d{8}_\d{6}\.db(\.zip)?$", NamePatternOptions, NamePatternTimeout);

    /// <summary>The kind of backup a file name is, or <c>null</c> for anything that is not EXACTLY a name the application writes
    /// (those files are never touched by retention). WAL/SHM side files and scratch files are not backups either, and neither
    /// is a name whose date or time is not a real one.</summary>
    public static BackupClass? ClassOf(string fileName)
    {
        if (string.IsNullOrEmpty(fileName) || IsSidecar(fileName) || IsTemporary(fileName))
            return null;

        try
        {
            BackupClass? kind = null;
            if (NightlyPattern.IsMatch(fileName))
                kind = BackupClass.Nightly;
            else if (PreMigrationPattern.IsMatch(fileName))
                kind = BackupClass.PreMigration;
            else
            {
                var m = StampedDbPattern.Match(fileName);
                if (m.Success)
                    kind = m.Groups["kind"].Value.ToLowerInvariant() switch
                    {
                        "backup" => BackupClass.Manual,
                        "pre_restore" => BackupClass.PreRestore,
                        _ => BackupClass.PrePurge,
                    };
            }

            return kind is not null && TimestampOf(fileName) is not null ? kind : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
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

    /// <summary>A new, unused path for a backup of <paramref name="kind"/> in <paramref name="directory"/>; see the internal overload.</summary>
    public static string NewPath(string directory, BackupClass kind, DateTime nowLocal, string? reason = null) =>
        throw new NotImplementedException();

    /// <summary>Test seam: <paramref name="randomHex"/> supplies the random part of the name.</summary>
    internal static string NewPath(string directory, BackupClass kind, DateTime nowLocal, string? reason, Func<string> randomHex) =>
        throw new NotImplementedException();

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
