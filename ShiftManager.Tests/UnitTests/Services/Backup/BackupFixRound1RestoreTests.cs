using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 fix round 1 (review M-1, M-2, M-4): extraction is size-limited, a plain <c>.db</c> restore source is integrity-checked
/// too (read-only: the backup file is never modified), and a half-written pre-restore copy is deleted.
/// </summary>
public sealed class BackupFixRound1RestoreTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    private string Db(string name, string tag = "backup", int rows = 300)
    {
        var path = _f.InBackups(name);
        BackupTestFolder.CreateDatabase(path, rows, tag);
        return path;
    }

    private static string ZipOf(string dbPath)
    {
        var zip = dbPath + ".zip";
        BackupTestFolder.WriteZip(zip, (Path.GetFileName(dbPath), File.ReadAllBytes(dbPath)));
        File.Delete(dbPath);
        return zip;
    }

    private string[] Scratch() => Directory.GetFiles(_f.BackupsDir, "*" + BackupFileNames.RestoreTempExtension);

    private static async Task<BackupRestoreException> Refused(Func<Task> act)
    {
        var thrown = await act.Should().ThrowAsync<BackupRestoreException>();
        return thrown.Which;
    }

    // ---- M-1: size limits ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Prepare_AnEntryLargerThanTheCap_IsRefused_AndNothingIsExtracted()
    {
        var zip = ZipOf(Db("backup_20261215_101010.db"));

        var refused = await Refused(() => BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, null, new BackupRestoreLimits(MaxEntryBytes: 1000)));

        refused.Reason.Should().Be(BackupRestoreFailure.UnexpectedZipContent);
        Scratch().Should().BeEmpty();
    }

    [Fact]
    public async Task Prepare_AnEntryThatDoesNotFitTwiceOnTheVolume_IsRefused_AndNothingIsExtracted()
    {
        var zip = ZipOf(Db("backup_20261215_101010.db"));
        var entryBytes = BackupTestFolder.ReadZipEntry(zip, "backup_20261215_101010.db").Length;

        var refused = await Refused(() => BackupRestoreSource.PrepareAsync(
            zip, _f.BackupsDir, null, new BackupRestoreLimits(FreeSpaceOf: _ => entryBytes * 2L - 1)));

        refused.Reason.Should().Be(BackupRestoreFailure.UnexpectedZipContent);
        refused.Message.Should().Contain("space");
        Scratch().Should().BeEmpty();
    }

    [Fact]
    public async Task Prepare_AnEntryThatFitsTwice_IsAccepted()
    {
        var zip = ZipOf(Db("backup_20261215_101010.db", tag: "fits"));
        var entryBytes = BackupTestFolder.ReadZipEntry(zip, "backup_20261215_101010.db").Length;

        using var source = await BackupRestoreSource.PrepareAsync(
            zip, _f.BackupsDir, null, new BackupRestoreLimits(FreeSpaceOf: _ => entryBytes * 2L));

        BackupTestFolder.ReadTag(source.PlainPath).Should().Be("fits");
    }

    [Fact]
    public async Task Prepare_AnUnknownFreeSpace_DoesNotStopARestore()
    {
        var zip = ZipOf(Db("backup_20261215_101010.db", tag: "unknown-free"));

        using var source = await BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, null, new BackupRestoreLimits(FreeSpaceOf: _ => null));

        BackupTestFolder.ReadTag(source.PlainPath).Should().Be("unknown-free");
    }

    [Fact]
    public async Task Prepare_AnEntryThatIsLargerThanItDeclares_IsRefused_AndTheScratchFileIsGone()
    {
        // A planted zip that declares a tiny size in its central directory but inflates to a whole database.
        var zip = ZipOf(Db("backup_20261215_101010.db", rows: 600));
        var bytes = File.ReadAllBytes(zip);
        var central = FindSignature(bytes, 0x50, 0x4B, 0x01, 0x02);
        BitConverter.GetBytes(16).CopyTo(bytes, central + 24);   // uncompressed size in the central directory entry
        File.WriteAllBytes(zip, bytes);

        var refused = await Refused(() => BackupRestoreSource.PrepareAsync(zip, _f.BackupsDir, null));

        // .NET's inflater stops at the declared size, so the entry comes out truncated (16 bytes: a valid SQLite header and nothing
        // else) and fails the integrity check; the bounded copy in ExtractOnlyEntryAsync refuses with UnexpectedZipContent where a
        // runtime would hand over more than declared. Either way it is refused and nothing stays on disk. (This guard cannot be
        // RED on .NET 8: the pre-fix code was already bounded by the runtime.)
        refused.Reason.Should().BeOneOf(BackupRestoreFailure.UnexpectedZipContent, BackupRestoreFailure.IntegrityCheckFailed);
        Scratch().Should().BeEmpty();
    }

    private static int FindSignature(byte[] haystack, params byte[] signature)
    {
        for (var i = haystack.Length - signature.Length; i >= 0; i--)
        {
            var match = true;
            for (var j = 0; j < signature.Length && match; j++) match = haystack[i + j] == signature[j];
            if (match) return i;
        }

        throw new InvalidOperationException("signature not found");
    }

    // ---- M-2: a plain .db source is integrity-checked, read-only -------------------------------------------------

    [Theory]
    [InlineData("backup_20261215_101010.db")]
    [InlineData("app.db.backup-20261215-030000-scheduled")]
    [InlineData("app.db.pre-migration-20261215-030000")]
    public async Task Prepare_APlainFileWithDamagedPages_IsRefused_AndTheFileIsLeftExactlyAsItWas(string name)
    {
        var path = Db(name, rows: 600);
        BackupTestFolder.CorruptPages(path, 3, 8);
        var sha = BackupTestFolder.Sha256Hex(path);

        var refused = await Refused(() => BackupRestoreSource.PrepareAsync(path, _f.BackupsDir, null));

        refused.Reason.Should().Be(BackupRestoreFailure.IntegrityCheckFailed);
        BackupTestFolder.Sha256Hex(path).Should().Be(sha, "the check never writes to the backup");
        Directory.GetFiles(_f.BackupsDir).Select(Path.GetFileName).Should().BeEquivalentTo(new[] { name }, "no side file, no scratch file");
    }

    [Fact]
    public async Task Prepare_APlainWalModeDatabase_IsAccepted_UnchangedAndWithoutSideFiles()
    {
        var path = _f.InBackups("backup_20261215_101010.db");
        BackupTestFolder.CreateDatabase(path, 100, "wal-mode");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL;";
            cmd.ExecuteScalar().Should().Be("wal");
        }

        File.Exists(path + "-wal").Should().BeFalse("the precondition: the last connection checkpointed and removed the WAL");
        var sha = BackupTestFolder.Sha256Hex(path);

        string plain;
        using (var source = await BackupRestoreSource.PrepareAsync(path, _f.BackupsDir, null))
        {
            source.IsTemporary.Should().BeFalse();
            plain = source.PlainPath;
        }

        plain.Should().Be(path);
        BackupTestFolder.Sha256Hex(path).Should().Be(sha);
        Directory.GetFiles(_f.BackupsDir).Select(Path.GetFileName).Should().BeEquivalentTo(new[] { "backup_20261215_101010.db" });
    }

    [Fact]
    public async Task Restore_FromAPlainFileWithDamagedPages_LeavesTheLiveDatabaseAndTheFolderUntouched()
    {
        var live = new BackupTestFolder();
        try
        {
            BackupTestFolder.CreateDatabase(live.DbPath, 40, "live");
            var backup = live.InBackups("backup_20261215_101010.db");
            BackupTestFolder.CreateDatabase(backup, 600, "damaged");
            BackupTestFolder.CorruptPages(backup, 3, 8);
            var liveSha = BackupTestFolder.Sha256Hex(live.DbPath);

            var refused = await Refused(() => DatabaseRestorer.RestoreAsync(
                live.DbPath, live.ConnectionString, backup, live.BackupsDir, null, new BackupRetentionOptions(), NullLogger.Instance));

            refused.Reason.Should().Be(BackupRestoreFailure.IntegrityCheckFailed);
            BackupTestFolder.Sha256Hex(live.DbPath).Should().Be(liveSha);
            Directory.GetFiles(live.BackupsDir).Should().ContainSingle("no pre-restore copy was made");
        }
        finally
        {
            live.Dispose();
        }
    }

    // ---- M-4: a half-written pre-restore copy is deleted ------------------------------------------------------------

    [Fact]
    public async Task Restore_WhenTheSafetyCopyFailsHalfWay_DeletesTheTornCopy_LeavesTheLiveDatabase_AndRethrows()
    {
        var live = new BackupTestFolder();
        try
        {
            BackupTestFolder.CreateDatabase(live.DbPath, 40, "live");
            var backup = live.InBackups("backup_20261215_101010.db");
            BackupTestFolder.CreateDatabase(backup, 100, "backup");
            var liveSha = BackupTestFolder.Sha256Hex(live.DbPath);

            Task TearHalfWay(string dbPath, FileStream copy)
            {
                copy.Write(new byte[2048], 0, 2048);
                copy.Flush();
                throw new IOException("disk full (simulated)");
            }

            var act = () => DatabaseRestorer.RestoreCoreAsync(
                live.DbPath, live.ConnectionString, backup, live.BackupsDir, null, new BackupRetentionOptions(), NullLogger.Instance,
                TearHalfWay, CancellationToken.None);

            await act.Should().ThrowAsync<IOException>();
            Directory.GetFiles(live.BackupsDir, "pre_restore_*").Should().BeEmpty("a half-written safety copy would later be kept as the newest and pushed a good one out");
            BackupTestFolder.Sha256Hex(live.DbPath).Should().Be(liveSha, "the live database was not overwritten");
        }
        finally
        {
            live.Dispose();
        }
    }
}
