using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ShiftManager.Services.Backup;

/// <summary>
/// PT-29 (R171): the kinds of backup file the application writes into the Backups folder. Each kind has its own
/// retention rule (<see cref="BackupRetentionPolicy"/>) and its own counter: nothing a nightly run keeps can push a
/// manual copy out, and the other way round.
/// </summary>
public enum BackupClass
{
    /// <summary><c>app.db.backup-{yyyyMMdd-HHmmss}[-{fff}-{random}]-{reason}</c>: written by <c>DatabaseBackupService</c> (startup and nightly).</summary>
    Nightly,

    /// <summary><c>backup_{yyyyMMdd_HHmmss}[-{fff}-{random}].db</c>: the Owner Backup page's "Create new backup".</summary>
    Manual,

    /// <summary><c>pre_restore_{yyyyMMdd_HHmmss}[-{fff}-{random}].db</c>: the copy of the live database taken just before a restore.</summary>
    PreRestore,

    /// <summary><c>pre_purge_{yyyyMMdd_HHmmss}[-{fff}-{random}].db</c>: the copy taken by the data purge.</summary>
    PrePurge,

    /// <summary><c>app.db.pre-migration-{yyyyMMdd-HHmmss}[-{fff}-{random}]</c>: taken on application start before a migration (Q27 = B: never zipped).</summary>
    PreMigration,

    /// <summary>
    /// <c>app.db.unverified-{yyyyMMdd-HHmmss}[-{fff}-{random}]-{reason}</c>: a nightly / startup backup that failed its integrity check (PT-29 D15).
    /// Kept for inspection under a name of its own, with its own counter: it never wins a daily / weekly / monthly slot of the
    /// verified <see cref="Nightly"/> backups and never ages one of them out.
    /// </summary>
    Unverified,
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
    public const string UnverifiedPrefix = "app.db.unverified-";
    public const string PreMigrationPrefix = "app.db.pre-migration-";
    public const string ManualPrefix = "backup_";
    public const string PreRestorePrefix = "pre_restore_";
    public const string PrePurgePrefix = "pre_purge_";

    public const string ZipExtension = ".zip";

    /// <summary>Scratch file of a restore (an extracted or decrypted backup); never listed, swept when stale.</summary>
    public const string RestoreTempExtension = ".restoretmp";

    /// <summary>A zip that is still being written; renamed to <c>.zip</c> only after it verified.</summary>
    public const string ZipTempExtension = ".zip.tmp";

    /// <summary>Names written since the unique-name change carry <c>-{fff}-{6 hex digits}</c> after the time (milliseconds and a random part, so two
    /// backups of the same second never share a name); older names have only the seconds.</summary>
    private static readonly Regex TimestampPattern = new(
        @"(?<d>\d{8})[-_](?<t>\d{6})(?:-(?<ms>\d{3})-[0-9a-f]{6}(?![0-9a-z]))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));

    private const int RandomHexDigits = 6;
    private const int ScratchHexDigits = 16;
    private const int MaxNameAttempts = 20;

    // PT-29 fix round 1 (I-3): the EXACT names the application writes, anchored. A file somebody put in the folder by hand
    // (backup_old.db, backup_notes.txt, pre_purge_x.db) is not one of ours and is never counted, zipped or deleted.
    private const RegexOptions NamePatternOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly TimeSpan NamePatternTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary><c>app.db.backup-{yyyyMMdd-HHmmss}[-{fff}-{random}]-{reason}[.enc][.zip]</c>; the reason is what <c>DatabaseBackupService</c> keeps (letters, digits, hyphens).</summary>
    private static readonly Regex NightlyPattern = new(
        @"^app\.db\.backup-\d{8}-\d{6}(-\d{3}-[0-9a-f]{6})?-[\p{L}\p{N}-]+(\.enc)?(\.zip)?$", NamePatternOptions, NamePatternTimeout);

    /// <summary><c>app.db.unverified-{yyyyMMdd-HHmmss}[-{fff}-{random}]-{reason}[.enc][.zip]</c>: a distinct prefix, so a verified nightly whose reason happens to say "unverified" is never mistaken for one.</summary>
    private static readonly Regex UnverifiedPattern = new(
        @"^app\.db\.unverified-\d{8}-\d{6}(-\d{3}-[0-9a-f]{6})?-[\p{L}\p{N}-]+(\.enc)?(\.zip)?$", NamePatternOptions, NamePatternTimeout);

    /// <summary>What <c>BackupRestore</c> writes while it extracts or decrypts a backup: <c>restore_{Guid "N"}.restoretmp</c>.</summary>
    private static readonly Regex RestoreScratchPattern = new(
        @"^restore_[0-9a-f]{32}\.restoretmp$", NamePatternOptions, NamePatternTimeout);

    /// <summary>What <c>BackupZipper</c> writes while it builds a zip: <c>{backup file}.zip.{16 hex}.tmp</c>; the backup file part must itself be a name we write.</summary>
    private static readonly Regex ZipScratchPattern = new(
        @"^(?<base>.+)\.zip\.[0-9a-f]{16}\.tmp$", NamePatternOptions, NamePatternTimeout);

    /// <summary><c>app.db.pre-migration-{yyyyMMdd-HHmmss}[-{fff}-{random}]</c>, never zipped (Q27 = B).</summary>
    private static readonly Regex PreMigrationPattern = new(
        @"^app\.db\.pre-migration-\d{8}-\d{6}(-\d{3}-[0-9a-f]{6})?$", NamePatternOptions, NamePatternTimeout);

    /// <summary><c>backup_</c> / <c>pre_restore_</c> / <c>pre_purge_</c> + <c>{yyyyMMdd_HHmmss}[-{fff}-{random}].db[.zip]</c>.</summary>
    private static readonly Regex StampedDbPattern = new(
        @"^(?<kind>backup|pre_restore|pre_purge)_\d{8}_\d{6}(-\d{3}-[0-9a-f]{6})?\.db(\.zip)?$", NamePatternOptions, NamePatternTimeout);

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
            else if (UnverifiedPattern.IsMatch(fileName))
                kind = BackupClass.Unverified;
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

    /// <summary>The local time embedded in a backup file name (<c>yyyyMMdd-HHmmss</c> or <c>yyyyMMdd_HHmmss</c>, plus the milliseconds a new name carries), or <c>null</c>.</summary>
    public static DateTime? TimestampOf(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        try
        {
            var m = TimestampPattern.Match(fileName);
            if (!m.Success) return null;
            if (!DateTime.TryParseExact(m.Groups["d"].Value + m.Groups["t"].Value, "yyyyMMddHHmmss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var ts))
                return null;
            return m.Groups["ms"].Success ? ts.AddMilliseconds(int.Parse(m.Groups["ms"].Value, CultureInfo.InvariantCulture)) : ts;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// A new path for a backup of <paramref name="kind"/> in <paramref name="directory"/> that no file uses yet. The name carries
    /// the time down to the millisecond and a random part (<c>-{fff}-{6 hex digits}</c> after the seconds), so two backups
    /// of the same second never share a name, and it is checked against the folder: a name whose file, or whose
    /// <c>.zip</c> / <c>.enc</c> form, already exists is never returned, so a backup can never overwrite another.
    /// </summary>
    /// <param name="directory">The Backups folder the file is going to be written into.</param>
    /// <param name="kind">Which kind of backup the file is.</param>
    /// <param name="nowLocal">The local time to put in the name.</param>
    /// <param name="reason">The reason part of a nightly or unverified name (<c>scheduled</c>, <c>startup</c>); ignored for the other kinds.</param>
    /// <exception cref="IOException">Every candidate was taken (practically impossible).</exception>
    public static string NewPath(string directory, BackupClass kind, DateTime nowLocal, string? reason = null) =>
        NewPath(directory, kind, nowLocal, reason, RandomHex);

    /// <summary>Test seam: <paramref name="randomHex"/> supplies the random part of the name.</summary>
    internal static string NewPath(string directory, BackupClass kind, DateTime nowLocal, string? reason, Func<string> randomHex)
    {
        for (var attempt = 0; attempt < MaxNameAttempts; attempt++)
        {
            var path = Path.Combine(directory, NewFileName(kind, nowLocal, reason, randomHex()));
            if (!IsTaken(path))
                return path;
        }

        throw new IOException($"No unused backup file name could be found in {directory}.");
    }

    private static string NewFileName(BackupClass kind, DateTime nowLocal, string? reason, string hex)
    {
        var millis = nowLocal.Millisecond.ToString("D3", CultureInfo.InvariantCulture);
        var dashed = nowLocal.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + millis + "-" + hex;
        var underscored = nowLocal.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "-" + millis + "-" + hex;
        return kind switch
        {
            BackupClass.Nightly => NightlyPrefix + dashed + "-" + (string.IsNullOrEmpty(reason) ? "manual" : reason),
            BackupClass.Unverified => UnverifiedPrefix + dashed + "-" + (string.IsNullOrEmpty(reason) ? "manual" : reason),
            BackupClass.PreMigration => PreMigrationPrefix + dashed,
            BackupClass.Manual => ManualPrefix + underscored + ".db",
            BackupClass.PreRestore => PreRestorePrefix + underscored + ".db",
            BackupClass.PrePurge => PrePurgePrefix + underscored + ".db",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    private static bool IsTaken(string path) =>
        File.Exists(path) || File.Exists(path + ZipExtension) || File.Exists(path + ".enc") || File.Exists(path + ".enc" + ZipExtension);

    private static string RandomHex() =>
        RandomNumberGenerator.GetInt32(1 << (4 * RandomHexDigits)).ToString("x" + RandomHexDigits, CultureInfo.InvariantCulture);

    private static string RandomHex(int digits) =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes((digits + 1) / 2)).ToLowerInvariant()[..digits];

    /// <summary>A <c>-wal</c> / <c>-shm</c> side file written next to a copied (not <c>VACUUM INTO</c>) backup.</summary>
    public static bool IsSidecar(string fileName) =>
        fileName.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);

    /// <summary>A name that looks like a scratch file of this feature (never listed or counted as a backup). Broad on purpose: only
    /// <see cref="IsOurScratchFile"/> says a file may be deleted.</summary>
    public static bool IsTemporary(string fileName) =>
        fileName.EndsWith(RestoreTempExtension, StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(ZipTempExtension, StringComparison.OrdinalIgnoreCase)
        || IsOurScratchFile(fileName);

    /// <summary>
    /// A scratch file this feature itself wrote: <c>restore_{32 hex}.restoretmp</c> (an extracted or decrypted backup of a restore) or
    /// <c>{backup file name}.zip.{16 hex}.tmp</c> (a zip still being written). Anchored and exact: it is the only kind the folder sweep
    /// may delete, so a <c>*.zip.tmp</c> / <c>*.restoretmp</c> somebody put in the folder is never touched.
    /// </summary>
    public static bool IsOurScratchFile(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return false;

        try
        {
            if (RestoreScratchPattern.IsMatch(fileName))
                return true;

            var m = ZipScratchPattern.Match(fileName);
            return m.Success && ClassOf(m.Groups["base"].Value) is not null;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>The scratch path the zipper writes a zip to before it is verified and renamed: <c>{zip}.{16 hex}.tmp</c>, never a name that
    /// could already be somebody else's file.</summary>
    internal static string NewZipScratchPath(string zipPath) => zipPath + "." + RandomHex(ScratchHexDigits) + ".tmp";

    /// <summary>The zip a backup file is compressed into
    /// <summary>The zip a backup file is compressed into: the file's own name plus <c>.zip</c>, one entry named like the file.</summary>
    public static string ZipNameFor(string fileName) => fileName + ZipExtension;
}
