using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>PT-29 (R171): zip the finished backup, then prune the folder; never throws, never prunes on the strength of an unzipped backup.</summary>
public sealed class BackupFinalizerTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    private static string ManualName(DateTime ts) => $"backup_{ts:yyyyMMdd_HHmmss}.db";

    private IEnumerable<string> Names() =>
        Directory.GetFiles(_f.BackupsDir).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public async Task ZipAndPrune_ZipsTheFile_DeletesTheOriginal_AndPrunesItsKind()
    {
        // Six older manual backups already zipped; the new one is the seventh: the two oldest go (keep 5).
        var now = DateTime.Now;
        var older = Enumerable.Range(1, 6).Select(i => ManualName(now.AddDays(-i)) + ".zip").ToList();
        foreach (var n in older) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        var fresh = _f.InBackups(ManualName(now));
        BackupTestFolder.CreateDatabase(fresh, 100, "fresh");

        var result = await BackupFinalizer.ZipAndPruneAsync(fresh, new BackupRetentionOptions(), NullLogger.Instance);

        result.Zipped.Should().BeTrue();
        result.FinalPath.Should().Be(fresh + ".zip");
        File.Exists(fresh).Should().BeFalse();
        BackupTestFolder.ReadTag(_f.ExtractOnlyEntry(result.FinalPath)).Should().Be("fresh");
        Names().Should().BeEquivalentTo(older.Take(4).Append(Path.GetFileName(fresh) + ".zip"), "the new one plus the four newest older ones");
    }

    [Fact]
    public async Task ZipAndPrune_WhenZippingFails_KeepsTheRawBackup_ReturnsItsPath_AndPrunesNothing()
    {
        var now = DateTime.Now;
        var older = Enumerable.Range(1, 6).Select(i => ManualName(now.AddDays(-i)) + ".zip").ToList();
        foreach (var n in older) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        var fresh = _f.InBackups(ManualName(now));
        BackupTestFolder.CreateDatabase(fresh, 100, "fresh");
        // Block the zip: a DIRECTORY with the zip's name makes the final rename fail.
        Directory.CreateDirectory(fresh + ".zip");

        var result = await BackupFinalizer.ZipAndPruneAsync(fresh, new BackupRetentionOptions(), NullLogger.Instance);

        result.Zipped.Should().BeFalse();
        result.FinalPath.Should().Be(fresh);
        BackupTestFolder.ReadTag(fresh).Should().Be("fresh", "the uncompressed backup is intact");
        Directory.GetFiles(_f.BackupsDir, "*.zip").Should().HaveCount(6, "retention is skipped when the new backup is not in its final form");
        Directory.GetFiles(_f.BackupsDir, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task ZipAndPrune_NeverDeletesAProtectedFile()
    {
        var now = DateTime.Now;
        var restoredFrom = ManualName(now.AddDays(-9)) + ".zip";
        BackupTestFolder.TouchFile(_f.BackupsDir, restoredFrom, now.AddDays(-9));
        foreach (var i in Enumerable.Range(1, 5))
            BackupTestFolder.TouchFile(_f.BackupsDir, ManualName(now.AddDays(-i)) + ".zip", now.AddDays(-i));
        var fresh = _f.InBackups(ManualName(now));
        BackupTestFolder.CreateDatabase(fresh, 10, "fresh");

        await BackupFinalizer.ZipAndPruneAsync(fresh, new BackupRetentionOptions(), NullLogger.Instance, protectedNames: new[] { restoredFrom });

        Names().Should().Contain(restoredFrom);
    }

    [Fact]
    public async Task ZipAndPrune_AMissingFile_DoesNotThrow()
    {
        var result = await BackupFinalizer.ZipAndPruneAsync(_f.InBackups(ManualName(DateTime.Now)), new BackupRetentionOptions(), NullLogger.Instance);

        result.Zipped.Should().BeFalse();
    }

    // ---- legacy catch-up -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ZipLegacyFiles_ZipsOldUncompressedBackups_ButNotPreMigrationCopiesNorYoungFilesNorZips()
    {
        var now = DateTime.Now;
        var oldAge = now.AddHours(-3);

        string Db(string name, DateTime written)
        {
            var path = _f.InBackups(name);
            BackupTestFolder.CreateDatabase(path, 30, name);
            File.SetLastWriteTime(path, written);
            return path;
        }

        Db("backup_20260101_101010.db", oldAge);
        Db("pre_restore_20260101_101010.db", oldAge);
        Db("pre_purge_20260101_101010.db", oldAge);
        Db("app.db.backup-20260101-030000-scheduled", oldAge);
        Db("app.db.pre-migration-20260101-030000", oldAge);          // Q27 = B: stays uncompressed
        Db("backup_20260202_101010.db", now.AddMinutes(-2));          // young: may still be being written
        BackupTestFolder.TouchFile(_f.BackupsDir, "backup_20260303_101010.db.zip", oldAge);   // already a zip
        BackupTestFolder.TouchFile(_f.BackupsDir, "notes.txt", oldAge);                       // not a backup

        var zipped = await BackupFinalizer.ZipLegacyFilesAsync(_f.BackupsDir, now, TimeSpan.FromMinutes(10), NullLogger.Instance);

        zipped.Should().Be(4);
        Names().Should().BeEquivalentTo(new[]
        {
            "app.db.backup-20260101-030000-scheduled.zip",
            "app.db.pre-migration-20260101-030000",
            "backup_20260101_101010.db.zip",
            "backup_20260202_101010.db",
            "backup_20260303_101010.db.zip",
            "notes.txt",
            "pre_purge_20260101_101010.db.zip",
            "pre_restore_20260101_101010.db.zip",
        });
        BackupTestFolder.ReadTag(_f.ExtractOnlyEntry(_f.InBackups("backup_20260101_101010.db.zip"))).Should().Be("backup_20260101_101010.db");
    }

    [Fact]
    public async Task ZipLegacyFiles_OneFileThatCannotBeZipped_DoesNotStopTheOthers_AndNeverThrows()
    {
        var now = DateTime.Now;
        var bad = BackupTestFolder.TouchFile(_f.BackupsDir, "backup_20260101_101010.db", now.AddHours(-3));
        Directory.CreateDirectory(bad + ".zip");   // blocks this one
        var good = BackupTestFolder.TouchFile(_f.BackupsDir, "backup_20260102_101010.db", now.AddHours(-3));

        var zipped = await BackupFinalizer.ZipLegacyFilesAsync(_f.BackupsDir, now, TimeSpan.FromMinutes(10), NullLogger.Instance);

        zipped.Should().Be(1);
        File.Exists(bad).Should().BeTrue();
        File.Exists(good).Should().BeFalse();
        File.Exists(good + ".zip").Should().BeTrue();
    }

    [Fact]
    public async Task ZipLegacyFiles_MissingFolder_ReturnsZero()
    {
        (await BackupFinalizer.ZipLegacyFilesAsync(Path.Combine(_f.Root, "nope"), DateTime.Now, TimeSpan.Zero, NullLogger.Instance)).Should().Be(0);
    }
}
