using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The desks Justice counts (plan §4.1): headquarters and the four seeded e2e test desks (by exact slug) are never
/// part of a molecule or an area; everything else is, composed in SQL. Real SQLite, never the in-memory provider.
/// Layout: area 1 = molecules 1 + 2; area 2 = molecule 3.
/// </summary>
public class JusticeScopeRulesTests : IDisposable
{
    private static readonly int[] OneAndThree = { 1, 3 };

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public JusticeScopeRulesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "A1", DisplayName = "A1" });
        _db.Areas.Add(new Area { Id = 2, ProjectId = 0, Name = "A2", DisplayName = "A2" });
        _db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1" });
        _db.Molecules.Add(new Molecule { Id = 2, AreaId = 1, Name = "M2", DisplayName = "M2" });
        _db.Molecules.Add(new Molecule { Id = 3, AreaId = 2, Name = "M3", DisplayName = "M3" });
        _db.Companies.Add(Desk(10, 1, "Ordinary", slug: "ordinary-desk"));
        _db.Companies.Add(Desk(11, 1, "No slug", slug: null));
        _db.Companies.Add(Desk(20, 2, "Other molecule"));
        _db.Companies.Add(Desk(30, 3, "Other area"));
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private static Company Desk(int id, int moleculeId, string name, string? slug = null, bool hq = false)
        => new() { Id = id, MoleculeId = moleculeId, Name = name, DisplayName = name, Slug = slug, IsHeadquarters = hq };

    private static List<int> Ids(IQueryable<Company> q) => q.OrderBy(c => c.Id).Select(c => c.Id).ToList();

    [Fact]
    public void CountedDesks_ExcludesHeadquarters()
    {
        _db.Companies.Add(Desk(99, 1, "HQ", slug: "hq-1", hq: true));
        _db.SaveChanges();

        var ids = Ids(JusticeScopeRules.CountedDesks(_db.Companies));

        ids.Should().NotContain(99);
        ids.Should().Contain(10).And.Contain(11).And.Contain(20).And.Contain(30);
    }

    [Theory]
    [InlineData(TestDataSeed.TestCompanies.EmptyCalendarCompanySlug)]
    [InlineData(TestDataSeed.TestCompanies.FullCalendarCompanySlug)]
    [InlineData(TestDataSeed.TestCompanies.MultiCompanyASlug)]
    [InlineData(TestDataSeed.TestCompanies.MultiCompanyBSlug)]
    public void CountedDesks_ExcludesEachSeededTestSlug(string slug)
    {
        JusticeScopeRules.TestDeskSlugs.Should().Contain(slug);     // exposed read-only
        _db.Companies.Add(Desk(98, 1, "Seeded test desk", slug: slug));
        _db.SaveChanges();

        Ids(JusticeScopeRules.CountedDesks(_db.Companies)).Should().NotContain(98);
        Ids(JusticeScopeRules.DesksOfMolecule(_db.Companies, 1)).Should().NotContain(98);
    }

    [Fact]
    public void CountedDesks_KeepsADeskWithNoSlug_AndOneWithAnOrdinarySlug()
    {
        // A null slug must not be swallowed by the NOT IN (SQL three-valued logic); a lookalike slug is not a test desk.
        _db.Companies.Add(Desk(97, 1, "Lookalike", slug: TestDataSeed.TestCompanies.FullCalendarCompanySlug + "-x"));
        _db.SaveChanges();

        var ids = Ids(JusticeScopeRules.CountedDesks(_db.Companies));

        ids.Should().Contain(10).And.Contain(11).And.Contain(97);
    }

    [Fact]
    public void DesksOfMolecule_AndDesksOfMolecules_LeaveOtherMoleculesOut()
    {
        Ids(JusticeScopeRules.DesksOfMolecule(_db.Companies, 1)).Should().Equal(10, 11);
        Ids(JusticeScopeRules.DesksOfMolecule(_db.Companies, 2)).Should().Equal(20);
        Ids(JusticeScopeRules.DesksOfMolecule(_db.Companies, 404)).Should().BeEmpty();
        Ids(JusticeScopeRules.DesksOfMolecules(_db.Companies, OneAndThree)).Should().Equal(10, 11, 30);
        Ids(JusticeScopeRules.DesksOfMolecules(_db.Companies, Array.Empty<int>())).Should().BeEmpty();
    }

    [Fact]
    public void DesksOfArea_LeavesOtherAreasOut()
    {
        Ids(JusticeScopeRules.DesksOfArea(_db.Companies, _db.Molecules, 1)).Should().Equal(10, 11, 20);
        Ids(JusticeScopeRules.DesksOfArea(_db.Companies, _db.Molecules, 2)).Should().Equal(30);
        Ids(JusticeScopeRules.DesksOfArea(_db.Companies, _db.Molecules, 404)).Should().BeEmpty();
    }
}
