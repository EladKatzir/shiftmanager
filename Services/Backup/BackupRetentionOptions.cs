using Microsoft.Extensions.Configuration;

namespace ShiftManager.Services.Backup;

/// <summary>
/// PT-29 (R171): how many backups of each kind are kept. Read from <c>Backup:Retention:*</c>; the defaults are the
/// owner's decision (7 daily + 4 weekly + 3 monthly nightly backups, the last 5 manual ones, the last 3 pre-restore
/// and the last 3 pre-purge copies, the last 3 pre-migration copies, the last 3 nightly backups that failed their integrity check).
/// </summary>
/// <param name="Daily">Nightly: the newest backup of each of the last N days.</param>
/// <param name="Weekly">Nightly: the newest backup of each of the last N weeks (weeks start on Monday, the current week counts).</param>
/// <param name="Monthly">Nightly: the newest backup of each of the last N calendar months (the current month counts).</param>
/// <param name="Manual">Manual backups from the Backup page: the newest N.</param>
/// <param name="Safety">Pre-restore and pre-purge copies: the newest N of each kind.</param>
/// <param name="PreMigration">Pre-migration copies (never zipped): the newest N.</param>
/// <param name="Unverified">Nightly backups that failed their integrity check: the newest N (they never take a slot of the verified ones).</param>
public sealed record BackupRetentionOptions(
    int Daily = 7,
    int Weekly = 4,
    int Monthly = 3,
    int Manual = 5,
    int Safety = 3,
    int PreMigration = 3,
    int Unverified = 3)
{
    public const string ConfigSection = "Backup:Retention";

    /// <summary>Reads <c>Backup:Retention:{Daily,Weekly,Monthly,Manual,Safety,PreMigration,Unverified}</c>; a missing or unreadable key keeps its default.</summary>
    public static BackupRetentionOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var d = new BackupRetentionOptions();
        return new BackupRetentionOptions(
            Read(configuration, nameof(Daily), d.Daily),
            Read(configuration, nameof(Weekly), d.Weekly),
            Read(configuration, nameof(Monthly), d.Monthly),
            Read(configuration, nameof(Manual), d.Manual),
            Read(configuration, nameof(Safety), d.Safety),
            Read(configuration, nameof(PreMigration), d.PreMigration),
            Read(configuration, nameof(Unverified), d.Unverified));
    }

    private static int Read(IConfiguration configuration, string key, int fallback) =>
        int.TryParse(configuration[$"{ConfigSection}:{key}"], System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    /// <summary>The same options with every count in range: at least 1 for the daily tier and the single-count kinds
    /// (the newest backup of a kind is never deleted), at least 0 for the weekly and monthly tiers.</summary>
    public BackupRetentionOptions Normalised() => new(
        Math.Max(Daily, 1),
        Math.Max(Weekly, 0),
        Math.Max(Monthly, 0),
        Math.Max(Manual, 1),
        Math.Max(Safety, 1),
        Math.Max(PreMigration, 1),
        Math.Max(Unverified, 1));

    /// <summary>A one-line description for the service start log.</summary>
    public string Describe()
    {
        var n = Normalised();
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"nightly {n.Daily} daily + {n.Weekly} weekly + {n.Monthly} monthly, manual {n.Manual}, pre-restore/pre-purge {n.Safety} each, pre-migration {n.PreMigration}, unverified {n.Unverified}");
    }
}
