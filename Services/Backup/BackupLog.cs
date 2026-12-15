using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Backup;

// Source-generated LoggerMessage delegates for the PT-29 backup helpers (Services/Backup/*).
// EventId range 18100-18199 is reserved for them (next to DatabaseBackupService, 18000-18099).
// File names only: no backup content and no passphrase ever reaches a log line.
internal static partial class BackupLog
{
    [LoggerMessage(EventId = 18100, Level = LogLevel.Information,
        Message = "Backup zipped: {FileName}, {OriginalKB:F1} KB -> {ZipKB:F1} KB, SHA256 of the content {Checksum}")]
    internal static partial void Zipped(ILogger logger, string fileName, double originalKB, double zipKB, string checksum);

    [LoggerMessage(EventId = 18101, Level = LogLevel.Warning,
        Message = "Could not zip backup {FileName}: the uncompressed copy is kept and backup retention is skipped this time")]
    internal static partial void ZipFailed(ILogger logger, Exception ex, string fileName);

    [LoggerMessage(EventId = 18102, Level = LogLevel.Information,
        Message = "Backup retention deleted old backup {FileName}")]
    internal static partial void RetentionDeleted(ILogger logger, string fileName);

    [LoggerMessage(EventId = 18103, Level = LogLevel.Warning,
        Message = "Backup retention could not delete {FileName}")]
    internal static partial void RetentionDeleteFailed(ILogger logger, string fileName);

    [LoggerMessage(EventId = 18104, Level = LogLevel.Warning,
        Message = "Backup retention failed")]
    internal static partial void RetentionFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 18105, Level = LogLevel.Information,
        Message = "Zipped {Count} backup(s) written before backups were compressed")]
    internal static partial void LegacyZipped(ILogger logger, int count);

    [LoggerMessage(EventId = 18106, Level = LogLevel.Information,
        Message = "WAL checkpoint completed before restore")]
    internal static partial void RestoreCheckpointed(ILogger logger);

    [LoggerMessage(EventId = 18107, Level = LogLevel.Warning,
        Message = "WAL checkpoint before restore failed, proceeding anyway")]
    internal static partial void RestoreCheckpointFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 18108, Level = LogLevel.Warning,
        Message = "Could not delete {Kind} file after restore")]
    internal static partial void RestoreSideFileNotDeleted(ILogger logger, Exception ex, string kind);

    [LoggerMessage(EventId = 18109, Level = LogLevel.Warning,
        Message = "A scratch file of a restore could not be deleted: {FileName}")]
    internal static partial void RestoreScratchNotDeleted(ILogger logger, Exception ex, string fileName);
}
