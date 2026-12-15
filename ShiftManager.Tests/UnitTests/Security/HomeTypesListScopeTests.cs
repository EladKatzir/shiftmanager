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
using ShiftManager.Pages.Admin.HomeTypes;
using ShiftManager.Resources;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// D3 (PT-36 follow-up): the GET of /Admin/HomeTypes listed every active molecule and rendered the home types, assigned users, users
/// of the molecule and regeneration banners of ANY <c>?MoleculeId=</c>. It now shows only molecules inside the caller's
/// <c>ManageHomeTypes</c> scope (the rule the POST guards use); a requested molecule outside it is ignored, as if none was asked for.
/// An Owner holds the grant at project scope, so every ACTIVE molecule of the project stays listed. Real SQLite, real HomeTypeService.
/// </summary>
public sealed class HomeTypesListScopeTests : IDisposable
{
    private const int Caller = 100;
    private const string GrantKey = "ManageHomeTypes";

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<ICompanyContext> _companyContext = new();
    private readonly int _hm1, _hm2, _u1, _u2, _u3;

    public HomeTypesListScopeTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        _db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        _db.Molecules.AddRange(
            new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = 2, AreaId = 1, Name = "M2", DisplayName = "M2" });
        _db.Companies.AddRange(
            new Company { Id = 11, Name = "D11", DisplayName = "D11", MoleculeId = 1 },
            new Company { Id = 21, Name = "D21", DisplayName = "D21", MoleculeId = 2 });
        var hm1 = new HomeType { CompanyId = 11, MoleculeId = 1, Name = "hm1", CreatedBy = Caller };
        var hm2 = new HomeType { CompanyId = 21, MoleculeId = 2, Name = "hm2", CreatedBy = Caller };
        _db.HomeTypes.AddRange(hm1, hm2);
        var u1 = new AppUser { CompanyId = 11, Email = "u1@example.test", DisplayName = "U1" };
        var u2 = new AppUser { CompanyId = 21, Email = "u2@example.test", DisplayName = "U2" };
        var u3 = new AppUser { CompanyId = 11, Email = "u3@example.test", DisplayName = "U3" };
        _db.Users.AddRange(u1, u2, u3);
        _db.SaveChanges();
        u1.HomeTypeId = hm1.Id;
        u2.HomeTypeId = hm2.Id;
        _db.SaveChanges();
        _hm1 = hm1.Id; _hm2 = hm2.Id; _u1 = u1.Id; _u2 = u2.Id; _u3 = u3.Id;

        _companyContext.Setup(c => c.CompanyId).Returns(11);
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

        var model = new IndexModel(_db, new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance), _companyContext.Object,
            NullLogger<IndexModel>.Instance, loc.Object, _grants.Object);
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

    private void AssertOnlyMolecule1(IndexModel model)
    {
        model.MoleculeId.Should().Be(1);
        model.AvailableMolecules.Select(m => m.Id).Should().BeEquivalentTo(new[] { 1 });
        model.HomeTypes.Select(h => h.Id).Should().BeEquivalentTo(new[] { _hm1 });
        model.AssignedUsersPerHomeType.Keys.Should().BeEquivalentTo(new[] { _hm1 });
        model.AssignedUsersPerHomeType.Values.SelectMany(v => v).Select(u => u.UserId).Should().BeEquivalentTo(new[] { _u1 });
        model.AvailableUsersInMolecule.Select(u => u.UserId).Should().BeEquivalentTo(new[] { _u1, _u3 }, "the users of molecule 2 are not listed");
        model.Banners.Select(b => b.Id).Should().BeEquivalentTo(new[] { _hm1 });
    }

    [Fact]
    public async Task AMoleculeAdmin_SeesOnlyHisMolecule()
    {
        Scope(1);
        var model = BuildModel();

        await model.OnGetAsync();

        AssertOnlyMolecule1(model);
    }

    [Fact]
    public async Task AMoleculeAdmin_AskingForAnotherMolecule_GetsHisOwn_AndNothingOfTheOther()
    {
        Scope(1);
        var model = BuildModel();
        model.MoleculeId = 2;

        await model.OnGetAsync();

        AssertOnlyMolecule1(model);
    }

    [Fact]
    public async Task AnOwner_WithTheGrantOnEveryActiveMolecule_CanOpenAnyOfThem()
    {
        Scope(1, 2);
        var model = BuildModel();
        model.MoleculeId = 2;

        await model.OnGetAsync();

        model.MoleculeId.Should().Be(2);
        model.AvailableMolecules.Select(m => m.Id).Should().BeEquivalentTo(new[] { 1, 2 });
        model.HomeTypes.Select(h => h.Id).Should().BeEquivalentTo(new[] { _hm2 });
        model.AvailableUsersInMolecule.Select(u => u.UserId).Should().BeEquivalentTo(new[] { _u2 });
        model.Banners.Select(b => b.Id).Should().BeEquivalentTo(new[] { _hm2 });
    }

    [Fact]
    public async Task TheDefaultIsTheCallersOwnMolecule_WhenItIsInScope()
    {
        Scope(1, 2);
        _companyContext.Setup(c => c.CompanyId).Returns(21);
        var model = BuildModel();

        await model.OnGetAsync();

        model.MoleculeId.Should().Be(2);
        model.HomeTypes.Select(h => h.Id).Should().BeEquivalentTo(new[] { _hm2 });
    }

    [Fact]
    public async Task TheDefaultIsTheFirstMoleculeInScope_WhenTheCallersOwnMoleculeIsNot()
    {
        Scope(2); // the caller's desk (11) is in molecule 1, which his grant does not cover
        var model = BuildModel();

        await model.OnGetAsync();

        model.MoleculeId.Should().Be(2);
        model.AvailableMolecules.Select(m => m.Id).Should().BeEquivalentTo(new[] { 2 });
        model.HomeTypes.Select(h => h.Id).Should().BeEquivalentTo(new[] { _hm2 }, "nothing of molecule 1 is shown");
        model.AvailableUsersInMolecule.Select(u => u.UserId).Should().BeEquivalentTo(new[] { _u2 });
    }

    [Fact]
    public async Task ACallerWithNoScope_SeesNothing_EvenWhenAMoleculeIsRequested()
    {
        Scope();
        var model = BuildModel();
        model.MoleculeId = 1;

        await model.OnGetAsync();

        model.MoleculeId.Should().BeNull();
        model.AvailableMolecules.Should().BeEmpty();
        model.HomeTypes.Should().BeEmpty();
        model.AssignedUsersPerHomeType.Should().BeEmpty();
        model.AvailableUsersInMolecule.Should().BeEmpty();
        model.Banners.Should().BeEmpty();
    }

    [Fact]
    public async Task ACallerWithoutAUserIdClaim_SeesNothing()
    {
        Scope(1, 2);
        var model = BuildModel(callerClaim: null);

        await model.OnGetAsync();

        model.MoleculeId.Should().BeNull();
        model.AvailableMolecules.Should().BeEmpty();
        model.HomeTypes.Should().BeEmpty();
    }
}
