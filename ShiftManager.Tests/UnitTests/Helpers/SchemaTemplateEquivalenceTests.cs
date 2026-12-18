using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Helpers;

/// <summary>
/// <see cref="SchemaTemplate"/> replaces <c>EnsureCreated()</c> with a copy of a template database in the shared test
/// helpers, so every test that uses them depends on the copy being the same schema EF would have created. This puts the
/// two side by side: the full <c>sqlite_master</c> text (every table, index and foreign key definition) of a real
/// <c>EnsureCreated</c> must equal that of a copy, for a plain and a tenant-aware context, and <c>PRAGMA foreign_keys</c>
/// must still follow each connection's own string (it is a property of the connection, not of the copied pages).
/// </summary>
public sealed class SchemaTemplateEquivalenceTests
{
    private const string SchemaQuery =
        "SELECT type || '|' || name || '|' || tbl_name || '|' || ifnull(sql, '') FROM sqlite_master ORDER BY type, name";

    [Fact]
    public async Task ACopiedSchema_EqualsARealEnsureCreated_ForPlainAndTenantAwareContexts_AndForeignKeysStayPerConnection()
    {
        var tenant = Mock.Of<ITenantResolver>(t => t.GetCurrentTenantId() == 1 && t.HasTenant());

        var cases = new (ITenantResolver? Resolver, string ConnectionString, long ForeignKeys)[]
        {
            (null, "DataSource=:memory:", 1),                          // plain context, SQLite default (foreign keys on)
            (tenant, "DataSource=:memory:;Foreign Keys=False", 0),     // tenant-aware (query filters on), keys off: the template was built with keys on
            (tenant, "DataSource=:memory:;Foreign Keys=True", 1),
        };

        foreach (var (resolver, connectionString, foreignKeys) in cases)
        {
            await using var real = new SqliteConnection(connectionString);
            await real.OpenAsync();
            await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(real).Options, resolver))
            {
                await db.Database.EnsureCreatedAsync();
            }

            await using var copy = new SqliteConnection(connectionString);
            await copy.OpenAsync();
            await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(copy).Options, resolver))
            {
                await SchemaTemplate.EnsureCreatedAsync(db);
            }

            var realSchema = await ReadAsync(real, SchemaQuery);
            var copiedSchema = await ReadAsync(copy, SchemaQuery);

            realSchema.Should().HaveCountGreaterThan(300, "EnsureCreated builds the whole production schema");
            copiedSchema.Should().Equal(realSchema, $"a copy must be the schema EF creates ({connectionString}, tenant-aware: {resolver != null})");
            (await ScalarAsync(copy, "PRAGMA foreign_keys")).Should().Be(foreignKeys, "foreign_keys follows the connection string, not the template");
            (await ScalarAsync(real, "PRAGMA foreign_keys")).Should().Be(foreignKeys);
        }
    }

    private static async Task<List<string>> ReadAsync(SqliteConnection connection, string sql)
    {
        var rows = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static async Task<long> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
