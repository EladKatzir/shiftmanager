using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Dto;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// /Admin/EditProfile is how a manager edits somebody's role template, active flag and e-mail. A Lead (מפ"צ) holds EditCompanyUsers across the
/// whole molecule, so without the role-rank rule that page let them rewrite a more senior person (reset the e-mail, deactivate, hand out a
/// senior role). Same rule as /Admin/Users: your own rank or below, never above; AdminAccess holders are exempt.
/// </summary>
public sealed class EditProfileRankGuardTests : IDisposable
{
    private const int Lead = 100, OtherLead = 101, Employee = 102, Senior = 103;
    private static readonly InvalidOperationException Reached = new("reached the profile service");

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<IProfileService> _profile = new();

    public EditProfileRankGuardTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();

        _db.RoleTemplates.AddRange(
            new RoleTemplate { Id = 7, Key = "MoleculeAdmin", SortOrder = 3, DerivedUserRole = UserRole.Manager },
            new RoleTemplate { Id = 3, Key = "Lead", SortOrder = 20, DerivedUserRole = UserRole.Manager },
            new RoleTemplate { Id = 1, Key = "Employee", SortOrder = 100, DerivedUserRole = UserRole.Employee });
        _db.Users.AddRange(
            new AppUser { Id = Lead, CompanyId = 11, Email = "lead@t", DisplayName = "Lead", RoleTemplateId = 3, Role = UserRole.Manager },
            new AppUser { Id = OtherLead, CompanyId = 11, Email = "lead2@t", DisplayName = "Lead2", RoleTemplateId = 3, Role = UserRole.Manager },
            new AppUser { Id = Employee, CompanyId = 11, Email = "emp@t", DisplayName = "Emp", RoleTemplateId = 1, Role = UserRole.Employee },
            new AppUser { Id = Senior, CompanyId = 11, Email = "sen@t", DisplayName = "Senior", RoleTemplateId = 7, Role = UserRole.Manager });
        _db.SaveChanges();

        _grants.Setup(g => g.HasGrantForCompanyAsync(Lead, "EditCompanyUsers", 11)).ReturnsAsync(true);
        _profile.Setup(p => p.UpdateProfileAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<ProfileUpdateDto>())).ThrowsAsync(Reached);
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private EditProfileModel BuildModel(int targetId, int? roleTemplateId = null)
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var roles = new Mock<IRoleService>();
        roles.Setup(r => r.GetRoleTemplateAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => _db.RoleTemplates.IgnoreQueryFilters().FirstOrDefault(t => t.Id == id));

        var model = new EditProfileModel(loc.Object, _db, _profile.Object, Mock.Of<IAvatarService>(), Mock.Of<ITenantResolver>(),
            Mock.Of<IAuditLogService>(), roles.Object, Mock.Of<IJobTypeService>(), _grants.Object)
        {
            UserId = targetId,
            Email = "changed@t",
            DisplayName = "Changed",
            RoleTemplateId = roleTemplateId
        };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Lead.ToString()) }, "test")) };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task AssertRefusedAsync(EditProfileModel model, int targetId)
    {
        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Admin/Users");
        model.TempData["ErrorMessage"].Should().Be("Error_CannotActOnHigherRankedUser");
        _profile.Verify(p => p.UpdateProfileAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<ProfileUpdateDto>()), Times.Never);
        (await _db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == targetId)).Email.Should().NotBe("changed@t");
    }

    private async Task AssertReachedTheProfileServiceAsync(EditProfileModel model)
    {
        var act = async () => await model.OnPostAsync();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(Reached.Message);
    }

    [Fact]
    public async Task Lead_EditingAMoreSeniorUser_IsRefused_AndNothingIsWritten()
        => await AssertRefusedAsync(BuildModel(Senior), Senior);

    [Fact]
    public async Task Lead_EditingAnEmployee_Passes()
        => await AssertReachedTheProfileServiceAsync(BuildModel(Employee));

    [Fact]
    public async Task Lead_EditingAnotherLead_PassesBecauseEqualRankIsAllowed()
    {
        _grants.Setup(g => g.HasGrantForCompanyAsync(Lead, "EditCompanyUsers", 11)).ReturnsAsync(true);

        await AssertReachedTheProfileServiceAsync(BuildModel(OtherLead));
    }

    [Fact]
    public async Task Lead_EditingThemself_Passes()
        => await AssertReachedTheProfileServiceAsync(BuildModel(Lead));

    [Fact]
    public async Task Lead_GivingAnEmployeeASeniorRole_IsRefused()
        => await AssertRefusedAsync(BuildModel(Employee, roleTemplateId: 7), Employee);

    [Fact]
    public async Task Lead_GivingAnEmployeeTheirOwnRole_Passes()
        => await AssertReachedTheProfileServiceAsync(BuildModel(Employee, roleTemplateId: 3));

    [Fact]
    public async Task AdminAccessHolder_MayEditAMoreSeniorUser()
    {
        _grants.Setup(g => g.HasGrantAsync(Lead, "AdminAccess")).ReturnsAsync(true);

        await AssertReachedTheProfileServiceAsync(BuildModel(Senior));
    }

    [Fact]
    public async Task ATamperedHiddenRoleField_IsNeverHandedToTheProfileService_M8()
    {
        ProfileUpdateDto? sent = null;
        _profile.Setup(p => p.UpdateProfileAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<ProfileUpdateDto>()))
            .Callback<int, int, ProfileUpdateDto>((_, _, dto) => sent = dto)
            .ThrowsAsync(Reached);
        var model = BuildModel(Employee);
        model.Role = UserRole.Owner;   // the hidden input of the form, rewritten by the caller

        await AssertReachedTheProfileServiceAsync(model);

        sent.Should().NotBeNull();
        sent!.Role.Should().BeNull("the posted legacy Role must never reach the service: only the checked role template changes a role");
    }

    [Fact]
    public void Lead_HoldsEditCompanyUsers_AtMoleculeScope_WhichIsWhyTheRankRuleMatters()
    {
        var editCompanyUsers = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == "EditCompanyUsers");

        var mapping = RoleTemplateSeed.GetRoleTemplateGrants().Single(g => g.RoleTemplateId == 3 && g.GrantTypeId == editCompanyUsers.Id);

        mapping.ScopeMode.Should().Be(GrantScopeMode.ExpandToMolecule);
    }
}
