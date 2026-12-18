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
using ShiftManager.Pages.Admin.HomeTypes;
using ShiftManager.Resources;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// PT-36 (N7 part 1): the HomeTypes POST handlers (create, edit, delete, toggle, assign, unassign, generate, save override) and the
/// override read acted on ids with IgnoreQueryFilters() and checked nothing but the page policy, so a molecule admin of molecule 1
/// could rewrite the rotation of molecule 2, delete it (which also clears the HomeTypeId of every user on it) or generate HOME shifts
/// for it. Each handler now re-checks that the home type's molecule is inside the caller's <c>ManageHomeTypes</c> scope; out of scope =
/// Forbid and nothing changes. Real SQLite, real HomeTypeService.
/// </summary>
public sealed class HomeTypesIdorTests : IDisposable
{
    private const int Caller = 100;
    private const int MyMolecule = 1;
    private const int OtherMolecule = 2;
    private const string GrantKey = "ManageHomeTypes";
    private const string OriginalRule = "{\"CycleWeeks\":2}";

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private int _mine;
    private int _theirs;
    private int _myUser;
    private int _theirUser;

    public HomeTypesIdorTests()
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

        var mine = new HomeType { CompanyId = 11, MoleculeId = MyMolecule, Name = "mine", DerivedRule = OriginalRule, IsActive = true, CreatedBy = Caller };
        var theirs = new HomeType { CompanyId = 21, MoleculeId = OtherMolecule, Name = "theirs", DerivedRule = OriginalRule, IsActive = true, CreatedBy = Caller };
        _db.HomeTypes.AddRange(mine, theirs);
        var myUser = new AppUser { CompanyId = 11, Email = "m@example.test", DisplayName = "Mine" };
        var theirUser = new AppUser { CompanyId = 21, Email = "t@example.test", DisplayName = "Theirs" };
        _db.Users.AddRange(myUser, theirUser);
        _db.SaveChanges();
        myUser.HomeTypeId = mine.Id;
        theirUser.HomeTypeId = theirs.Id;
        _db.HomeTypeOverrides.Add(new HomeTypeOverride { CompanyId = 21, HomeTypeId = theirs.Id, UserId = theirUser.Id, OverridePatternJson = "[\"2026-12-01\"]" });
        _db.SaveChanges();
        _mine = mine.Id;
        _theirs = theirs.Id;
        _myUser = myUser.Id;
        _theirUser = theirUser.Id;

        // The caller holds ManageHomeTypes for molecule 1 only (a molecule admin).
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

        var model = new IndexModel(_db, new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance), Mock.Of<ICompanyContext>(),
            NullLogger<IndexModel>.Instance, loc.Object, _grants.Object);

        var identity = callerClaim == null
            ? new ClaimsIdentity("test")
            : new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, callerClaim) }, "test");
        var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        model.PageContext = new PageContext { HttpContext = httpContext };
        model.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task<HomeType> ReloadAsync(int id)
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        return await db.HomeTypes.IgnoreQueryFilters().SingleAsync(h => h.Id == id);
    }

    private async Task<int?> HomeTypeOfAsync(int userId)
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        return (await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == userId)).HomeTypeId;
    }

    private async Task AssertUntouchedAsync(int homeTypeId, int userId)
    {
        var ht = await ReloadAsync(homeTypeId);
        ht.Name.Should().Be("theirs");
        ht.IsActive.Should().BeTrue();
        ht.DerivedRule.Should().Be(OriginalRule);
        ht.LastGeneratedAt.Should().BeNull();
        (await HomeTypeOfAsync(userId)).Should().Be(homeTypeId, "the user still follows the rotation");
    }

    // --- Create ----------------------------------------------------------------------------------

    [Fact]
    public async Task Create_InAnotherMolecule_IsForbidden_AndCreatesNothing()
    {
        var model = BuildModel();
        model.Name = "planted";
        model.CreateMoleculeId = OtherMolecule;

        var result = await model.OnPostCreateAsync();

        result.Should().BeOfType<ForbidResult>("N7: the caller manages molecule 1, not molecule 2");
        (await _db.HomeTypes.IgnoreQueryFilters().CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Create_InTheCallersMolecule_StillWorks()
    {
        var model = BuildModel();
        model.Name = "fresh";
        model.CreateMoleculeId = MyMolecule;
        model.RuleHomeDays = new List<DayOfWeek> { DayOfWeek.Monday }; // a rotation needs at least one home day (HomeTypesPageUsabilityTests)

        var result = await model.OnPostCreateAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await _db.HomeTypes.IgnoreQueryFilters().AnyAsync(h => h.Name == "fresh" && h.MoleculeId == MyMolecule)).Should().BeTrue();
    }

    // --- Edit / delete / toggle ------------------------------------------------------------------

    [Fact]
    public async Task Edit_AHomeTypeOfAnotherMolecule_IsForbidden_AndChangesNothing()
    {
        var model = BuildModel();
        model.EditId = _theirs;
        model.EditName = "hijacked";
        model.RuleCycleWeeks = 3;

        var result = await model.OnPostEditAsync();

        result.Should().BeOfType<ForbidResult>();
        await AssertUntouchedAsync(_theirs, _theirUser);
    }

    [Fact]
    public async Task Edit_AHomeTypeOfTheCallersMolecule_StillWorks()
    {
        var model = BuildModel();
        model.EditId = _mine;
        model.EditName = "renamed";
        model.RuleCycleWeeks = 3;
        model.RuleHomeDays = new List<DayOfWeek> { DayOfWeek.Monday }; // a rotation needs at least one home day (HomeTypesPageUsabilityTests)

        var result = await model.OnPostEditAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await ReloadAsync(_mine)).Name.Should().Be("renamed");
    }

    [Fact]
    public async Task Delete_AHomeTypeOfAnotherMolecule_IsForbidden_AndKeepsItsUsers()
    {
        var result = await BuildModel().OnPostDeleteAsync(_theirs);

        result.Should().BeOfType<ForbidResult>();
        await AssertUntouchedAsync(_theirs, _theirUser);
    }

    [Fact]
    public async Task Delete_AHomeTypeOfTheCallersMolecule_StillWorks_AndClearsItsUsersOnly()
    {
        var result = await BuildModel().OnPostDeleteAsync(_mine);

        result.Should().BeOfType<RedirectToPageResult>();
        (await _db.HomeTypes.IgnoreQueryFilters().AnyAsync(h => h.Id == _mine)).Should().BeFalse();
        (await HomeTypeOfAsync(_myUser)).Should().BeNull();
        (await HomeTypeOfAsync(_theirUser)).Should().Be(_theirs);
    }

    [Fact]
    public async Task ToggleActive_AHomeTypeOfAnotherMolecule_IsForbidden_AndChangesNothing()
    {
        var result = await BuildModel().OnPostToggleActiveAsync(_theirs);

        result.Should().BeOfType<ForbidResult>();
        await AssertUntouchedAsync(_theirs, _theirUser);
    }

    [Fact]
    public async Task ToggleActive_AHomeTypeOfTheCallersMolecule_StillWorks()
    {
        var result = await BuildModel().OnPostToggleActiveAsync(_mine);

        result.Should().BeOfType<RedirectToPageResult>();
        (await ReloadAsync(_mine)).IsActive.Should().BeFalse();
    }

    // --- Assign / unassign -----------------------------------------------------------------------

    [Fact]
    public async Task AssignUsers_ToAHomeTypeOfAnotherMolecule_IsForbidden_AndAssignsNobody()
    {
        using var other = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        var spare = new AppUser { CompanyId = 21, Email = "s@example.test", DisplayName = "Spare" };
        other.Users.Add(spare);
        await other.SaveChangesAsync();

        var updatedBefore = (await ReloadAsync(_theirs)).UpdatedAt;
        var model = BuildModel();
        model.AssignHomeTypeId = _theirs;
        model.AssignUserIds = spare.Id.ToString();

        var result = await model.OnPostAssignUsersAsync();

        result.Should().BeOfType<ForbidResult>();
        (await HomeTypeOfAsync(spare.Id)).Should().BeNull();
        (await ReloadAsync(_theirs)).UpdatedAt.Should().Be(updatedBefore, "the rotation was not flagged for regeneration");
    }

    [Fact]
    public async Task UnassignUser_FromAHomeTypeOfAnotherMolecule_IsForbidden_AndKeepsTheUser()
    {
        var model = BuildModel();
        model.UnassignHomeTypeId = _theirs;
        model.UnassignUserId = _theirUser;

        var result = await model.OnPostUnassignUserAsync();

        result.Should().BeOfType<ForbidResult>();
        (await HomeTypeOfAsync(_theirUser)).Should().Be(_theirs);
    }

    [Fact]
    public async Task UnassignUser_FromAHomeTypeOfTheCallersMolecule_StillWorks()
    {
        var model = BuildModel();
        model.UnassignHomeTypeId = _mine;
        model.UnassignUserId = _myUser;

        var result = await model.OnPostUnassignUserAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await HomeTypeOfAsync(_myUser)).Should().BeNull();
    }

    // --- Generate --------------------------------------------------------------------------------

    [Fact]
    public async Task Generate_ForAHomeTypeOfAnotherMolecule_IsForbidden_AndGeneratesNothing()
    {
        var model = BuildModel();
        model.GenerateHomeTypeId = _theirs;
        model.GenerateMode = "overwrite";
        model.GenerateStartDate = "2026-12-01";
        model.GenerateEndDate = "2026-12-31";

        var result = await model.OnPostGenerateAsync();

        result.Should().BeOfType<ForbidResult>();
        (await _db.ShiftAssignments.IgnoreQueryFilters().CountAsync()).Should().Be(0, "no HOME shifts generated and none overwritten");
        await AssertUntouchedAsync(_theirs, _theirUser);
    }

    // --- Per-user overrides ----------------------------------------------------------------------

    [Fact]
    public async Task GetOverride_OfAHomeTypeOfAnotherMolecule_IsForbidden()
    {
        var result = await BuildModel().OnGetGetOverrideAsync(_theirUser, _theirs);

        result.Should().BeOfType<ForbidResult>("the override dates of another molecule's user are not the caller's to read");
    }

    [Fact]
    public async Task GetOverride_OfAHomeTypeOfTheCallersMolecule_StillWorks()
    {
        var result = await BuildModel().OnGetGetOverrideAsync(_myUser, _mine);

        result.Should().BeOfType<JsonResult>();
    }

    [Fact]
    public async Task SaveOverride_ForAHomeTypeOfAnotherMolecule_IsForbidden_AndWritesNothing()
    {
        var req = new IndexModel.OverrideRequest(_theirUser, _theirs, new List<string> { "2026-12-24" });

        var result = await BuildModel().OnPostSaveOverrideAsync(req);

        result.Should().BeOfType<ForbidResult>();
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        (await db.HomeTypeOverrides.IgnoreQueryFilters().SingleAsync(o => o.HomeTypeId == _theirs)).OverridePatternJson.Should().Be("[\"2026-12-01\"]");
        await AssertUntouchedAsync(_theirs, _theirUser);
    }

    [Fact]
    public async Task SaveOverride_ForAHomeTypeOfTheCallersMolecule_StillWorks()
    {
        var req = new IndexModel.OverrideRequest(_myUser, _mine, new List<string> { "2026-12-24" });

        var result = await BuildModel().OnPostSaveOverrideAsync(req);

        result.Should().BeOfType<JsonResult>();
        (await _db.HomeTypeOverrides.IgnoreQueryFilters().AnyAsync(o => o.HomeTypeId == _mine && o.UserId == _myUser)).Should().BeTrue();
    }

    // --- The check itself fails closed -----------------------------------------------------------

    [Fact]
    public async Task ACallerWithNoScopeAtAll_IsForbiddenEverywhere()
    {
        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(new List<int>());
        var model = BuildModel();

        (await model.OnPostToggleActiveAsync(_mine)).Should().BeOfType<ForbidResult>("an empty scope covers nothing, not even the caller's own molecule");
        (await model.OnPostDeleteAsync(_mine)).Should().BeOfType<ForbidResult>();
        (await HomeTypeOfAsync(_myUser)).Should().Be(_mine);
    }

    [Fact]
    public async Task ACallerWithoutAUserIdClaim_IsForbidden()
    {
        var result = await BuildModel(callerClaim: null).OnPostDeleteAsync(_mine);

        result.Should().BeOfType<ForbidResult>();
        (await _db.HomeTypes.IgnoreQueryFilters().AnyAsync(h => h.Id == _mine)).Should().BeTrue();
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
