using System.Security.Cryptography;
using FluentAssertions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>D-10 / PT-29: backup encryption is one format, shared by the nightly job and the restore, and old <c>.enc</c> backups stay readable.</summary>
public sealed class BackupCryptoTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    private string WriteFile(string name, byte[] bytes)
    {
        var p = Path.Combine(_f.Root, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    [Fact]
    public async Task EncryptThenDecrypt_RoundTrips_ABinaryFileOfAnySize()
    {
        foreach (var size in new[] { 0, 1, 15, 16, 17, 100_000 })
        {
            var data = RandomNumberGenerator.GetBytes(size);
            var input = WriteFile($"in{size}.bin", data);
            var enc = Path.Combine(_f.Root, $"enc{size}.bin");
            var dec = Path.Combine(_f.Root, $"dec{size}.bin");

            await BackupCrypto.EncryptFileAsync(input, enc, "pass phrase");
            await BackupCrypto.DecryptFileAsync(enc, dec, "pass phrase");

            File.ReadAllBytes(dec).Should().Equal(data, "size {0}", size);
        }
    }

    [Fact]
    public async Task Encrypt_WritesTheLegacyFormat_SaltIvCiphertext_ThatAnIndependentDecryptorReads()
    {
        var data = RandomNumberGenerator.GetBytes(5000);
        var input = WriteFile("in.bin", data);
        var enc = Path.Combine(_f.Root, "out.enc");

        await BackupCrypto.EncryptFileAsync(input, enc, "correct horse");

        new FileInfo(enc).Length.Should().BeGreaterThan(32);
        BackupTestFolder.LegacyDecrypt(enc, "correct horse").Should().Equal(data);
    }

    [Fact]
    public async Task Decrypt_ReadsAFileTheOldNightlyJobWrote()
    {
        var data = RandomNumberGenerator.GetBytes(7000);
        var input = WriteFile("in.bin", data);
        var legacy = Path.Combine(_f.Root, "legacy.enc");
        BackupTestFolder.LegacyEncrypt(input, legacy, "old secret");
        var dec = Path.Combine(_f.Root, "dec.bin");

        await BackupCrypto.DecryptFileAsync(legacy, dec, "old secret");

        File.ReadAllBytes(dec).Should().Equal(data);
    }

    [Fact]
    public async Task Decrypt_WithAnotherPassphrase_NeverYieldsThePlaintext()
    {
        var data = RandomNumberGenerator.GetBytes(4000);
        var input = WriteFile("in.bin", data);
        var enc = Path.Combine(_f.Root, "out.enc");
        await BackupCrypto.EncryptFileAsync(input, enc, "right");
        var dec = Path.Combine(_f.Root, "dec.bin");

        // CBC + PKCS7: a wrong key almost always fails the padding check (CryptographicException); once in ~256 tries
        // the padding happens to be valid and the output is garbage. Both are "not the plaintext".
        var threw = false;
        try { await BackupCrypto.DecryptFileAsync(enc, dec, "wrong"); }
        catch (CryptographicException) { threw = true; }

        if (!threw) File.ReadAllBytes(dec).Should().NotEqual(data);
    }

    [Fact]
    public async Task Decrypt_ATruncatedFile_Throws()
    {
        var enc = WriteFile("short.enc", new byte[10]);

        var act = () => BackupCrypto.DecryptFileAsync(enc, Path.Combine(_f.Root, "dec.bin"), "x");

        await act.Should().ThrowAsync<Exception>();
    }
}
