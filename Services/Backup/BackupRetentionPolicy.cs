namespace ShiftManager.Services.Backup;

/// <summary>
/// PT-29 (R171): which backup files to delete. Pure: no file system, no clock; the caller passes the files and "now".
///
/// <list type="bullet">
/// <item>Nightly: a file is kept if it is the newest of its day among the last <c>Daily</c> days, or the newest of its
/// week among the last <c>Weekly</c> weeks, or the newest of its month among the last <c>Monthly</c> months. A file kept
/// by any tier stays.</item>
/// <item>Manual / pre-migration: the newest <c>Manual</c> / <c>PreMigration</c> files. Pre-restore and pre-purge: the
/// newest <c>Safety</c> files of each.</item>
/// <item>Unverified (a nightly that failed its integrity check, PT-29 D15): the newest <c>Unverified</c> files, counted
/// on their own. They are never part of the nightly tiers above, so one can neither win a daily / weekly / monthly slot
/// nor push a verified backup out of its day.</item>
/// <item>The kinds never influence each other, and the newest file of a kind is never selected.</item>
/// <item>A file dated after "now" (the clock was set back) is never selected and does not count against any cap: with the
/// clock wrong the rotation cannot tell which backup is the old one.</item>
/// </list>
/// </summary>
public static class BackupRetentionPolicy
{
    /// <summary>Whether a backup is dated after "now": the host clock was set back since it was written.</summary>
    public static bool IsFutureDated(BackupFileEntry file, DateTime nowLocal) => file.TimestampLocal > nowLocal;

    /// <returns>The names of the files to delete, ascending by name.</returns>
    public static IReadOnlyList<string> SelectForDeletion(
        IReadOnlyList<BackupFileEntry> files, BackupRetentionOptions options, DateTime nowLocal)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(options);
        var o = options.Normalised();
        var delete = new List<string>();

        // PT-29 fix round 1 (I-1): a clock set back must not age out good backups; future-dated files are left out entirely.
        foreach (var group in files.Where(f => !IsFutureDated(f, nowLocal)).GroupBy(f => f.Class))
        {
            // Newest first; the name breaks a tie so the outcome never depends on the order the files were listed in.
            var ordered = group
                .OrderByDescending(f => f.TimestampLocal)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .ToList();

            var keep = group.Key switch
            {
                BackupClass.Nightly => KeepNightly(ordered, o, nowLocal),
                BackupClass.Manual => Newest(ordered, o.Manual),
                BackupClass.PreRestore or BackupClass.PrePurge => Newest(ordered, o.Safety),
                BackupClass.PreMigration => Newest(ordered, o.PreMigration),
                BackupClass.Unverified => Newest(ordered, o.Unverified),
                _ => ordered.Select(f => f.Name).ToHashSet(StringComparer.Ordinal),   // an unknown kind is never deleted
            };

            // Whatever the counts say, the newest backup of a kind is never selected.
            keep.Add(ordered[0].Name);

            delete.AddRange(ordered.Where(f => !keep.Contains(f.Name)).Select(f => f.Name));
        }

        delete.Sort(StringComparer.Ordinal);
        return delete;
    }

    private static HashSet<string> Newest(List<BackupFileEntry> newestFirst, int count) =>
        newestFirst.Take(count).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>Daily, weekly and monthly tiers over the same files: a file kept by any tier stays. A file dated in the
    /// future is inside no window (only "newest of its kind" can keep it).</summary>
    private static HashSet<string> KeepNightly(List<BackupFileEntry> newestFirst, BackupRetentionOptions o, DateTime nowLocal)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var today = nowLocal.Date;

        // Daily: the newest of each of the last N calendar days (today counts).
        var firstDay = today.AddDays(-(o.Daily - 1));
        foreach (var day in newestFirst.Where(f => f.TimestampLocal.Date >= firstDay && f.TimestampLocal.Date <= today).GroupBy(f => f.TimestampLocal.Date))
            keep.Add(day.First().Name);

        // Weekly: the newest of each of the last N weeks (Monday start; the current week counts).
        if (o.Weekly > 0)
        {
            var thisWeek = StartOfWeek(today);
            var firstWeek = thisWeek.AddDays(-7 * (o.Weekly - 1));
            foreach (var week in newestFirst
                         .Where(f => StartOfWeek(f.TimestampLocal.Date) >= firstWeek && StartOfWeek(f.TimestampLocal.Date) <= thisWeek)
                         .GroupBy(f => StartOfWeek(f.TimestampLocal.Date)))
                keep.Add(week.First().Name);
        }

        // Monthly: the newest of each of the last N calendar months (the current month counts).
        if (o.Monthly > 0)
        {
            var thisMonth = new DateTime(today.Year, today.Month, 1);
            var firstMonth = thisMonth.AddMonths(-(o.Monthly - 1));
            foreach (var month in newestFirst
                         .Where(f => StartOfMonth(f.TimestampLocal) >= firstMonth && StartOfMonth(f.TimestampLocal) <= thisMonth)
                         .GroupBy(f => StartOfMonth(f.TimestampLocal)))
                keep.Add(month.First().Name);
        }

        return keep;
    }

    private static DateTime StartOfWeek(DateTime date) => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private static DateTime StartOfMonth(DateTime date) => new(date.Year, date.Month, 1);
}
