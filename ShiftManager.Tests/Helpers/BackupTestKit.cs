using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-29: a throw-away folder under %TEMP%\pts9 holding a real SQLite "live" database and a Backups folder, plus the
/// small helpers the backup tests share (make a database with a known tag, read the tag back, read a database out of a
/// zip, build zips by hand). Every connection the kit opens is non-pooled, so disposing the folder always succeeds.
/// </summary>
public sealed class BackupTestFolder : IDisposable
{
    public BackupTestFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "pts9", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(BackupsDir);
    }

    public string Root { get; }

    public string DbPath => Path.Combine(Root, "app.db");

    public string BackupsDir => Path.Combine(Root, "Backups");

    /// <summary>The configured "Default" connection string exactly as appsettings.json has it: just the path.</summary>
    public string ConnectionString => "Data Source=" + DbPath;

    public string InBackups(string fileName) => Path.Combine(BackupsDir, fileName);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        // Deliberately not best-effort: a failure here means a test (or the code under test) left a handle open.
        Directory.Delete(Root, recursive: true);
    }

    // ---- databases -----------------------------------------------------------------------------------------------

    private static string Plain(string path) =>
        new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

    /// <summary>A SQLite file with a <c>Meta(Tag)</c> row and <paramref name="rows"/> compressible rows.</summary>
    public static void CreateDatabase(string path, int rows, string tag)
    {
        using var conn = new SqliteConnection(Plain(path));
        conn.Open();
        Exec(conn, "CREATE TABLE Meta(Tag TEXT NOT NULL); CREATE TABLE Rows(Id INTEGER PRIMARY KEY, Payload TEXT NOT NULL);");
        using (var meta = conn.CreateCommand())
        {
            meta.CommandText = "INSERT INTO Meta(Tag) VALUES (@t)";
            meta.Parameters.AddWithValue("@t", tag);
            meta.ExecuteNonQuery();
        }
        Exec(conn, "BEGIN;");
        for (var i = 1; i <= rows; i++)
            Exec(conn, $"INSERT INTO Rows(Id, Payload) VALUES ({i}, '{new string('x', 200)}');");
        Exec(conn, "COMMIT;");
    }

    /// <summary>Overwrites whole data pages (1-based, page size 4096) with garbage: the header page stays intact, so the file still looks like SQLite but fails <c>integrity_check</c>.</summary>
    public static void CorruptPages(string path, int firstPage, int lastPage)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        var garbage = new byte[4096];
        Array.Fill(garbage, (byte)0xFF);
        for (var page = firstPage; page <= lastPage; page++)
        {
            stream.Position = (page - 1L) * 4096;
            stream.Write(garbage, 0, garbage.Length);
        }
    }

    public static string ReadTag(string path) => Scalar<string>(path, "SELECT Tag FROM Meta");

    public static long RowCount(string path) => Scalar<long>(path, "SELECT COUNT(*) FROM Rows");

    public static string IntegrityCheck(string path) => Scalar<string>(path, "PRAGMA integrity_check");

    private static T Scalar<T>(string path, string sql)
    {
        using var conn = new SqliteConnection(Plain(path));
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T), CultureInfo.InvariantCulture);
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // ---- zips ----------------------------------------------------------------------------------------------------

    /// <summary>The names of the entries of a zip, in order.</summary>
    public static IReadOnlyList<string> ZipEntryNames(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    public static byte[] ReadZipEntry(string zipPath, string entryName)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(entryName) ?? throw new InvalidOperationException($"No entry {entryName} in {zipPath}");
        using var ms = new MemoryStream();
        using var s = entry.Open();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Extracts the only entry of a zip to a scratch file next to the zip and returns its path (the caller's folder is deleted at the end of the test).</summary>
    public string ExtractOnlyEntry(string zipPath)
    {
        var names = ZipEntryNames(zipPath);
        if (names.Count != 1) throw new InvalidOperationException($"{zipPath} holds {names.Count} entries");
        var target = Path.Combine(Root, "extract_" + Guid.NewGuid().ToString("N") + ".db");
        File.WriteAllBytes(target, ReadZipEntry(zipPath, names[0]));
        return target;
    }

    /// <summary>A zip with the given (name, bytes) entries; names are written exactly as given (zip-slip names included).</summary>
    public static void WriteZip(string zipPath, params (string Name, byte[] Content)[] entries)
    {
        using var stream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
            using var s = entry.Open();
            s.Write(content, 0, content.Length);
        }
    }

    // ---- files ---------------------------------------------------------------------------------------------------

    public static string Sha256Hex(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    /// <summary>A small stand-in backup file with a fixed write time (what retention looks at when the name has no time).</summary>
    /// <summary>
    /// Makes every zip written in the current async flow fail its verification (the temporary zip is overwritten with
    /// garbage after it was written), so a test can force "the backup cannot be zipped" without knowing the file name,
    /// which now carries a random part. Dispose to restore.
    /// </summary>
    public static IDisposable CorruptEveryZip()
    {
        ShiftManager.Services.Backup.BackupZipper.AfterWriteForTests.Value = tempZip => File.WriteAllText(tempZip, "not a zip");
        return new ResetZipHook();
    }

    private sealed class ResetZipHook : IDisposable
    {
        public void Dispose() => ShiftManager.Services.Backup.BackupZipper.AfterWriteForTests.Value = null;
    }

    public static string TouchFile(string directory, string fileName, DateTime lastWriteLocal, int bytes = 64)
    {
        var path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTime(path, lastWriteLocal);
        return path;
    }

    /// <summary>The legacy encryption exactly as <c>DatabaseBackupService</c> wrote it before PT-29 (the format old <c>.enc</c> backups are in).</summary>
    public static void LegacyEncrypt(string inputPath, string outputPath, string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        using var keyDerivation = new Rfc2898DeriveBytes(passphrase, salt, 100_000, HashAlgorithmName.SHA256);
        var key = keyDerivation.GetBytes(32);

        using var aes = Aes.Create();
        aes.Key = key;
        aes.GenerateIV();

        using var output = File.Create(outputPath);
        output.Write(salt);
        output.Write(aes.IV);
        using var crypto = new CryptoStream(output, aes.CreateEncryptor(), CryptoStreamMode.Write);
        using var input = File.OpenRead(inputPath);
        input.CopyTo(crypto);
    }

    /// <summary>The legacy decryption counterpart, written independently of the production code.</summary>
    public static byte[] LegacyDecrypt(string inputPath, string passphrase)
    {
        var all = File.ReadAllBytes(inputPath);
        var salt = all[..16];
        var iv = all[16..32];
        using var keyDerivation = new Rfc2898DeriveBytes(passphrase, salt, 100_000, HashAlgorithmName.SHA256);
        using var aes = Aes.Create();
        aes.Key = keyDerivation.GetBytes(32);
        aes.IV = iv;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(all, 32, all.Length - 32);
    }
}
