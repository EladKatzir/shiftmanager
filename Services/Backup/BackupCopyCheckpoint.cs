using Microsoft.Data.Sqlite;

namespace ShiftManager.Services.Backup;

/// <summary>PT-29: makes a plain file copy of a WAL-mode database stand alone.</summary>
public static class BackupCopyCheckpoint
{
    /// <summary>
    /// Opens the copy (non-pooled), folds its <c>-wal</c> into the main file (<c>wal_checkpoint(TRUNCATE)</c>), switches it
    /// to <c>journal_mode=DELETE</c> and removes the side files, so the single file holds every committed transaction.
    /// The zipper stores only the main file: without this the committed WAL tail of a copied backup would be lost.
    /// </summary>
    /// <exception cref="SqliteException">The copy cannot be opened (damaged); the caller decides what that means.</exception>
    public static void MakeStandalone(string databaseCopyPath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databaseCopyPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString();

        using (var conn = new SqliteConnection(connectionString))
        {
            conn.Open();
            Exec(conn, "PRAGMA wal_checkpoint(TRUNCATE);");
            Exec(conn, "PRAGMA journal_mode=DELETE;");
        }

        // SQLite removes the side files when the last connection closes cleanly; make sure of it (a leftover would be orphaned).
        foreach (var side in new[] { databaseCopyPath + "-wal", databaseCopyPath + "-shm" })
        {
            try
            {
                if (File.Exists(side))
                    File.Delete(side);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // leave it: the file only matters while the backup is being made
            }
        }
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
