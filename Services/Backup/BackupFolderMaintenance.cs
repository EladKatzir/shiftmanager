namespace ShiftManager.Services.Backup;

/// <summary>What a retention pass did.</summary>
/// <param name="Deleted">Names of the files deleted.</param>
/// <param name="Failed">Names of the files that should have been deleted and could not be.</param>
public sealed record BackupRetentionOutcome(IReadOnlyList<string> Deleted, IReadOnlyList<string> Failed)
{
    /// <summary>Backups dated after "now" (the clock was set back): never deleted, reported so the caller can warn.</summary>
    public IReadOnlyList<string> FutureDated { get; init; } = Array.Empty<string>();
}

/// <summary>PT-29 (R171): the Backups folder on disk: listing it and applying <see cref="BackupRetentionPolicy"/>.</summary>
public static class BackupFolderMaintenance
{
    /// <summary>Every backup file in <paramref name="directory"/> (files the application does not write as backups, side
    /// files and scratch files are not listed). The timestamp is the one in the name, the write time if the name has none.</summary>
    public static IReadOnlyList<BackupFileEntry> Scan(string directory)
    {
        var entries = new List<BackupFileEntry>();
        if (!Directory.Exists(directory))
            return entries;

        foreach (var path in Directory.EnumerateFiles(directory))
        {
            var name = Path.GetFileName(path);
            var kind = BackupFileNames.ClassOf(name);
            if (kind is null)
                continue;

            var info = new FileInfo(path);
            entries.Add(new BackupFileEntry(name, kind.Value, BackupFileNames.TimestampOf(name) ?? info.LastWriteTime, info.Length));
        }

        return entries;
    }

    /// <summary>Deletes what the policy selects (and the <c>-wal</c>/<c>-shm</c> side files of those), and sweeps the scratch
    /// files this feature wrote (<see cref="BackupFileNames.IsOurScratchFile"/>) that are older than a day. A file named in <paramref name="protectedNames"/> is never deleted. When
    /// <paramref name="classes"/> is given only those kinds are looked at (each writer rotates its own kind: a manual
    /// backup never ages out a nightly one). Files dated after <paramref name="nowLocal"/> are never deleted and are
    /// reported in <see cref="BackupRetentionOutcome.FutureDated"/>.</summary>
    public static BackupRetentionOutcome ApplyRetention(
        string directory,
        BackupRetentionOptions options,
        DateTime nowLocal,
        IReadOnlyCollection<string>? protectedNames = null,
        IReadOnlyCollection<BackupClass>? classes = null)
    {
        var deleted = new List<string>();
        var failed = new List<string>();
        if (!Directory.Exists(directory))
            return new BackupRetentionOutcome(deleted, failed);

        var protect = new HashSet<string>(protectedNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var scanned = Scan(directory);
        var inScope = classes is null ? scanned : scanned.Where(e => classes.Contains(e.Class)).ToList();
        var future = inScope.Where(e => BackupRetentionPolicy.IsFutureDated(e, nowLocal)).Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        foreach (var name in BackupRetentionPolicy.SelectForDeletion(inScope, options, nowLocal))
        {
            if (protect.Contains(name))
                continue;

            var path = Path.Combine(directory, name);
            try
            {
                File.Delete(path);
                foreach (var side in new[] { path + "-wal", path + "-shm" })
                    if (File.Exists(side))
                        File.Delete(side);
                deleted.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(name);
            }
        }

        SweepStaleScratchFiles(directory, nowLocal);
        return new BackupRetentionOutcome(deleted, failed) { FutureDated = future };
    }

    private static void SweepStaleScratchFiles(string directory, DateTime nowLocal)
    {
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            // Only scratch files this feature itself wrote (exact generated names); a hand-placed *.zip.tmp / *.restoretmp is never deleted.
            if (!BackupFileNames.IsOurScratchFile(Path.GetFileName(path)))
                continue;
            try
            {
                if (nowLocal - File.GetLastWriteTime(path) > TimeSpan.FromDays(1))
                    File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A scratch file that is in use right now is not stale; the next pass looks again.
            }
        }
    }
}
