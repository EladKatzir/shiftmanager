using FluentAssertions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>PT-29 (R171): the Backups folder on disk: listing and the retention pass (real files under %TEMP%\pts9).</summary>
public sealed class BackupFolderMaintenanceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 16, 3, 5, 0);

    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    private string Touch(string name, DateTime? lastWrite = null, int bytes = 64) =>
        BackupTestFolder.TouchFile(_f.BackupsDir, name, lastWrite ?? Now, bytes);

    private static string NightlyName(DateTime ts) => $"app.db.backup-{ts:yyyyMMdd-HHmmss}-scheduled.zip";

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    // ---- Scan ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Scan_ListsBackupFilesWithTheirKindTimeAndSize_AndNothingElse()
    {
        Touch("app.db.backup-20261215-030000-scheduled.zip", bytes: 100);
        Touch("backup_20261214_101010.db.zip", bytes: 200);
        Touch("pre_restore_20261213_101010.db.zip", bytes: 300);
        Touch("pre_purge_20261212_101010.db", bytes: 400);
        Touch("app.db.pre-migration-20261211-101010", bytes: 500);
        Touch("notes.txt");
        Touch("app.db.backup-20261215-030000-scheduled-wal");
        Touch("restore_abc.restoretmp");
        Touch("backup_20261214_101010.db.zip.tmp");
        Directory.CreateDirectory(Path.Combine(_f.BackupsDir, "backup_sub"));

        var scan = BackupFolderMaintenance.Scan(_f.BackupsDir);

        scan.Select(e => (e.Name, e.Class, e.TimestampLocal, e.SizeBytes)).OrderBy(e => e.Name, StringComparer.Ordinal).Should().Equal(new[]
        {
            ("app.db.backup-20261215-030000-scheduled.zip", BackupClass.Nightly, new DateTime(2026, 12, 15, 3, 0, 0), 100L),
            ("app.db.pre-migration-20261211-101010", BackupClass.PreMigration, new DateTime(2026, 12, 11, 10, 10, 10), 500L),
            ("backup_20261214_101010.db.zip", BackupClass.Manual, new DateTime(2026, 12, 14, 10, 10, 10), 200L),
            ("pre_purge_20261212_101010.db", BackupClass.PrePurge, new DateTime(2026, 12, 12, 10, 10, 10), 400L),
            ("pre_restore_20261213_101010.db.zip", BackupClass.PreRestore, new DateTime(2026, 12, 13, 10, 10, 10), 300L),
        });
    }

    [Fact]
    public void Scan_AFileWhoseNameHasNoTime_IsNotABackup()
    {
        // PT-29 fix round 1 (I-3): a hand-placed backup_old.db is not one of ours; it is never listed, so never deleted.
        Touch("backup_old.db", new DateTime(2026, 5, 6, 7, 8, 9));

        BackupFolderMaintenance.Scan(_f.BackupsDir).Should().BeEmpty();
    }

    [Fact]
    public void Scan_MissingFolder_IsEmpty()
    {
        BackupFolderMaintenance.Scan(Path.Combine(_f.Root, "nope")).Should().BeEmpty();
    }

    // ---- ApplyRetention ------------------------------------------------------------------------------------------

    [Fact]
    public void ApplyRetention_After120SimulatedNights_TheFolderHoldsAtMostSevenFourThreeNightly_FiveManual_ThreePerSafetyClass()
    {
        for (var i = 119; i >= 0; i--)
        {
            var night = Now.Date.AddDays(-i).AddHours(3);
            Touch(NightlyName(night));
            Touch($"backup_{night.AddHours(1):yyyyMMdd_HHmmss}.db.zip");
            Touch($"pre_restore_{night.AddHours(2):yyyyMMdd_HHmmss}.db.zip");
            Touch($"pre_purge_{night.AddHours(2):yyyyMMdd_HHmmss}.db.zip");
            Touch($"app.db.pre-migration-{night.AddHours(-1):yyyyMMdd-HHmmss}");

            // The pass runs after everything of that night was written: a file dated after "now" is future-dated and is never deleted.
            BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), night.AddHours(2).AddMinutes(5));
        }
        Touch("notes.txt");
        Touch("app.db", Now);

        var all = BackupFolderMaintenance.Scan(_f.BackupsDir);
        all.Count(e => e.Class == BackupClass.Nightly).Should().Be(11, "7 daily + 4 weekly + 3 monthly, overlapping: 10-16 Dec, 6 Dec, 29-30 Nov, 31 Oct");
        all.Count(e => e.Class == BackupClass.Nightly).Should().BeLessThanOrEqualTo(7 + 4 + 3);
        all.Count(e => e.Class == BackupClass.Manual).Should().Be(5);
        all.Count(e => e.Class == BackupClass.PreRestore).Should().Be(3);
        all.Count(e => e.Class == BackupClass.PrePurge).Should().Be(3);
        all.Count(e => e.Class == BackupClass.PreMigration).Should().Be(3);
        Names().Should().Contain("notes.txt").And.Contain("app.db", "files that are not backups are never touched");
    }

    [Fact]
    public void ApplyRetention_ReportsWhatItDeleted_AndLeavesTheNewestOfEachKind()
    {
        var names = Enumerable.Range(0, 7).Select(i => $"backup_{Now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip").ToList();
        foreach (var n in names) Touch(n);

        var outcome = BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), Now);

        outcome.Deleted.Should().BeEquivalentTo(names.Skip(5));
        outcome.Failed.Should().BeEmpty();
        Names().Should().BeEquivalentTo(names.Take(5));
    }

    [Fact]
    public void ApplyRetention_NeverDeletesAProtectedFile_EvenWhenThePolicySelectsIt()
    {
        var names = Enumerable.Range(0, 7).Select(i => $"pre_restore_{Now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip").ToList();
        foreach (var n in names) Touch(n);

        var outcome = BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), Now,
            protectedNames: new[] { names[6].ToUpperInvariant() });   // the oldest: the file a restore is reading

        outcome.Deleted.Should().BeEquivalentTo(new[] { names[3], names[4], names[5] });
        Names().Should().Contain(names[6]);
    }

    [Fact]
    public void ApplyRetention_DeletesTheSideFilesOfADeletedBackup_AndNeverTreatsThemAsBackups()
    {
        var oldRaw = "app.db.backup-20261201-030000-scheduled";
        var newRaw = "app.db.backup-20261216-030000-scheduled";
        Touch(oldRaw); Touch(oldRaw + "-wal"); Touch(oldRaw + "-shm");
        Touch(newRaw); Touch(newRaw + "-wal");

        BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(Daily: 1, Weekly: 0, Monthly: 0), Now);

        Names().Should().BeEquivalentTo(new[] { newRaw, newRaw + "-wal" });
    }

    [Fact]
    public void ApplyRetention_SweepsScratchFilesOlderThanADay_AndKeepsFreshOnes()
    {
        // The scratch files this feature writes (exact generated names; M-8: a hand-placed *.tmp is never swept, see BackupScratchFileTests).
        var oldRestore = "restore_" + new string('a', 32) + ".restoretmp";
        var freshRestore = "restore_" + new string('b', 32) + ".restoretmp";
        Touch(oldRestore, Now.AddDays(-2));
        Touch("backup_20261214_101010.db.zip.0123456789abcdef.tmp", Now.AddDays(-2));
        Touch(freshRestore, Now.AddMinutes(-5));
        Touch("backup_20261216_030000.db.zip", Now);

        BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), Now);

        Names().Should().BeEquivalentTo(freshRestore, "backup_20261216_030000.db.zip");
    }

    [Fact]
    public void ApplyRetention_AFileThatCannotBeDeleted_IsReported_AndTheRestIsStillDeleted()
    {
        if (!OperatingSystem.IsWindows()) return;   // an open handle blocks deletion on Windows only

        var names = Enumerable.Range(0, 8).Select(i => $"backup_{Now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip").ToList();
        foreach (var n in names) Touch(n);
        using var lockedHandle = new FileStream(_f.InBackups(names[5]), FileMode.Open, FileAccess.Read, FileShare.None);

        var outcome = BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), Now);

        outcome.Failed.Should().BeEquivalentTo(new[] { names[5] });
        outcome.Deleted.Should().BeEquivalentTo(new[] { names[6], names[7] });
    }

    [Fact]
    public void ApplyRetention_MissingFolder_DoesNothing()
    {
        var outcome = BackupFolderMaintenance.ApplyRetention(Path.Combine(_f.Root, "nope"), new BackupRetentionOptions(), Now);

        outcome.Deleted.Should().BeEmpty();
        outcome.Failed.Should().BeEmpty();
    }
}
