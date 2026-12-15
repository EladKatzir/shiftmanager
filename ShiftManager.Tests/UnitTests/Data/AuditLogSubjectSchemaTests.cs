using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-22 (PD-8): the audit table gets a structured subject. <c>AuditLogs.SubjectUserId</c> is a plain nullable integer
/// (no foreign key: the people an old action was about may be deleted later, and a foreign key to Users would make the user
/// delete depend on audit rows), and two new indexes serve the history lookups: <c>(CompanyId, SubjectUserId, Timestamp)</c>
/// for "what happened to this person" and <c>(CompanyId, EntityType, EntityId)</c> for the per-entity history. The three
/// indexes that existed before stay.
///
/// Checked on the EF model AND on the schema SQLite builds from it. The migration file itself is pinned by
/// <c>AuditLogSubjectMigrationTests</c>.
/// </summary>
public sealed class AuditLogSubjectSchemaTests
{
    [Fact]
    public async Task SubjectUserId_IsANullableInteger_WithoutAForeignKey()
    {
        await using var fx = await SqliteDbContextFixture.CreateAsync();
        var entity = fx.Db.Model.FindEntityType(typeof(AuditLog))!;

        var property = entity.FindProperty(nameof(AuditLog.SubjectUserId));
        property.Should().NotBeNull("AuditLog.SubjectUserId must exist");
        property!.ClrType.Should().Be(typeof(int?));
        property.IsNullable.Should().BeTrue();
        entity.GetForeignKeys().SelectMany(f => f.Properties).Select(p => p.Name)
            .Should().NotContain(nameof(AuditLog.SubjectUserId), "no foreign key: audit rows must never block deleting a user");

        var conn = (SqliteConnection)fx.Db.Database.GetDbConnection();
        var columns = await ColumnsAsync(conn, "AuditLogs");
        columns.Should().ContainKey("SubjectUserId");
        columns["SubjectUserId"].Type.Should().Be("INTEGER");
        columns["SubjectUserId"].NotNull.Should().BeFalse();
    }

    [Fact]
    public async Task TheTwoNewIndexes_AndTheThreeOldOnes_Exist()
    {
        await using var fx = await SqliteDbContextFixture.CreateAsync();
        var conn = (SqliteConnection)fx.Db.Database.GetDbConnection();

        var indexes = await IndexColumnsAsync(conn, "AuditLogs");

        indexes.Should().Contain(i => i.SequenceEqual(new[] { "CompanyId", "SubjectUserId", "Timestamp" }), "history of a person");
        indexes.Should().Contain(i => i.SequenceEqual(new[] { "CompanyId", "EntityType", "EntityId" }), "history of an entity");
        indexes.Should().Contain(i => i.SequenceEqual(new[] { "CompanyId", "Timestamp" }));
        indexes.Should().Contain(i => i.SequenceEqual(new[] { "CompanyId", "UserId", "Timestamp" }));
        indexes.Should().Contain(i => i.SequenceEqual(new[] { "CompanyId", "Action" }));
    }

    [Fact]
    public async Task TheNewIndexes_AreNotUnique()
    {
        await using var fx = await SqliteDbContextFixture.CreateAsync();
        var entity = fx.Db.Model.FindEntityType(typeof(AuditLog))!;

        var wanted = new[]
        {
            new[] { "CompanyId", "SubjectUserId", "Timestamp" },
            new[] { "CompanyId", "EntityType", "EntityId" },
        };
        foreach (var columns in wanted)
        {
            var index = entity.GetIndexes().SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(columns));
            index.Should().NotBeNull(string.Join(",", columns));
            index!.IsUnique.Should().BeFalse();
            index.GetFilter().Should().BeNull();
        }
    }

    private static async Task<Dictionary<string, (string Type, bool NotNull)>> ColumnsAsync(SqliteConnection conn, string table)
    {
        var result = new Dictionary<string, (string, bool)>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetString(1)] = (reader.GetString(2).ToUpperInvariant(), reader.GetInt32(3) == 1);
        return result;
    }

    private static async Task<List<string[]>> IndexColumnsAsync(SqliteConnection conn, string table)
    {
        var names = new List<string>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"PRAGMA index_list(\"{table}\")";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) names.Add(reader.GetString(1));
        }

        var result = new List<string[]>();
        foreach (var name in names)
        {
            var columns = new List<(int Seq, string Name)>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA index_info(\"{name}\")";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) columns.Add((reader.GetInt32(0), reader.GetString(2)));
            result.Add(columns.OrderBy(c => c.Seq).Select(c => c.Name).ToArray());
        }
        return result;
    }
}
