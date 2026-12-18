using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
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
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin.HomeTypes;
using ShiftManager.Resources;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// מפ"צ (Lead) may create, edit, delete and assign hometypes in their own molecule, but only to people at or below their own role
/// rank: a more senior user is not offered in the dropdown, is skipped (and counted) on assign and refused on unassign.
/// The roles above מפ"צ (קב"ר, מ"מ) hold the same grant; the roles below do not. Real SQLite, real HomeTypeService.
/// </summary>
public sealed class HomeTypesRankTests : IDisposable
{
    private const int Caller = 100;   // a Lead (rank 20)
    private const int Employee = 101; // rank 100
    private const int Peer = 102;     // another Lead
    private const int Senior = 103;   // a MoleculeAdmin (rank 3)
    private const int Stranger = 104; // an Employee of the other molecule
    private const int Molecule = 1;
    private const string GrantKey = "ManageHomeTypes";

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<ICompanyContext> _companyContext = new();
    private readonly int _homeType;

    public HomeTypesRankTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        _db.Molecules.AddRange(
            new Molecule { Id = Molecule, AreaId = 1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = 2, AreaId = 1, Name = "M2", DisplayName = "M2" });
        _db.Companies.AddRange(
            new Company { Id = 11, Name = "D11", DisplayName = "D11", MoleculeId = Molecule },
            new Company { Id = 21, Name = "D21", DisplayName = "D21", MoleculeId = 2 });
        _db.RoleTemplates.AddRange(
            new RoleTemplate { Id = 7, Key = "MoleculeAdmin", SortOrder = 3, DerivedUserRole = UserRole.Manager },
            new RoleTemplate { Id = 3, Key = "Lead", SortOrder = 20, DerivedUserRole = UserRole.Manager },
            new RoleTemplate { Id = 1, Key = "Employee", SortOrder = 100, DerivedUserRole = UserRole.Employee });
        var rule = new DerivedRotationRule(1, new List<DayOfWeek> { DayOfWeek.Sunday }, new List<int> { 0 }, new DateOnly(2026, 1, 5), null, null);
        var ht = new HomeType { CompanyId = 11, MoleculeId = Molecule, Name = "Rotation", IsActive = true, CreatedBy = Caller, DerivedRule = JsonSerializer.Serialize(rule) };
        var foreign = new HomeType { CompanyId = 21, MoleculeId = 2, Name = "Foreign", IsActive = true, CreatedBy = Caller, DerivedRule = JsonSerializer.Serialize(rule) };
        _db.HomeTypes.AddRange(ht, foreign);
        _db.Users.AddRange(
            new AppUser { Id = Caller, CompanyId = 11, Email = "lead@t", DisplayName = "Lead", RoleTemplateId = 3, Role = UserRole.Manager },
            new AppUser { Id = Employee, CompanyId = 11, Email = "emp@t", DisplayName = "Emp", RoleTemplateId = 1, Role = UserRole.Employee },
            new AppUser { Id = Peer, CompanyId = 11, Email = "peer@t", DisplayName = "Peer", RoleTemplateId = 3, Role = UserRole.Manager },
            new AppUser { Id = Senior, CompanyId = 11, Email = "sen@t", DisplayName = "Senior", RoleTemplateId = 7, Role = UserRole.Manager },
            new AppUser { Id = Stranger, CompanyId = 21, Email = "str@t", DisplayName = "Stranger", RoleTemplateId = 1, Role = UserRole.Employee });
        _db.SaveChanges();
        _homeType = ht.Id;
        ForeignHomeType = foreign.Id;

        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(new List<int> { Molecule });
        _companyContext.Setup(c => c.CompanyId).Returns(11);
    }

    private int ForeignHomeType { get; }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private IndexModel BuildModel()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, a) => new LocalizedString(k, k + ":" + string.Join("|", a)));

        var model = new IndexModel(_db, new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance), _companyContext.Object,
            NullLogger<IndexModel>.Instance, loc.Object, _grants.Object);
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Caller.ToString()) }, "test")) };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task<int?> HomeTypeOfAsync(int userId)
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        return (await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == userId)).HomeTypeId;
    }

    // ---------------------------------------------------------------- dropdown

    [Fact]
    public async Task OnGet_AvailableUsers_ExcludesUsersAboveTheCaller()
    {
        var model = BuildModel();

        await model.OnGetAsync();

        model.AvailableUsersInMolecule.Select(u => u.UserId).Should().BeEquivalentTo(new[] { Caller, Employee, Peer },
            "a מפ\"צ is offered themself, people at their rank and below; the מפק\"מ is not offered at all");
    }

    [Fact]
    public async Task OnGet_AdminAccessHolder_IsOfferedEveryone()
    {
        _grants.Setup(g => g.HasGrantAsync(Caller, "AdminAccess")).ReturnsAsync(true);
        var model = BuildModel();

        await model.OnGetAsync();

        model.AvailableUsersInMolecule.Select(u => u.UserId).Should().BeEquivalentTo(new[] { Caller, Employee, Peer, Senior });
    }

    // ---------------------------------------------------------------- assign

    [Fact]
    public async Task AssignUsers_LeadAssignsEmployeeInOwnMolecule_Succeeds()
    {
        var model = BuildModel();
        model.AssignHomeTypeId = _homeType;
        model.AssignUserIds = Employee.ToString();

        var result = await model.OnPostAssignUsersAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await HomeTypeOfAsync(Employee)).Should().Be(_homeType);
    }

    [Fact]
    public async Task AssignUsers_TargetAboveCaller_IsSkipped_AndReportedWithCount()
    {
        var model = BuildModel();
        model.AssignHomeTypeId = _homeType;
        model.AssignUserIds = $"{Employee},{Senior}";

        await model.OnPostAssignUsersAsync();

        (await HomeTypeOfAsync(Employee)).Should().Be(_homeType);
        (await HomeTypeOfAsync(Senior)).Should().BeNull("a מפק\"מ is above the caller: nothing is written for them");
        model.TempData["SuccessMessage"].Should().BeOfType<string>().Which.Should().Contain("HomeTypes_SkippedSenior:1");
    }

    [Fact]
    public async Task AssignUsers_OnlySeniorTargets_AssignsNobody_AndSaysSo()
    {
        var model = BuildModel();
        model.AssignHomeTypeId = _homeType;
        model.AssignUserIds = Senior.ToString();

        await model.OnPostAssignUsersAsync();

        (await HomeTypeOfAsync(Senior)).Should().BeNull();
        var message = (model.TempData["SuccessMessage"] ?? model.TempData["ErrorMessage"]) as string;
        message.Should().Contain("HomeTypes_SkippedSenior:1");
    }

    [Fact]
    public async Task AssignUsers_AdminAccessHolder_MayAssignASeniorUser()
    {
        _grants.Setup(g => g.HasGrantAsync(Caller, "AdminAccess")).ReturnsAsync(true);
        var model = BuildModel();
        model.AssignHomeTypeId = _homeType;
        model.AssignUserIds = Senior.ToString();

        await model.OnPostAssignUsersAsync();

        (await HomeTypeOfAsync(Senior)).Should().Be(_homeType);
    }

    // ---------------------------------------------------------------- unassign

    [Fact]
    public async Task Unassign_TargetAboveCaller_IsRefused()
    {
        var senior = _db.Users.Single(u => u.Id == Senior);
        senior.HomeTypeId = _homeType;
        _db.SaveChanges();
        var model = BuildModel();
        model.UnassignHomeTypeId = _homeType;
        model.UnassignUserId = Senior;

        var result = await model.OnPostUnassignUserAsync();

        result.Should().BeOfType<ForbidResult>();
        (await HomeTypeOfAsync(Senior)).Should().Be(_homeType, "nothing is written for a more senior user");
    }

    [Fact]
    public async Task Unassign_Employee_StillWorks()
    {
        _db.Users.Single(u => u.Id == Employee).HomeTypeId = _homeType;
        _db.SaveChanges();
        var model = BuildModel();
        model.UnassignHomeTypeId = _homeType;
        model.UnassignUserId = Employee;

        var result = await model.OnPostUnassignUserAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await HomeTypeOfAsync(Employee)).Should().BeNull();
    }

    // ---------------------------------------------------------------- override

    [Fact]
    public async Task SaveOverride_ForAnEmployeeOfTheMolecule_Works()
    {
        var result = await BuildModel().OnPostSaveOverrideAsync(new IndexModel.OverrideRequest(Employee, _homeType, new List<string> { "2030-01-06" }));

        result.Should().BeOfType<JsonResult>();
        (await _db.HomeTypeOverrides.IgnoreQueryFilters().AnyAsync(o => o.UserId == Employee)).Should().BeTrue();
    }

    [Fact]
    public async Task SaveOverride_ForAUserAboveTheCaller_IsRefused_AndNothingIsSaved()
    {
        var result = await BuildModel().OnPostSaveOverrideAsync(new IndexModel.OverrideRequest(Senior, _homeType, new List<string> { "2030-01-06" }));

        result.Should().BeOfType<ForbidResult>();
        (await _db.HomeTypeOverrides.IgnoreQueryFilters().AnyAsync(o => o.UserId == Senior)).Should().BeFalse();
    }

    [Fact]
    public async Task SaveOverride_ForAUserOfAnotherMolecule_IsRefused_AndNothingIsSaved()
    {
        var result = await BuildModel().OnPostSaveOverrideAsync(new IndexModel.OverrideRequest(Stranger, _homeType, new List<string> { "2030-01-06" }));

        result.Should().BeOfType<ForbidResult>();
        (await _db.HomeTypeOverrides.IgnoreQueryFilters().AnyAsync(o => o.UserId == Stranger)).Should().BeFalse();
    }

    // ---------------------------------------------------------------- rotation-level actions (edit / switch off / delete / generate)
    // They act on EVERY person on the rotation, so a rotation that holds somebody above the caller is not the caller's to change: the
    // same rule that refuses "Remove" for that person. The roles above (AdminAccess) are never locked out.

    private void PutOnRotation(params int[] userIds)
    {
        foreach (var id in userIds)
            _db.Users.Single(u => u.Id == id).HomeTypeId = _homeType;
        _db.SaveChanges();
    }

    private IndexModel EditModel(string newName)
    {
        var model = BuildModel();
        model.EditId = _homeType;
        model.Name = newName;
        model.RuleCycleWeeks = 2;
        model.RuleHomeDays = new List<DayOfWeek> { DayOfWeek.Friday };
        model.RuleWeekOffsets = new List<int> { 0 };
        model.RuleAnchor = new DateOnly(2026, 1, 5);
        return model;
    }

    private async Task<HomeType> StoredHomeTypeAsync()
        => await _db.HomeTypes.IgnoreQueryFilters().AsNoTracking().SingleAsync(h => h.Id == _homeType);

    [Fact]
    public async Task Edit_ARotationHoldingSomebodyAboveTheCaller_IsRefused_AndNothingChanges()
    {
        PutOnRotation(Employee, Senior);
        var before = await StoredHomeTypeAsync();
        var model = EditModel("Renamed");

        var result = await model.OnPostEditAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["ErrorMessage"].Should().Be("HomeTypes_RotationHasSeniorUsers");
        var after = await StoredHomeTypeAsync();
        after.Name.Should().Be("Rotation");
        after.DerivedRule.Should().Be(before.DerivedRule);
    }

    [Fact]
    public async Task Edit_ARotationOfPeersAndEmployees_StillWorks()
    {
        PutOnRotation(Employee, Peer);

        var result = await EditModel("Renamed").OnPostEditAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await StoredHomeTypeAsync()).Name.Should().Be("Renamed");
    }

    [Fact]
    public async Task Edit_AdminAccessHolder_IsNotLockedOutOfARotationWithSeniors()
    {
        _grants.Setup(g => g.HasGrantAsync(Caller, "AdminAccess")).ReturnsAsync(true);
        PutOnRotation(Employee, Senior);

        await EditModel("Renamed").OnPostEditAsync();

        (await StoredHomeTypeAsync()).Name.Should().Be("Renamed");
    }

    [Fact]
    public async Task Delete_ARotationHoldingSomebodyAboveTheCaller_IsRefused_AndTheSeniorKeepsTheirRotation()
    {
        PutOnRotation(Senior);
        var model = BuildModel();

        var result = await model.OnPostDeleteAsync(_homeType);

        result.Should().BeOfType<RedirectToPageResult>();
        model.TempData["ErrorMessage"].Should().Be("HomeTypes_RotationHasSeniorUsers");
        (await _db.HomeTypes.IgnoreQueryFilters().AnyAsync(h => h.Id == _homeType)).Should().BeTrue();
        (await HomeTypeOfAsync(Senior)).Should().Be(_homeType);
    }

    [Fact]
    public async Task Delete_ARotationOfEmployees_StillWorks()
    {
        PutOnRotation(Employee);

        await BuildModel().OnPostDeleteAsync(_homeType);

        (await _db.HomeTypes.IgnoreQueryFilters().AnyAsync(h => h.Id == _homeType)).Should().BeFalse();
    }

    [Fact]
    public async Task ToggleActive_ARotationHoldingSomebodyAboveTheCaller_IsRefused_AndStaysActive()
    {
        PutOnRotation(Senior);
        var model = BuildModel();

        await model.OnPostToggleActiveAsync(_homeType);

        model.TempData["ErrorMessage"].Should().Be("HomeTypes_RotationHasSeniorUsers");
        (await StoredHomeTypeAsync()).IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task Generate_ARotationHoldingSomebodyAboveTheCaller_IsRefused_AndNothingIsGenerated()
    {
        PutOnRotation(Employee, Senior);
        var model = BuildModel();
        model.GenerateHomeTypeId = _homeType;
        model.GenerateStartDate = "2030-01-01";
        model.GenerateEndDate = "2030-03-01";
        model.GenerateMode = "overwrite";

        await model.OnPostGenerateAsync();

        model.TempData["ErrorMessage"].Should().Be("HomeTypes_RotationHasSeniorUsers");
        (await _db.ShiftAssignments.IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task OnGet_ExposesTheLockedRotationsAndTheActableUsers_ForTheButtons()
    {
        var other = new HomeType { CompanyId = 11, MoleculeId = Molecule, Name = "Other", IsActive = true, CreatedBy = Caller };
        _db.HomeTypes.Add(other);
        _db.SaveChanges();
        PutOnRotation(Employee, Senior);                       // _homeType holds the senior
        _db.Users.Single(u => u.Id == Peer).HomeTypeId = other.Id; // "Other" holds only a peer
        _db.SaveChanges();
        var model = BuildModel();

        await model.OnGetAsync();

        model.LockedHomeTypeIds.Should().BeEquivalentTo(new[] { _homeType });
        model.ActableUserIds.Should().BeEquivalentTo(new[] { Employee, Peer });
    }

    // ---------------------------------------------------------------- molecule scope (unchanged by the grant)

    [Fact]
    public async Task Lead_CannotManageHomeTypesOfAnotherMolecule()
    {
        var model = BuildModel();
        model.AssignHomeTypeId = ForeignHomeType;
        model.AssignUserIds = Employee.ToString();

        var result = await model.OnPostAssignUsersAsync();

        result.Should().BeOfType<ForbidResult>();
        (await HomeTypeOfAsync(Employee)).Should().BeNull();
    }

    // ---------------------------------------------------------------- the grant itself

    [Theory]
    [InlineData(3)]  // Lead (מפ"צ)
    [InlineData(2)]  // BRDirector (קב"ר)
    [InlineData(5)]  // Director (מ"מ)
    [InlineData(7)]  // MoleculeAdmin (מפק"מ), unchanged
    public void RolesFromLeadUp_HoldManageHomeTypes_AtMoleculeScopeOrWider(int templateId)
    {
        var manageHomeTypes = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == "ManageHomeTypes");

        var mapping = RoleTemplateSeed.GetRoleTemplateGrants()
            .Where(g => g.RoleTemplateId == templateId && g.GrantTypeId == manageHomeTypes.Id).ToList();

        mapping.Should().ContainSingle();
        mapping[0].ScopeMode.Should().Be(GrantScopeMode.ExpandToMolecule, "molecule-wide was the owner's decision");
    }

    [Theory]
    [InlineData(1)]   // Employee
    [InlineData(8)]   // Assigner
    [InlineData(9)]   // DepartmentLead
    [InlineData(12)]  // Trainee
    public void RolesBelowLead_DoNotHoldManageHomeTypes(int templateId)
    {
        var manageHomeTypes = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == "ManageHomeTypes");

        RoleTemplateSeed.GetRoleTemplateGrants()
            .Where(g => g.RoleTemplateId == templateId && g.GrantTypeId == manageHomeTypes.Id)
            .Should().BeEmpty();
    }

    [Fact]
    public void GrantTypeCount_StaysAt138_BecauseNoNewGrantTypeWasAdded()
    {
        GrantTypeSeed.GetGrantTypes().Should().HaveCount(138);
    }
}
