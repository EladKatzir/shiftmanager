using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// Justice redesign B4 (plan 7.7, W-B4b): the data side of the <c>AddUserOnDutyPool</c> upgrade. A database one migration BEFORE ours is
/// filled with realistic rows (users, a desk, on-duty rows including a cancelled one, the seeded and an edited <c>JusticeTargets</c> row,
/// a shift assignment, chores), a per-table row digest is taken, our migration is applied, and the digest is taken again: every
/// pre-existing table is byte-identical (the migration history gains exactly its own row), and the new table is empty - the pool state is
/// derived from the assignment history and is never back-filled. The digest is the idea of <c>tests/e2e/notes-excel/db.py</c>'s
/// <c>table_digests</c>: one hash per row of <c>SELECT rowid, *</c>, compared by rowid.
/// </summary>
[Collection(PreP008DatabaseTemplate.CollectionName)]
public sealed class UserOnDutyPoolUpgradeDataTests : IDisposable
{
    private const string MigrationSuffix = "_AddUserOnDutyPool";
    private const string HistoryTable = "__EFMigrationsHistory";

    private readonly string _dir;
    private readonly string _dbPath;
    private readonly string _cs;

    public UserOnDutyPoolUpgradeDataTests(PreP008DatabaseTemplate template)
    {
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
    public async Task Upgrading_LeavesEveryExistingTableByteIdentical_AndTheHistoryGainsExactlyOneRow()
    {
        var migrationId = await MigrateToTheOneBeforeOursAsync();
        await SeedRealisticRowsAsync();
        var before = await DigestAsync();

        // sanity: the check is not vacuous - the tables this release must never disturb really hold rows
        foreach (var table in new[] { "Users", "Companies", "OnDuties", "JusticeTargets", "ShiftAssignments", "Chores" })
            before[table].Should().NotBeEmpty($"{table} was seeded before the upgrade");
        before["OnDuties"].Should().HaveCount(3);

        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
            ctx.GetService<IMigrator>().Migrate(migrationId);
        var after = await DigestAsync();

        foreach (var (table, rows) in before.Where(t => t.Key != HistoryTable))
        {
            after.Should().ContainKey(table);
            after[table].Should().Equal(rows, $"{table} must be byte-identical after the upgrade");
        }

        after[HistoryTable].Keys.Except(before[HistoryTable].Keys).Should().HaveCount(1, "only our own history row is added");
        after[HistoryTable].Should().Contain(before[HistoryTable], "no existing history row changed");
        after.Keys.Except(before.Keys).Should().BeEquivalentTo("UserOnDutyPools");
    }

    [Fact]
    public async Task TheNewTable_IsEmptyAfterTheUpgrade_BecauseThePoolIsDerivedAndNeverBackfilled()
    {
        var migrationId = await MigrateToTheOneBeforeOursAsync();
        await SeedRealisticRowsAsync();

        await using (var ctx = PreP008DatabaseTemplate.Context(_cs))
            ctx.GetService<IMigrator>().Migrate(migrationId);

        await using var read = PreP008DatabaseTemplate.Context(_cs);
        (await read.OnDuties.CountAsync()).Should().Be(3, "the on-duty history is still there to derive the pool from");
        (await read.UserOnDutyPools.CountAsync()).Should().Be(0, "no pool row is invented for anyone");
    }

    // ------------------------------------------------------------------------------------------------------------

    private async Task<string> MigrateToTheOneBeforeOursAsync()
    {
        await using var ctx = PreP008DatabaseTemplate.Context(_cs);
        var all = ctx.Database.GetMigrations().ToList();
        var migrationId = all.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        ctx.GetService<IMigrator>().Migrate(all[all.IndexOf(migrationId) - 1]);
        return migrationId;
    }

    /// <summary>Realistic rows in the older tables only; the model's newer DbSet is simply never touched.</summary>
    private async Task SeedRealisticRowsAsync()
    {
        await using var ctx = PreP008DatabaseTemplate.OlderSchemaContext(_cs);
        var project = new Project { Name = "P", DisplayName = "P" };
        ctx.Projects.Add(project);
        await ctx.SaveChangesAsync();
        var area = new Area { ProjectId = project.Id, Name = "A", DisplayName = "A" };
        ctx.Areas.Add(area);
        await ctx.SaveChangesAsync();
        var molecule = new Molecule { AreaId = area.Id, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce };
        ctx.Molecules.Add(molecule);
        await ctx.SaveChangesAsync();
        var desk = new Company { MoleculeId = molecule.Id, Name = "Desk One", Slug = "desk-one", DisplayName = "Desk One" };
        ctx.Companies.Add(desk);
        await ctx.SaveChangesAsync();

        var dana = new AppUser { CompanyId = desk.Id, Email = "dana@test.local", DisplayName = "Dana", Rank = MilitaryRank.Turai };
        var avi = new AppUser { CompanyId = desk.Id, Email = "avi@test.local", DisplayName = "Avi", Rank = MilitaryRank.Turai };
        ctx.Users.AddRange(dana, avi);
        await ctx.SaveChangesAsync();

        var shiftType = new ShiftType
        {
            Key = "UP_MORNING", Scope = ShiftScope.Company, CompanyId = desk.Id, NameEn = "Morning", NameHe = "בוקר",
            Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0),
        };
        ctx.ShiftTypes.Add(shiftType);
        await ctx.SaveChangesAsync();
        var instance = new ShiftInstance { CompanyId = desk.Id, ShiftTypeId = shiftType.Id, WorkDate = new DateOnly(2026, 12, 10), Name = "i", StaffingRequired = 2 };
        ctx.ShiftInstances.Add(instance);
        await ctx.SaveChangesAsync();
        ctx.ShiftAssignments.Add(new ShiftAssignment { CompanyId = desk.Id, ShiftInstanceId = instance.Id, UserId = dana.Id });

        var created = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);
        ctx.OnDuties.AddRange(
            new OnDuty { UserId = dana.Id, Date = new DateOnly(2026, 12, 10), Type = OnDutyType.Hakam, CreatedBy = avi.Id, CreatedAt = created },
            new OnDuty { UserId = avi.Id, Date = new DateOnly(2026, 12, 12), Type = OnDutyType.Lead, CreatedBy = dana.Id, CreatedAt = created },
            new OnDuty
            {
                UserId = dana.Id, Date = new DateOnly(2026, 12, 14), Type = OnDutyType.Hakam, CreatedBy = avi.Id, CreatedAt = created,
                CanceledAt = created.AddDays(1), CanceledBy = avi.Id,
            });

        ctx.Chores.AddRange(
            new Chore { CompanyId = desk.Id, MoleculeId = molecule.Id, UserId = dana.Id, Date = new DateOnly(2026, 12, 11), Title = "Kitchen", WeightMinutes = 480, CreatedBy = avi.Id, CreatedAt = created },
            new Chore { CompanyId = desk.Id, MoleculeId = molecule.Id, UserId = avi.Id, Date = new DateOnly(2026, 12, 13), Title = "Gate", WeightMinutes = 240, CreatedBy = dana.Id, CreatedAt = created });

        // the seeded global targets (3 chores / 2 duties per user per month) already exist; an admin override sits beside them
        ctx.JusticeTargets.Add(new JusticeTarget
        {
            WorkType = JusticeWorkType.Chore, ScopeKind = JusticeScope.Molecule, ScopeId = molecule.Id, ExpectedCount = 5m,
            PeriodKind = PeriodKind.PerMonth, Note = "override", CreatedByUserId = dana.Id, UpdatedAt = created,
        });
        await ctx.SaveChangesAsync();
    }

    /// <summary>table -> (rowid -> SHA-256 of every column of the row, type-tagged), for every table including the internal sequence table.</summary>
    private async Task<Dictionary<string, Dictionary<long, string>>> DigestAsync()
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync();

        var tables = new List<string>();
        await using (var list = conn.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        }

        var result = new Dictionary<string, Dictionary<long, string>>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            var rows = new Dictionary<long, string>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT rowid, * FROM \"{table}\" ORDER BY rowid";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var text = new StringBuilder();
                for (var i = 1; i < reader.FieldCount; i++)
                {
                    text.Append(reader.GetName(i)).Append('=');
                    var value = reader.GetValue(i);
                    text.Append(value switch
                    {
                        DBNull => "null",
                        byte[] bytes => "blob:" + Convert.ToHexString(bytes),
                        long l => "int:" + l.ToString(CultureInfo.InvariantCulture),
                        double d => "real:" + d.ToString("R", CultureInfo.InvariantCulture),
                        _ => "text:" + Convert.ToString(value, CultureInfo.InvariantCulture),
                    }).Append('|');
                }
                rows[reader.GetInt64(0)] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
            }
            result[table] = rows;
        }
        return result;
    }
}
