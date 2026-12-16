using System.Globalization;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Tests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// Justice redesign B4 (plan 3, 7.7): migration <c>AddUserOnDutyPool</c> against a real SQLite FILE (the schema a site database has
/// before the release, <see cref="PreP008DatabaseTemplate"/>), applied the way the application applies it
/// (<see cref="StartupMigrator"/>). The contract: additive only - one new table and its two indexes, one history row; no existing table,
/// index or row is rebuilt, altered or dropped; the owner reference cascades, the setter reference is set to null, and the model snapshot
/// matches the model once the whole chain is applied. The test finds ITS migration by name and its predecessor by position, so a later
/// migration cannot break it (pattern of <c>DeskHiddenShiftTypeMigrationTests</c>).
/// </summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class UserOnDutyPoolMigrationTests : IDisposable
{
    private const string MigrationSuffix = "_AddUserOnDutyPool";

    private readonly ITestOutputHelper _output;
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly string _cs;

    public UserOnDutyPoolMigrationTests(PreP008DatabaseTemplate template, ITestOutputHelper output)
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
        GC.SuppressFinalize(this);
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
        added.Where(a => a.Type == "table").Select(a => a.Name).Should().BeEquivalentTo("UserOnDutyPools");
        added.Where(a => a.Type == "index").Where(a => !a.Name.StartsWith("sqlite_autoindex", StringComparison.Ordinal))
            .Select(a => a.Name).Should().BeEquivalentTo(
                "IX_UserOnDutyPools_UserId_TypeValue", "IX_UserOnDutyPools_SetByUserId");
        added.Should().OnlyContain(a => a.Type == "table" || a.Type == "index", "no view, trigger or other object is added");

        historyAfter.Take(historyBefore.Count).Should().Equal(historyBefore);
        historyAfter.Skip(historyBefore.Count).Should().ContainSingle().Which.Should().Be(migrationId);
    }

    [Fact]
    public async Task TheMigratedTable_ReferencesTheUserTwice_TheOwnerCascades_TheSetterIsSetToNull_AndNothingElse()
    {
        await MigrateLikeStartupAsync();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();

        var keys = (await QueryAsync(conn, "PRAGMA foreign_key_list(\"UserOnDutyPools\")"))
            .Select(k => (Table: k["table"], From: k["from"], OnDelete: k["on_delete"])).ToList();
        keys.Should().BeEquivalentTo(new[] { ("Users", "UserId", "CASCADE"), ("Users", "SetByUserId", "SET NULL") },
            "the pool references only the owner (cascade) and the person who set the switch (audit only, set null)");

        var columns = (await QueryAsync(conn, "PRAGMA table_info(\"UserOnDutyPools\")")).Select(c => c["name"]).ToList();
        columns.Should().BeEquivalentTo("Id", "UserId", "TypeValue", "Mode", "SetAt", "SetByUserId");

        var unique = (await QueryAsync(conn, "PRAGMA index_list(\"UserOnDutyPools\")"))
            .Where(i => i["origin"] == "c" && i["unique"] == "1").ToList();
        unique.Should().ContainSingle();
        (await QueryAsync(conn, $"PRAGMA index_info(\"{unique[0]["name"]}\")")).OrderBy(c => long.Parse(c["seqno"], CultureInfo.InvariantCulture))
            .Select(c => c["name"]).Should().Equal("UserId", "TypeValue");
    }

    [Fact]
    public async Task OnTheMigratedDatabase_APoolRowRoundTrips_RefusesADuplicate_AndTheSnapshotMatchesTheModel()
    {
        await MigrateLikeStartupAsync();

        int user, setter;
        await using (var write = PreP008DatabaseTemplate.Context(_cs))
        {
            var desk = new Company { Name = "Desk One", Slug = "desk-one", DisplayName = "Desk One" };
            write.Companies.Add(desk);
            await write.SaveChangesAsync();
            var a = new AppUser { CompanyId = desk.Id, Email = "a@test.local", DisplayName = "Alef" };
            var b = new AppUser { CompanyId = desk.Id, Email = "b@test.local", DisplayName = "Bet" };
            write.Users.AddRange(a, b);
            await write.SaveChangesAsync();
            (user, setter) = (a.Id, b.Id);
            var setAt = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            write.UserOnDutyPools.Add(new UserOnDutyPool { UserId = user, TypeValue = 0, Mode = OnCallPoolMode.On, SetAt = setAt, SetByUserId = setter });
            await write.SaveChangesAsync();
        }

        await using (var read = PreP008DatabaseTemplate.Context(_cs))
        {
            var row = await read.UserOnDutyPools.AsNoTracking().SingleAsync();
            (row.UserId, row.TypeValue, row.Mode, row.SetByUserId).Should().Be((user, 0, OnCallPoolMode.On, (int?)setter));
            row.SetAt.Should().Be(new DateTime(2026, 12, 5, 12, 0, 0));
        }

        await using (var dup = PreP008DatabaseTemplate.Context(_cs))
        {
            dup.UserOnDutyPools.Add(new UserOnDutyPool { UserId = user, TypeValue = 0, Mode = OnCallPoolMode.Off, SetAt = DateTime.UtcNow });
            var act = () => dup.SaveChangesAsync();
            await act.Should().ThrowAsync<DbUpdateException>("(UserId, TypeValue) is unique");
        }

        await using var check = PreP008DatabaseTemplate.Context(_cs);
        (await check.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        check.Database.HasPendingModelChanges().Should().BeFalse("the model snapshot matches the model exactly");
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
