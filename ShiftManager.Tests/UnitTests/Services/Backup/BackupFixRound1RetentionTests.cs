using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 fix round 1 (review I-1, I-2, I-3): retention never deletes a backup dated after "now" (a clock set back) nor the
/// file that was just written; each writer prunes only its own kind; and only files whose names match the exact patterns
/// the application writes are ever backups (a hand-placed <c>backup_old.db</c> is never touched).
/// </summary>
public sealed class BackupFixRound1RetentionTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 16, 3, 5, 0);

    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    private static BackupFileEntry Manual(DateTime ts) =>
        new($"backup_{ts:yyyyMMdd_HHmmss}.db.zip", BackupClass.Manual, ts, 64);

    private string Touch(string name, DateTime? lastWrite = null) =>
        BackupTestFolder.TouchFile(_f.BackupsDir, name, lastWrite ?? Now);

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    private static string NightlyZip(DateTime ts) => $"app.db.backup-{ts:yyyyMMdd-HHmmss}-scheduled.zip";

    // ---- I-1: a clock set back --------------------------------------------------------------------------------------

    [Fact]
    public void Policy_AManualBackupDatedAfterNow_IsNeverSelected_AndDoesNotCountAgainstTheCap()
    {
        var past = Enumerable.Range(1, 7).Select(i => Manual(Now.AddDays(-i))).ToList();
        var futureSoon = Manual(Now.AddMinutes(1));
        var futureFar = Manual(Now.AddDays(30));

        var deleted = BackupRetentionPolicy.SelectForDeletion(past.Append(futureSoon).Append(futureFar).ToList(), new BackupRetentionOptions(), Now);

        deleted.Should().BeEquivalentTo(new[] { past[6].Name, past[5].Name },
            "the five newest past backups stay, the two oldest go; the two future-dated ones are neither deleted nor counted");
    }

    [Fact]
    public void Policy_ANightlyBackupDatedAfterNow_IsNeverSelected_WhateverElseIsInTheFolder()
    {
        var oldNight = new BackupFileEntry(NightlyZip(new DateTime(2025, 1, 1, 3, 0, 0)), BackupClass.Nightly, new DateTime(2025, 1, 1, 3, 0, 0), 64);
        var future = new BackupFileEntry(NightlyZip(Now.AddDays(20)), BackupClass.Nightly, Now.AddDays(20), 64);

        var deleted = BackupRetentionPolicy.SelectForDeletion(new[] { oldNight, future }, new BackupRetentionOptions(), Now);

        deleted.Should().NotContain(future.Name);
        deleted.Should().BeEmpty("the old one is the newest of the files that count, so it stays too");
    }

    [Fact]
    public void Folder_ApplyRetention_ReportsTheFutureDatedBackups_AndTheyStayOnDisk()
    {
        var future1 = Touch(NightlyZip(Now.AddDays(5)));
        var future2 = Touch($"backup_{Now.AddHours(2):yyyyMMdd_HHmmss}.db.zip");
        for (var i = 1; i <= 12; i++) Touch(NightlyZip(Now.Date.AddDays(-i).AddHours(3)));

        var outcome = BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), Now);

        outcome.FutureDated.Should().BeEquivalentTo(new[] { Path.GetFileName(future1), Path.GetFileName(future2) });
        File.Exists(future1).Should().BeTrue();
        File.Exists(future2).Should().BeTrue();
        outcome.Deleted.Should().NotBeEmpty("the ordinary rotation still runs on the files that count");
    }

    [Fact]
    public async Task Finalizer_NeverDeletesTheFileItJustFinalized_EvenWhenItsStampIsOlderThanTheFiveKept()
    {
        // Five manual backups stamped later than the new one (but not in the future): by the count alone the new one is the sixth.
        var now = DateTime.Now;
        var newer = Enumerable.Range(1, 5).Select(i => $"backup_{now.AddMinutes(-i):yyyyMMdd_HHmmss}.db.zip").ToList();
        foreach (var n in newer) Touch(n, now);
        var fresh = _f.InBackups($"backup_{now.AddDays(-30):yyyyMMdd_HHmmss}.db");
        BackupTestFolder.CreateDatabase(fresh, 50, "fresh");

        var result = await BackupFinalizer.ZipAndPruneAsync(fresh, new BackupRetentionOptions(), NullLogger.Instance);

        result.Zipped.Should().BeTrue();
        File.Exists(result.FinalPath).Should().BeTrue("the backup the Owner was just told about is never pruned by its own run");
        newer.Should().OnlyContain(n => File.Exists(_f.InBackups(n)));
    }

    // ---- I-2: each writer prunes only its own kind; an unverified backup prunes nothing -----------------------------

    private void SeedEveryKind(DateTime now)
    {
        for (var i = 1; i <= 12; i++) Touch(NightlyZip(now.Date.AddDays(-i).AddHours(3)), now.AddDays(-i));
        for (var i = 1; i <= 8; i++) Touch($"backup_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));
        for (var i = 1; i <= 6; i++) Touch($"pre_purge_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));
        for (var i = 1; i <= 6; i++) Touch($"pre_restore_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));
        for (var i = 1; i <= 6; i++) Touch($"app.db.pre-migration-{now.AddDays(-i):yyyyMMdd-HHmmss}", now.AddDays(-i));
        for (var i = 1; i <= 6; i++) Touch($"app.db.unverified-{now.AddDays(-i):yyyyMMdd-HHmmss}-scheduled.zip", now.AddDays(-i));
    }

    private Dictionary<BackupClass, int> Counts() =>
        BackupFolderMaintenance.Scan(_f.BackupsDir).GroupBy(e => e.Class).ToDictionary(g => g.Key, g => g.Count());

    private string FreshRaw(string name, string tag = "fresh")
    {
        var raw = _f.InBackups(name);
        BackupTestFolder.CreateDatabase(raw, 30, tag);
        return raw;
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("pre_purge")]
    [InlineData("pre_restore")]
    public async Task Finalizer_ASafetyOrManualWriter_PrunesOnlyItsOwnKind(string writer)
    {
        var now = DateTime.Now;
        SeedEveryKind(now);
        var before = Counts();
        var raw = writer switch
        {
            "manual" => FreshRaw($"backup_{now:yyyyMMdd_HHmmss}.db"),
            "pre_purge" => FreshRaw($"pre_purge_{now:yyyyMMdd_HHmmss}.db"),
            _ => FreshRaw($"pre_restore_{now:yyyyMMdd_HHmmss}.db"),
        };

        await BackupFinalizer.ZipAndPruneAsync(raw, new BackupRetentionOptions(), NullLogger.Instance);

        var after = Counts();
        var own = writer switch { "manual" => BackupClass.Manual, "pre_purge" => BackupClass.PrePurge, _ => BackupClass.PreRestore };
        foreach (var kind in Enum.GetValues<BackupClass>())
        {
            if (kind == own)
                after[kind].Should().Be(kind == BackupClass.Manual ? 5 : 3, $"{writer} prunes its own kind to the cap");
            else
                after[kind].Should().Be(before[kind], $"{writer} must not touch {kind}");
        }
    }

    [Fact]
    public async Task Finalizer_ANightlyWriter_PrunesNightlyAndPreMigration_AndNothingElse()
    {
        var now = DateTime.Now;
        SeedEveryKind(now);
        var before = Counts();
        var raw = FreshRaw($"app.db.backup-{now:yyyyMMdd-HHmmss}-scheduled");

        await BackupFinalizer.ZipAndPruneAsync(raw, new BackupRetentionOptions(), NullLogger.Instance);

        var after = Counts();
        after[BackupClass.Nightly].Should().BeLessThan(before[BackupClass.Nightly] + 1, "the nightly rotation ran");
        after[BackupClass.PreMigration].Should().Be(3);
        after[BackupClass.Manual].Should().Be(before[BackupClass.Manual]);
        after[BackupClass.PrePurge].Should().Be(before[BackupClass.PrePurge]);
        after[BackupClass.PreRestore].Should().Be(before[BackupClass.PreRestore]);
        after[BackupClass.Unverified].Should().Be(before[BackupClass.Unverified], "a verified nightly writer never rotates the unverified files (PT-29 D15)");
    }

    [Fact]
    public async Task Finalizer_WithPruneOff_ZipsTheBackup_AndDeletesNothing()
    {
        var now = DateTime.Now;
        SeedEveryKind(now);
        var before = Names().ToList();
        var raw = FreshRaw($"app.db.backup-{now:yyyyMMdd-HHmmss}-scheduled");

        var result = await BackupFinalizer.ZipAndPruneAsync(raw, new BackupRetentionOptions(), NullLogger.Instance, prune: false);

        result.Zipped.Should().BeTrue();
        File.Exists(result.FinalPath).Should().BeTrue();
        Names().Should().BeEquivalentTo(before.Append(Path.GetFileName(result.FinalPath)), "an unverified nightly rotates nothing");
    }

    [Fact]
    public void Folder_ApplyRetention_WithAClassScope_DeletesOnlyThoseKinds()
    {
        for (var i = 1; i <= 12; i++) Touch(NightlyZip(Now.Date.AddDays(-i).AddHours(3)));
        for (var i = 1; i <= 9; i++) Touch($"backup_{Now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip");

        var outcome = BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), Now, classes: new[] { BackupClass.Manual });

        outcome.Deleted.Should().HaveCount(4).And.OnlyContain(n => n.StartsWith("backup_", StringComparison.Ordinal));
        Names("app.db.backup-*").Should().HaveCount(12, "the nightly files are outside the scope of this pass");
        Names("backup_*").Should().HaveCount(5);
    }

    // ---- I-3: exact file-name patterns ------------------------------------------------------------------------------

    [Theory]
    [InlineData("backup_old.db")]
    [InlineData("backup_notes.txt")]
    [InlineData("backup_before_v5.db")]
    [InlineData("backup_20261215_101010.txt")]
    [InlineData("backup_20261215_101010.db.bak")]
    [InlineData("backup_20261215_101010.dbx")]
    [InlineData("backup_20261345_999999.db")]
    [InlineData("pre_purge_x.db")]
    [InlineData("pre_restore_old.db.zip")]
    [InlineData("app.db.backup-notes")]
    [InlineData("app.db.backup-20261215-030000")]
    [InlineData("app.db.pre-migration-notes")]
    [InlineData("app.db.pre-migration-20261215-030000.zip")]
    public void ClassOf_AFileThatIsNotExactlyAnApplicationBackupName_IsNotABackup(string name)
    {
        BackupFileNames.ClassOf(name).Should().BeNull();
    }

    [Fact]
    public void Folder_HandPlacedFiles_AreNeverListedCountedDeletedOrZipped()
    {
        var handPlaced = new[] { "backup_old.db", "backup_notes.txt", "backup_before_v5.db", "pre_purge_x.db", "pre_restore_old.db" };
        foreach (var n in handPlaced) Touch(n, Now.AddYears(-3));
        for (var i = 1; i <= 8; i++) Touch($"backup_{Now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", Now.AddDays(-i));

        BackupFolderMaintenance.Scan(_f.BackupsDir).Select(e => e.Name).Should().NotIntersectWith(handPlaced);
        var outcome = BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), Now);

        outcome.Deleted.Should().HaveCount(3, "only the eight application-named manual backups count against the cap of five");
        handPlaced.Should().OnlyContain(n => File.Exists(_f.InBackups(n)));
    }

    [Fact]
    public async Task ZipLegacyFiles_LeavesHandPlacedFilesUncompressed()
    {
        var old = DateTime.Now.AddDays(-3);
        Touch("backup_old.db", old);
        Touch("backup_notes.txt", old);
        Touch($"backup_{old:yyyyMMdd_HHmmss}.db", old);

        var zipped = await BackupFinalizer.ZipLegacyFilesAsync(_f.BackupsDir, DateTime.Now, TimeSpan.FromMinutes(10), NullLogger.Instance);

        zipped.Should().Be(1, "only the file whose name the application wrote is a backup");
        File.Exists(_f.InBackups("backup_old.db")).Should().BeTrue();
        File.Exists(_f.InBackups("backup_notes.txt")).Should().BeTrue();
        Names("*.zip").Should().ContainSingle();
    }
}
