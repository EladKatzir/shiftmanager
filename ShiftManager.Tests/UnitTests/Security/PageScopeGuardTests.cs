using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.RoleGuardWorld;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// Pages whose policy only proves "you hold the grant somewhere" and then act on ANY desk: Directors (assign / revoke / reassign),
/// Roles/Index (revoke) and Companies (rename / move / delete). Each now needs the grant OVER the desk it touches (and, where a
/// person is acted on, a rank at or above theirs). Every refusal is paired with the same actor doing the in-reach thing, and an
/// administrator is exempt, so nothing a legitimate actor did before is taken away.
///
/// World: Area 1 = { Molecule 1 = { C1, C2, Hq1 }, Molecule 2 = { C3 } }; Area 2 = { Molecule 3 = { C4 } }.
/// </summary>
public sealed class PageScopeGuardTests : IAsyncLifetime
{
    private W _w = null!;
    private int _owner, _areaAdmin, _director, _lead, _targetDirector, _molAdmin, _employee;

    public async Task InitializeAsync()
    {
        _w = await W.CreateAsync();
        _owner = await _w.UserAsync("owner@t", "Owner", W.C2);
        _areaAdmin = await _w.UserAsync("area@t", "AreaAdmin", W.C1);
        _director = await _w.UserAsync("dir@t", "Director", W.C1);          // Molecule 1
        _lead = await _w.UserAsync("lead@t", "Lead", W.C1);
        _targetDirector = await _w.UserAsync("dir2@t", "Director", W.C3);   // Molecule 2
        _molAdmin = await _w.UserAsync("mol@t", "MoleculeAdmin", W.C1);
        _employee = await _w.UserAsync("emp@t", "Employee", W.C1);
    }

    public Task DisposeAsync() { _w.Dispose(); return Task.CompletedTask; }

    private async Task<int> DirectorDeskAsync(int director, int desk, int grantedBy)
    {
        var row = new DirectorCompany { UserId = director, CompanyId = desk, GrantedBy = grantedBy, GrantedAt = DateTime.UtcNow };
        _w.Db.DirectorCompanies.Add(row);
        await _w.Db.SaveChangesAsync();
        _w.Db.ChangeTracker.Clear();
        return row.Id;
    }

    private Task<List<DirectorCompany>> DeskRowsAsync(int director) =>
        _w.Db.DirectorCompanies.IgnoreQueryFilters().AsNoTracking().Where(d => d.UserId == director && !d.IsDeleted).ToListAsync();

    // ---- Directors -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Directors_Assign_ADeskOutsideTheCallersReach_IsRefused()
    {
        var page = _w.DirectorsPage(_director);
        page.DirectorUserId = _targetDirector; page.CompanyId = W.C4;   // Molecule 3: not this Director's

        await page.OnPostAssignAsync();

        (await DeskRowsAsync(_targetDirector)).Should().BeEmpty();
    }

    [Fact]
    public async Task Directors_Assign_ADeskInTheCallersMolecule_StillWorks()
    {
        var page = _w.DirectorsPage(_director);
        page.DirectorUserId = _targetDirector; page.CompanyId = W.C2;

        await page.OnPostAssignAsync();

        (await DeskRowsAsync(_targetDirector)).Select(d => d.CompanyId).Should().Equal(W.C2);
    }

    [Fact]
    public async Task Directors_Assign_ALeadCannotPutADirectorOnTheirOwnDesk_RankRule()
    {
        var page = _w.DirectorsPage(_lead);
        page.DirectorUserId = _targetDirector; page.CompanyId = W.C1;

        await page.OnPostAssignAsync();

        (await DeskRowsAsync(_targetDirector)).Should().BeEmpty("a Lead may not act on someone more senior");
    }

    [Fact]
    public async Task Directors_Assign_AnAdministratorStillAssignsAnywhere()
    {
        var page = _w.DirectorsPage(_owner);
        page.DirectorUserId = _targetDirector; page.CompanyId = W.C4;

        await page.OnPostAssignAsync();

        (await DeskRowsAsync(_targetDirector)).Select(d => d.CompanyId).Should().Equal(W.C4);
    }

    [Fact]
    public async Task Directors_Revoke_ADeskOutsideTheCallersReach_IsRefused_AndInReachStillWorks()
    {
        var outside = await DirectorDeskAsync(_targetDirector, W.C3, _owner);
        var inside = await DirectorDeskAsync(_targetDirector, W.C2, _owner);

        await _w.DirectorsPage(_director).OnPostRevokeAsync(outside);
        (await DeskRowsAsync(_targetDirector)).Select(d => d.CompanyId).Should().BeEquivalentTo(new[] { W.C3, W.C2 }, "Molecule 2 is not this Director's");

        await _w.DirectorsPage(_director).OnPostRevokeAsync(inside);
        (await DeskRowsAsync(_targetDirector)).Select(d => d.CompanyId).Should().Equal(W.C3);
    }

    [Fact]
    public async Task Directors_Reassign_ToADeskOutsideTheCallersReach_IsRefused_AndInReachStillWorks()
    {
        var row = await DirectorDeskAsync(_targetDirector, W.C1, _owner);

        await _w.DirectorsPage(_director).OnPostReassignAsync(row, W.C4);
        (await DeskRowsAsync(_targetDirector)).Select(d => d.CompanyId).Should().Equal(W.C1);

        await _w.DirectorsPage(_director).OnPostReassignAsync(row, W.C2);
        (await DeskRowsAsync(_targetDirector)).Select(d => d.CompanyId).Should().Equal(W.C2);
    }

    // ---- Roles/Index revoke ----------------------------------------------------------------------------------------

    private async Task<bool> RoleActiveAsync(int id) =>
        (await _w.Db.UserRoleAssignments.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id)).IsActive;

    [Fact]
    public async Task RolesIndex_Revoke_ALeadCannotTakeAwayAMoreSeniorUsersRole()
    {
        var row = await _w.RoleAssignmentAsync(_molAdmin, "MoleculeAdmin", W.C1);

        await _w.RolesIndexPage(_lead).OnPostRevokeAsync(row);

        (await RoleActiveAsync(row)).Should().BeTrue();
    }

    [Fact]
    public async Task RolesIndex_Revoke_ADeskOutsideTheCallersReach_IsRefused()
    {
        var row = await _w.RoleAssignmentAsync(_targetDirector, "Director", W.C3);

        await _w.RolesIndexPage(_director).OnPostRevokeAsync(row);

        (await RoleActiveAsync(row)).Should().BeTrue("Molecule 2 is not this Director's");
    }

    [Fact]
    public async Task RolesIndex_Revoke_InReachAtOrBelowTheCallersRank_StillWorks_AndAdministratorsAreExempt()
    {
        var employeeRow = await _w.RoleAssignmentAsync(_employee, "Employee", W.C1);
        await _w.RolesIndexPage(_director).OnPostRevokeAsync(employeeRow);
        (await RoleActiveAsync(employeeRow)).Should().BeFalse();

        var farRow = await _w.RoleAssignmentAsync(_targetDirector, "Director", W.C3);
        await _w.RolesIndexPage(_owner).OnPostRevokeAsync(farRow);
        (await RoleActiveAsync(farRow)).Should().BeFalse();
    }

    // ---- Companies: rename / move / delete -------------------------------------------------------------------------

    private async Task<string> NameOfAsync(int companyId) =>
        (await _w.Db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == companyId)).Name;

    [Fact]
    public async Task Companies_Rename_ADeskOutsideTheCallersReach_IsRefused_AndInReachStillWorks()
    {
        var before = await NameOfAsync(W.C3);
        var page = _w.CompaniesPage(_director);
        page.RenameCompanyId = W.C3; page.NewCompanyName = "Renamed by a stranger";
        await page.OnPostRenameCompanyAsync();
        (await NameOfAsync(W.C3)).Should().Be(before);

        page = _w.CompaniesPage(_director);
        page.RenameCompanyId = W.C2; page.NewCompanyName = "Renamed in reach";
        await page.OnPostRenameCompanyAsync();
        (await NameOfAsync(W.C2)).Should().Be("Renamed in reach");
    }

    [Fact]
    public async Task Companies_Move_NeedsTheGrantOverTheDeskAndOverTheDestinationMolecule()
    {
        // A Director of Molecule 1: not over the desk in Molecule 2, and not over Molecule 2 as a destination.
        var page = _w.CompaniesPage(_director);
        page.MoveCompanyId = W.C3; page.MoveTargetMoleculeId = W.Molecule1;
        await page.OnPostMoveCompanyAsync();
        page = _w.CompaniesPage(_director);
        page.MoveCompanyId = W.C1; page.MoveTargetMoleculeId = W.Molecule2;
        await page.OnPostMoveCompanyAsync();

        _w.CompanyMoves.Verify(m => m.MoveCompanyToMoleculeAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Companies_Move_AnAreaAdminMovesBetweenTheMoleculesOfTheirArea_AndAnAdministratorAnywhere()
    {
        var page = _w.CompaniesPage(_areaAdmin);
        page.MoveCompanyId = W.C1; page.MoveTargetMoleculeId = W.Molecule2;
        await page.OnPostMoveCompanyAsync();
        _w.CompanyMoves.Verify(m => m.MoveCompanyToMoleculeAsync(W.C1, W.Molecule2, _areaAdmin), Times.Once);

        page = _w.CompaniesPage(_areaAdmin);
        page.MoveCompanyId = W.C1; page.MoveTargetMoleculeId = W.Molecule3;   // another area
        await page.OnPostMoveCompanyAsync();
        _w.CompanyMoves.Verify(m => m.MoveCompanyToMoleculeAsync(W.C1, W.Molecule3, It.IsAny<int>()), Times.Never);

        page = _w.CompaniesPage(_owner);
        page.MoveCompanyId = W.C1; page.MoveTargetMoleculeId = W.Molecule3;
        await page.OnPostMoveCompanyAsync();
        _w.CompanyMoves.Verify(m => m.MoveCompanyToMoleculeAsync(W.C1, W.Molecule3, _owner), Times.Once);
    }

    [Fact]
    public async Task Companies_Delete_ADeskOutsideTheCallersReach_IsRefused_NothingDeleted()
    {
        await _w.CompaniesPage(_director).OnPostDeleteCompanyAsync(W.C3);

        (await _w.Db.Companies.IgnoreQueryFilters().AsNoTracking().AnyAsync(c => c.Id == W.C3)).Should().BeTrue();
        (await _w.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == _targetDirector)).IsActive.Should().BeTrue();
    }

    // ---- Refusals the user can SEE ---------------------------------------------------------------------------------

    [Fact]
    public async Task GrantsAssign_EveryRefusalReachesTheFeedbackBridge_NotJustTheNewOnes()
    {
        // "You cannot hand out what you do not hold" was set on Error, which this page never renders: the Lead pressed Assign and nothing happened.
        var page = _w.GrantAssignPage(_lead);
        page.SelectedUserId = _employee;
        page.SelectedGrantTypeId = _w.Db.GrantTypes.Single(g => g.Key == "AdminAccess").Id;

        await page.OnPostAsync();

        page.Error.Should().NotBeNullOrEmpty();
        page.TempData["ErrorMessage"].Should().Be(page.Error, "the layout shows TempData[\"ErrorMessage\"]; Error alone is never rendered");
    }

    [Fact]
    public async Task RolesAssign_EveryRefusalReachesTheFeedbackBridge_NotJustTheNewOnes()
    {
        var page = _w.RoleAssignPage(_lead);
        page.SelectedUserId = _molAdmin;                       // more senior than a Lead
        page.SelectedRoleId = _w.TemplateId("Employee");

        await page.OnPostAsync();

        page.Error.Should().NotBeNullOrEmpty();
        page.TempData["ErrorMessage"].Should().Be(page.Error);
    }
}
