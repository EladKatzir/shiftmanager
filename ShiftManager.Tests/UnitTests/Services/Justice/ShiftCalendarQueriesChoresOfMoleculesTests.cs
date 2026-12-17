using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// <c>ShiftCalendarQueries.ChoresOfMolecules</c> (plan 4.7 Chores step 3): the set form of <c>ChoresOfMolecule</c>. A chore
/// belongs to the molecules it is stamped for, or, when it carries no molecule (a legacy chore), to the molecule of its own
/// desk. Real SQLite.
/// </summary>
public class ShiftCalendarQueriesChoresOfMoleculesTests : IDisposable
{
    private static readonly int[] MoleculeIds1And2 = [1, 2];

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public ShiftCalendarQueriesChoresOfMoleculesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "A", DisplayName = "A" });
        _db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1" });
        _db.Molecules.Add(new Molecule { Id = 2, AreaId = 1, Name = "M2", DisplayName = "M2" });
        _db.Molecules.Add(new Molecule { Id = 3, AreaId = 1, Name = "M3", DisplayName = "M3" });
        _db.Companies.Add(new Company { Id = 10, MoleculeId = 1, Name = "D10", DisplayName = "D10" });
        _db.Companies.Add(new Company { Id = 20, MoleculeId = 2, Name = "D20", DisplayName = "D20" });
        _db.Companies.Add(new Company { Id = 30, MoleculeId = 3, Name = "D30", DisplayName = "D30" });
        _db.Companies.Add(new Company { Id = 40, MoleculeId = null, Name = "NoMolecule", DisplayName = "NoMolecule" });

        // 1: stamped M1 · 2: stamped M2 · 3: legacy of desk 10 (M1) · 4: legacy of desk 20 (M2) · 5: legacy of desk 30 (M3)
        // 6: legacy of a desk with no molecule · 7: stamped M3
        _db.Chores.AddRange(Chore(1, 10, 1), Chore(2, 20, 2), Chore(3, 10, null), Chore(4, 20, null), Chore(5, 30, null),
            Chore(6, 40, null), Chore(7, 30, 3));
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private static Chore Chore(int id, int companyId, int? moleculeId)
        => new() { Id = id, CompanyId = companyId, MoleculeId = moleculeId, UserId = 1, Date = new DateOnly(2026, 12, 10), WeightMinutes = 480 };

    private static List<int> Ids(IQueryable<Chore> q) => q.OrderBy(c => c.Id).Select(c => c.Id).ToList();

    [Fact]
    public void ChoresOfMolecules_EqualsTheUnionOfChoresOfMolecule_ForEachId()
    {
        var union = MoleculeIds1And2
            .SelectMany(m => Ids(ShiftCalendarQueries.ChoresOfMolecule(_db.Chores, _db.Companies, m)))
            .Distinct().OrderBy(id => id).ToList();

        var set = Ids(ShiftCalendarQueries.ChoresOfMolecules(_db.Chores, _db.Companies, [1, 2]));

        set.Should().Equal(union);
        set.Should().Equal(1, 2, 3, 4);
        Ids(ShiftCalendarQueries.ChoresOfMolecules(_db.Chores, _db.Companies, [3]))
            .Should().Equal(Ids(ShiftCalendarQueries.ChoresOfMolecule(_db.Chores, _db.Companies, 3)));
    }

    [Fact]
    public void ChoresOfMolecules_GivesNoChores_ForAnEmptyIdSet()
    {
        Ids(ShiftCalendarQueries.ChoresOfMolecules(_db.Chores, _db.Companies, Array.Empty<int>())).Should().BeEmpty();
    }
}
