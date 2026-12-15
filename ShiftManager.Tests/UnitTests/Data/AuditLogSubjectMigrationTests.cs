using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Tests.Helpers;
using Xunit.Abstractions;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-22 migration <c>AuditLogSubjectUser</c> against a real SQLite FILE in WAL mode, starting from the schema a site
/// database has just before it (the migration that precedes it in the assembly's order). The migration is applied on its OWN
/// (migrated to its id), so a migration added after it does not change what this test asserts; the whole chain is applied the
/// way the application starts (<see cref="StartupMigrator"/>) only for the "nothing left to apply" checks.
///
/// The migration is additive and only that: one new nullable integer column on <c>AuditLogs</c> and two new indexes on it. No
/// existing object other than the <c>AuditLogs</c> table itself (whose stored CREATE statement grows by the column) changes,
/// no row is rewritten (old audit rows keep a NULL subject and stay as they are), no other table is rebuilt.
/// </summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class AuditLogSubjectMigrationTests : IDisposable
{
    private const string MigrationSuffix = "_AuditLogSubjectUser";

    private readonly ITestOutputHelper _output;
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly string _cs;

    public AuditLogSubjectMigrationTests(PreP008DatabaseTemplate template, ITestOutputHelper output)
    {
        _output = output;
        _dir = PreP008DatabaseTemplate.NewTempDirectory();
        _dbPath = template.CopyTo(_dir);
        _cs = PreP008DatabaseTemplate.ConnectionStringFor(_dbPath);
    }

    public void Dispose()
    {
        PreP008DatabaseTemplate.ReleaseConnections(_dbPath);
        PreP008DatabaseTemplate.DeleteDirectory(_dir);
    }

    [Fact]
    public async Task TheMigration_AddsOneColumnAndTwoIndexes_AndNothingElseChanges()
    {
        var previousId = await MigrateToPreviousAsync();
        var before = await ReadSchemaAsync();
        var historyBefore = await ReadHistoryAsync();
        historyBefore.Last().Should().Be(previousId);

        var ownId = await MigrateToOwnAsync(); // this migration only: a later migration is applied further down
        var after = await ReadSchemaAsync();
        var historyAfter = await ReadHistoryAsync();

        var touched = before.Where(o => !after.TryGetValue(o.Key, out var now) || now.Sql != o.Value.Sql).Select(o => o.Key).ToList();
        touched.Should().Equal(new[] { "table:AuditLogs" }, "only the audit table itself grows by the new column; nothing is rebuilt or dropped");

        var added = after.Where(o => !before.ContainsKey(o.Key)).Select(o => o.Value).ToList();
        _output.WriteLine("Added schema objects:\n" + string.Join("\n", added.Select(a => $"{a.Type} {a.Name} ({a.Table}): {a.Sql}")));
        added.Should().OnlyContain(a => a.Type == "index" && a.Table == "AuditLogs");
        added.Should().HaveCount(2);
        added.Select(a => a.Sql!.Replace("\r", "", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal)).Should().Contain(s => s.Contains("\"CompanyId\", \"SubjectUserId\", \"Timestamp\"", StringComparison.Ordinal))
            .And.Contain(s => s.Contains("\"CompanyId\", \"EntityType\", \"EntityId\"", StringComparison.Ordinal));
        added.Should().OnlyContain(a => !a.Sql!.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) && !a.Sql.Contains("WHERE", StringComparison.OrdinalIgnoreCase));

        historyAfter.Take(historyBefore.Count).Should().Equal(historyBefore);
        historyAfter.Skip(historyBefore.Count).Should().ContainSingle().Which.Should().Be(ownId);

        await MigrateLikeStartupAsync(); // the rest of the assembly, the way the application starts

        await using var ctx = PreP008DatabaseTemplate.Context(_cs);
        (await ctx.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        ctx.Database.HasPendingModelChanges().Should().BeFalse("the model snapshot matches the model exactly");
    }

    [Fact]
    public async Task TheNewColumn_IsANullableInteger_WithoutAForeignKey()
    {
        await MigrateLikeStartupAsync();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();

        var column = (await QueryAsync(conn, "PRAGMA table_info(\"AuditLogs\")")).Single(c => c["name"] == "SubjectUserId");
        column["type"].Should().Be("INTEGER");
        column["notnull"].Should().Be("0");

        (await QueryAsync(conn, "PRAGMA foreign_key_list(\"AuditLogs\")")).Select(f => f["from"])
            .Should().BeEquivalentTo(new[] { "UserId", "CompanyId" }, "the same two foreign keys as before; none on the subject");
    }

    [Fact]
    public async Task AnOldAuditRow_SurvivesTheMigrationUntouched_WithANullSubject()
    {
        await MigrateToPreviousAsync();
        await using (var conn = new SqliteConnection(_cs))
        {
            await conn.OpenAsync();
            // The template holds no company: the foreign keys are switched off for this one raw insert of a legacy row.
            await ExecuteAsync(conn, "PRAGMA foreign_keys = OFF;");
            await ExecuteAsync(conn,
                "INSERT INTO AuditLogs (CompanyId, UserId, UserEmail, UserDisplayName, Action, EntityType, EntityId, Description, Details, Timestamp, IpAddress, UserAgent) " +
                "VALUES (5, NULL, 'x@test', 'X', 'ShiftAssigned', 'ShiftAssignment', 126, 'Assigned user 662 to shift instance 126', NULL, '2026-12-01 08:00:00', 'ip', 'ua');");
        }

        await MigrateToOwnAsync();

        await using var after = new SqliteConnection(_cs);
        await after.OpenAsync();
        var rows = await QueryAsync(after, "SELECT Id, CompanyId, Action, Description, SubjectUserId FROM AuditLogs");
        var row = rows.Should().ContainSingle().Subject;
        row["Description"].Should().Be("Assigned user 662 to shift instance 126", "old rows are never rewritten");
        row["Action"].Should().Be("ShiftAssigned");
        row["SubjectUserId"].Should().Be("", "NULL");
    }

    [Fact]
    public async Task StartingAgainAfterTheMigration_FindsNothingToApply()
    {
        await MigrateLikeStartupAsync();
        var schema = await ReadSchemaAsync();

        await MigrateLikeStartupAsync();

        (await ReadSchemaAsync()).Select(o => (o.Key, o.Value.Sql)).Should().BeEquivalentTo(schema.Select(o => (o.Key, o.Value.Sql)));
    }

    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Migrates to the migration just before this one in the assembly's order and returns its id.</summary>
    private async Task<string> MigrateToPreviousAsync()
    {
        await using var ctx = PreP008DatabaseTemplate.Context(_cs);
        var all = ctx.Database.GetMigrations().ToList();
        var own = all.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        var previous = all[all.IndexOf(own) - 1];
        ctx.GetService<IMigrator>().Migrate(previous);
        return previous;
    }

    /// <summary>Migrates to this migration (and no further) and returns its id.</summary>
    private async Task<string> MigrateToOwnAsync()
    {
        await using var ctx = PreP008DatabaseTemplate.Context(_cs);
        var own = ctx.Database.GetMigrations().Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        ctx.GetService<IMigrator>().Migrate(own);
        return own;
    }

    private async Task MigrateLikeStartupAsync()
    {
        await using var ctx = PreP008DatabaseTemplate.Context(_cs);
        await StartupMigrator.MigrateAsync(ctx, NullLogger.Instance);
    }

    private sealed record SchemaObject(string Type, string Name, string Table, string? Sql);

    private async Task<Dictionary<string, SchemaObject>> ReadSchemaAsync()
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();
        var rows = await QueryAsync(conn, "SELECT type, name, tbl_name, sql FROM sqlite_master");
        return rows.ToDictionary(r => r["type"] + ":" + r["name"],
            r => new SchemaObject(r["type"], r["name"], r["tbl_name"], r["sql"] == "" ? null : r["sql"]));
    }

    private async Task<List<string>> ReadHistoryAsync()
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();
        return (await QueryAsync(conn, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId"))
            .Select(r => r["MigrationId"]).ToList();
    }

    private static async Task ExecuteAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Runs <paramref name="sql"/> and returns every row as column name → text ("" for NULL).</summary>
    private static async Task<List<Dictionary<string, string>>> QueryAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, string>>();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i)
                    ? ""
                    : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture) ?? "";
            rows.Add(row);
        }
        return rows;
    }
}
