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
}
