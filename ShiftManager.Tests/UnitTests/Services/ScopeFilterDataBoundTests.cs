using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-1 / C41 (QA-01 D-1): <see cref="IScopeFilterService.ValidateScopeAccessAsync"/> for a CONCRETE molecule or area.
/// A data endpoint must answer exactly for the calendars the corresponding PAGE offers the caller, and never for
/// another Project:
/// <list type="bullet">
/// <item>Shifts = <see cref="ShiftCalendarAccess"/> (ViewShifts reach plus the ACTIVE desk's molecule);</item>
/// <item>Chores = ViewChores ∪ AssignChores ∪ the ACTIVE desk's molecule (Chores page);</item>
/// <item>On-Call = the areas the On-Call page offers (ViewAllAreas: every active area; else the home desk's area plus the
/// area of any grant row), here Project-bounded;</item>
/// <item>the Project bound = the Project of the caller's ACTIVE, switcher-aware desk — for everyone, the Owner included.</item>
/// </list>
/// A Director / AreaAdmin role claim or a <c>View*Molecule</c> grant of any scope level opens nothing by itself.
/// Real SQLite, two Projects (<see cref="CalendarAnnotationWorld"/>), the real grant, hierarchy and tenant services.
/// </summary>
public sealed class ScopeFilterDataBoundTests : IAsyncLifetime
{
    /// <summary>An AreaAdmin (role template 10) of Area 1, home Desk1 (Molecule 1).</summary>
    private const int AreaAdmin = 90;

    /// <summary>A ViewShiftsArea holder whose HOME is Area 2 (Desk7) but whose grant reaches Area 1: the legacy scope
    /// switcher offers it its own area only.</summary>
    private const int AreaGrantHolderHomeArea2 = 91;

    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
        _world.Db.Users.Add(new AppUser
        {
            Id = AreaAdmin,
            CompanyId = W.Desk1,
            Email = "u90@fx1.test",
            DisplayName = "Area Admin",
            IsActive = true,
            DoesShifts = true,
            DoesChores = true,
            AccountType = AccountType.Standard,
            JobTypeId = W.Alhut,
            Role = UserRole.AreaAdmin,
            Rank = MilitaryRank.Seren,
            RoleTemplateId = 10
        });
        _world.Db.Users.Add(new AppUser
        {
            Id = AreaGrantHolderHomeArea2,
            CompanyId = W.Desk7,
            Email = "u91@fx1.test",
            DisplayName = "Area Grant Holder",
            IsActive = true,
            DoesShifts = true,
            DoesChores = true,
            AccountType = AccountType.Standard,
            JobTypeId = W.Alhut,
            Role = UserRole.Employee,
            Rank = MilitaryRank.Seren,
            RoleTemplateId = 10
        });
        await _world.Db.SaveChangesAsync();
        var grants = new GrantService(_world.Db, new HierarchyService(_world.Db), Mock.Of<IAuditLogService>());
        await grants.ApplyAutoGrantsAsync(AreaGrantHolderHomeArea2, 10, new GrantScope(
            ProjectId: W.Project1, AreaId: W.Area1));
        await grants.ApplyAutoGrantsAsync(AreaAdmin, 10, new GrantScope(
            ProjectId: W.Project1, AreaId: W.Area1, MoleculeId: W.Molecule1, CompanyId: W.Desk1, JobTypeId: W.Alhut));
        _world.Db.ChangeTracker.Clear();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private async Task<bool> CanAsync(int userId, string scopeType, int scopeId, string calendar,
        int? switchedDesk = null, string? roleClaim = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        if (roleClaim is not null)
            caller.WithRole(roleClaim);
        return await FxScopeHelpers.ScopeFilter(caller).ValidateScopeAccessAsync(scopeType, scopeId, calendar);
    }

    // ---- Shifts: ShiftCalendarAccess + the Project bound ------------------------------------------------------------

    [Theory]
    // The observed leaks (QA-01 D-1): a Project-2 molecule, and an in-Project molecule the page does not offer.
    [InlineData(W.Owner, null, null, W.Molecule4, false)]                 // Project-1 Owner -> Project 2
    [InlineData(W.POwner, null, null, W.Molecule4, false)]
    [InlineData(W.PMoleculeAdmin, null, null, W.Molecule4, false)]        // moladmin_oren: ViewShiftsMolecule opens any molecule
    [InlineData(W.POtherMoleculeAdmin, null, null, W.Molecule4, false)]   // moladmin_ella
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Molecule4, false)]        // areaadmin: role claim + area-wide grant
    [InlineData(W.Employee, null, "Director", W.Molecule4, false)]        // dir_alhut: the Director role claim
    [InlineData(W.Employee, null, "AreaAdmin", W.Molecule4, false)]
    [InlineData(W.PMoleculeAdmin, null, null, W.Molecule2, false)]        // same Project, a molecule the page does not offer
    [InlineData(W.PMoleculeAdmin, null, null, W.Molecule6Tech, false)]
    [InlineData(W.PMoleculeAdmin, null, null, W.Molecule7NoJobTypes, false)]
    [InlineData(W.POtherMoleculeAdmin, null, null, W.Molecule1, false)]
    [InlineData(W.Employee, null, "Director", W.Molecule2, false)]
    [InlineData(W.Employee, null, "Director", W.Molecule6Tech, false)]
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Molecule7NoJobTypes, false)] // another area of the same Project
    // The allowed side: own molecule, the page's reach, area-wide roles inside their area, the Owner inside its Project.
    [InlineData(W.Employee, null, null, W.Molecule1, true)]
    [InlineData(W.Employee, null, null, W.Molecule2, false)]
    [InlineData(W.Employee, null, "Director", W.Molecule1, true)]
    [InlineData(W.PMoleculeAdmin, null, null, W.Molecule1, true)]
    [InlineData(W.POtherMoleculeAdmin, null, null, W.Molecule2, true)]
    [InlineData(W.M2ShiftViewer, null, null, W.Molecule1, true)]
    [InlineData(W.M2ShiftViewer, null, null, W.Molecule2, true)]
    [InlineData(W.M2ShiftViewer, null, null, W.Molecule6Tech, false)]
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Molecule1, true)]
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Molecule2, true)]
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Molecule6Tech, true)]
    [InlineData(W.Owner, null, null, W.Molecule1, true)]
    [InlineData(W.Owner, null, null, W.Molecule2, true)]
    [InlineData(W.Owner, null, null, W.Molecule6Tech, true)]
    [InlineData(W.Owner, null, null, W.Molecule7NoJobTypes, true)]
    [InlineData(W.Owner, null, null, W.Molecule8Inactive, false)]         // an inactive molecule is never offered
    [InlineData(W.Owner, W.Desk4, null, W.Molecule4, true)]               // an Owner who selected a Project-2 desk is bound to Project 2
    [InlineData(W.Owner, W.Desk4, null, W.Molecule1, false)]
    [InlineData(W.P2User, null, null, W.Molecule4, true)]
    [InlineData(W.P2User, null, null, W.Molecule1, false)]
    [InlineData(W.MultiDesk, null, null, W.Molecule1, true)]
    [InlineData(W.MultiDesk, W.Desk7, null, W.Molecule7NoJobTypes, true)] // a switched member: the ACTIVE desk's molecule
    [InlineData(W.MultiDesk, W.Desk7, null, W.Molecule1, false)]          // ... and no longer the home desk's (the page offers only the active one)
    [InlineData(W.PTechEmployee, null, null, W.Molecule6Tech, true)]
    [InlineData(W.Employee, null, null, 999, false)]
    public async Task Shifts_MoleculeData_AnswersExactlyForTheMoleculesTheShiftsPageOffers_InTheCallersProject(
        int userId, int? switchedDesk, string? roleClaim, int moleculeId, bool expected)
    {
        (await CanAsync(userId, "molecule", moleculeId, "shifts", switchedDesk, roleClaim)).Should().Be(expected);
    }

    // ---- Chores: ViewChores ∪ AssignChores ∪ the active desk's molecule + the Project bound ---------------------------

    [Theory]
    [InlineData(W.Owner, null, null, W.Molecule4, false)]
    [InlineData(W.POwner, null, null, W.Molecule4, false)]
    [InlineData(W.Employee, null, "Director", W.Molecule4, false)]        // dir_alhut GetChoresData?moleculeId=<Project 2>
    [InlineData(W.Employee, null, "Director", W.Molecule2, false)]        // in-Project, not offered by the Chores page
    [InlineData(W.Employee, null, "AreaAdmin", W.Molecule4, false)]
    [InlineData(W.PMoleculeAdmin, null, null, W.Molecule4, false)]
    [InlineData(W.ChoreAssigner, null, null, W.Molecule4, false)]
    [InlineData(W.AreaChoreViewer, null, null, W.Molecule4, false)]
    [InlineData(W.Employee, null, null, W.Molecule1, true)]
    [InlineData(W.Employee, null, null, W.Molecule2, false)]
    [InlineData(W.Employee, null, "Director", W.Molecule1, true)]
    [InlineData(W.ChoreAssigner, null, null, W.Molecule1, true)]          // own molecule
    [InlineData(W.ChoreAssigner, null, null, W.Molecule2, true)]          // AssignChores at Molecule 2
    [InlineData(W.ChoreAssigner, null, null, W.Molecule6Tech, false)]
    [InlineData(W.AreaChoreViewer, null, null, W.Molecule7NoJobTypes, true)] // own molecule
    [InlineData(W.AreaChoreViewer, null, null, W.Molecule1, true)]        // ViewChores at Area 1 ...
    [InlineData(W.AreaChoreViewer, null, null, W.Molecule2, true)]
    [InlineData(W.AreaChoreViewer, null, null, W.Molecule6Tech, true)]
    [InlineData(W.AreaChoreViewer, null, null, W.Molecule8Inactive, false)]
    [InlineData(W.Owner, null, null, W.Molecule1, true)]
    [InlineData(W.Owner, null, null, W.Molecule7NoJobTypes, true)]
    [InlineData(W.Owner, null, null, W.Molecule8Inactive, false)]
    [InlineData(W.Owner, W.Desk4, null, W.Molecule4, true)]
    [InlineData(W.Owner, W.Desk4, null, W.Molecule1, false)]
    [InlineData(W.P2User, null, null, W.Molecule4, true)]
    [InlineData(W.P2User, null, null, W.Molecule1, false)]
    [InlineData(W.MultiDesk, W.Desk7, null, W.Molecule7NoJobTypes, true)] // C35: a switched member's own molecule is the ACTIVE desk's
    [InlineData(W.MultiDesk, W.Desk7, null, W.Molecule1, false)]
    [InlineData(W.MultiDesk, null, null, W.Molecule7NoJobTypes, false)]
    public async Task Chores_MoleculeData_AnswersExactlyForTheMoleculesTheChoresPageOffers_InTheCallersProject(
        int userId, int? switchedDesk, string? roleClaim, int moleculeId, bool expected)
    {
        (await CanAsync(userId, "molecule", moleculeId, "chores", switchedDesk, roleClaim)).Should().Be(expected);
    }

    // ---- On-Call: the areas the On-Call page offers, Project-bounded --------------------------------------------------

    [Theory]
    [InlineData(W.Owner, null, null, W.Area3, false)]                     // the Owner reads Project 2's On-Call data today
    [InlineData(W.Employee, null, "Director", W.Area3, false)]
    [InlineData(W.Employee, null, "AreaAdmin", W.Area3, false)]
    [InlineData(W.Employee, null, "Director", W.Area2, false)]            // in-Project, not offered
    [InlineData(W.AreaViewer, null, null, W.Area3, false)]                // ViewAllAreas: the page lists Project 2's area (DEF-OCAREA); the data is bounded
    [InlineData(W.Owner, null, null, W.Area1, true)]
    [InlineData(W.Owner, null, null, W.Area2, true)]
    [InlineData(W.Owner, null, null, W.Area4Inactive, false)]
    [InlineData(W.Owner, W.Desk4, null, W.Area3, true)]
    [InlineData(W.Owner, W.Desk4, null, W.Area1, false)]
    [InlineData(W.AreaViewer, null, null, W.Area1, true)]
    [InlineData(W.AreaViewer, null, null, W.Area2, true)]
    [InlineData(W.AreaViewer, null, null, W.Area4Inactive, false)]
    [InlineData(W.Employee, null, null, W.Area1, true)]                   // the home desk's area
    [InlineData(W.Employee, null, null, W.Area2, false)]
    [InlineData(W.Employee, null, null, W.Area3, false)]
    [InlineData(W.OnCallEditor, null, null, W.Area2, true)]               // home desk Desk7 -> Area 2
    [InlineData(W.OnCallEditor, null, null, W.Area1, false)]              // its grant row has a MoleculeId, no AreaId: the page does not offer Area 1
    [InlineData(W.AreaChoreViewer, null, null, W.Area2, true)]
    [InlineData(W.AreaChoreViewer, null, null, W.Area1, true)]            // a grant row WITH an AreaId: the page offers it (DEF-OCAREA, wider than the resolver)
    [InlineData(W.AreaChoreViewer, null, null, W.Area3, false)]
    [InlineData(W.P2User, null, null, W.Area3, true)]
    [InlineData(W.P2User, null, null, W.Area1, false)]
    public async Task OnCall_AreaData_AnswersExactlyForTheAreasTheOnCallPageOffers_InTheCallersProject(
        int userId, int? switchedDesk, string? roleClaim, int areaId, bool expected)
    {
        (await CanAsync(userId, "area", areaId, "oncall", switchedDesk, roleClaim)).Should().Be(expected);
    }

    // The eligible-users-for-on-duty endpoint asks about a MOLECULE with the on-call calendar type: it follows the area.
    [Theory]
    [InlineData(W.Employee, null, "Director", W.Molecule4, false)]
    [InlineData(W.Owner, null, null, W.Molecule4, false)]
    [InlineData(W.Employee, null, "Director", W.Molecule7NoJobTypes, false)] // Area 2 is not offered
    [InlineData(W.Employee, null, null, W.Molecule1, true)]               // the home desk's area offers its molecules
    [InlineData(W.AreaViewer, null, null, W.Molecule7NoJobTypes, true)]
    [InlineData(W.AreaViewer, null, null, W.Molecule4, false)]
    public async Task OnCall_MoleculeData_FollowsTheMoleculesArea(int userId, int? switchedDesk, string? roleClaim,
        int moleculeId, bool expected)
    {
        (await CanAsync(userId, "molecule", moleculeId, "oncall", switchedDesk, roleClaim)).Should().Be(expected);
    }

    // ---- other callers of the same method (legacy Day/Week/Month pages) ----------------------------------------------

    [Theory]
    [InlineData(W.Owner, W.Area3, false)]
    [InlineData(W.Owner, W.Area1, true)]
    public async Task ShiftsAreaScope_IsBoundedByTheProject(int userId, int areaId, bool expected)
    {
        (await CanAsync(userId, "area", areaId, "shifts")).Should().Be(expected);
    }

    // The legacy Day/Week/Month scope switcher offers `scope=area` WITHOUT an id (the caller's own area, resolved from the
    // home desk's hierarchy path). A concrete area id is therefore a hand-made request: only the caller's own area (with the
    // View{Type}Area grant) and, for the Owner, any area of its Project (DEF-PRJ) answer - another area of the SAME Project
    // does not (security review I-1; Area 1 and Area 2 are both in Project 1).
    [Theory]
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Area1, true)]                  // own area
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Area2, false)]                 // another area of the same Project (I-1)
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Area3, false)]                 // another Project
    [InlineData(AreaAdmin, null, "AreaAdmin", W.Area4Inactive, false)]
    [InlineData(AreaGrantHolderHomeArea2, null, null, W.Area2, true)]          // own (home) area
    [InlineData(AreaGrantHolderHomeArea2, null, null, W.Area1, false)]         // the grant reaches Area 1, the switcher offers Area 2 only
    [InlineData(W.Employee, null, "Director", W.Area1, false)]                 // a role claim alone opens nothing
    [InlineData(W.Employee, null, "Director", W.Area2, false)]
    [InlineData(W.Owner, null, null, W.Area1, true)]
    [InlineData(W.Owner, null, null, W.Area2, true)]                           // the Owner, inside its Project (DEF-PRJ)
    [InlineData(W.Owner, null, null, W.Area3, false)]
    [InlineData(W.Owner, null, null, W.Area4Inactive, false)]
    [InlineData(W.Owner, W.Desk4, null, W.Area3, true)]                        // the Owner's selected desk moves its Project
    [InlineData(W.Owner, W.Desk4, null, W.Area1, false)]
    public async Task LegacyAreaScope_WithAConcreteArea_IsTheCallersOwnArea_OrTheOwnersProject(
        int userId, int? switchedDesk, string? roleClaim, int areaId, bool expected)
    {
        (await CanAsync(userId, "area", areaId, "shifts", switchedDesk, roleClaim)).Should().Be(expected);
    }

    [Fact]
    public async Task AnUnknownCalendarType_WithAConcreteMolecule_IsRefused()
    {
        (await CanAsync(W.Owner, "molecule", W.Molecule1, "payroll")).Should().BeFalse("only a calendar with a page rule can answer");
    }

    // M-5: a switcher cookie for a desk the caller is NOT a member of (no MemberCompanyIds entry) is ignored by the tenant
    // resolver, so the Project bound and the own-molecule rule keep following the login desk.
    [Theory]
    [InlineData(W.Employee, W.Desk4, W.Molecule4, false)]                     // Project 2 desk forged: nothing opens
    [InlineData(W.Employee, W.Desk3, W.Molecule2, false)]                     // a sibling molecule's desk forged: not the own molecule
    [InlineData(W.Employee, W.Desk3, W.Molecule1, true)]                      // the login desk's molecule still answers
    public async Task AForgedSwitcherCookie_ChangesNothing(int userId, int forgedDesk, int moleculeId, bool expected)
    {
        using var caller = _world.As(userId);
        caller.Http.Request.Headers["Cookie"] = $"member_selected_company={forgedDesk}";
        (await FxScopeHelpers.ScopeFilter(caller).ValidateScopeAccessAsync("molecule", moleculeId, "shifts"))
            .Should().Be(expected);
    }

    [Fact]
    public async Task TheBound_NeverChangesTheMineAndCompanyScopes()
    {
        (await CanAsync(W.Employee, "mine", 0, "shifts")).Should().BeTrue();
        (await CanAsync(W.Employee, "company", 0, "shifts")).Should().BeTrue();
    }
}
