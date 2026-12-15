using FluentAssertions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>PT-29: any backup file the Backups folder can hold becomes a plain, verified SQLite file; anything else is refused before the live database is touched.</summary>
public sealed class BackupRestoreSourceTests : IDisposable
{
    private const string Pass = "backup passphrase";

    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    private string Db(string name, string tag = "backup", int rows = 300)
    {
        var path = _f.InBackups(name);
        BackupTestFolder.CreateDatabase(path, rows, tag);
        return path;
    }

    private static string ZipOf(string dbPath, string? entryName = null)
    {
        var zip = dbPath + ".zip";
        BackupTestFolder.WriteZip(zip, (entryName ?? Path.GetFileName(dbPath), File.ReadAllBytes(dbPath)));
        File.Delete(dbPath);
        return zip;
    }

    private static string Enc(string dbPath, string passphrase = Pass)
    {
        var enc = dbPath + ".enc";
        BackupTestFolder.LegacyEncrypt(dbPath, enc, passphrase);
        File.Delete(dbPath);
        return enc;
    }

    private string[] Scratch() => Directory.GetFiles(_f.BackupsDir, "*" + BackupFileNames.RestoreTempExtension);

    // ---- accepted shapes -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("backup_20261215_101010.db")]
    [InlineData("app.db.backup-20261215-030000-scheduled")]
    [InlineData("app.db.pre-migration-20261215-030000")]
    public async Task PlainFile_IsUsedInPlace_AndNeverDeleted(string name)
    {
        var path = Db(name);

        string plain;
        using (var source = await BackupRestoreSource.PrepareAsync(path, _f.BackupsDir, null))
        {
            source.IsTemporary.Should().BeFalse();
            plain = source.PlainPath;
        }

        plain.Should().Be(path);
        File.Exists(path).Should().BeTrue("a restore source that is the backup itself is not scratch");
    }

    [Fact]
    public async Task Zip_IsExtractedToAScratchFile_ThatDisposeDeletes()
    {
        var zip = ZipOf(Db("backup_20261215_101010.db", tag: "from-zip"));

        string scratch;
        using (var source = await BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, null))
        {
            source.IsTemporary.Should().BeTrue();
            scratch = source.PlainPath;
            Path.GetDirectoryName(scratch).Should().Be(_f.BackupsDir);
            scratch.Should().EndWith(BackupFileNames.RestoreTempExtension);
            BackupTestFolder.ReadTag(scratch).Should().Be("from-zip");
            BackupTestFolder.RowCount(scratch).Should().Be(300);
        }

        File.Exists(scratch).Should().BeFalse();
        Scratch().Should().BeEmpty();
        File.Exists(zip).Should().BeTrue("the zip stays");
    }

    [Fact]
    public async Task EncryptedFile_IsDecryptedWithThePassphrase()
    {
        var enc = Enc(Db("app.db.backup-20261215-030000-scheduled", tag: "from-enc"));

        using var source = await BackupRestoreSource.PrepareAsync(enc, _f.BackupsDir, Pass);

        source.IsTemporary.Should().BeTrue();
        BackupTestFolder.ReadTag(source.PlainPath).Should().Be("from-enc");
        Scratch().Should().ContainSingle();
    }

    [Fact]
    public async Task ZipOfAnEncryptedFile_IsExtractedThenDecrypted_LeavingOnlyOneScratchFile()
    {
        var zip = ZipOf(Enc(Db("app.db.backup-20261215-030000-scheduled", tag: "zip-enc")));

        string scratch;
        using (var source = await BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, Pass))
        {
            scratch = source.PlainPath;
            BackupTestFolder.ReadTag(scratch).Should().Be("zip-enc");
            Scratch().Should().ContainSingle("the intermediate encrypted copy is already gone");
        }

        Scratch().Should().BeEmpty();
    }

    // ---- refused shapes ------------------------------------------------------------------------------------------

    [Fact]
    public async Task EncryptedFile_WithoutAConfiguredPassphrase_IsRefused()
    {
        var enc = Enc(Db("app.db.backup-20261215-030000-scheduled"));

        var act = () => BackupRestoreSource.PrepareAsync(enc, _f.BackupsDir, null);

        (await act.Should().ThrowAsync<BackupRestoreException>()).Which.Reason.Should().Be(BackupRestoreFailure.PassphraseMissing);
        Scratch().Should().BeEmpty();
    }

    [Fact]
    public async Task EncryptedFile_WithAWrongPassphrase_IsRefused_AndLeavesNoScratch()
    {
        var enc = Enc(Db("app.db.backup-20261215-030000-scheduled"), "right one");

        var act = () => BackupRestoreSource.PrepareAsync(enc, _f.BackupsDir, "wrong one");

        (await act.Should().ThrowAsync<BackupRestoreException>()).Which.Reason.Should().Be(BackupRestoreFailure.WrongPassphrase);
        Scratch().Should().BeEmpty();
    }

    [Theory]
    [InlineData("../evil.db")]
    [InlineData("..\\evil.db")]
    [InlineData("sub/evil.db")]
    [InlineData("sub\\evil.db")]
    [InlineData("/abs/evil.db")]
    [InlineData("C:\\evil.db")]
    [InlineData("a..b/../../evil.db")]
    public async Task Zip_WithAnEntryThatIsAPath_IsRefusedAsZipSlip_AndWritesNothingAnywhere(string entryName)
    {
        var db = Db("seed.db");
        var zip = _f.InBackups("backup_20261215_101010.db.zip");
        BackupTestFolder.WriteZip(zip, (entryName, File.ReadAllBytes(db)));
        var before = Directory.GetFiles(_f.Root, "*", SearchOption.AllDirectories).Length;

        var act = () => BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, null);

        (await act.Should().ThrowAsync<BackupRestoreException>()).Which.Reason.Should().Be(BackupRestoreFailure.UnsafeZipEntry);
        Directory.GetFiles(_f.Root, "*", SearchOption.AllDirectories).Length.Should().Be(before, "nothing was extracted anywhere");
        File.Exists(Path.Combine(_f.Root, "evil.db")).Should().BeFalse();
    }

    [Fact]
    public async Task Zip_WithNoEntry_OrSeveralEntries_IsRefused()
    {
        var db = File.ReadAllBytes(Db("seed.db"));
        var empty = _f.InBackups("backup_20261215_101010.db.zip");
        BackupTestFolder.WriteZip(empty);
        var two = _f.InBackups("backup_20261215_101011.db.zip");
        BackupTestFolder.WriteZip(two, ("a.db", db), ("b.db", db));

        foreach (var zip in new[] { empty, two })
        {
            var act = () => BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, null);
            (await act.Should().ThrowAsync<BackupRestoreException>()).Which.Reason.Should().Be(BackupRestoreFailure.UnexpectedZipContent);
        }
        Scratch().Should().BeEmpty();
    }

    [Fact]
    public async Task Zip_ThatIsNotAZip_IsRefused()
    {
        var path = _f.InBackups("backup_20261215_101010.db.zip");
        File.WriteAllText(path, "this is not a zip file at all");

        var act = () => BackupRestoreSource.PrepareAsync(path, _f.BackupsDir, null);

        (await act.Should().ThrowAsync<BackupRestoreException>()).Which.Reason.Should().Be(BackupRestoreFailure.UnexpectedZipContent);
    }

    [Fact]
    public async Task Zip_HoldingATextFile_IsRefusedAsNotASqliteDatabase_AndLeavesNoScratch()
    {
        var zip = _f.InBackups("backup_20261215_101010.db.zip");
        BackupTestFolder.WriteZip(zip, ("backup_20261215_101010.db", System.Text.Encoding.UTF8.GetBytes("just some text, long enough to look like a file")));

        var act = () => BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, null);

        (await act.Should().ThrowAsync<BackupRestoreException>()).Which.Reason.Should().Be(BackupRestoreFailure.NotASqliteDatabase);
        Scratch().Should().BeEmpty();
    }

    [Fact]
    public async Task PlainFile_ThatIsNotSqlite_IsRefused()
    {
        var path = _f.InBackups("backup_20261215_101010.db");
        File.WriteAllText(path, "this is not a sqlite database but it is longer than sixteen bytes");

        var act = () => BackupRestoreSource.PrepareAsync(path, _f.BackupsDir, null);

        (await act.Should().ThrowAsync<BackupRestoreException>()).Which.Reason.Should().Be(BackupRestoreFailure.NotASqliteDatabase);
        File.Exists(path).Should().BeTrue();
    }

    [Fact]
    public async Task Zip_HoldingADamagedDatabase_IsRefusedByTheIntegrityCheck_AndLeavesNoScratch()
    {
        var db = Db("seed.db", rows: 600);
        var bytes = File.ReadAllBytes(db);
        for (var i = 8192; i < 8192 + 8192; i++) bytes[i] = 0xFF;   // wreck pages 3 and 4, keep the header intact
        var zip = _f.InBackups("backup_20261215_101010.db.zip");
        BackupTestFolder.WriteZip(zip, ("backup_20261215_101010.db", bytes));

        var act = () => BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, null);

        (await act.Should().ThrowAsync<BackupRestoreException>()).Which.Reason.Should().Be(BackupRestoreFailure.IntegrityCheckFailed);
        Scratch().Should().BeEmpty();
        Directory.GetFiles(_f.BackupsDir, "*-wal").Should().BeEmpty();
        Directory.GetFiles(_f.BackupsDir, "*-shm").Should().BeEmpty();
    }
}
