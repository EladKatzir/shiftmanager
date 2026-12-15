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
/// <item>The kinds never influence each other, and the newest file of a kind is never selected.</item>
/// </list>
/// </summary>
public static class BackupRetentionPolicy
{
    /// <returns>The names of the files to delete, ascending by name.</returns>
    public static IReadOnlyList<string> SelectForDeletion(
        IReadOnlyList<BackupFileEntry> files, BackupRetentionOptions options, DateTime nowLocal) =>
        throw new NotImplementedException();
}
