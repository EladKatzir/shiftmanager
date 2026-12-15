namespace ShiftManager.Services.Backup;

/// <summary>
/// D-10 / PT-29: the backup encryption format, in one place so the nightly job (encrypt) and the restore (decrypt)
/// cannot drift apart. AES-256-CBC, key = PBKDF2-SHA256(passphrase, 16-byte salt, 100,000 iterations);
/// file = [16-byte salt][16-byte IV][ciphertext].
/// </summary>
public static class BackupCrypto
{
    public static Task EncryptFileAsync(string inputPath, string outputPath, string passphrase, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <exception cref="System.Security.Cryptography.CryptographicException">Wrong passphrase or damaged file.</exception>
    public static Task DecryptFileAsync(string inputPath, string outputPath, string passphrase, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
