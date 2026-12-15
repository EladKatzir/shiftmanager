using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 fix round 1, controller ruling D15: a nightly backup that fails its integrity check never wins a rotation slot.
/// It is stored under its own exact name kind (<c>app.db.unverified-...</c>), the last 3 of those are kept separately, and
/// the 7 daily / 4 weekly / 3 monthly slots are picked from verified backups only.
/// </summary>
public sealed class BackupUnverifiedNightlyTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public BackupUnverifiedNightlyTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 250, tag: "live");
    }

    public void Dispose() => _f.Dispose();

    private sealed class TestLogger<T> : ILogger<T>
    {
        public ListLogger Inner { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Inner.Log(logLevel, eventId, state, exception, formatter);
    }

    private DatabaseBackupService NewService(TestLogger<DatabaseBackupService>? logger = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _f.ConnectionString,
            ["Backup:Directory"] = _f.BackupsDir,
        };
        return new DatabaseBackupService(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), logger ?? new TestLogger<DatabaseBackupService>())
        {
            LegacyBackupDirectory = Path.Combine(_f.Root, "no-such-legacy-folder"),
        };
    }

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    private static string NightlyZip(DateTime ts) => $"app.db.backup-{ts:yyyyMMdd-HHmmss}-scheduled.zip";

    private static string UnverifiedZip(DateTime ts) => $"app.db.unverified-{ts:yyyyMMdd-HHmmss}-scheduled.zip";

    private static BackupFileEntry Entry(string name, BackupClass kind, DateTime ts) => new(name, kind, ts, 64);

    private static void DamageThePagesOf(string dbPath) => BackupTestFolder.CorruptPages(dbPath, 3, 10);

    // ---- names -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("app.db.unverified-20261215-033000-scheduled")]
    [InlineData("app.db.unverified-20261215-033000-scheduled.zip")]
    [InlineData("app.db.unverified-20261215-033000-scheduled.enc")]
    [InlineData("app.db.unverified-20261215-033000-scheduled.enc.zip")]
    [InlineData("app.db.unverified-20261215-033000-123-a1b2c3-startup.zip")]
    [InlineData("APP.DB.UNVERIFIED-20261215-033000-123-a1b2c3-scheduled.ZIP")]
    public void ClassOf_AnUnverifiedNightlyName_IsItsOwnKind(string name)
    {
        BackupFileNames.ClassOf(name).Should().Be(BackupClass.Unverified);
        BackupFileNames.TimestampOf(name)!.Value.Date.Should().Be(new DateTime(2026, 12, 15));
    }

    [Fact]
    public void TimestampOf_AnUnverifiedName_CarriesItsMilliseconds()
    {
        BackupFileNames.TimestampOf("app.db.unverified-20261215-033000-123-a1b2c3-scheduled.zip")
            .Should().Be(new DateTime(2026, 12, 15, 3, 30, 0, 123));
    }

    [Theory]
    [InlineData("app.db.unverified-notes.txt")]
    [InlineData("app.db.unverified-20261215-033000.zip")]                       // no reason part
    [InlineData("app.db.unverified-20261315-033000-scheduled.zip")]             // not a real date
    [InlineData("xapp.db.unverified-20261215-033000-scheduled.zip")]            // a longer name
    [InlineData("app.db.unverified-20261215-033000-scheduled.7z")]              // another extension
    [InlineData("app.db.unverified-20261215-033000-scheduled.zip.tmp")]         // a zip still being written
    [InlineData("app.db.unverified-20261215-033000-scheduled-wal")]             // a side file
    [InlineData("app.db.unverified-20261215-033000-sched uled.zip")]            // a space is not in a reason
    public void ClassOf_ALookAlikeOfTheUnverifiedName_IsNotABackupAndIsNeverTouched(string name)
    {
        BackupFileNames.ClassOf(name).Should().BeNull();
    }

    [Theory]
    [InlineData("app.db.backup-20261215-033000-unverified.zip")]
    [InlineData("app.db.backup-20261215-033000-unverified-scheduled.zip")]
    public void ClassOf_AVerifiedNightlyWhoseReasonSaysUnverified_StaysANightly(string name)
    {
        // The new kind is told apart by its own prefix, never by a word in the reason part.
        BackupFileNames.ClassOf(name).Should().Be(BackupClass.Nightly);
    }

    [Fact]
    public void NewPath_ForAnUnverifiedBackup_CarriesTheTimeTheRandomPartAndTheReason_AndIsItsOwnKind()
    {
        var ts = new DateTime(2026, 12, 15, 3, 30, 0, 42);

        var name = Path.GetFileName(BackupFileNames.NewPath(_f.BackupsDir, BackupClass.Unverified, ts, "scheduled", () => "a1b2c3"));

        name.Should().Be("app.db.unverified-20261215-033000-042-a1b2c3-scheduled");
        BackupFileNames.ClassOf(name).Should().Be(BackupClass.Unverified);
        BackupFileNames.TimestampOf(name).Should().Be(ts);
    }

    // ---- options -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Options_ReadTheUnverifiedCount_DefaultThree_AndNeverBelowOne()
    {
        new BackupRetentionOptions().Unverified.Should().Be(3);

        var configured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Backup:Retention:Unverified"] = "2",
        }).Build();
        BackupRetentionOptions.From(configured).Unverified.Should().Be(2);
        BackupRetentionOptions.From(new ConfigurationBuilder().Build()).Unverified.Should().Be(3);

        new BackupRetentionOptions(Unverified: 0).Normalised().Unverified.Should().Be(1, "the newest backup of a kind is never deleted");
        new BackupRetentionOptions().Describe().Should().Contain("unverified");
    }

    // ---- the policy: its own counter ----------------------------------------------------------------------------------

    [Fact]
    public void Policy_UnverifiedBackups_KeepTheNewestThree_AndNothingElseIsAffected()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0);
        var unverified = Enumerable.Range(0, 5)
            .Select(i => Entry(UnverifiedZip(now.Date.AddDays(-i).AddHours(3)), BackupClass.Unverified, now.Date.AddDays(-i).AddHours(3)))
            .ToList();
        var verified = Entry(NightlyZip(now.Date.AddHours(2)), BackupClass.Nightly, now.Date.AddHours(2));

        var deleted = BackupRetentionPolicy.SelectForDeletion(unverified.Append(verified).ToList(), new BackupRetentionOptions(), now);

        deleted.Should().BeEquivalentTo(new[] { unverified[3].Name, unverified[4].Name }, "only the two oldest unverified files go");
    }

    [Fact]
    public void Policy_TheNewestUnverifiedBackup_IsNeverSelected_WhateverTheCountSays()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0);
        var a = Entry(UnverifiedZip(now.Date.AddHours(3)), BackupClass.Unverified, now.Date.AddHours(3));
        var b = Entry(UnverifiedZip(now.Date.AddDays(-1).AddHours(3)), BackupClass.Unverified, now.Date.AddDays(-1).AddHours(3));

        var deleted = BackupRetentionPolicy.SelectForDeletion(new[] { a, b }, new BackupRetentionOptions(Unverified: 0), now);

        deleted.Should().BeEquivalentTo(new[] { b.Name });
    }

    [Fact]
    public void Policy_AnUnverifiedBackup_NeverTakesTheSlotOfAGoodBackupOfTheSameDay()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0);
        var yesterdayGood = Entry(NightlyZip(now.Date.AddDays(-1).AddHours(3)), BackupClass.Nightly, now.Date.AddDays(-1).AddHours(3));
        var yesterdayBad = Entry(UnverifiedZip(now.Date.AddDays(-1).AddHours(3).AddMinutes(30)), BackupClass.Unverified, now.Date.AddDays(-1).AddHours(3).AddMinutes(30));
        var todayGood = Entry(NightlyZip(now.Date.AddHours(3)), BackupClass.Nightly, now.Date.AddHours(3));

        var deleted = BackupRetentionPolicy.SelectForDeletion(
            new[] { yesterdayGood, yesterdayBad, todayGood }, new BackupRetentionOptions(Daily: 2, Weekly: 0, Monthly: 0), now);

        deleted.Should().BeEmpty("yesterday's good backup is still the newest VERIFIED one of its day, and the unverified one is counted on its own");
    }

    // ---- on disk -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Folder_ApplyRetention_KeepsTheLastThreeUnverifiedFiles_AndTheVerifiedSlotsAreUnchanged()
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0);
        for (var i = 0; i < 5; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, UnverifiedZip(now.Date.AddDays(-i).AddHours(4)), now.AddDays(-i));
        for (var i = 0; i < 7; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, NightlyZip(now.Date.AddDays(-i).AddHours(3)), now.AddDays(-i));

        var outcome = BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), now);

        outcome.Deleted.Should().BeEquivalentTo(new[] { UnverifiedZip(now.Date.AddDays(-3).AddHours(4)), UnverifiedZip(now.Date.AddDays(-4).AddHours(4)) });
        Names("app.db.backup-*").Should().HaveCount(7);
        Names("app.db.unverified-*").Should().HaveCount(3);
    }

    [Fact]
    public async Task Finalizer_AnUnverifiedWriter_RotatesOnlyTheUnverifiedKind()
    {
        var now = DateTime.Now;
        for (var i = 1; i <= 5; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, UnverifiedZip(now.Date.AddDays(-i).AddHours(4)), now.AddDays(-i));
        for (var i = 1; i <= 30; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, NightlyZip(now.Date.AddDays(-i).AddHours(3)), now.AddDays(-i));
        BackupTestFolder.TouchFile(_f.BackupsDir, "app.db.pre-migration-20250101-000000", now.AddDays(-1));
        // The raw file just written under the unverified name.
        var raw = BackupFileNames.NewPath(_f.BackupsDir, BackupClass.Unverified, now.AddSeconds(-1), "scheduled");
        BackupTestFolder.CreateDatabase(raw, rows: 20, tag: "unverified");
        var nightlyBefore = Names("app.db.backup-*").ToList();

        var result = await BackupFinalizer.ZipAndPruneAsync(raw, new BackupRetentionOptions(), NullLogger.Instance);

        result.Zipped.Should().BeTrue();
        Names("app.db.unverified-*").Should().HaveCount(3, "the new file and the two newest older ones");
        File.Exists(result.FinalPath).Should().BeTrue();
        Names("app.db.backup-*").Should().Equal(nightlyBefore, "an unverified writer deletes nothing of the verified kind");
        File.Exists(_f.InBackups("app.db.pre-migration-20250101-000000")).Should().BeTrue();
    }

    // ---- the nightly service -----------------------------------------------------------------------------------------

    [Fact]
    public async Task PerformBackup_WhenTheNewBackupFailsItsIntegrityCheck_IsStoredAsAnUnverifiedBackup()
    {
        DamageThePagesOf(_f.DbPath);
        var logger = new TestLogger<DatabaseBackupService>();

        var path = await NewService(logger).PerformBackupAsync("scheduled");

        path.Should().NotBeNull("the backup is kept for inspection even though it did not verify");
        var name = Path.GetFileName(path!);
        name.Should().StartWith(BackupFileNames.UnverifiedPrefix).And.EndWith(".zip");
        BackupFileNames.ClassOf(name).Should().Be(BackupClass.Unverified);
        File.Exists(path).Should().BeTrue();
        Names("app.db.backup-*").Should().BeEmpty("a backup that did not verify never carries the nightly name");
        Names("*-wal").Concat(Names("*-shm")).Should().BeEmpty();
        logger.Inner.Entries.Should().Contain(e => e.EventId == 18114 && e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task PerformBackup_AGoodBackupOfTheSameDay_IsKept_WhenALaterNightlyFailsItsCheck()
    {
        DamageThePagesOf(_f.DbPath);
        var path = await NewService().PerformBackupAsync("scheduled");
        var failedAt = BackupFileNames.TimestampOf(Path.GetFileName(path!))!.Value;
        // The good backup of the same day, taken a little earlier.
        var good = BackupTestFolder.TouchFile(_f.BackupsDir, NightlyZip(failedAt.AddSeconds(-2)), failedAt.AddSeconds(-2));

        // A later retention pass (the next night's, or any other writer's) must not age the good one out for the bad one.
        BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(Daily: 2, Weekly: 0, Monthly: 0), failedAt.AddSeconds(1));

        File.Exists(good).Should().BeTrue("the unverified backup does not take the day's slot");
        File.Exists(path).Should().BeTrue("the newest unverified backup is kept for inspection");
    }

    [Fact]
    public async Task PerformBackup_UnverifiedBackups_KeepTheNewestThree_AndEveryVerifiedBackupStays()
    {
        var now = DateTime.Now;
        var verified = Enumerable.Range(1, 12).Select(i => NightlyZip(now.Date.AddDays(-i).AddHours(3))).ToList();
        foreach (var n in verified) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        var olderUnverified = Enumerable.Range(1, 3).Select(i => UnverifiedZip(now.Date.AddDays(-i).AddHours(4))).ToList();
        foreach (var n in olderUnverified) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        DamageThePagesOf(_f.DbPath);

        var path = await NewService().PerformBackupAsync("scheduled");

        Names("app.db.unverified-*").Should().HaveCount(3, "the new backup and the two newest of the older ones");
        File.Exists(path).Should().BeTrue();
        File.Exists(_f.InBackups(olderUnverified[2])).Should().BeFalse("the oldest unverified backup is the one that goes");
        verified.Should().OnlyContain(n => File.Exists(_f.InBackups(n)), "no good backup is deleted on the strength of one that did not verify");
    }

    [Fact]
    public async Task PerformBackup_WhenTheNewBackupVerifies_LeavesTheUnverifiedFilesAlone_AndRotatesTheNightlyFiles()
    {
        var now = DateTime.Now;
        for (var i = 1; i <= 30; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, NightlyZip(now.Date.AddDays(-i).AddHours(3)), now.AddDays(-i));
        var unverified = Enumerable.Range(1, 3).Select(i => UnverifiedZip(now.Date.AddDays(-i).AddHours(4))).ToList();
        foreach (var n in unverified) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));

        var path = await NewService().PerformBackupAsync("scheduled");

        BackupFileNames.ClassOf(Path.GetFileName(path!)).Should().Be(BackupClass.Nightly);
        unverified.Should().OnlyContain(n => File.Exists(_f.InBackups(n)));
        Names("app.db.backup-*").Count().Should().BeLessThanOrEqualTo(7 + 4 + 3);

    }
}
