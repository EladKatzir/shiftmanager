using Microsoft.Extensions.Configuration;

namespace ShiftManager.Services.Backup;

/// <summary>What <see cref="PreMigrationBackup.TakeAndRotate"/> did.</summary>
/// <param name="CopyPath">The copy taken, or <c>null</c> when none was (no database file yet).</param>
/// <param name="CopyKilobytes">Size of the copy in KB.</param>
/// <param name="Deleted">Old pre-migration copies the rotation deleted.</param>
/// <param name="Failed">Old copies the rotation should have deleted and could not.</param>
/// <param name="RotationError">The rotation threw (the copy itself is still valid).</param>
public sealed record PreMigrationBackupResult(
    string? CopyPath, double CopyKilobytes, IReadOnlyList<string> Deleted, IReadOnlyList<string> Failed, Exception? RotationError);

/// <summary>PT-29 (R171, Q27 = B): the copy of the database taken on application start before a migration, and its rotation.</summary>
public static class PreMigrationBackup
{
    public static PreMigrationBackupResult TakeAndRotate(string databaseFilePath, string backupDirectory, IConfiguration configuration, DateTime nowLocal) =>
        throw new NotImplementedException();
}
