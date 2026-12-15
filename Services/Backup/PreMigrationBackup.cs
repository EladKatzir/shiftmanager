using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ShiftManager.Services.Backup;

/// <summary>What <see cref="PreMigrationBackup.TakeAndRotate"/> did.</summary>
/// <param name="CopyPath">The copy taken, or <c>null</c> when none was (no database file yet).</param>
/// <param name="CopyKilobytes">Size of the copy in KB.</param>
/// <param name="Deleted">Old pre-migration copies the rotation deleted.</param>
/// <param name="Failed">Old copies the rotation should have deleted and could not.</param>
/// <param name="RotationError">The rotation threw (the copy itself is still valid).</param>
/// <param name="SkippedNoPendingMigrations">No copy was taken because the database is already at the newest migration.</param>
/// <param name="PendingCheckError">The pending-migrations check threw; the copy was taken anyway (the safe side).</param>
public sealed record PreMigrationBackupResult(
    string? CopyPath, double CopyKilobytes, IReadOnlyList<string> Deleted, IReadOnlyList<string> Failed, Exception? RotationError,
    bool SkippedNoPendingMigrations = false, Exception? PendingCheckError = null);

/// <summary>PT-29 (R171, Q27 = B): the copy of the database taken on application start before a migration, and its rotation.</summary>
public static class PreMigrationBackup
{
    /// <summary>
    /// Copies the database file to a new, never-used <c>app.db.pre-migration-...</c> name (byte for byte, uncompressed: a fast rollback after a
    /// failed upgrade), then keeps the newest <c>Backup:Retention:PreMigration</c> copies. Only names this application writes are rotated (a
    /// hand-placed <c>app.db.pre-migration-notes</c> is left alone), the copy just taken is never deleted, and a copy dated in the future (the
    /// clock was set back) is kept. A failed rotation never invalidates the copy: it is reported in the result.
    /// </summary>
    /// <exception cref="IOException">The copy could not be made.</exception>
    public static PreMigrationBackupResult TakeAndRotate(
        string databaseFilePath, string backupDirectory, IConfiguration configuration, DateTime nowLocal, Func<bool>? hasPendingMigrations = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!File.Exists(databaseFilePath))
            return new PreMigrationBackupResult(null, 0, Array.Empty<string>(), Array.Empty<string>(), null);

        Directory.CreateDirectory(backupDirectory);
        // A name no file uses yet (time to the millisecond plus a random part), never overwriting another copy.
        var copyPath = BackupFileNames.NewPath(backupDirectory, BackupClass.PreMigration, nowLocal);
        File.Copy(databaseFilePath, copyPath, overwrite: false);
        var kilobytes = new FileInfo(copyPath).Length / 1024.0;

        try
        {
            var outcome = BackupFolderMaintenance.ApplyRetention(
                backupDirectory, BackupRetentionOptions.From(configuration).Normalised(), nowLocal,
                protectedNames: new[] { Path.GetFileName(copyPath) },
                classes: new[] { BackupClass.PreMigration });
            return new PreMigrationBackupResult(copyPath, kilobytes, outcome.Deleted, outcome.Failed, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PreMigrationBackupResult(copyPath, kilobytes, Array.Empty<string>(), Array.Empty<string>(), ex);
        }
    }

    /// <summary>True when the database <paramref name="db"/> opens is behind the newest migration (skeleton: always true).</summary>
    public static bool HasPendingMigrations(DbContext db) => true;
}
