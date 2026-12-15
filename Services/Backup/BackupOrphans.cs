using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Backup;

/// <summary>
/// PT-29 / decision D7: before PT-29 the data purge wrote its pre-purge copies to <c>&lt;app folder&gt;\Backups</c>; it now
/// writes to the configured <c>Backup:Directory</c>. Where those differ, the old copies are orphaned: never listed, never
/// pruned. Nothing outside the configured folder is ever deleted, so they are only reported, once, at startup.
/// </summary>
public static class BackupOrphans
{
    /// <summary>Logs (Warning, once) the old folder and how many pre-purge copies it holds. Never deletes anything, never throws.</summary>
    /// <returns>The number of orphaned pre-purge copies found (0 when the folders are the same, or the old one is missing).</returns>
    public static int ReportOldPrePurgeFolder(ILogger logger, string configuredDirectory, string legacyDirectory)
    {
        try
        {
            if (!Directory.Exists(legacyDirectory))
                return 0;

            var configured = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredDirectory));
            var legacy = Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyDirectory));
            if (string.Equals(configured, legacy, StringComparison.OrdinalIgnoreCase))
                return 0;

            var count = Directory.EnumerateFiles(legacy)
                .Count(path => BackupFileNames.ClassOf(Path.GetFileName(path)) == BackupClass.PrePurge);
            if (count == 0)
                return 0;

            BackupLog.OrphanedPrePurgeFolder(logger, count, legacy, configured);
            return count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;   // a diagnostic: if the old folder cannot be read there is nothing to report
        }
    }
}
