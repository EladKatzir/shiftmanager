namespace ShiftManager.Services.Backup;

/// <summary>What a retention pass did.</summary>
/// <param name="Deleted">Names of the files deleted.</param>
/// <param name="Failed">Names of the files that should have been deleted and could not be.</param>
public sealed record BackupRetentionOutcome(IReadOnlyList<string> Deleted, IReadOnlyList<string> Failed);

/// <summary>PT-29 (R171): the Backups folder on disk: listing it and applying <see cref="BackupRetentionPolicy"/>.</summary>
public static class BackupFolderMaintenance
{
    /// <summary>Every backup file in <paramref name="directory"/> (files the application does not write as backups, side
    /// files and scratch files are not listed). The timestamp is the one in the name, the write time if the name has none.</summary>
    public static IReadOnlyList<BackupFileEntry> Scan(string directory) => throw new NotImplementedException();

    /// <summary>Deletes what the policy selects (and the <c>-wal</c>/<c>-shm</c> side files of those), and sweeps scratch
    /// files older than a day. A file named in <paramref name="protectedNames"/> is never deleted.</summary>
    public static BackupRetentionOutcome ApplyRetention(
        string directory,
        BackupRetentionOptions options,
        DateTime nowLocal,
        IReadOnlyCollection<string>? protectedNames = null) =>
        throw new NotImplementedException();
}
