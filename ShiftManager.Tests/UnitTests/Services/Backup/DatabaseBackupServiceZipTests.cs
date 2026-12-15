using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 (R171): the nightly / startup backup is zipped, optionally encrypted first, and pruned with the configured
/// counts. Real SQLite files under %TEMP%\pts9; the service is driven through <c>PerformBackupAsync</c> as the
/// scheduler does.
/// </summary>
public sealed class DatabaseBackupServiceZipTests : IDisposable
{
    private const string Pass = "nightly passphrase";

    private readonly BackupTestFolder _f = new();

    public DatabaseBackupServiceZipTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 250, tag: "live");
    }

    public void Dispose() => _f.Dispose();

    private DatabaseBackupService NewService(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _f.ConnectionString,
            ["Backup:Directory"] = _f.BackupsDir,
        };
        if (extra != null)
            foreach (var kv in extra) settings[kv.Key] = kv.Value;
        return new DatabaseBackupService(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), NullLogger<DatabaseBackupService>.Instance);
    }

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    private static string NightlyZip(DateTime ts) => $"app.db.backup-{ts:yyyyMMdd-HHmmss}-scheduled.zip";

    // ---- zipping -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PerformBackup_WritesAZipHoldingAVerifiedCopy_AndNoUncompressedFile()
    {
        var path = await NewService().PerformBackupAsync("scheduled");

        path.Should().NotBeNull();
        Path.GetFileName(path).Should().MatchRegex(@"^app\.db\.backup-\d{8}-\d{6}-scheduled\.zip$");
        File.Exists(path).Should().BeTrue("the returned path is the file that is on disk");
        Names().Should().ContainSingle().Which.Should().Be(Path.GetFileName(path), "the uncompressed copy is deleted after the zip verified");

        var inner = BackupTestFolder.ZipEntryNames(path!).Should().ContainSingle().Subject;
        inner.Should().Be(Path.GetFileName(path)![..^".zip".Length]);
        var extracted = _f.ExtractOnlyEntry(path!);
        BackupTestFolder.ReadTag(extracted).Should().Be("live");
        BackupTestFolder.RowCount(extracted).Should().Be(250);
        BackupTestFolder.IntegrityCheck(extracted).Should().Be("ok");
    }

    [Fact]
    public async Task PerformBackup_ZipIsMuchSmallerThanTheDatabase()
    {
        var path = await NewService().PerformBackupAsync("scheduled");

        new FileInfo(path!).Length.Should().BeLessThan(new FileInfo(_f.DbPath).Length / 3);
    }

    [Fact]
    public async Task PerformBackup_WithAPassphrase_ZipsTheEncryptedFile_AndItDecryptsToTheDatabase()
    {
        var path = await NewService(new() { ["Backup:EncryptionPassphrase"] = Pass }).PerformBackupAsync("scheduled");

        var entry = BackupTestFolder.ZipEntryNames(path!).Should().ContainSingle().Subject;
        entry.Should().EndWith(".enc");
        var encPath = Path.Combine(_f.Root, "extracted.enc");
        File.WriteAllBytes(encPath, BackupTestFolder.ReadZipEntry(path!, entry));
        var plain = Path.Combine(_f.Root, "plain.db");
        File.WriteAllBytes(plain, BackupTestFolder.LegacyDecrypt(encPath, Pass));
        BackupTestFolder.ReadTag(plain).Should().Be("live");
        Names().Should().ContainSingle("no plaintext and no .enc copy is left in the folder");
    }

    [Fact]
    public async Task PerformBackup_ThenRestore_BringsBackTheBackedUpDatabase()
    {
        var path = await NewService().PerformBackupAsync("scheduled");
        // The live database moves on after the backup...
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(_f.ConnectionString))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Rows WHERE Id > 10; UPDATE Meta SET Tag = 'changed';";
            cmd.ExecuteNonQuery();
        }
        BackupTestFolder.RowCount(_f.DbPath).Should().Be(10);

        await DatabaseRestorer.RestoreAsync(_f.DbPath, _f.ConnectionString, path!, _f.BackupsDir, null, new BackupRetentionOptions(), NullLogger.Instance);

        BackupTestFolder.ReadTag(_f.DbPath).Should().Be("live");
        BackupTestFolder.RowCount(_f.DbPath).Should().Be(250);
    }

    [Fact]
    public async Task PerformBackup_WhenTheZipCannotBeWritten_KeepsTheUncompressedBackup_ReturnsIt_AndPrunesNothing()
    {
        var now = DateTime.Now;
        var older = Enumerable.Range(1, 12).Select(i => NightlyZip(now.AddDays(-i))).ToList();
        foreach (var n in older) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        for (var s = -1; s <= 8; s++)
            Directory.CreateDirectory(_f.InBackups($"app.db.backup-{now.AddSeconds(s):yyyyMMdd-HHmmss}-scheduled.zip"));

        var path = await NewService().PerformBackupAsync("scheduled");

        Path.GetFileName(path).Should().MatchRegex(@"^app\.db\.backup-\d{8}-\d{6}-scheduled$", "no .zip: the raw copy is the backup now");
        BackupTestFolder.ReadTag(path!).Should().Be("live");
        Names().Where(n => older.Contains(n)).Should().HaveCount(12, "nothing is pruned on the strength of a backup that is not in its final form");
    }

    // ---- rotation ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PerformBackup_PrunesWithTheDefaultSevenFourThree()
    {
        var now = DateTime.Now;
        // One zip per night for the last 120 nights (as the rotation would have left them: the policy decides).
        for (var i = 120; i >= 1; i--)
            BackupTestFolder.TouchFile(_f.BackupsDir, NightlyZip(now.Date.AddDays(-i).AddHours(3)), now.AddDays(-i));

        var path = await NewService().PerformBackupAsync("scheduled");

        var nightly = Names("app.db.backup-*").ToList();
        nightly.Should().Contain(Path.GetFileName(path));
        nightly.Count.Should().BeLessThanOrEqualTo(7 + 4 + 3);
        nightly.Count.Should().BeGreaterThanOrEqualTo(7, "at least the last seven days are kept");
    }

    [Fact]
    public async Task PerformBackup_PrunesWithTheConfiguredCounts_NotAHardCodedTwo()
    {
        var now = DateTime.Now;
        for (var i = 1; i <= 12; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, NightlyZip(now.Date.AddDays(-i).AddHours(3)), now.AddDays(-i));
        for (var i = 1; i <= 5; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, $"app.db.pre-migration-{now.AddDays(-i):yyyyMMdd-HHmmss}", now.AddDays(-i));
        for (var i = 1; i <= 9; i++)
            BackupTestFolder.TouchFile(_f.BackupsDir, $"backup_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));

        var path = await NewService(new()
        {
            ["Backup:Retention:Daily"] = "2",
            ["Backup:Retention:Weekly"] = "0",
            ["Backup:Retention:Monthly"] = "0",
            ["Backup:Retention:PreMigration"] = "2",
            ["Backup:Retention:Manual"] = "4",
        }).PerformBackupAsync("scheduled");

        Names("app.db.backup-*").Should().BeEquivalentTo(new[] { Path.GetFileName(path), NightlyZip(now.Date.AddDays(-1).AddHours(3)) });
        Names("app.db.pre-migration-*").Should().HaveCount(2);
        Names("backup_*").Should().HaveCount(9, "the nightly run prunes nightly and pre-migration copies only; manual backups are the Owner page's to prune (PT-29 fix round 1, I-2)");
    }

    [Fact]
    public async Task PerformBackup_ZipsLegacyUncompressedBackupsThatAreStillKept()
    {
        var now = DateTime.Now;
        var legacy = _f.InBackups($"backup_{now.AddDays(-2):yyyyMMdd_HHmmss}.db");
        BackupTestFolder.CreateDatabase(legacy, 20, "legacy");
        File.SetLastWriteTime(legacy, now.AddDays(-2));
        var migration = BackupTestFolder.TouchFile(_f.BackupsDir, $"app.db.pre-migration-{now.AddDays(-2):yyyyMMdd-HHmmss}", now.AddDays(-2));

        await NewService().PerformBackupAsync("scheduled");

        File.Exists(legacy).Should().BeFalse();
        File.Exists(legacy + ".zip").Should().BeTrue();
        File.Exists(migration).Should().BeTrue("pre-migration copies stay uncompressed (Q27 = B)");
    }
}
