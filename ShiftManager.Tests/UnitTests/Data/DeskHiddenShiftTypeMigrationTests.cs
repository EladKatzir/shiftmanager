using System.Globalization;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-07 migration <c>AddDeskHiddenShiftTypes</c> against a real SQLite FILE (the schema a site database has before the release,
/// <see cref="PreP008DatabaseTemplate"/>, no rows at all), applied the way the application applies it (<see cref="StartupMigrator"/>).
/// The contract: additive only - one new table, two new indexes, one history row; no existing table, index or row is rebuilt, altered or
/// dropped; the table references the shift type and the desk (both CASCADE) and nothing else; and the model snapshot matches the model
/// once the whole chain is applied. The test finds ITS migration by name and its predecessor by position, so a later migration cannot
/// break it (pattern of <c>SidebarHideRuleMigrationTests</c>).
/// </summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class DeskHiddenShiftTypeMigrationTests : IDisposable
{
    private const string MigrationSuffix = "_AddDeskHiddenShiftTypes";

    private readonly ITestOutputHelper _output;
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly string _cs;

    public DeskHiddenShiftTypeMigrationTests(PreP008DatabaseTemplate template, ITestOutputHelper output)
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
    public async Task TheMigration_AddsOnlyTheTableAndItsTwoIndexes_AndTouchesNothingThatExisted()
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
        touched.Should().BeEmpty("the migration must add a table and indexes only - no existing table is rebuilt");

        var added = after.Where(o => !before.ContainsKey(o.Key)).Select(o => o.Value).ToList();
        _output.WriteLine("Added schema objects:\n" + string.Join("\n", added.Select(a => $"{a.Type} {a.Name} ({a.Table})")));
        added.Where(a => a.Type == "table").Select(a => a.Name).Should().BeEquivalentTo("DeskHiddenShiftTypes");
        added.Where(a => a.Type == "index").Where(a => !a.Name.StartsWith("sqlite_autoindex", StringComparison.Ordinal))
            .Select(a => a.Name).Should().BeEquivalentTo(
                "IX_DeskHiddenShiftTypes_CompanyId_ShiftTypeId", "IX_DeskHiddenShiftTypes_ShiftTypeId");
        added.Should().OnlyContain(a => a.Type == "table" || a.Type == "index", "no view, trigger or other object is added");

        historyAfter.Take(historyBefore.Count).Should().Equal(historyBefore);
        historyAfter.Skip(historyBefore.Count).Should().ContainSingle().Which.Should().Be(migrationId);
    }

    [Fact]
    public async Task TheMigratedTable_ReferencesTheShiftTypeAndTheDesk_BothCascade_AndNothingElse()
    {
        await MigrateLikeStartupAsync();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();

        var keys = (await QueryAsync(conn, "PRAGMA foreign_key_list(\"DeskHiddenShiftTypes\")"))
            .Select(k => (Table: k["table"], From: k["from"], OnDelete: k["on_delete"])).ToList();
        keys.Should().BeEquivalentTo(new[] { ("Companies", "CompanyId", "CASCADE"), ("ShiftTypes", "ShiftTypeId", "CASCADE") },
            "HiddenByUserId is a plain stamp: no reference to a user");

        var unique = (await QueryAsync(conn, "PRAGMA index_list(\"DeskHiddenShiftTypes\")"))
            .Where(i => i["origin"] == "c" && i["unique"] == "1").ToList();
        unique.Should().ContainSingle();
        (await QueryAsync(conn, $"PRAGMA index_info(\"{unique[0]["name"]}\")")).OrderBy(c => long.Parse(c["seqno"], CultureInfo.InvariantCulture))
            .Select(c => c["name"]).Should().Equal("CompanyId", "ShiftTypeId");
    }

    [Fact]
    public async Task OnTheMigratedDatabase_AHideRowRoundTrips_Cascades_RefusesADuplicate_AndTheSnapshotMatchesTheModel()
    {
        await MigrateLikeStartupAsync();

        int desk, otherDesk, shiftType;
        await using (var write = PreP008DatabaseTemplate.Context(_cs))
        {
            var d1 = new Company { Name = "Desk One", Slug = "desk-one", DisplayName = "Desk One" };
            var d2 = new Company { Name = "Desk Two", Slug = "desk-two", DisplayName = "Desk Two" };
            write.Companies.AddRange(d1, d2);
            await write.SaveChangesAsync();
            // a company-scoped type (the table's CHECK constraints ask for the owner of the scope to be set)
            var st = new ShiftType { Key = "PT07_MORNING", Scope = ShiftScope.Company, CompanyId = d1.Id, NameEn = "Morning", NameHe = "בוקר", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0) };
            write.ShiftTypes.Add(st);
            await write.SaveChangesAsync();
            (desk, otherDesk, shiftType) = (d1.Id, d2.Id, st.Id);
            write.DeskHiddenShiftTypes.AddRange(
                new DeskHiddenShiftType { CompanyId = desk, ShiftTypeId = shiftType, HiddenByUserId = 99, HiddenAt = DateTime.UtcNow },
                new DeskHiddenShiftType { CompanyId = otherDesk, ShiftTypeId = shiftType, HiddenByUserId = 99, HiddenAt = DateTime.UtcNow });
            await write.SaveChangesAsync();
        }

        await using (var dup = PreP008DatabaseTemplate.Context(_cs))
        {
            dup.DeskHiddenShiftTypes.Add(new DeskHiddenShiftType { CompanyId = desk, ShiftTypeId = shiftType, HiddenByUserId = 1, HiddenAt = DateTime.UtcNow });
            var act = () => dup.SaveChangesAsync();
            await act.Should().ThrowAsync<DbUpdateException>("(CompanyId, ShiftTypeId) is unique");
        }

        await using (var del = PreP008DatabaseTemplate.Context(_cs))
        {
            await del.Companies.Where(c => c.Id == otherDesk).ExecuteDeleteAsync();
            (await del.DeskHiddenShiftTypes.CountAsync()).Should().Be(1, "deleting a desk takes its hide rows");
            await del.ShiftTypes.Where(s => s.Id == shiftType).ExecuteDeleteAsync();
            (await del.DeskHiddenShiftTypes.CountAsync()).Should().Be(0, "deleting the shift type takes its hide rows");
        }

        await using var read = PreP008DatabaseTemplate.Context(_cs);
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
