using Microsoft.Extensions.Configuration;

namespace ShiftManager.Services.Backup;

/// <summary>
/// PT-29 (R171): how many backups of each kind are kept. Read from <c>Backup:Retention:*</c>; the defaults are the
/// owner's decision (7 daily + 4 weekly + 3 monthly nightly backups, the last 5 manual ones, the last 3 pre-restore
/// and the last 3 pre-purge copies, the last 3 pre-migration copies).
/// </summary>
/// <param name="Daily">Nightly: the newest backup of each of the last N days.</param>
/// <param name="Weekly">Nightly: the newest backup of each of the last N weeks (weeks start on Monday, the current week counts).</param>
/// <param name="Monthly">Nightly: the newest backup of each of the last N calendar months (the current month counts).</param>
/// <param name="Manual">Manual backups from the Backup page: the newest N.</param>
/// <param name="Safety">Pre-restore and pre-purge copies: the newest N of each kind.</param>
/// <param name="PreMigration">Pre-migration copies (never zipped): the newest N.</param>
public sealed record BackupRetentionOptions(
    int Daily = 7,
    int Weekly = 4,
    int Monthly = 3,
    int Manual = 5,
    int Safety = 3,
    int PreMigration = 3)
{
    public const string ConfigSection = "Backup:Retention";

    /// <summary>Reads <c>Backup:Retention:{Daily,Weekly,Monthly,Manual,Safety,PreMigration}</c>; a missing or unreadable key keeps its default.</summary>
    public static BackupRetentionOptions From(IConfiguration configuration) => throw new NotImplementedException();

    /// <summary>The same options with every count in range: at least 1 for the daily tier and the single-count kinds
    /// (the newest backup of a kind is never deleted), at least 0 for the weekly and monthly tiers.</summary>
    public BackupRetentionOptions Normalised() => throw new NotImplementedException();

    /// <summary>A one-line description for the service start log.</summary>
    public string Describe() => throw new NotImplementedException();
}
