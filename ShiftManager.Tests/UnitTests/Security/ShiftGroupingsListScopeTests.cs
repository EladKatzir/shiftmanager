using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Admin.Organization.ShiftGroupings;
using ShiftManager.Resources;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// D3 (PT-36 follow-up): the GET of the ShiftGroupings page listed every molecule's groupings, every molecule, every desk and every
/// job type. It now lists only what the caller's <c>ManageShiftGroupings</c> scope covers (the rule the POST guards use): groupings of
/// those molecules, those molecules, the desks inside them, and the job types of their areas (or of those molecules). An Owner holds
/// the grant at project scope, so every ACTIVE molecule of the project stays listed. Real SQLite.
/// </summary>
public sealed class ShiftGroupingsListScopeTests : IDisposable
{
    private const int Caller = 100;
    private const string GrantKey = "ManageShiftGroupings";

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly List<JobType> _jobTypes;
    private readonly int _g1, _g2, _g3;

    public ShiftGroupingsListScopeTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        var area1 = new Area { Id = 1, ProjectId = 1, Name = "A1", DisplayName = "A1" };
        var area2 = new Area { Id = 2, ProjectId = 1, Name = "A2", DisplayName = "A2" };
        _db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        _db.Areas.AddRange(area1, area2);
        _db.Molecules.AddRange(
            new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = 2, AreaId = 2, Name = "M2", DisplayName = "M2" },
            new Molecule { Id = 3, AreaId = 1, Name = "M3", DisplayName = "M3", IsActive = false });
        _db.Companies.AddRange(
            new Company { Id = 11, Name = "D11", DisplayName = "D11", MoleculeId = 1 },
            new Company { Id = 21, Name = "D21", DisplayName = "D21", MoleculeId = 2 },
            new Company { Id = 31, Name = "D31", DisplayName = "D31", MoleculeId = 3 },
            new Company { Id = 41, Name = "D41", DisplayName = "D41", MoleculeId = null });
        var g1 = new ShiftGrouping { MoleculeId = 1, Name = "g1", DisplayName = "G1" };
        var g2 = new ShiftGrouping { MoleculeId = 2, Name = "g2", DisplayName = "G2" };
        var g3 = new ShiftGrouping { MoleculeId = 3, Name = "g3", DisplayName = "G3" };
        _db.ShiftGroupings.AddRange(g1, g2, g3);
        _db.SaveChanges();
        _g1 = g1.Id; _g2 = g2.Id; _g3 = g3.Id;

        _jobTypes = new List<JobType>
        {
            new() { Id = 1, AreaId = 1, Name = "JT-A", DisplayName = "JT-A", Area = area1 },                  // area 1, every molecule of it
            new() { Id = 2, AreaId = 2, Name = "JT-B", DisplayName = "JT-B", Area = area2 },                  // area 2
            new() { Id = 3, AreaId = 1, MoleculeId = 3, Name = "JT-C", DisplayName = "JT-C", Area = area1 }   // area 1, but only molecule 3
        };
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private IndexModel BuildModel(string? callerClaim = "100")
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetAllJobTypesAsync()).ReturnsAsync(_jobTypes);

        var model = new IndexModel(loc.Object, _db, new ShiftGroupingService(_db), NullLogger<IndexModel>.Instance,
            jobTypes.Object, Mock.Of<IAuditLogService>(), _grants.Object);
        var identity = callerClaim == null
            ? new ClaimsIdentity("test")
            : new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, callerClaim) }, "test");
        var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        return model;
    }

    private void Scope(params int[] moleculeIds) =>
        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(moleculeIds.ToList());

    [Fact]
    public async Task AMoleculeAdmin_SeesOnlyHisMoleculesGroupings_Molecules_Desks_AndJobTypes()
    {
        Scope(1);
        var model = BuildModel();

        await model.OnGetAsync();

        model.ShiftGroupings.Select(g => g.Id).Should().BeEquivalentTo(new[] { _g1 }, "the groupings of molecules 2 and 3 are not his to see");
        model.AvailableMolecules.Select(m => m.Id).Should().BeEquivalentTo(new[] { 1 });
        model.AvailableCompanies.Select(c => c.Id).Should().BeEquivalentTo(new[] { 11 }, "the desks of other molecules, and of no molecule, are not listed");
        model.AvailableJobTypes.Select(j => j.Id).Should().BeEquivalentTo(new[] { 1 }, "area 1's general job type; not area 2's, not the one that belongs to molecule 3");
    }

    [Fact]
    public async Task AnOwner_WithTheGrantOnEveryActiveMolecule_KeepsEverythingActive()
    {
        Scope(1, 2); // project scope resolves to the project's ACTIVE molecules; molecule 3 is inactive
        var model = BuildModel();

        await model.OnGetAsync();

        model.ShiftGroupings.Select(g => g.Id).Should().BeEquivalentTo(new[] { _g1, _g2 });
        model.AvailableMolecules.Select(m => m.Id).Should().BeEquivalentTo(new[] { 1, 2 });
        model.AvailableCompanies.Select(c => c.Id).Should().BeEquivalentTo(new[] { 11, 21 });
        model.AvailableJobTypes.Select(j => j.Id).Should().BeEquivalentTo(new[] { 1, 2 });
    }

    [Fact]
    public async Task ACallerWithNoScope_SeesNothing()
    {
        Scope();
        var model = BuildModel();

        await model.OnGetAsync();

        model.ShiftGroupings.Should().BeEmpty();
        model.AvailableMolecules.Should().BeEmpty();
        model.AvailableCompanies.Should().BeEmpty();
        model.AvailableJobTypes.Should().BeEmpty();
    }

    [Fact]
    public async Task ACallerWithoutAUserIdClaim_SeesNothing()
    {
        Scope(1, 2);
        var model = BuildModel(callerClaim: null);

        await model.OnGetAsync();

        model.ShiftGroupings.Should().BeEmpty();
        model.AvailableMolecules.Should().BeEmpty();
        model.AvailableCompanies.Should().BeEmpty();
        model.AvailableJobTypes.Should().BeEmpty();
    }
}
