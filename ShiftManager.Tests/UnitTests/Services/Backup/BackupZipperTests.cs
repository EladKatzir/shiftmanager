using System.IO.Compression;
using FluentAssertions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>PT-29 (R171): a backup becomes <c>{file}.zip</c>; the original goes only after the zip verified.</summary>
public sealed class BackupZipperTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    private string MakeBackup(string name, int rows = 300, string tag = "backup")
    {
        var path = _f.InBackups(name);
        BackupTestFolder.CreateDatabase(path, rows, tag);
        return path;
    }

    [Fact]
    public async Task Zip_ProducesOneEntryNamedLikeTheFile_WithIdenticalBytes_AndDeletesTheOriginal()
    {
        var source = MakeBackup("backup_20261215_101010.db");
        var originalBytes = File.ReadAllBytes(source);
        var originalSha = BackupTestFolder.Sha256Hex(source);

        var result = await BackupZipper.ZipAsync(source);

        result.ZipPath.Should().Be(source + ".zip");
        File.Exists(source).Should().BeFalse("the original is deleted once the zip verified");
        BackupTestFolder.ZipEntryNames(result.ZipPath).Should().Equal("backup_20261215_101010.db");
        BackupTestFolder.ReadZipEntry(result.ZipPath, "backup_20261215_101010.db").Should().Equal(originalBytes);
        result.OriginalBytes.Should().Be(originalBytes.Length);
        result.ZipBytes.Should().Be(new FileInfo(result.ZipPath).Length);
        result.Sha256.Should().Be(originalSha);
        Directory.GetFiles(_f.BackupsDir).Should().ContainSingle().Which.Should().Be(result.ZipPath, "no .tmp is left behind");
    }

    [Fact]
    public async Task Zip_ActuallyCompresses_ASqliteBackup()
    {
        var source = MakeBackup("app.db.backup-20261215-030000-scheduled", rows: 2000);
        var originalLength = new FileInfo(source).Length;

        var result = await BackupZipper.ZipAsync(source);

        result.ZipBytes.Should().BeLessThan(originalLength / 3, "a SQLite file of repetitive rows shrinks well");
    }

    [Fact]
    public async Task Zip_AnEncryptedBackup_IsZippedAsIs_AndRoundTripsByteForByte()
    {
        var plain = MakeBackup("work.db", rows: 50);
        var enc = _f.InBackups("app.db.backup-20261215-030000-scheduled.enc");
        await BackupCrypto.EncryptFileAsync(plain, enc, "pass phrase");
        var encBytes = File.ReadAllBytes(enc);

        var result = await BackupZipper.ZipAsync(enc);

        BackupTestFolder.ZipEntryNames(result.ZipPath).Should().Equal("app.db.backup-20261215-030000-scheduled.enc");
        BackupTestFolder.ReadZipEntry(result.ZipPath, "app.db.backup-20261215-030000-scheduled.enc").Should().Equal(encBytes);
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("bitflip")]
    public async Task Zip_WhenTheWrittenZipFailsVerification_KeepsTheOriginal_AndLeavesNoZipOrTemp(string damage)
    {
        var source = MakeBackup("backup_20261215_101010.db");
        var originalSha = BackupTestFolder.Sha256Hex(source);

        void Tamper(string tmp)
        {
            var bytes = File.ReadAllBytes(tmp);
            if (damage == "truncated") bytes = bytes[..(bytes.Length / 2)];
            else bytes[bytes.Length / 3] ^= 0xFF;
            File.WriteAllBytes(tmp, bytes);
        }

        var act = () => BackupZipper.ZipAsync(source, afterWrite: Tamper, CancellationToken.None);

        await act.Should().ThrowAsync<Exception>();
        File.Exists(source).Should().BeTrue("a zip that did not verify never costs the original");
        BackupTestFolder.Sha256Hex(source).Should().Be(originalSha);
        Directory.GetFiles(_f.BackupsDir).Should().ContainSingle().Which.Should().Be(source);
    }

    [Fact]
    public async Task Zip_WhenTheEntryIsChangedAfterWriting_VerificationCatchesIt()
    {
        var source = MakeBackup("backup_20261215_101010.db");

        // A zip that is structurally fine but holds different bytes: replace the temp zip by one with another payload.
        var act = () => BackupZipper.ZipAsync(source, afterWrite: tmp =>
        {
            File.Delete(tmp);
            BackupTestFolder.WriteZip(tmp, ("backup_20261215_101010.db", new byte[] { 1, 2, 3 }));
        }, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidDataException>();
        File.Exists(source).Should().BeTrue();
        Directory.GetFiles(_f.BackupsDir).Should().ContainSingle();
    }

    [Fact]
    public async Task Zip_AnExistingZipThatDoesNotMatch_IsNeverOverwritten_AndTheOriginalStays()
    {
        var source = MakeBackup("backup_20261215_101010.db");
        BackupTestFolder.WriteZip(source + ".zip", ("backup_20261215_101010.db", new byte[] { 9, 9, 9 }));
        var zipSha = BackupTestFolder.Sha256Hex(source + ".zip");

        var act = () => BackupZipper.ZipAsync(source);

        await act.Should().ThrowAsync<IOException>();
        BackupTestFolder.Sha256Hex(source + ".zip").Should().Be(zipSha, "an earlier zip is never overwritten");
        File.Exists(source).Should().BeTrue();
        Directory.GetFiles(_f.BackupsDir).Should().HaveCount(2);
    }

    [Fact]
    public async Task Zip_AnExistingZipThatMatches_ACrashAfterTheZipWasWritten_IsReused_AndTheOriginalDeleted()
    {
        var source = MakeBackup("backup_20261215_101010.db");
        // Simulate the crash: write the zip by hand with the exact bytes, leave the original in place.
        BackupTestFolder.WriteZip(source + ".zip", ("backup_20261215_101010.db", File.ReadAllBytes(source)));

        var result = await BackupZipper.ZipAsync(source);

        result.ZipPath.Should().Be(source + ".zip");
        File.Exists(source).Should().BeFalse();
        Directory.GetFiles(_f.BackupsDir).Should().ContainSingle().Which.Should().Be(source + ".zip");
    }

    [Fact]
    public async Task Zip_MissingSource_Throws_FileNotFound()
    {
        var act = () => BackupZipper.ZipAsync(_f.InBackups("backup_20261215_101010.db"));

        await act.Should().ThrowAsync<FileNotFoundException>();
    }

    [Fact]
    public async Task Zip_Cancelled_KeepsTheOriginal_AndLeavesNothingBehind()
    {
        var source = MakeBackup("backup_20261215_101010.db", rows: 2000);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => BackupZipper.ZipAsync(source, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.Exists(source).Should().BeTrue();
        Directory.GetFiles(_f.BackupsDir).Should().ContainSingle();
    }

    [Fact]
    public async Task Zip_TheEntryOpensWithAnIndependentZipReader()
    {
        var source = MakeBackup("backup_20261215_101010.db");

        var result = await BackupZipper.ZipAsync(source);

        using var zip = ZipFile.OpenRead(result.ZipPath);
        zip.Entries.Should().ContainSingle().Which.Length.Should().Be(result.OriginalBytes);
        BackupTestFolder.RowCount(_f.ExtractOnlyEntry(result.ZipPath)).Should().Be(300);
    }
}
