using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// Gives a fresh private in-memory SQLite database the production schema by COPYING a template instead of asking EF
/// Core to generate it again. <see cref="EnsureCreated"/> is a drop-in for <c>db.Database.EnsureCreated()</c>.
///
/// **Why.** <c>EnsureCreated()</c> walks the whole model (113 tables counting <c>sqlite_sequence</c>, 335 indexes, 448
/// schema objects in all, plus their foreign keys), builds the DDL and runs it: 150 to 580 ms of CPU and a large
/// allocation churn, paid again by every test. Measured on this suite, schema creation was about a third of the
/// 46-minute serialized run, and the allocation churn is what stopped a parallel run from scaling (the same tests used
/// about 1.3x the CPU on four threads and about 2.8x on eight). SQLite's online backup API copies an already-built
/// in-memory database in 2 to 4 ms.
///
/// **What it does.** The first call builds one template database with the real <c>EnsureCreated</c> (so the schema is
/// exactly what EF produces; nothing is hand-written) and keeps its connection open for the life of the test run. The
/// model has no <c>HasData</c>, so every table is empty after <c>EnsureCreated</c> and the template is the schema only.
/// Every later call copies the template into the caller's connection under a lock (the copy is milliseconds, and a
/// <see cref="SqliteConnection"/> is not thread-safe). <c>PRAGMA foreign_keys</c> is a property of the connection, not
/// of the copied pages, so each caller's connection string (<c>Foreign Keys=True/False</c>) still decides it.
///
/// **When it falls back to the real <c>EnsureCreated</c>**, so a caller never gets a different result: the context is a
/// subclass of <see cref="AppDbContext"/> (it could model more than the template does), the connection is not a
/// <see cref="SqliteConnection"/>, is closed, is a file or a shared-cache database, or already holds a table. The
/// query filters of the tenant-aware model do not change the DDL, so the template serves tenant-aware and plain
/// contexts alike.
///
/// **Command interceptors.** A command interceptor on the passed context does not see the DDL that a real
/// <c>EnsureCreated</c> would send. <c>SidebarRuleWorld</c> attaches a query counter to its context and is wired here;
/// that is harmless because it calls <c>Counter.Reset()</c> after the setup. A helper whose interceptor must see the
/// schema commands (<c>AuditPagesWorld</c>) keeps calling <c>EnsureCreated</c> directly, as does <c>ApiKeyTestKit</c>
/// (a file database).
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
        if (db.GetType() != typeof(AppDbContext)
            || db.Database.GetDbConnection() is not SqliteConnection target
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
        try
        {
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using var context = new AppDbContext(options);
            context.Database.EnsureCreated();
            return connection;
        }
        catch
        {
            // The connection is only handed out on success; do not leak it (and its in-memory database) when the
            // schema could not be built.
            connection.Dispose();
            throw;
        }
    }
}
