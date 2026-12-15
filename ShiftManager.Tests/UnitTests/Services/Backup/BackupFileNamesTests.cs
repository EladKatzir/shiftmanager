using FluentAssertions;
using ShiftManager.Services.Backup;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>PT-29: which kind of backup a file in the Backups folder is, and when it was taken.</summary>
public sealed class BackupFileNamesTests
{
    [Theory]
    [InlineData("app.db.backup-20261215-030000-scheduled", BackupClass.Nightly)]
    [InlineData("app.db.backup-20261215-030000-scheduled.zip", BackupClass.Nightly)]
    [InlineData("app.db.backup-20261215-030000-startup.enc", BackupClass.Nightly)]
    [InlineData("app.db.backup-20261215-030000-startup.enc.zip", BackupClass.Nightly)]
    [InlineData("APP.DB.BACKUP-20261215-030000-scheduled.ZIP", BackupClass.Nightly)]
    [InlineData("app.db.pre-migration-20261215-030000", BackupClass.PreMigration)]
    [InlineData("backup_20261215_101010.db", BackupClass.Manual)]
    [InlineData("backup_20261215_101010.db.zip", BackupClass.Manual)]
    [InlineData("pre_restore_20261215_101010.db", BackupClass.PreRestore)]
    [InlineData("pre_restore_20261215_101010.db.zip", BackupClass.PreRestore)]
    [InlineData("pre_purge_20261215_101010.db", BackupClass.PrePurge)]
    [InlineData("pre_purge_20261215_101010.db.zip", BackupClass.PrePurge)]
    public void ClassOf_RecognisesEveryBackupTheApplicationWrites(string fileName, BackupClass expected)
    {
        BackupFileNames.ClassOf(fileName).Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("app.db")]
    [InlineData("notes.txt")]
    [InlineData("my backup.db")]
    [InlineData("old_backup_20261215_101010.db")]
    [InlineData("backup_old.db")]
    [InlineData("backup_notes.txt")]
    [InlineData("pre_purge_x.db")]
    [InlineData("app.db.backup-20261215-030000-scheduled-wal")]
    [InlineData("app.db.backup-20261215-030000-scheduled-shm")]
    [InlineData("restore_0123456789abcdef.restoretmp")]
    [InlineData("backup_20261215_101010.db.zip.tmp")]
    public void ClassOf_IgnoresEverythingElse_SoRetentionNeverTouchesIt(string fileName)
    {
        BackupFileNames.ClassOf(fileName).Should().BeNull();
    }

    [Theory]
    [InlineData("app.db.backup-20261215-030000-scheduled.zip", 2026, 12, 15, 3, 0, 0)]
    [InlineData("app.db.pre-migration-20260101-235959", 2026, 1, 1, 23, 59, 59)]
    [InlineData("backup_20261215_101011.db.zip", 2026, 12, 15, 10, 10, 11)]
    [InlineData("pre_purge_20270301_000001.db", 2027, 3, 1, 0, 0, 1)]
    public void TimestampOf_ReadsTheLocalTimeFromTheName(string fileName, int y, int mo, int d, int h, int mi, int s)
    {
        BackupFileNames.TimestampOf(fileName).Should().Be(new DateTime(y, mo, d, h, mi, s));
    }

    [Theory]
    [InlineData("backup_old.db")]
    [InlineData("backup_20261345_999999.db")]
    [InlineData("")]
    public void TimestampOf_NamesWithoutAValidTime_GiveNull(string fileName)
    {
        BackupFileNames.TimestampOf(fileName).Should().BeNull();
    }

    [Fact]
    public void ZipNameFor_IsTheFileNamePlusZip()
    {
        BackupFileNames.ZipNameFor("backup_20261215_101010.db").Should().Be("backup_20261215_101010.db.zip");
        BackupFileNames.ZipNameFor("app.db.backup-20261215-030000-scheduled").Should().Be("app.db.backup-20261215-030000-scheduled.zip");
        BackupFileNames.ZipNameFor("app.db.backup-20261215-030000-scheduled.enc").Should().Be("app.db.backup-20261215-030000-scheduled.enc.zip");
    }

    [Theory]
    [InlineData("x-wal", true)]
    [InlineData("x-shm", true)]
    [InlineData("x", false)]
    public void IsSidecar_RecognisesWalAndShmFiles(string fileName, bool expected)
    {
        BackupFileNames.IsSidecar(fileName).Should().Be(expected);
    }

    [Theory]
    [InlineData("x.restoretmp", true)]
    [InlineData("x.db.zip.tmp", true)]
    [InlineData("x.db.zip", false)]
    [InlineData("x.db", false)]
    public void IsTemporary_RecognisesTheScratchFiles(string fileName, bool expected)
    {
        BackupFileNames.IsTemporary(fileName).Should().Be(expected);
    }
}
