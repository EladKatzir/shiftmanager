using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Backup;

/// <summary>What <see cref="BackupFinalizer"/> did with one backup file.</summary>
/// <param name="FinalPath">The zip, or the original file when it could not be zipped.</param>
/// <param name="Zipped">Whether the file was zipped (and the original deleted).</param>
public sealed record BackupFinalizeResult(string FinalPath, bool Zipped);

/// <summary>
/// PT-29 (R171): the step every backup writer ends with: zip the finished file, then apply the retention rule of the
/// Backups folder. Never throws: a backup that exists stays valid whatever happens here. When the zip fails the
/// uncompressed copy is kept and retention is skipped (nothing is deleted on the strength of a backup that is not
/// in its final form).
/// </summary>
public static class BackupFinalizer
{
    /// <param name="protectedNames">File names retention must not delete (the file a restore is reading).</param>
    public static Task<BackupFinalizeResult> ZipAndPruneAsync(
        string backupPath,
        BackupRetentionOptions options,
        ILogger logger,
        IReadOnlyCollection<string>? protectedNames = null,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <summary>
    /// One-off catch-up for backups written before PT-29: zips every file of the kinds that are always zipped
    /// (nightly, manual, pre-restore, pre-purge; never pre-migration, Q27 = B) that is still uncompressed and was last
    /// written at least <paramref name="minAge"/> ago (a younger file may still be being written). Never throws.
    /// </summary>
    /// <returns>The number of files zipped.</returns>
    public static Task<int> ZipLegacyFilesAsync(
        string directory,
        DateTime nowLocal,
        TimeSpan minAge,
        ILogger logger,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
