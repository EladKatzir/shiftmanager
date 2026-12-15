using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 (R171): restoring from a zip works end to end on a temp database, and so do the formats that already worked
/// (<c>.db</c>, <c>.enc</c>, the bare nightly name). The live database is a real SQLite file that the test itself has
/// open in the connection pool, as the running application does.
/// </summary>
public sealed class DatabaseRestorerTests : IDisposable
{
    private const string Pass = "restore passphrase";

    private readonly BackupTestFolder _f = new();

    public DatabaseRestorerTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 40, tag: "live");
    }

    public void Dispose() => _f.Dispose();

    private static BackupRetentionOptions Defaults => new();

    private Task<DatabaseRestoreResult> Restore(string backupFile, string? passphrase = null, BackupRetentionOptions? retention = null) =>
        DatabaseRestorer.RestoreAsync(
            _f.DbPath, _f.ConnectionString, _f.InBackups(backupFile), _f.BackupsDir, passphrase, retention ?? Defaults, NullLogger.Instance);

    private string PlainBackup(string name, string tag = "backup", int rows = 300)
    {
        var path = _f.InBackups(name);
        BackupTestFolder.CreateDatabase(path, rows, tag);
        return path;
    }

    private void HoldThePoolOpen()
    {
        // The running application keeps pooled connections to the live file; the restore must release them.
        var pooled = new SqliteConnection(_f.ConnectionString);
        pooled.Open();
        using var cmd = pooled.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Rows";
        cmd.ExecuteScalar().Should().NotBeNull();
        pooled.Close();   // returned to the pool, the file handle stays open
    }

    private IEnumerable<string> Names(string pattern) =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    private void AssertRestoredFrom(string tag, long rows)
    {
        BackupTestFolder.ReadTag(_f.DbPath).Should().Be(tag);
        BackupTestFolder.RowCount(_f.DbPath).Should().Be(rows);
        BackupTestFolder.IntegrityCheck(_f.DbPath).Should().Be("ok");
        File.Exists(_f.DbPath + "-wal").Should().BeFalse();
        File.Exists(_f.DbPath + "-shm").Should().BeFalse();
        Names("*" + BackupFileNames.RestoreTempExtension).Should().BeEmpty("no scratch file is left behind");
        Names("pre_restore_*.db").Should().BeEmpty("the pre-restore copy is zipped and the raw one deleted");
    }

    private void AssertPreRestoreCopyIsTheOldLiveDatabase(DatabaseRestoreResult result)
    {
        result.PreRestoreZipped.Should().BeTrue();
        Path.GetFileName(result.PreRestoreBackupPath).Should().MatchRegex(@"^pre_restore_\d{8}_\d{6}\.db\.zip$");
        var copy = _f.ExtractOnlyEntry(result.PreRestoreBackupPath);
        BackupTestFolder.ReadTag(copy).Should().Be("live");
        BackupTestFolder.RowCount(copy).Should().Be(40);
    }

    // ---- every shape of backup file restores ----------------------------------------------------------------------

    [Fact]
    public async Task Restore_FromAZip_ReplacesTheLiveDatabase_EndToEnd()
    {
        var zipped = await BackupZipper.ZipAsync(PlainBackup("backup_20261215_101010.db", tag: "from-zip", rows: 300));
        HoldThePoolOpen();

        var result = await Restore(Path.GetFileName(zipped.ZipPath));

        AssertRestoredFrom("from-zip", 300);
        AssertPreRestoreCopyIsTheOldLiveDatabase(result);
        File.Exists(zipped.ZipPath).Should().BeTrue("the backup that was restored stays");
    }

    [Fact]
    public async Task Restore_FromAPlainDbFile_StillWorks()
    {
        PlainBackup("backup_20261215_101010.db", tag: "from-db", rows: 120);
        HoldThePoolOpen();

        var result = await Restore("backup_20261215_101010.db");

        AssertRestoredFrom("from-db", 120);
        AssertPreRestoreCopyIsTheOldLiveDatabase(result);
        File.Exists(_f.InBackups("backup_20261215_101010.db")).Should().BeTrue();
    }

    [Fact]
    public async Task Restore_FromABareNightlyName_StillWorks()
    {
        PlainBackup("app.db.backup-20261215-030000-scheduled", tag: "from-nightly", rows: 90);

        await Restore("app.db.backup-20261215-030000-scheduled");

        AssertRestoredFrom("from-nightly", 90);
    }

    [Fact]
    public async Task Restore_FromAnEncryptedBackup_StillWorks_WithThePassphrase()
    {
        var plain = PlainBackup("work.db", tag: "from-enc", rows: 70);
        BackupTestFolder.LegacyEncrypt(plain, _f.InBackups("app.db.backup-20261215-030000-scheduled.enc"), Pass);
        File.Delete(plain);

        await Restore("app.db.backup-20261215-030000-scheduled.enc", Pass);

        AssertRestoredFrom("from-enc", 70);
    }

    [Fact]
    public async Task Restore_FromAZipOfAnEncryptedBackup_Works_WithThePassphrase()
    {
        var plain = PlainBackup("work.db", tag: "from-zip-enc", rows: 65);
        var enc = _f.InBackups("app.db.backup-20261215-030000-scheduled.enc");
        await BackupCrypto.EncryptFileAsync(plain, enc, Pass);
        File.Delete(plain);
        var zip = await BackupZipper.ZipAsync(enc);

        await Restore(Path.GetFileName(zip.ZipPath), Pass);

        AssertRestoredFrom("from-zip-enc", 65);
    }

    // ---- refusals touch nothing ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("text-in-zip")]
    [InlineData("zip-slip")]
    [InlineData("encrypted-no-passphrase")]
    [InlineData("encrypted-wrong-passphrase")]
    public async Task Restore_OfABackupThatCannotBeUsed_LeavesTheLiveDatabaseAndTheFolderUntouched(string kind)
    {
        string name;
        string? passphrase = null;
        switch (kind)
        {
            case "text-in-zip":
                name = "backup_20261215_101010.db.zip";
                BackupTestFolder.WriteZip(_f.InBackups(name), ("backup_20261215_101010.db", System.Text.Encoding.UTF8.GetBytes("not a database, just a long enough line of text")));
                break;
            case "zip-slip":
                name = "backup_20261215_101010.db.zip";
                BackupTestFolder.WriteZip(_f.InBackups(name), ("..\\..\\app.db", File.ReadAllBytes(PlainBackup("seed.db"))));
                File.Delete(_f.InBackups("seed.db"));
                break;
            case "encrypted-no-passphrase":
                name = "app.db.backup-20261215-030000-scheduled.enc";
                BackupTestFolder.LegacyEncrypt(PlainBackup("seed.db"), _f.InBackups(name), Pass);
                File.Delete(_f.InBackups("seed.db"));
                break;
            default:
                name = "app.db.backup-20261215-030000-scheduled.enc";
                BackupTestFolder.LegacyEncrypt(PlainBackup("seed.db"), _f.InBackups(name), Pass);
                File.Delete(_f.InBackups("seed.db"));
                passphrase = "not the one";
                break;
        }
        var liveSha = BackupTestFolder.Sha256Hex(_f.DbPath);
        var folderBefore = Names("*").ToList();

        var act = () => Restore(name, passphrase);

        await act.Should().ThrowAsync<BackupRestoreException>();
        BackupTestFolder.Sha256Hex(_f.DbPath).Should().Be(liveSha, "the live database is byte-identical");
        BackupTestFolder.ReadTag(_f.DbPath).Should().Be("live");
        Names("*").Should().Equal(folderBefore, "no pre-restore copy, no scratch file");
    }

    [Fact]
    public async Task Restore_OfAMissingBackup_Throws_AndTouchesNothing()
    {
        var liveSha = BackupTestFolder.Sha256Hex(_f.DbPath);

        var act = () => Restore("backup_20990101_000000.db.zip");

        await act.Should().ThrowAsync<Exception>();
        BackupTestFolder.Sha256Hex(_f.DbPath).Should().Be(liveSha);
        Names("pre_restore_*").Should().BeEmpty();
    }

    // ---- the safety copy is capped -------------------------------------------------------------------------------

    [Fact]
    public async Task Restore_KeepsTheLastThreePreRestoreCopies_ZippedAndNothingElseAffected()
    {
        // Three old pre-restore zips, a manual backup and a nightly one: the fourth pre-restore copy pushes out the oldest only.
        var now = DateTime.Now;
        var oldCopies = Enumerable.Range(3, 3).Reverse().Select(d => $"pre_restore_{now.AddDays(-d):yyyyMMdd_HHmmss}.db.zip").ToList();
        foreach (var n in oldCopies) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));
        BackupTestFolder.TouchFile(_f.BackupsDir, $"backup_{now.AddDays(-30):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-30));
        BackupTestFolder.TouchFile(_f.BackupsDir, $"app.db.backup-{now.AddDays(-30):yyyyMMdd-HHmmss}-scheduled.zip", now.AddDays(-30));
        var zipped = await BackupZipper.ZipAsync(PlainBackup("backup_20261215_101010.db", tag: "b"));

        var result = await Restore(Path.GetFileName(zipped.ZipPath));

        Names("pre_restore_*").Should().BeEquivalentTo(oldCopies.Skip(1).Append(Path.GetFileName(result.PreRestoreBackupPath)));
        Names("backup_*").Should().HaveCount(2, "the manual backup of 30 days ago is the newest of its kind (with the restored one)");
        Names("app.db.backup-*").Should().HaveCount(1);
    }

    [Fact]
    public async Task Restore_PrunesOnlyPreRestoreCopies_NightlyManualAndHandPlacedFilesAreLeftAlone()
    {
        var now = DateTime.Now;
        var others = new List<string>();
        for (var i = 1; i <= 12; i++) others.Add(BackupTestFolder.TouchFile(_f.BackupsDir, $"app.db.backup-{now.Date.AddDays(-i).AddHours(3):yyyyMMdd-HHmmss}-scheduled.zip", now.AddDays(-i)));
        for (var i = 1; i <= 8; i++) others.Add(BackupTestFolder.TouchFile(_f.BackupsDir, $"backup_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i)));
        for (var i = 1; i <= 5; i++) BackupTestFolder.TouchFile(_f.BackupsDir, $"pre_restore_{now.AddDays(-i):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-i));
        others.Add(BackupTestFolder.TouchFile(_f.BackupsDir, "backup_old.db", now.AddYears(-1)));
        PlainBackup("pick_me.db", tag: "pick");

        await Restore("pick_me.db");

        others.Should().OnlyContain(p => File.Exists(p));
        Names("pre_restore_*").Should().HaveCount(3, "its own kind is pruned to the cap");
    }

    [Fact]
    public async Task Restore_NeverPrunesTheBackupItIsRestoringFrom_EvenAnOldPreRestoreCopy()
    {
        var now = DateTime.Now;
        var restoreFrom = $"pre_restore_{now.AddDays(-9):yyyyMMdd_HHmmss}.db.zip";
        var zip = _f.InBackups(restoreFrom);
        var seed = PlainBackup("seed.db", tag: "old-copy", rows: 55);
        BackupTestFolder.WriteZip(zip, ($"pre_restore_{now.AddDays(-9):yyyyMMdd_HHmmss}.db", File.ReadAllBytes(seed)));
        File.Delete(seed);
        File.SetLastWriteTime(zip, now.AddDays(-9));
        foreach (var d in new[] { 3, 2, 1 })
            BackupTestFolder.TouchFile(_f.BackupsDir, $"pre_restore_{now.AddDays(-d):yyyyMMdd_HHmmss}.db.zip", now.AddDays(-d));

        await Restore(restoreFrom);

        AssertRestoredFrom("old-copy", 55);
        File.Exists(zip).Should().BeTrue("the file a restore reads is protected from the prune that follows it");
    }

    [Fact]
    public async Task Restore_WhenTheSafetyCopyCannotBeZipped_KeepsTheRawCopy_AndStillRestores()
    {
        PlainBackup("backup_20261215_101010.db", tag: "from-db", rows: 100);
        // Occupy every zip name the pre-restore copy could get in the next seconds with a directory: the rename fails.
        var now = DateTime.Now;
        for (var s = -1; s <= 4; s++)
            Directory.CreateDirectory(_f.InBackups($"pre_restore_{now.AddSeconds(s):yyyyMMdd_HHmmss}.db.zip"));

        var result = await Restore("backup_20261215_101010.db");

        result.PreRestoreZipped.Should().BeFalse();
        File.Exists(result.PreRestoreBackupPath).Should().BeTrue();
        BackupTestFolder.ReadTag(result.PreRestoreBackupPath).Should().Be("live");
        BackupTestFolder.ReadTag(_f.DbPath).Should().Be("from-db");
    }
}
