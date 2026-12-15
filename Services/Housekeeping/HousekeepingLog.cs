using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Housekeeping;

/// <summary>
/// PT-27/28/30: log messages of the storage housekeeping (EventIds 19700-19799). File names, table names, months and counts only,
/// never a row value.
/// </summary>
internal static partial class HousekeepingLog
{
    [LoggerMessage(EventId = 19700, Level = LogLevel.Information,
        Message = "Housekeeping archive written: {Table} {Month}, {Rows} rows into {ZipFile} ({ZipKilobytes:F1} KB), verified")]
    internal static partial void ArchiveWritten(ILogger logger, string table, string month, int rows, string zipFile, double zipKilobytes);

    [LoggerMessage(EventId = 19701, Level = LogLevel.Information,
        Message = "Housekeeping archive reused: {Table} {Month} is already held by a verified {ZipFile}")]
    internal static partial void ArchiveReused(ILogger logger, string table, string month, string zipFile);

    [LoggerMessage(EventId = 19702, Level = LogLevel.Error,
        Message = "Housekeeping archive failed verification: {Table} {Month}, {ZipFile}: {Reason}. Nothing was deleted.")]
    internal static partial void ArchiveVerificationFailed(ILogger logger, string table, string month, string zipFile, string reason);

    [LoggerMessage(EventId = 19703, Level = LogLevel.Warning,
        Message = "Housekeeping archive set aside: {FileName} could not be used and was renamed {NewName}")]
    internal static partial void ArchiveSetAside(ILogger logger, string fileName, string newName);

    [LoggerMessage(EventId = 19704, Level = LogLevel.Information,
        Message = "Housekeeping deleted {Deleted} {Table} rows of {Month} after their archive verified")]
    internal static partial void RowsDeleted(ILogger logger, int deleted, string table, string month);

    [LoggerMessage(EventId = 19705, Level = LogLevel.Warning,
        Message = "Housekeeping refused {Table} {Month}: {Reason}")]
    internal static partial void ArchiveRefused(ILogger logger, string table, string month, string reason);

    [LoggerMessage(EventId = 19706, Level = LogLevel.Error,
        Message = "Housekeeping could not archive {Table} {Month}; nothing more was deleted")]
    internal static partial void ArchiveFailed(ILogger logger, Exception ex, string table, string month);

    [LoggerMessage(EventId = 19707, Level = LogLevel.Information,
        Message = "Housekeeping dry run: {Table} {Month} has {Rows} rows archived in {ZipFile}; Apply would delete them")]
    internal static partial void DryRunArchive(ILogger logger, string table, string month, int rows, string zipFile);

    [LoggerMessage(EventId = 19708, Level = LogLevel.Warning,
        Message = "Housekeeping audit row not written: there is no desk to file it under")]
    internal static partial void AuditRowNoDesk(ILogger logger);

    [LoggerMessage(EventId = 19709, Level = LogLevel.Warning,
        Message = "Housekeeping audit row {Action} could not be written")]
    internal static partial void AuditRowFailed(ILogger logger, Exception ex, string action);

    [LoggerMessage(EventId = 19710, Level = LogLevel.Information,
        Message = "Housekeeping job started: mode {Mode}, runs at {RunAt}, archives in {ArchiveDirectory}")]
    internal static partial void JobStarted(ILogger logger, string mode, string runAt, string archiveDirectory);

    [LoggerMessage(EventId = 19711, Level = LogLevel.Information,
        Message = "Housekeeping run finished ({Kind}, {Mode}): {Months} month(s) archived, {Deleted} row(s) deleted, {Errors} problem(s), {Seconds:F1} s")]
    internal static partial void RunFinished(ILogger logger, string kind, string mode, int months, int deleted, int errors, double seconds);

    [LoggerMessage(EventId = 19712, Level = LogLevel.Information,
        Message = "Housekeeping run skipped: {Reason}")]
    internal static partial void RunSkipped(ILogger logger, string reason);

    [LoggerMessage(EventId = 19713, Level = LogLevel.Warning,
        Message = "Housekeeping step {Step} failed; the other steps carry on")]
    internal static partial void StepFailed(ILogger logger, Exception ex, string step);

    [LoggerMessage(EventId = 19714, Level = LogLevel.Error,
        Message = "Housekeeping scheduling loop error; trying again in five minutes")]
    internal static partial void SchedulingLoopError(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 19716, Level = LogLevel.Information,
        Message = "Housekeeping vacuum finished: database file {BytesBefore} -> {BytesAfter} bytes in {Seconds:F1} s")]
    internal static partial void VacuumFinished(ILogger logger, long bytesBefore, long bytesAfter, double seconds);

    [LoggerMessage(EventId = 19717, Level = LogLevel.Error,
        Message = "Housekeeping vacuum failed after {Seconds:F1} s; the database ({BytesBefore} bytes) was not changed")]
    internal static partial void VacuumFailed(ILogger logger, Exception ex, long bytesBefore, double seconds);

    [LoggerMessage(EventId = 19718, Level = LogLevel.Warning,
        Message = "Housekeeping vacuum skipped ({Reason}): {Detail}")]
    internal static partial void VacuumSkipped(ILogger logger, string reason, string detail);

    [LoggerMessage(EventId = 19719, Level = LogLevel.Warning,
        Message = "Housekeeping archive zip could not be read after several attempts: {Table} {Month}, {ZipFile}. Nothing was written or deleted; it is not set aside, the next run reads it again.")]
    internal static partial void ArchiveZipUnreadable(ILogger logger, Exception ex, string table, string month, string zipFile);

    [LoggerMessage(EventId = 19715, Level = LogLevel.Information,
        Message = "Housekeeping notifications ({Mode}): {Eligible} read notification(s) are past the retention, {Deleted} deleted")]
    internal static partial void NotificationsChecked(ILogger logger, string mode, int eligible, int deleted);
}
