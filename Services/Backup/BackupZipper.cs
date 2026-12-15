namespace ShiftManager.Services.Backup;

/// <summary>The result of zipping one backup file.</summary>
/// <param name="ZipPath">The zip, next to where the file was.</param>
/// <param name="OriginalBytes">Size of the file that was zipped.</param>
/// <param name="ZipBytes">Size of the zip.</param>
/// <param name="Sha256">SHA-256 (lower-case hex) of the zipped file's bytes.</param>
public sealed record BackupZipResult(string ZipPath, long OriginalBytes, long ZipBytes, string Sha256);

/// <summary>
/// PT-29 (R171): compresses one backup file into <c>{file}.zip</c> (one entry, named like the file) and deletes the
/// original only after the zip was re-opened and its entry's length and SHA-256 matched the original.
/// </summary>
public static class BackupZipper
{
    public static Task<BackupZipResult> ZipAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        ZipAsync(sourcePath, afterWrite: null, cancellationToken);

    /// <param name="afterWrite">Test seam: called with the path of the finished temporary zip, before it is verified.</param>
    internal static Task<BackupZipResult> ZipAsync(string sourcePath, Action<string>? afterWrite, CancellationToken cancellationToken) =>
        throw new NotImplementedException();
}
