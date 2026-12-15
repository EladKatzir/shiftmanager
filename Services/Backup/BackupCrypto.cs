using System.Security.Cryptography;

namespace ShiftManager.Services.Backup;

/// <summary>
/// D-10 / PT-29: the backup encryption format, in one place so the nightly job (encrypt) and the restore (decrypt)
/// cannot drift apart. AES-256-CBC, key = PBKDF2-SHA256(passphrase, 16-byte salt, 100,000 iterations);
/// file = [16-byte salt][16-byte IV][ciphertext].
/// </summary>
public static class BackupCrypto
{
    private const int SaltBytes = 16;
    private const int IvBytes = 16;
    private const int Iterations = 100_000;
    private const int KeyBytes = 32;   // AES-256

    public static async Task EncryptFileAsync(string inputPath, string outputPath, string passphrase, CancellationToken cancellationToken = default)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        using var aes = Aes.Create();
        aes.Key = DeriveKey(passphrase, salt);
        aes.GenerateIV();

        await using var outputStream = File.Create(outputPath);
        await outputStream.WriteAsync(salt, cancellationToken).ConfigureAwait(false);
        await outputStream.WriteAsync(aes.IV, cancellationToken).ConfigureAwait(false);

        await using var cryptoStream = new CryptoStream(outputStream, aes.CreateEncryptor(), CryptoStreamMode.Write);
        await using var inputStream = File.OpenRead(inputPath);
        await inputStream.CopyToAsync(cryptoStream, cancellationToken).ConfigureAwait(false);
    }

    /// <exception cref="System.Security.Cryptography.CryptographicException">Wrong passphrase or damaged file.</exception>
    public static async Task DecryptFileAsync(string inputPath, string outputPath, string passphrase, CancellationToken cancellationToken = default)
    {
        await using var inputStream = File.OpenRead(inputPath);
        var salt = new byte[SaltBytes];
        var iv = new byte[IvBytes];
        try
        {
            await inputStream.ReadExactlyAsync(salt, cancellationToken).ConfigureAwait(false);
            await inputStream.ReadExactlyAsync(iv, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException ex)
        {
            throw new CryptographicException("The file is too short to be an encrypted backup.", ex);
        }

        using var aes = Aes.Create();
        aes.Key = DeriveKey(passphrase, salt);
        aes.IV = iv;

        await using var outputStream = File.Create(outputPath);
        await using var cryptoStream = new CryptoStream(inputStream, aes.CreateDecryptor(), CryptoStreamMode.Read);
        await cryptoStream.CopyToAsync(outputStream, cancellationToken).ConfigureAwait(false);
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Iterations, HashAlgorithmName.SHA256, KeyBytes);
}
