using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The job types a molecule offers (plan 4.7 Shifts step 8 and 7.7 B3). No JobTypeService test existed, so the predicate is
/// pinned here BEFORE it is extracted into <c>JobTypeService.JobTypesOfMolecule</c> (a behaviour-preserving refactor): the
/// first six facts read through the public <c>GetJobTypesForMoleculeAsync</c> and were green on the pre-refactor code; the
/// seventh pins the extracted predicate against that method. Real SQLite, never the in-memory provider.
/// Layout: area 1 = molecules 1 (Workforce), 2 (Tech), 3 (Helper), 4 (System); area 2 = molecule 5.
/// </summary>
public class JobTypesOfMoleculeTests : IDisposable
{
    private static readonly int[] Only2 = [2];
    private static readonly int[] Ids1And2 = [1, 2];
    private static readonly int[] Ids1And3 = [1, 3];

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly JobTypeService _service;

    public JobTypesOfMoleculeTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "A1", DisplayName = "A1" });
        _db.Areas.Add(new Area { Id = 2, ProjectId = 0, Name = "A2", DisplayName = "A2" });
        _db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "Work", DisplayName = "Work", Type = MoleculeType.Workforce });
        _db.Molecules.Add(new Molecule { Id = 2, AreaId = 1, Name = "Tech", DisplayName = "Tech", Type = MoleculeType.Tech });
        _db.Molecules.Add(new Molecule { Id = 3, AreaId = 1, Name = "Help", DisplayName = "Help", Type = MoleculeType.Helper });
        _db.Molecules.Add(new Molecule { Id = 4, AreaId = 1, Name = "Sys", DisplayName = "Sys", Type = MoleculeType.System });
        _db.Molecules.Add(new Molecule { Id = 5, AreaId = 2, Name = "Far", DisplayName = "Far", Type = MoleculeType.Workforce });
        _db.SaveChanges();

        _service = new JobTypeService(_db, Mock.Of<IHierarchyService>(), Mock.Of<ILogger<JobTypeService>>(),
            Mock.Of<IStringLocalizer<SharedResources>>());
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    private void AddJobType(int id, string name, int areaId = 1, int? moleculeId = null, int sortOrder = 0,
        bool active = true, bool workforceOnly = false)
    {
        _db.JobTypes.Add(new JobType
        {
            Id = id, AreaId = areaId, MoleculeId = moleculeId, Name = name, DisplayName = name,
            SortOrder = sortOrder, IsActive = active, IsWorkforceOnly = workforceOnly
        });
        _db.SaveChanges();
    }

    private async Task<List<int>> IdsAsync(int moleculeId)
        => (await _service.GetJobTypesForMoleculeAsync(moleculeId)).Select(j => j.Id).ToList();

    [Fact]
    public async Task OnlyActiveJobTypes_AreOffered()
    {
        AddJobType(1, "Active");
        AddJobType(2, "Retired", active: false);

        (await IdsAsync(1)).Should().Equal(1);
    }

    [Fact]
    public async Task OnlyJobTypesOfTheMoleculesOwnArea_AreOffered_AndAnUnknownMoleculeOffersNone()
    {
        AddJobType(1, "Same area");
        AddJobType(2, "Other area", areaId: 2);

        (await IdsAsync(1)).Should().Equal(1);
        (await IdsAsync(5)).Should().BeEquivalentTo(Only2, "molecule 5 belongs to area 2");
        (await IdsAsync(999)).Should().BeEmpty("a molecule that does not exist offers nothing, without throwing");
    }

    [Fact]
    public async Task AJobTypeOfNoMolecule_OrOfThisMolecule_IsOffered_ButNotOneOfAnotherMolecule()
    {
        AddJobType(1, "Area wide", moleculeId: null);
        AddJobType(2, "This molecule", moleculeId: 1);
        AddJobType(3, "Another molecule", moleculeId: 3);

        (await IdsAsync(1)).Should().BeEquivalentTo(Ids1And2);
        (await IdsAsync(3)).Should().BeEquivalentTo(Ids1And3);
    }

    [Fact]
    public async Task WorkforceOnlyJobTypes_AreOfferedOnWorkforceAndHelperMolecules()
    {
        AddJobType(1, "Everyone");
        AddJobType(2, "Workforce only", workforceOnly: true);

        (await IdsAsync(1)).Should().BeEquivalentTo(Ids1And2, "a Workforce molecule sees workforce-only types");
        (await IdsAsync(3)).Should().BeEquivalentTo(Ids1And2, "a Helper molecule is workforce too");
    }

    [Fact]
    public async Task WorkforceOnlyJobTypes_AreHiddenOnTechAndSystemMolecules()
    {
        AddJobType(1, "Everyone");
        AddJobType(2, "Workforce only", workforceOnly: true);

        (await IdsAsync(2)).Should().Equal(1);
        (await IdsAsync(4)).Should().Equal(1);
    }

    [Fact]
    public async Task JobTypes_AreOrderedBySortOrder_ThenByName()
    {
        AddJobType(1, "Zeta", sortOrder: 1);
        AddJobType(2, "Beta", sortOrder: 2);
        AddJobType(3, "Alpha", sortOrder: 2);
        AddJobType(4, "First", sortOrder: 0);

        (await IdsAsync(1)).Should().Equal(4, 1, 3, 2);
    }

    [Fact]
    public async Task TheExtractedPredicate_GivesTheSameJobTypes_AsGetJobTypesForMoleculeAsync()
    {
        AddJobType(1, "Area wide", sortOrder: 2);
        AddJobType(2, "This molecule", moleculeId: 1, sortOrder: 1);
        AddJobType(3, "Workforce only", workforceOnly: true, sortOrder: 3);
        AddJobType(4, "Retired", active: false);
        AddJobType(5, "Other area", areaId: 2);
        AddJobType(6, "Helper molecule", moleculeId: 3, sortOrder: 0);

        foreach (var moleculeId in new[] { 1, 2, 3, 4, 5 })
        {
            var molecule = await _db.Molecules.AsNoTracking().FirstAsync(m => m.Id == moleculeId);
            var viaPredicate = await JobTypeService.JobTypesOfMolecule(_db.JobTypes.IgnoreQueryFilters(), molecule)
                .OrderBy(jt => jt.SortOrder).ThenBy(jt => jt.Name)
                .Select(jt => jt.Id).ToListAsync();

            viaPredicate.Should().Equal(await IdsAsync(moleculeId), $"molecule {moleculeId}");
        }
    }
}
