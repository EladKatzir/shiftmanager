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
/// D3 fix round 1, M-1: after D3 the edit form lists only the desks and job types the caller's scope covers, but
/// <c>ShiftGroupingService.UpdateGroupingAsync</c> replaces the grouping's links with the posted ids, so saving a grouping silently
/// deleted every existing link the form could not show. The page now (a) keeps only posted ids that belong to the grouping's molecule
/// (desks) or to its molecule / area (job types), or that were already linked, and (b) re-adds existing links the caller's lists hide.
/// A link the caller could see and unchecked is still removed. Real SQLite.
/// </summary>
public sealed class ShiftGroupingsLinkShapingTests : IDisposable
{
    private const int Caller = 100;
    private const string GrantKey = "ManageShiftGroupings";

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private int _g1;

    public ShiftGroupingsLinkShapingTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        _db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        _db.Areas.AddRange(
            new Area { Id = 1, ProjectId = 1, Name = "A1", DisplayName = "A1" },
            new Area { Id = 2, ProjectId = 1, Name = "A2", DisplayName = "A2" });
        _db.Molecules.AddRange(
            new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = 2, AreaId = 2, Name = "M2", DisplayName = "M2" },
            new Molecule { Id = 3, AreaId = 1, Name = "M3", DisplayName = "M3", IsActive = false });
        _db.Companies.AddRange(
            new Company { Id = 11, Name = "D11", DisplayName = "D11", MoleculeId = 1 },
            new Company { Id = 12, Name = "D12", DisplayName = "D12", MoleculeId = 1 },
            new Company { Id = 21, Name = "D21", DisplayName = "D21", MoleculeId = 2 },
            new Company { Id = 31, Name = "D31", DisplayName = "D31", MoleculeId = 3 },
            new Company { Id = 41, Name = "D41", DisplayName = "D41", MoleculeId = null });
        _db.JobTypes.AddRange(
            new JobType { Id = 1, AreaId = 1, Name = "JT1", DisplayName = "JT1" },                         // area 1, every molecule of it
            new JobType { Id = 2, AreaId = 2, Name = "JT2", DisplayName = "JT2" },                         // area 2
            new JobType { Id = 3, AreaId = 1, MoleculeId = 3, Name = "JT3", DisplayName = "JT3" },         // area 1, but molecule 3 only
            new JobType { Id = 4, AreaId = 1, Name = "JT4", DisplayName = "JT4", IsActive = false });      // area 1, deactivated
        var g1 = new ShiftGrouping { MoleculeId = 1, Name = "g1", DisplayName = "G1" };
        _db.ShiftGroupings.Add(g1);
        _db.SaveChanges();
        _g1 = g1.Id;

        // The grouping of molecule 1 links: desks 11, 12 (molecule 1), 21 (molecule 2), 41 (no molecule), 31 (inactive molecule 3);
        // job types 1 (its area), 2 (another area), 4 (deactivated).
        foreach (var companyId in new[] { 11, 12, 21, 31, 41 })
            _db.ShiftGroupingCompanies.Add(new ShiftGroupingCompany { ShiftGroupingId = g1.Id, CompanyId = companyId });
        foreach (var jobTypeId in new[] { 1, 2, 4 })
            _db.ShiftGroupingJobTypes.Add(new ShiftGroupingJobType { ShiftGroupingId = g1.Id, JobTypeId = jobTypeId });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private void Scope(params int[] moleculeIds) =>
        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(moleculeIds.ToList());

    private IndexModel BuildModel()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));

        var model = new IndexModel(loc.Object, _db, new ShiftGroupingService(_db), NullLogger<IndexModel>.Instance,
            Mock.Of<IJobTypeService>(), Mock.Of<IAuditLogService>(), _grants.Object);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "100") }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task<(List<int> Companies, List<int> JobTypes)> LinksAsync(int groupingId)
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        var companies = await db.ShiftGroupingCompanies.IgnoreQueryFilters().Where(l => l.ShiftGroupingId == groupingId).Select(l => l.CompanyId).ToListAsync();
        var jobTypes = await db.ShiftGroupingJobTypes.IgnoreQueryFilters().Where(l => l.ShiftGroupingId == groupingId).Select(l => l.JobTypeId).ToListAsync();
        return (companies, jobTypes);
    }

    private async Task EditAsync(IndexModel model, int[] companies, int[] jobTypes)
    {
        model.EditId = _g1;
        model.EditName = "g1";
        model.EditDisplayName = "G1";
        model.EditCompanyIds = companies.ToList();
        model.EditJobTypeIds = jobTypes.ToList();
        await model.OnPostEditAsync();
    }

    // --- Edit: links the caller's lists hide are kept -----------------------------------------------------

    [Fact]
    public async Task AMoleculeAdmin_SavingWhatTheFormShowed_KeepsTheLinksThatTheFormCouldNotShow()
    {
        Scope(1); // lists: desks 11, 12; job types 1 (area 1). Hidden: desks 21, 31, 41; job types 2 (area 2) and 4 (deactivated).
        await EditAsync(BuildModel(), companies: new[] { 11, 12 }, jobTypes: new[] { 1 });

        var links = await LinksAsync(_g1);
        links.Companies.Should().BeEquivalentTo(new[] { 11, 12, 21, 31, 41 }, "the links to desks of other molecules, of no molecule and of an inactive molecule were not on his form and are not his to remove");
        links.JobTypes.Should().BeEquivalentTo(new[] { 1, 2, 4 }, "the links to a job type of another area and to a deactivated one were not on his form");
    }

    [Fact]
    public async Task AnOwner_SavingWhatTheFormShowed_KeepsTheLinksToDesksWithoutAnActiveMolecule()
    {
        Scope(1, 2); // lists: desks 11, 12, 21; job types 1, 2. Hidden: desks 31 (inactive molecule), 41 (no molecule); job type 4 (deactivated).
        await EditAsync(BuildModel(), companies: new[] { 11, 12, 21 }, jobTypes: new[] { 1, 2 });

        var links = await LinksAsync(_g1);
        links.Companies.Should().BeEquivalentTo(new[] { 11, 12, 21, 31, 41 });
        links.JobTypes.Should().BeEquivalentTo(new[] { 1, 2, 4 });
    }

    // --- Edit: what the caller could see is still his to change ---------------------------------------------

    [Fact]
    public async Task AVisibleLink_TheUserUnchecked_IsStillRemoved()
    {
        Scope(1);
        await EditAsync(BuildModel(), companies: new[] { 11 }, jobTypes: Array.Empty<int>());

        var links = await LinksAsync(_g1);
        links.Companies.Should().BeEquivalentTo(new[] { 11, 21, 31, 41 }, "desk 12 was on his form and he unchecked it; the hidden desks stay");
        links.JobTypes.Should().BeEquivalentTo(new[] { 2, 4 }, "job type 1 was on his form and he unchecked it; the hidden ones stay");
    }

    [Fact]
    public async Task AnExistingLinkToAnotherMolecule_ThatIsVisibleAndLeftChecked_IsKept()
    {
        Scope(1, 2); // desk 21 and job type 2 are listed for this caller and he leaves them checked
        await EditAsync(BuildModel(), companies: new[] { 11, 21 }, jobTypes: new[] { 1, 2 });

        var links = await LinksAsync(_g1);
        links.Companies.Should().Contain(new[] { 11, 21 });
        links.JobTypes.Should().Contain(new[] { 1, 2 });
        links.Companies.Should().NotContain(12, "desk 12 was listed and unchecked");
    }

    // --- Posted ids that do not belong to the grouping are dropped --------------------------------------------

    [Fact]
    public async Task Edit_DropsPostedDesksAndJobTypesThatBelongToAnotherMolecule_AndWereNotLinked()
    {
        // Desk 31 / 41 and job type 3 are not linked yet in this grouping: remove them first, then post them (a crafted request).
        _db.ShiftGroupingCompanies.RemoveRange(_db.ShiftGroupingCompanies.Where(l => l.ShiftGroupingId == _g1 && (l.CompanyId == 31 || l.CompanyId == 41)));
        await _db.SaveChangesAsync();
        Scope(1, 2);

        await EditAsync(BuildModel(), companies: new[] { 11, 12, 21, 31, 41 }, jobTypes: new[] { 1, 2, 3 });

        var links = await LinksAsync(_g1);
        links.Companies.Should().BeEquivalentTo(new[] { 11, 12, 21 }, "31 (another molecule) and 41 (no molecule) were not linked and do not belong to molecule 1; 21 was already linked");
        links.JobTypes.Should().BeEquivalentTo(new[] { 1, 2, 4 }, "job type 3 belongs to molecule 3 and was not linked; 2 was already linked; 4 is hidden and stays");
    }

    [Fact]
    public async Task Create_KeepsOnlyDesksAndJobTypesOfTheMoleculeItIsCreatedIn()
    {
        Scope(1, 2);
        var model = BuildModel();
        model.GroupingName = "fresh";
        model.GroupingDisplayName = "Fresh";
        model.SelectedMoleculeId = 1;
        model.SelectedCompanyIds = new List<int> { 11, 21, 41 };
        model.SelectedJobTypeIds = new List<int> { 1, 2, 3 };

        await model.OnPostCreateAsync();

        var fresh = await _db.ShiftGroupings.IgnoreQueryFilters().SingleAsync(g => g.Name == "fresh");
        var links = await LinksAsync(fresh.Id);
        links.Companies.Should().BeEquivalentTo(new[] { 11 }, "desks of other molecules and a desk of no molecule are not linkable");
        links.JobTypes.Should().BeEquivalentTo(new[] { 1 }, "job type 1 is area 1's general one (molecule 1 is in area 1); 2 is another area's, 3 belongs to molecule 3");
    }
}
