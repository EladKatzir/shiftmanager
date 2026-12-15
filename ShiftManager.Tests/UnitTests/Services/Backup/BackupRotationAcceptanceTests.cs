using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 (R171) acceptance line, with real files end to end: after 120 simulated nights the Backups folder holds at most
/// 7 + 4 + 3 nightly zips, 5 manual backups and 3 copies of each safety class, and EVERY file left in it restores.
/// (Manual, pre-restore, pre-purge and pre-migration copies are capped by count, so ten nights of them stand for the 120.)
/// Each night makes real SQLite databases (a copy of one template whose header <c>user_version</c> is stamped with a
/// unique number, so a restored file can be told apart without opening 600 connections), zips them with the real zipper
/// and runs the real retention pass; the survivors are then restored one by one through <see cref="DatabaseRestorer"/>
/// (each into its own scratch folder, because a restore itself prunes the folder it runs in).
/// </summary>
public sealed class BackupRotationAcceptanceTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 12, 16, 3, 5, 0);

    private readonly BackupTestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string TemplatePath => Path.Combine(_folder.Root, "template.db");

    private int _nextStamp;

    /// <summary>A copy of the template with a unique <c>user_version</c> (SQLite header bytes 60-63, big-endian); returns the stamp.</summary>
    private int NewDatabaseCopy(string path)
    {
        File.Copy(TemplatePath, path);
        var stamp = ++_nextStamp;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        stream.Position = 60;
        stream.Write(new[] { (byte)(stamp >> 24), (byte)(stamp >> 16), (byte)(stamp >> 8), (byte)stamp });
        return stamp;
    }

    private static int StampOf(string dbPath)
    {
        var header = new byte[64];
        using var stream = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.ReadExactly(header, 0, header.Length);
        return (header[60] << 24) | (header[61] << 16) | (header[62] << 8) | header[63];
    }

    private async Task<(string Name, int Stamp)> MakeZippedBackupAsync(string fileName)
    {
        var raw = _folder.InBackups(fileName);
        var stamp = NewDatabaseCopy(raw);
        File.SetLastWriteTime(raw, Today);
        var zipped = await BackupZipper.ZipAsync(raw);
        return (Path.GetFileName(zipped.ZipPath), stamp);
    }

    [Fact]
    public async Task After120SimulatedNights_TheFolderIsBounded_AndEveryBackupLeftRestores()
    {
        var options = new BackupRetentionOptions();
        BackupTestFolder.CreateDatabase(TemplatePath, rows: 10, tag: "template");
        var stampOf = new Dictionary<string, int>(StringComparer.Ordinal);   // file name -> stamp of the database inside

        for (var i = 119; i >= 0; i--)
        {
            var night = Today.Date.AddDays(-i).AddHours(3);

            var nightly = await MakeZippedBackupAsync($"app.db.backup-{night:yyyyMMdd-HHmmss}-scheduled");
            stampOf[nightly.Name] = nightly.Stamp;
            // The other kinds are capped by count, not by age, so ten nights of them (more than any cap) prove the cap.
            if (i < 10)
            {
                var manual = await MakeZippedBackupAsync($"backup_{night.AddHours(1):yyyyMMdd_HHmmss}.db");
                stampOf[manual.Name] = manual.Stamp;
                var preRestore = await MakeZippedBackupAsync($"pre_restore_{night.AddHours(2):yyyyMMdd_HHmmss}.db");
                stampOf[preRestore.Name] = preRestore.Stamp;
                var prePurge = await MakeZippedBackupAsync($"pre_purge_{night.AddHours(2):yyyyMMdd_HHmmss}.db");
                stampOf[prePurge.Name] = prePurge.Stamp;

                // pre-migration copies are never zipped (Q27 = B): a plain database named like Program.cs names it
                var migrationName = $"app.db.pre-migration-{night.AddHours(-1):yyyyMMdd-HHmmss}";
                stampOf[migrationName] = NewDatabaseCopy(_folder.InBackups(migrationName));
            }

            // Run after everything of that night was written (a file dated after "now" is future-dated and never deleted).
            BackupFolderMaintenance.ApplyRetention(_folder.BackupsDir, options, night.AddHours(2).AddMinutes(5));
        }

        var left = BackupFolderMaintenance.Scan(_folder.BackupsDir);
        left.Count(e => e.Class == BackupClass.Nightly).Should().BeLessThanOrEqualTo(7 + 4 + 3);
        left.Count(e => e.Class == BackupClass.Manual).Should().Be(5);
        left.Count(e => e.Class == BackupClass.PreRestore).Should().Be(3);
        left.Count(e => e.Class == BackupClass.PrePurge).Should().Be(3);
        left.Count(e => e.Class == BackupClass.PreMigration).Should().Be(3);
        left.Should().OnlyContain(e => e.Class != BackupClass.PreMigration || !e.Name.EndsWith(".zip", StringComparison.Ordinal),
            "pre-migration copies stay uncompressed");
        left.Where(e => e.Class != BackupClass.PreMigration).Should().OnlyContain(
            e => e.Name.EndsWith(BackupFileNames.ZipExtension, StringComparison.Ordinal), "everything else is a zip");
        left.Should().HaveCountGreaterThan(20, "the survivors are what is restored below");
        Directory.GetFiles(_folder.BackupsDir).Should().HaveCount(left.Count, "nothing but backups is in the folder");

        foreach (var entry in left)
        {
            using var scratch = new BackupTestFolder();
            File.Copy(_folder.InBackups(entry.Name), scratch.InBackups(entry.Name));
            BackupTestFolder.CreateDatabase(scratch.DbPath, rows: 3, tag: "live");

            await DatabaseRestorer.RestoreAsync(
                scratch.DbPath, scratch.ConnectionString, scratch.InBackups(entry.Name), scratch.BackupsDir,
                passphrase: null, options, NullLogger.Instance);

            StampOf(scratch.DbPath).Should().Be(stampOf[entry.Name], $"restoring {entry.Name} brings back its own database");
            BackupTestFolder.ReadTag(scratch.DbPath).Should().Be("template");
            BackupTestFolder.IntegrityCheck(scratch.DbPath).Should().Be("ok");
        }
    }
}
