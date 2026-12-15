using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Backup;

/// <summary>PT-29 / decision D7: reports (never deletes) pre-purge copies left in the old Backups folder.</summary>
public static class BackupOrphans
{
    public static int ReportOldPrePurgeFolder(ILogger logger, string configuredDirectory, string legacyDirectory) => throw new NotImplementedException();
}
