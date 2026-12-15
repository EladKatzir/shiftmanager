using System.Globalization;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models.Navigation;
using ShiftManager.Tests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-19 migration <c>AddSidebarHideRules</c> against a real SQLite FILE (the schema a site database has before the release,
/// <see cref="PreP008DatabaseTemplate"/>, no rows at all), applied the way the application applies it
/// (<see cref="StartupMigrator"/>). The contract: additive only - two new tables, one new index, one history row; no existing
/// table, index or row is rebuilt, altered or dropped; and the model snapshot matches the model once everything is applied.
/// </summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class SidebarHideRuleMigrationTests : IDisposable
{
    private const string MigrationSuffix = "_AddSidebarHideRules";

    private readonly ITestOutputHelper _output;
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly string _cs;

    public SidebarHideRuleMigrationTests(PreP008DatabaseTemplate template, ITestOutputHelper output)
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
    public async Task TheMigration_AddsOnlyTheTwoTablesAndTheirIndex_AndTouchesNothingThatExisted()
    {
        string migrationId;
        string previousId;
        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            var all = ctx.Database.GetMigrations().ToList();
            migrationId = all.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
            previousId = all[all.IndexOf(migrationId) - 1];
            ctx.GetService<IMigrator>().Migrate(previousId); // everything before it
        }
        var before = await ReadSchemaAsync();
        var historyBefore = await ReadHistoryAsync();
        historyBefore.Last().Should().Be(previousId);

        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
            ctx.GetService<IMigrator>().Migrate(migrationId);
        var after = await ReadSchemaAsync();
        var historyAfter = await ReadHistoryAsync();

        var touched = before.Where(o => !after.TryGetValue(o.Key, out var now) || now.Sql != o.Value.Sql).Select(o => o.Key).ToList();
        touched.Should().BeEmpty("the migration must add tables and indexes only - no existing table is rebuilt");

        var added = after.Where(o => !before.ContainsKey(o.Key)).Select(o => o.Value).ToList();
        _output.WriteLine("Added schema objects:\n" + string.Join("\n", added.Select(a => $"{a.Type} {a.Name} ({a.Table})")));
        added.Where(a => a.Type == "table").Select(a => a.Name).Should().BeEquivalentTo("SidebarHideRules", "SidebarHideRuleItems");
        added.Where(a => a.Type == "index").Where(a => !a.Name.StartsWith("sqlite_autoindex", StringComparison.Ordinal))
            .Select(a => a.Name).Should().BeEquivalentTo("IX_SidebarHideRuleItems_RuleId_NavKey");
        added.Should().OnlyContain(a => a.Type == "table" || a.Type == "index", "no view, trigger or other object is added");

        historyAfter.Take(historyBefore.Count).Should().Equal(historyBefore);
        historyAfter.Skip(historyBefore.Count).Should().ContainSingle().Which.Should().Be(migrationId);
    }

    [Fact]
    public async Task TheMigratedTables_HaveExactlyTheDecidedForeignKeyAndIndex()
    {
        await MigrateLikeStartupAsync();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();

        (await QueryAsync(conn, "PRAGMA foreign_key_list(\"SidebarHideRules\")")).Should().BeEmpty(
            "the four filter columns are plain integers: no foreign key can null, block or cascade a rule");
        var fks = await QueryAsync(conn, "PRAGMA foreign_key_list(\"SidebarHideRuleItems\")");
        var fk = fks.Should().ContainSingle().Which;
        fk["from"].Should().Be("RuleId");
        fk["table"].Should().Be("SidebarHideRules");
        fk["on_delete"].Should().Be("CASCADE");

        var unique = (await QueryAsync(conn, "PRAGMA index_list(\"SidebarHideRuleItems\")"))
            .Where(i => i["origin"] == "c" && i["unique"] == "1").ToList();
        unique.Should().ContainSingle();
        (await QueryAsync(conn, $"PRAGMA index_info(\"{unique[0]["name"]}\")")).OrderBy(c => long.Parse(c["seqno"], CultureInfo.InvariantCulture))
            .Select(c => c["name"]).Should().Equal("RuleId", "NavKey");
    }

    [Fact]
    public async Task OnTheMigratedDatabase_ARuleWithItemsRoundTrips_AndTheSnapshotMatchesTheModel()
    {
        await MigrateLikeStartupAsync();

        await using (var write = PreP008DatabaseTemplate.Context(_cs))
        {
            write.SidebarHideRules.Add(new SidebarHideRule
            {
                Name = "Alhut employees",
                RoleTemplateId = 5,
                DeskCompanyId = 9,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                Items = { new SidebarHideRuleItem { NavKey = "Nav2_People" }, new SidebarHideRuleItem { NavKey = "Requests" } },
            });
            await write.SaveChangesAsync();
        }

        await using var read = PreP008DatabaseTemplate.Context(_cs);
        var rule = await read.SidebarHideRules.Include(r => r.Items).SingleAsync();
        rule.RoleTemplateId.Should().Be(5);
        rule.JobTypeId.Should().BeNull();
        rule.Items.Select(i => i.NavKey).Should().BeEquivalentTo("Nav2_People", "Requests");
        (await read.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        read.Database.HasPendingModelChanges().Should().BeFalse("the model snapshot matches the model exactly");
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

    /// <summary>Runs <paramref name="sql"/> and returns every row as column name -> text ("" for NULL).</summary>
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
                    : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            rows.Add(row);
        }
        return rows;
    }
}
