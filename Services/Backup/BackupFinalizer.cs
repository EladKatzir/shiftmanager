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
    /// <param name="backupPath">The finished backup file (a zip is made next to it).</param>
    /// <param name="options">Retention counts.</param>
    /// <param name="logger">Where the outcome is logged.</param>
    /// <param name="protectedNames">File names retention must not delete (the file a restore is reading).</param>
    /// <param name="cancellationToken">Cancels the zip; a cancelled zip leaves the original untouched.</param>
    public static async Task<BackupFinalizeResult> ZipAndPruneAsync(
        string backupPath,
        BackupRetentionOptions options,
        ILogger logger,
        IReadOnlyCollection<string>? protectedNames = null,
        CancellationToken cancellationToken = default)
    {
        var finalPath = backupPath;
        var zipped = false;
        try
        {
            var zip = await BackupZipper.ZipAsync(backupPath, cancellationToken).ConfigureAwait(false);
            finalPath = zip.ZipPath;
            zipped = true;
            BackupLog.Zipped(logger, Path.GetFileName(zip.ZipPath), zip.OriginalBytes / 1024.0, zip.ZipBytes / 1024.0, zip.Sha256);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            BackupLog.ZipFailed(logger, ex, Path.GetFileName(backupPath));
        }

        if (zipped)
            Prune(Path.GetDirectoryName(Path.GetFullPath(finalPath))!, options, logger, protectedNames);

        return new BackupFinalizeResult(finalPath, zipped);
    }

    /// <summary>
    /// One-off catch-up for backups written before PT-29: zips every file of the kinds that are always zipped
    /// (nightly, manual, pre-restore, pre-purge; never pre-migration, Q27 = B) that is still uncompressed and was last
    /// written at least <paramref name="minAge"/> ago (a younger file may still be being written). Never throws.
    /// </summary>
    /// <returns>The number of files zipped.</returns>
    public static async Task<int> ZipLegacyFilesAsync(
        string directory,
        DateTime nowLocal,
        TimeSpan minAge,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var count = 0;
        try
        {
            if (!Directory.Exists(directory))
                return 0;

            foreach (var path in Directory.EnumerateFiles(directory).ToList())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                var kind = BackupFileNames.ClassOf(name);
                if (kind is null or BackupClass.PreMigration)
                    continue;
                if (name.EndsWith(BackupFileNames.ZipExtension, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (nowLocal - File.GetLastWriteTime(path) < minAge)
                    continue;

                try
                {
                    var zip = await BackupZipper.ZipAsync(path, cancellationToken).ConfigureAwait(false);
                    BackupLog.Zipped(logger, Path.GetFileName(zip.ZipPath), zip.OriginalBytes / 1024.0, zip.ZipBytes / 1024.0, zip.Sha256);
                    count++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    BackupLog.ZipFailed(logger, ex, name);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            BackupLog.RetentionFailed(logger, ex);
        }

        if (count > 0)
            BackupLog.LegacyZipped(logger, count);
        return count;
    }

    /// <summary>Applies the retention rule to a Backups folder and logs what it did. Never throws.</summary>
    internal static void Prune(string directory, BackupRetentionOptions options, ILogger logger, IReadOnlyCollection<string>? protectedNames = null)
    {
        try
        {
            var outcome = BackupFolderMaintenance.ApplyRetention(directory, options, DateTime.Now, protectedNames);
            foreach (var name in outcome.Deleted)
                BackupLog.RetentionDeleted(logger, name);
            foreach (var name in outcome.Failed)
                BackupLog.RetentionDeleteFailed(logger, name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            BackupLog.RetentionFailed(logger, ex);
        }
    }
}
