using FluentAssertions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 re-review M-8: the folder sweep deletes only scratch files this feature itself wrote (an exact name it generates:
/// <c>restore_{32 hex}.restoretmp</c>, <c>{backup file}.zip.{16 hex}.tmp</c>), never a hand-placed <c>*.zip.tmp</c> / <c>*.restoretmp</c>.
/// </summary>
public sealed class BackupScratchFileTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 16, 3, 5, 0);

    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    private const string Hex16 = "0123456789abcdef";
    private static readonly string Hex32 = new('a', 32);

    [Theory]
    [InlineData("restore_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.restoretmp", true)]
    [InlineData("RESTORE_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA.RESTORETMP", true)]
    [InlineData("restore_old.restoretmp", false)]
    [InlineData("restore_aaaa.restoretmp", false)]
    [InlineData("my restore_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.restoretmp", false)]
    [InlineData("notes.restoretmp", false)]
    [InlineData("backup_20261215_101010.db.zip.0123456789abcdef.tmp", true)]
    [InlineData("backup_20261215_101010-123-a1b2c3.db.zip.0123456789abcdef.tmp", true)]
    [InlineData("app.db.backup-20261215-030000-scheduled.zip.0123456789abcdef.tmp", true)]
    [InlineData("app.db.backup-20261215-030000-123-a1b2c3-scheduled.enc.zip.0123456789abcdef.tmp", true)]
    [InlineData("app.db.unverified-20261215-030000-scheduled.zip.0123456789abcdef.tmp", true)]
    [InlineData("pre_purge_20261215_101010.db.zip.0123456789abcdef.tmp", true)]
    [InlineData("notes.zip.tmp", false)]
    [InlineData("backup_x.db.zip.tmp", false)]
    [InlineData("backup_20261215_101010.db.zip.tmp", false)]                           // the old, suffix-less form is nobody's scratch file now
    [InlineData("backup_x.db.zip.0123456789abcdef.tmp", false)]                        // the backup name is not one this feature writes
    [InlineData("backup_20261215_101010.db.zip.0123456789abcde.tmp", false)]           // 15 hex digits
    [InlineData("backup_20261215_101010.db.zip.0123456789abcdeg.tmp", false)]          // not hex
    [InlineData("backup_20261215_101010.db.0123456789abcdef.tmp", false)]              // not a zip scratch
    [InlineData("x.tmp", false)]
    public void IsOurScratchFile_IsExactlyTheNamesThisFeatureGenerates(string fileName, bool expected)
    {
        BackupFileNames.IsOurScratchFile(fileName).Should().Be(expected);
    }

    [Fact]
    public void OurScratchFiles_AreStillTemporary_SoTheyAreNeverListedAsBackups()
    {
        BackupFileNames.IsTemporary($"app.db.backup-20261215-030000-scheduled.zip.{Hex16}.tmp").Should().BeTrue();
        BackupFileNames.ClassOf($"app.db.backup-20261215-030000-scheduled.zip.{Hex16}.tmp").Should().BeNull();
        BackupFileNames.ClassOf($"restore_{Hex32}.restoretmp").Should().BeNull();
    }

    [Fact]
    public void Sweep_DeletesOnlyOurOwnStaleScratchFiles_AndNeverAHandPlacedOne()
    {
        var old = Now.AddDays(-2);
        BackupTestFolder.TouchFile(_f.BackupsDir, $"restore_{Hex32}.restoretmp", old);                                  // ours, stale
        BackupTestFolder.TouchFile(_f.BackupsDir, $"backup_20261214_101010.db.zip.{Hex16}.tmp", old);                  // ours, stale
        BackupTestFolder.TouchFile(_f.BackupsDir, $"restore_{new string('b', 32)}.restoretmp", Now.AddMinutes(-5));    // ours, fresh
        BackupTestFolder.TouchFile(_f.BackupsDir, "restore_old.restoretmp", old);                                      // hand-placed
        BackupTestFolder.TouchFile(_f.BackupsDir, "notes.zip.tmp", old);                                               // hand-placed
        BackupTestFolder.TouchFile(_f.BackupsDir, "backup_x.db.zip.tmp", old);                                         // hand-placed
        BackupTestFolder.TouchFile(_f.BackupsDir, "backup_20261214_101010.db.zip.tmp", old);                           // hand-placed (the old suffix-less form)

        BackupFolderMaintenance.ApplyRetention(_f.BackupsDir, new BackupRetentionOptions(), Now);

        Names().Should().BeEquivalentTo(
            $"restore_{new string('b', 32)}.restoretmp", "restore_old.restoretmp", "notes.zip.tmp", "backup_x.db.zip.tmp", "backup_20261214_101010.db.zip.tmp");
    }

    [Fact]
    public async Task Zip_AHandPlacedFileWithTheOldScratchName_DoesNotBlockTheZip_AndIsLeftAlone()
    {
        var source = _f.InBackups("backup_20261215_101010.db");
        BackupTestFolder.CreateDatabase(source, 50, "backup");
        var handPlaced = BackupTestFolder.TouchFile(_f.BackupsDir, "backup_20261215_101010.db.zip.tmp", Now);

        var result = await BackupZipper.ZipAsync(source);

        File.Exists(result.ZipPath).Should().BeTrue();
        File.Exists(handPlaced).Should().BeTrue("a file somebody put there is not this feature's scratch file");
    }

    [Fact]
    public async Task Zip_TheScratchFileItWrites_IsOneOfOurOwnScratchNames_AndIsGoneAfterwards()
    {
        var source = _f.InBackups("app.db.backup-20261215-030000-scheduled");
        BackupTestFolder.CreateDatabase(source, 50, "backup");
        string? seen = null;
        BackupZipper.AfterWriteForTests.Value = p => seen = p;
        try
        {
            await BackupZipper.ZipAsync(source);
        }
        finally
        {
            BackupZipper.AfterWriteForTests.Value = null;
        }

        seen.Should().NotBeNull();
        BackupFileNames.IsOurScratchFile(Path.GetFileName(seen!)).Should().BeTrue("the sweep must be able to recognise exactly what the zipper writes");
        File.Exists(seen!).Should().BeFalse();
    }
}
