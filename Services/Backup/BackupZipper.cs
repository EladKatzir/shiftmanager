using System.IO.Compression;
using System.Security.Cryptography;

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
    private const int BufferSize = 81920;

    /// <summary>Test seam: used as <c>afterWrite</c> when a call passes none, so a test can make every zip of its own async flow fail
    /// verification without knowing the (random) file names. Async-local: parallel tests cannot see each other's value.</summary>
    internal static readonly AsyncLocal<Action<string>?> AfterWriteForTests = new();

    public static Task<BackupZipResult> ZipAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        ZipAsync(sourcePath, afterWrite: null, cancellationToken);

    /// <param name="sourcePath">The backup file to zip.</param>
    /// <param name="afterWrite">Test seam: called with the path of the finished temporary zip, before it is verified.</param>
    /// <param name="cancellationToken">Cancels the zip; the original is left untouched.</param>
    internal static async Task<BackupZipResult> ZipAsync(string sourcePath, Action<string>? afterWrite, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Backup file not found", sourcePath);

        afterWrite ??= AfterWriteForTests.Value;

        var entryName = Path.GetFileName(sourcePath);
        var zipPath = sourcePath + BackupFileNames.ZipExtension;
        var tempPath = BackupFileNames.NewZipScratchPath(zipPath);

        // A zip with the final name is already there (a crash between "zip written" and "original deleted", or a name
        // collision). It is reused only if it is a verified zip of exactly this file; it is never overwritten.
        if (File.Exists(zipPath))
        {
            var (existingSha, existingLength) = await HashFileAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            if (!TryVerify(zipPath, entryName, existingSha, existingLength))
                throw new IOException($"{Path.GetFileName(zipPath)} already exists and is not a zip of {entryName}; it was not overwritten.");

            File.Delete(sourcePath);
            return new BackupZipResult(zipPath, existingLength, new FileInfo(zipPath).Length, existingSha);
        }

        string sha;
        long length;
        try
        {
            var zipStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
            try
            {
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    var written = File.GetLastWriteTime(sourcePath);
                    if (written.Year is >= 1980 and <= 2107)   // the zip format's range
                        entry.LastWriteTime = new DateTimeOffset(written);
                    await using var entryStream = entry.Open();
                    await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
                    (sha, length) = await CopyAndHashAsync(source, entryStream, cancellationToken).ConfigureAwait(false);
                }

                await zipStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                zipStream.Flush(flushToDisk: true);
            }
            finally
            {
                await zipStream.DisposeAsync().ConfigureAwait(false);
            }

            afterWrite?.Invoke(tempPath);

            if (!TryVerify(tempPath, entryName, sha, length))
                throw new InvalidDataException($"The zip of {entryName} did not match the original after it was written; the original was kept.");

            File.Move(tempPath, zipPath);   // no overwrite: throws if the name was taken in the meantime
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }

        File.Delete(sourcePath);
        return new BackupZipResult(zipPath, length, new FileInfo(zipPath).Length, sha);
    }

    /// <summary>True when <paramref name="zipPath"/> opens, holds exactly one entry named <paramref name="entryName"/>,
    /// and that entry's length and SHA-256 are the given ones.</summary>
    private static bool TryVerify(string zipPath, string entryName, string expectedSha, long expectedLength)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            if (zip.Entries.Count != 1)
                return false;
            var entry = zip.Entries[0];
            if (!string.Equals(entry.FullName, entryName, StringComparison.Ordinal) || entry.Length != expectedLength)
                return false;

            using var stream = entry.Open();
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[BufferSize];
            long total = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                total += read;
            }

            return total == expectedLength
                && string.Equals(Convert.ToHexString(sha.GetHashAndReset()), expectedSha, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<(string Sha256, long Length)> CopyAndHashAsync(Stream source, Stream destination, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            total += read;
        }

        return (Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(), total);
    }

    private static async Task<(string Sha256, long Length)> HashFileAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            total += read;
        }

        return (Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(), total);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover .tmp is swept by the next retention pass.
        }
    }
}
