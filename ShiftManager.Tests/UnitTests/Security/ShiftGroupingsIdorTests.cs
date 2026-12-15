using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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
/// PT-36 (N7 part 1): the ShiftGroupings POST handlers act on ids with IgnoreQueryFilters() and used to check nothing but the page
/// policy, so a molecule admin of molecule 1 could create, rename, toggle and delete the groupings of molecule 2. Each handler now
/// re-checks that the target's molecule is inside the caller's <c>ManageShiftGroupings</c> scope; out of scope = Forbid, nothing changed,
/// no audit entry. Real SQLite, real ShiftGroupingService.
/// </summary>
public sealed class ShiftGroupingsIdorTests : IDisposable
{
    private const int Caller = 100;
    private const int MyMolecule = 1;
    private const int OtherMolecule = 2;
    private const string GrantKey = "ManageShiftGroupings";

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<IAuditLogService> _audit = new();
    private int _mine;
    private int _theirs;

    public ShiftGroupingsIdorTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        _db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        _db.Molecules.AddRange(
            new Molecule { Id = MyMolecule, AreaId = 1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = OtherMolecule, AreaId = 1, Name = "M2", DisplayName = "M2" });
        _db.Companies.AddRange(
            new Company { Id = 11, Name = "D11", DisplayName = "D11", MoleculeId = MyMolecule },
            new Company { Id = 21, Name = "D21", DisplayName = "D21", MoleculeId = OtherMolecule });
        var mine = new ShiftGrouping { MoleculeId = MyMolecule, Name = "mine", DisplayName = "Mine", IsActive = true };
        var theirs = new ShiftGrouping { MoleculeId = OtherMolecule, Name = "theirs", DisplayName = "Theirs", IsActive = true };
        _db.ShiftGroupings.AddRange(mine, theirs);
        _db.SaveChanges();
        _db.ShiftGroupingCompanies.AddRange(
            new ShiftGroupingCompany { ShiftGroupingId = mine.Id, CompanyId = 11 },
            new ShiftGroupingCompany { ShiftGroupingId = theirs.Id, CompanyId = 21 });
        _db.SaveChanges();
        _mine = mine.Id;
        _theirs = theirs.Id;

        // The caller holds ManageShiftGroupings for molecule 1 only (a molecule admin).
        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(new List<int> { MyMolecule });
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
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));

        var model = new IndexModel(loc.Object, _db, new ShiftGroupingService(_db), NullLogger<IndexModel>.Instance,
            Mock.Of<IJobTypeService>(), _audit.Object, _grants.Object);

        var identity = callerClaim == null
            ? new ClaimsIdentity("test")
            : new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, callerClaim) }, "test");
        var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        return model;
    }

    private void AuditNeverWritten() =>
        _audit.Verify(a => a.LogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()), Times.Never);

    private async Task<ShiftGrouping> ReloadAsync(int id)
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        return await db.ShiftGroupings.IgnoreQueryFilters().Include(g => g.Companies).SingleAsync(g => g.Id == id);
    }

    // --- Create ----------------------------------------------------------------------------------

    [Fact]
    public async Task Create_InAnotherMolecule_IsForbidden_AndCreatesNothing()
    {
        var model = BuildModel();
        model.GroupingName = "planted";
        model.GroupingDisplayName = "Planted";
        model.SelectedMoleculeId = OtherMolecule;

        var result = await model.OnPostCreateAsync();

        result.Should().BeOfType<ForbidResult>("N7: the caller manages molecule 1, not molecule 2");
        (await _db.ShiftGroupings.IgnoreQueryFilters().CountAsync()).Should().Be(2, "nothing was created");
        AuditNeverWritten();
    }

    [Fact]
    public async Task Create_InTheCallersMolecule_StillWorks()
    {
        var model = BuildModel();
        model.GroupingName = "fresh";
        model.GroupingDisplayName = "Fresh";
        model.SelectedMoleculeId = MyMolecule;

        var result = await model.OnPostCreateAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await _db.ShiftGroupings.IgnoreQueryFilters().AnyAsync(g => g.Name == "fresh" && g.MoleculeId == MyMolecule)).Should().BeTrue();
    }

    // --- Edit ------------------------------------------------------------------------------------

    [Fact]
    public async Task Edit_AGroupingOfAnotherMolecule_IsForbidden_AndChangesNothing()
    {
        var model = BuildModel();
        model.EditId = _theirs;
        model.EditName = "hijacked";
        model.EditDisplayName = "Hijacked";
        model.EditCompanyIds = new List<int> { 11 };

        var result = await model.OnPostEditAsync();

        result.Should().BeOfType<ForbidResult>();
        var theirs = await ReloadAsync(_theirs);
        theirs.Name.Should().Be("theirs");
        theirs.DisplayName.Should().Be("Theirs");
        theirs.Companies.Select(c => c.CompanyId).Should().BeEquivalentTo(new[] { 21 }, "the company links are untouched");
        AuditNeverWritten();
    }

    [Fact]
    public async Task Edit_AGroupingOfTheCallersMolecule_StillWorks()
    {
        var model = BuildModel();
        model.EditId = _mine;
        model.EditName = "renamed";
        model.EditDisplayName = "Renamed";
        model.EditCompanyIds = new List<int> { 11 };

        var result = await model.OnPostEditAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await ReloadAsync(_mine)).DisplayName.Should().Be("Renamed");
    }

    // --- Toggle active ---------------------------------------------------------------------------

    [Fact]
    public async Task ToggleActive_AGroupingOfAnotherMolecule_IsForbidden_AndChangesNothing()
    {
        var result = await BuildModel().OnPostToggleActiveAsync(_theirs);

        result.Should().BeOfType<ForbidResult>();
        (await ReloadAsync(_theirs)).IsActive.Should().BeTrue();
        AuditNeverWritten();
    }

    [Fact]
    public async Task ToggleActive_AGroupingOfTheCallersMolecule_StillWorks()
    {
        var result = await BuildModel().OnPostToggleActiveAsync(_mine);

        result.Should().BeOfType<RedirectToPageResult>();
        (await ReloadAsync(_mine)).IsActive.Should().BeFalse();
    }

    // --- Delete ----------------------------------------------------------------------------------

    [Fact]
    public async Task Delete_AGroupingOfAnotherMolecule_IsForbidden_AndDeletesNothing()
    {
        var result = await BuildModel().OnPostDeleteAsync(_theirs);

        result.Should().BeOfType<ForbidResult>();
        (await ReloadAsync(_theirs)).Companies.Should().HaveCount(1, "the grouping and its company link are still there");
        AuditNeverWritten();
    }

    [Fact]
    public async Task Delete_AGroupingOfTheCallersMolecule_StillWorks()
    {
        var result = await BuildModel().OnPostDeleteAsync(_mine);

        result.Should().BeOfType<RedirectToPageResult>();
        (await _db.ShiftGroupings.IgnoreQueryFilters().AnyAsync(g => g.Id == _mine)).Should().BeFalse();
        (await _db.ShiftGroupings.IgnoreQueryFilters().AnyAsync(g => g.Id == _theirs)).Should().BeTrue();
    }

    // --- The check itself fails closed ------------------------------------------------------------

    [Fact]
    public async Task ACallerWithNoScopeAtAll_IsForbiddenEverywhere()
    {
        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(new List<int>());
        var model = BuildModel();

        (await model.OnPostToggleActiveAsync(_mine)).Should().BeOfType<ForbidResult>("an empty scope covers nothing, not even the caller's own molecule");
        (await model.OnPostDeleteAsync(_mine)).Should().BeOfType<ForbidResult>();
        (await ReloadAsync(_mine)).IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task ACallerWithoutAUserIdClaim_IsForbidden()
    {
        var result = await BuildModel(callerClaim: null).OnPostDeleteAsync(_mine);

        result.Should().BeOfType<ForbidResult>();
        (await _db.ShiftGroupings.IgnoreQueryFilters().AnyAsync(g => g.Id == _mine)).Should().BeTrue();
    }

    [Fact]
    public async Task TheScopeIsAskedForThePagesOwnGrant()
    {
        await BuildModel().OnPostToggleActiveAsync(_mine);

        _grants.Verify(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey), Times.AtLeastOnce);
        _grants.Verify(g => g.GetAccessibleMoleculeIdsForGrantAsync(It.IsAny<int>(), It.Is<string>(k => k != GrantKey)), Times.Never);
    }

    [Fact]
    public void TheGrantTheScopeIsAskedFor_IsTheGrantOfThePagePolicy()
    {
        var policy = typeof(IndexModel).GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true).Cast<AuthorizeAttribute>().Single().Policy;

        policy.Should().Be("Grant:" + GrantKey, "the handler's scope check and the page's policy must name the same grant");
    }
}
