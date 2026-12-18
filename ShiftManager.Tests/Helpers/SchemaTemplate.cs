using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Gives a fresh private in-memory SQLite database the production schema by COPYING a template instead of asking EF
/// Core to generate it again. <see cref="EnsureCreated"/> is a drop-in for <c>db.Database.EnsureCreated()</c>.
///
/// **Why.** <c>EnsureCreated()</c> walks the whole model (about 250 tables, several hundred indexes and foreign keys,
/// the seeded rows), builds the DDL and runs it: 150 to 580 ms of CPU and a large allocation churn, paid again by
/// every test. Measured on this suite, schema creation was about a third of the 46-minute serialized run, and the
/// allocation churn is what stopped a parallel run from scaling (the same tests used about 1.3x the CPU on four threads
/// and about 2.8x on eight). SQLite's online backup API copies an already-built in-memory database in 2 to 4 ms.
///
/// **What it does.** The first call builds one template database with the real <c>EnsureCreated</c> (so the schema and
/// the seeded <c>HasData</c> rows are exactly what EF produces; nothing is hand-written) and keeps its connection open
/// for the life of the test run. Every later call copies the template into the caller's connection under a lock (the
/// copy is milliseconds, and a <see cref="SqliteConnection"/> is not thread-safe).
///
/// **When it falls back to the real <c>EnsureCreated</c>**, so a caller never gets a different result: the connection is
/// not a <see cref="SqliteConnection"/>, is closed, is a file or a shared-cache database, or already holds a table. The
/// query filters of the tenant-aware model do not change the DDL, so the template serves tenant-aware and plain
/// contexts alike.
/// </summary>
internal static class SchemaTemplate
{
    private static readonly object Gate = new();
    private static SqliteConnection? _template;

    /// <summary>Same effect as <c>db.Database.EnsureCreated()</c> for a context on a fresh private in-memory SQLite database.</summary>
    public static void EnsureCreated(AppDbContext db)
    {
        if (!TryCopyTemplate(db))
        {
            db.Database.EnsureCreated();
        }
    }

    /// <summary>Same effect as <c>await db.Database.EnsureCreatedAsync()</c> (the copy itself is synchronous and takes milliseconds).</summary>
    public static async Task EnsureCreatedAsync(AppDbContext db)
    {
        if (!TryCopyTemplate(db))
        {
            await db.Database.EnsureCreatedAsync();
        }
    }

    private static bool TryCopyTemplate(AppDbContext db)
    {
        if (db.Database.GetDbConnection() is not SqliteConnection target
            || target.State != System.Data.ConnectionState.Open
            || !IsPrivateMemory(target)
            || HasAnyTable(target))
        {
            return false;
        }

        lock (Gate)
        {
            _template ??= BuildTemplate();
            _template.BackupDatabase(target);
        }

        return true;
    }

    private static bool IsPrivateMemory(SqliteConnection connection)
    {
        var builder = new SqliteConnectionStringBuilder(connection.ConnectionString);
        return string.Equals(builder.DataSource, ":memory:", StringComparison.Ordinal)
            && builder.Cache != SqliteCacheMode.Shared;
    }

    private static bool HasAnyTable(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master";
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static SqliteConnection BuildTemplate()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        using (var context = new AppDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        return connection;
    }
}
