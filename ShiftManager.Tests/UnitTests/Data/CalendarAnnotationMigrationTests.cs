using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit.Abstractions;
using static ShiftManager.Tests.Helpers.AnnotationRows;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// FND-02 migration 3 (<c>AddCalendarAnnotations</c>) against a real SQLite FILE in WAL mode, starting from the schema a
/// site database has just before the release (<see cref="PreP008DatabaseTemplate"/>, no rows at all — so also the "no
/// molecules" case), applied the way the application applies it: through <see cref="StartupMigrator"/>, after the two
/// P0-08 migrations, in the same run.
/// </summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class CalendarAnnotationMigrationTests : IDisposable
{
    private const string MigrationSuffix = "_AddCalendarAnnotations";

    private readonly PreP008DatabaseTemplate _template;
    private readonly ITestOutputHelper _output;
    private readonly string _dir;
    private readonly string _dbPath;
    private readonly string _cs;

    public CalendarAnnotationMigrationTests(PreP008DatabaseTemplate template, ITestOutputHelper output)
    {
        _template = template;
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
    public async Task TheMigration_AddsOnlyTheSixTablesAndTheirIndexes_AfterTheTwoP008Migrations()
    {
        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            ctx.GetService<IMigrator>().Migrate(_template.VacuumMigrationId); // migrations 1 and 2 (and everything before)
        }
        var before = await ReadSchemaAsync();
        var historyBefore = await ReadHistoryAsync();
        historyBefore.Last().Should().Be(_template.VacuumMigrationId);

        // Migration 3 only: a migration added after it (PT-19 and later) is applied further down and has tests of its own, so this
        // test keeps asserting what it was written for - that AddCalendarAnnotations adds exactly the six tables and their indexes.
        await using (var target = PreP008DatabaseTemplate.Context(_cs))
        {
            var id = target.Database.GetMigrations().Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
            target.GetService<IMigrator>().Migrate(id);
        }
        var after = await ReadSchemaAsync();
        var historyAfter = await ReadHistoryAsync();

        // Additive: nothing that existed was rebuilt, altered or dropped (a rebuild would change or drop the SQL).
        var touched = before.Where(o => !after.TryGetValue(o.Key, out var now) || now.Sql != o.Value.Sql).Select(o => o.Key).ToList();
        touched.Should().BeEmpty("migration 3 must add tables and indexes only — no existing table is rebuilt");

        var added = after.Where(o => !before.ContainsKey(o.Key)).Select(o => o.Value).ToList();
        _output.WriteLine("Added schema objects:\n" + string.Join("\n", added.Select(a => $"{a.Type} {a.Name} ({a.Table})")));
        added.Where(a => a.Type == "table").Select(a => a.Name)
            .Should().BeEquivalentTo(CalendarAnnotationSchemaExpectations.Tables);
        added.Should().OnlyContain(a => a.Type == "table" || a.Type == "index", "no view, trigger or other object is added");
        added.Where(a => a.Type == "index").Should().OnlyContain(
            a => CalendarAnnotationSchemaExpectations.Tables.Contains(a.Table), "every new index belongs to one of the six tables");

        // Order: the P0-08 migrations first, this one last, exactly one new history row.
        historyAfter.Take(historyBefore.Count).Should().Equal(historyBefore);
        historyAfter.Skip(historyBefore.Count).Should().ContainSingle().Which.Should().EndWith(MigrationSuffix);
        var vacuumIndex = historyAfter.IndexOf(_template.VacuumMigrationId);
        historyAfter[vacuumIndex + 1].Should().EndWith(MigrationSuffix, "AddCalendarAnnotations is migration 3, right after ApiKeyVacuum");
        (await ReadMigrationOrderAsync()).Should().StartWith(historyAfter, "the migrations applied so far are the first ones of the assembly, in order, and no other");

        await MigrateLikeStartupAsync(); // the rest of the assembly (later migrations), the way the application starts

        await using var ctxAfter = PreP008DatabaseTemplate.Context(_cs);
        (await ctxAfter.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        ctxAfter.Database.HasPendingModelChanges().Should().BeFalse("the model snapshot matches the model exactly");
    }

    [Fact]
    public async Task TheMigratedTables_HaveExactlyTheDecidedForeignKeysAndIndexes()
    {
        await MigrateLikeStartupAsync();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();

        var actualForeignKeys = new List<string>();
        foreach (var table in CalendarAnnotationSchemaExpectations.Tables)
        {
            foreach (var row in await QueryAsync(conn, $"PRAGMA foreign_key_list(\"{table}\")"))
            {
                actualForeignKeys.Add($"{table}.{row["from"]} -> {row["table"]} {row["on_delete"]}");
                row["on_update"].Should().Be("NO ACTION");
            }
        }
        actualForeignKeys.Should().BeEquivalentTo(CalendarAnnotationSchemaExpectations.ForeignKeys
            .Select(f => $"{f.Table}.{f.Column} -> {f.PrincipalTable} {f.SqliteAction}"));

        foreach (var expected in CalendarAnnotationSchemaExpectations.Indexes)
        {
            var found = false;
            foreach (var index in await QueryAsync(conn, $"PRAGMA index_list(\"{expected.Table}\")"))
            {
                var columns = (await QueryAsync(conn, $"PRAGMA index_info(\"{index["name"]}\")"))
                    .OrderBy(c => long.Parse(c["seqno"], System.Globalization.CultureInfo.InvariantCulture))
                    .Select(c => c["name"]).ToList();
                if (!columns.SequenceEqual(expected.Columns)) continue;

                found = true;
                (index["unique"] == "1").Should().Be(expected.Unique, expected.ToString());
                (index["partial"] == "1").Should().Be(expected.Filter != null, expected.ToString());
                if (expected.Filter != null)
                {
                    var sql = (await QueryAsync(conn, $"SELECT sql FROM sqlite_master WHERE name = '{index["name"]}'")).Single()["sql"];
                    sql.Should().Contain("WHERE " + expected.Filter, expected.ToString());
                }
            }
            found.Should().BeTrue($"{expected} must exist in the migrated database");
        }
    }

    [Fact]
    public async Task TheMigratedTables_CarryTheSameAnchorColumns_WithTheSameTypeAndNullability()
    {
        // 05 §4: "same anchor columns as CalendarFreeText" on the Cell Notes and the staged changes (review I1, R103).
        await MigrateLikeStartupAsync();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();

        var reference = await ColumnsAsync(conn, CalendarAnnotationSchemaExpectations.AnchorTables[0]);
        var problems = new List<string>();
        foreach (var table in CalendarAnnotationSchemaExpectations.AnchorTables.Skip(1))
        {
            var actual = await ColumnsAsync(conn, table);
            foreach (var column in CalendarAnnotationSchemaExpectations.AnchorColumns)
            {
                if (!reference.TryGetValue(column, out var expected)) { problems.Add($"{CalendarAnnotationSchemaExpectations.AnchorTables[0]}.{column} does not exist"); continue; }
                if (!actual.TryGetValue(column, out var found)) { problems.Add($"{table}.{column} is missing"); continue; }
                if (found != expected) problems.Add($"{table}.{column} is {found}, expected {expected}");
            }
        }
        string.Join("; ", problems).Should().BeEmpty("every annotation table carries the whole anchor block of 05 §4");

        var staged = await ColumnsAsync(conn, CalendarAnnotationSchemaExpectations.StagedChanges);
        foreach (var column in CalendarAnnotationSchemaExpectations.StagedDetailColumns)
            staged.GetValueOrDefault(column).Should().NotContain("NOT NULL", $"DraftAnnotationChanges.{column} is nullable");
    }

    [Fact]
    public async Task OnTheMigratedDatabase_OneFreeTextAndTwoNotesOnOneAnchorInsert_AndADuplicateFreeTextFails()
    {
        await MigrateLikeStartupAsync();

        // The template database holds no molecule, job type or user at all: rows whose typed scope parents are gone
        // are exactly what the SetNull foreign keys leave behind, so the typed columns are null.
        var anchor = new CellAnchor(CalendarRef.Shifts(1, 1), AnnotationAnchorKind.DateHeader, D, 0);
        var text = Detach(FreeText(anchor, "Big boss visiting"));
        var first = Detach(Note(anchor, "first"));
        var second = Detach(Note(anchor, "second"));
        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
        {
            ctx.AddRange(text, first, second);
            ctx.Add(FreeTextRevision(text, 1, "Big boss visiting"));
            ctx.Add(NoteRevision(first, 1, "first"));
            await ctx.SaveChangesAsync();
        }

        await using (var read = PreP008DatabaseTemplate.Context(_cs))
        {
            (await read.CalendarFreeTexts.CountAsync()).Should().Be(1);
            (await read.CalendarCellNotes.CountAsync(n => n.ScopeKey == "shifts:1:1")).Should().Be(2);
            (await read.CalendarFreeTextRevisions.CountAsync()).Should().Be(1);
            (await read.CalendarCellNoteRevisions.CountAsync()).Should().Be(1);
        }

        await using var dup = PreP008DatabaseTemplate.Context(_cs);
        dup.Add(Detach(FreeText(anchor, "second writer")));
        var act = () => dup.SaveChangesAsync();
        var ex = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        ex.InnerException.Should().BeOfType<SqliteException>().Which.SqliteExtendedErrorCode.Should().Be(2067);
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

    private static T Detach<T>(T row) where T : class
    {
        switch (row)
        {
            case CalendarFreeText f: f.MoleculeId = null; f.JobTypeId = null; break;
            case CalendarCellNote n: n.MoleculeId = null; n.JobTypeId = null; break;
        }
        return row;
    }

    /// <summary>Column name → "TYPE" or "TYPE NOT NULL", from <c>PRAGMA table_info</c>.</summary>
    private static async Task<Dictionary<string, string>> ColumnsAsync(SqliteConnection conn, string table) =>
        (await QueryAsync(conn, $"PRAGMA table_info(\"{table}\")"))
            .ToDictionary(c => c["name"], c => c["type"] + (c["notnull"] == "1" ? " NOT NULL" : ""));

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

    /// <summary>The migrations the assembly knows, in the order EF applies them.</summary>
    private async Task<List<string>> ReadMigrationOrderAsync()
    {
        await using var ctx = PreP008DatabaseTemplate.Context(_cs);
        return ctx.Database.GetMigrations().ToList();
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
