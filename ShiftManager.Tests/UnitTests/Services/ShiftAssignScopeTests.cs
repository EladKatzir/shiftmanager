using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// P0-09 (DEF-AES): <see cref="IShiftAssignScope"/> owns WHO may assign or clear a shift type (its own scope and job
/// type — never the caller's desk, never an all-null scope) and WHICH desk a new instance is stamped on. Real SQLite,
/// real GrantService / HierarchyService / TenantResolver (<see cref="ShiftAssignScopeWorld"/>).
/// </summary>
public sealed class ShiftAssignScopeTests
{
    private static Task<ShiftType> TypeAsync(ShiftAssignScopeWorld w, int id)
        => w.Db.ShiftTypes.AsNoTracking().SingleAsync(s => s.Id == id);

    // ================================ CanAssignAsync ================================

    [Theory]
    // AdminAccess: accepted as unscoped (RD-04).
    [InlineData(Admin, StM2, true)]
    [InlineData(Admin, StArea2, true)]
    // A type with a CompanyId is checked as a company FIRST, even when its Scope says Molecule (ShiftScopeRedesign
    // leftovers): the molecule grant cascades to DeskA2; the DeskA1 department lead would pass the molecule rule
    // (RD-11) but not the company check.
    [InlineData(M1Admin, StCompanyA2, true)]
    [InlineData(DeptLead, StCompanyA2, false)]
    [InlineData(M2Admin, StCompanyA2, false)]
    // Molecule scope: own molecule yes, foreign molecule no.
    [InlineData(M1Admin, StM1, true)]
    [InlineData(M1Admin, StM2, false)]
    [InlineData(M2Admin, StM2, true)]
    // RD-11: a desk-scoped (SameAsRole) grant reaches molecule-wide types of the desk's molecule only.
    [InlineData(DeptLead, StM1, true)]
    [InlineData(DeptLead, StM2, false)]
    // RD-11 job-type compatibility (grant job type null or equal): a job-typed desk grant does not reach another job
    // type nor a type without a job type (R78; GrantService's company + job-type rule says the same).
    [InlineData(AlhutDeskLead, StM1, true)]
    [InlineData(AlhutDeskLead, StM1Text, false)]
    [InlineData(AlhutDeskLead, StM1Shared, false)]
    // Molecule grant restricted to a job type: mismatch denied. A type WITHOUT a job type is covered, because the
    // molecule branch delegates to HasGrantWithScopeAsync, whose rule flags a mismatch only when both sides carry a
    // job type (R78 escape clause: GrantService semantics followed, not changed).
    [InlineData(AlhutLead, StM1, true)]
    [InlineData(AlhutLead, StM1Text, false)]
    [InlineData(AlhutLead, StM1Shared, true)]
    // Pins current GrantService behaviour; owner decision C14; a GrantService fix turns this row red. The latent
    // job-type clause of HasGrantWithScopeAsync (GrantService.cs:276-280) returns true for a row whose job type equals
    // the requested one and that has no CompanyId, without consulting its MoleculeId / AreaId / ProjectId — so a
    // Molecule-1 Alhut grant authorizes a Molecule-2 Alhut type through the delegated molecule branch (R80).
    [InlineData(AlhutLead, StM2, true)]
    // RD-03 area types: any AssignShifts grant whose scope covers the area or a molecule/desk inside it.
    [InlineData(M2Admin, StAreaWithMol, true)]   // sibling molecule of the creator molecule
    [InlineData(M2Admin, StAreaNoMol, true)]
    [InlineData(M1Admin, StAreaNoMol, true)]
    [InlineData(AreaAdmin, StAreaNoMol, true)]
    [InlineData(DeptLead, StAreaNoMol, true)]    // desk inside the area
    [InlineData(Project1Holder, StAreaNoMol, true)]  // Project row = the AREA's project
    [InlineData(ForeignProjectHolder, StAreaNoMol, false)] // Project 2 row, although the holder's own desk is in Project 1
    [InlineData(OtherAreaAdmin, StAreaNoMol, false)]
    [InlineData(OtherAreaAdmin, StAreaWithMol, false)]
    [InlineData(OtherAreaAdmin, StArea2, true)]
    [InlineData(M1Admin, StArea2, false)]
    // The explicit area query applies R78's job-type line literally: a job-typed row does not reach a type without one.
    [InlineData(AlhutLead, StAreaShared, false)]
    [InlineData(AreaAdmin, StAreaShared, true)]
    // Self-scoped (all-null) rows never count; no grant, no right.
    [InlineData(SelfHolder, StM1, false)]
    [InlineData(SelfHolder, StAreaNoMol, false)]
    [InlineData(NoGrant, StM1, false)]
    public async Task CanAssign_FollowsTheShiftTypesOwnScopeAndJobType(int actor, int shiftTypeId, bool expected)
    {
        using var w = Create();
        using var req = w.As(actor);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        var allowed = await scope.CanAssignAsync(actor, await TypeAsync(w, shiftTypeId));

        allowed.Should().Be(expected);
    }

    [Theory]
    [InlineData(M1Admin)]
    [InlineData(AreaAdmin)]
    [InlineData(Project1Holder)]
    [InlineData(SelfHolder)]
    public async Task CanAssign_ATypeWithNeitherCompanyMoleculeNorArea_IsDenied_ToEveryGrantHolder(int actor)
    {
        using var w = Create();
        using var req = w.As(actor);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.CanAssignAsync(actor, NoScopeType())).Should().BeFalse("there is no scope to be authorized in (never an all-null scope)");
    }

    [Theory]
    [InlineData(M1Admin, Molecule1, Alhut, true)]
    [InlineData(M1Admin, Molecule2, Alhut, false)]
    [InlineData(DeptLead, Molecule1, Alhut, true)]     // RD-11
    [InlineData(DeptLead, Molecule2, Alhut, false)]
    [InlineData(AreaAdmin, Molecule2, Alhut, true)]
    [InlineData(AlhutLead, Molecule1, Text, false)]
    [InlineData(AlhutLead, Molecule1, null, true)]     // GrantService molecule rule (see CanAssign above)
    [InlineData(AlhutDeskLead, Molecule1, null, false)] // desk rule: job-typed row vs a board without a job type
    [InlineData(Admin, Molecule4, Alhut, true)]
    [InlineData(NoGrant, Molecule1, Alhut, false)]
    [InlineData(SelfHolder, Molecule1, Alhut, false)]
    public async Task CanAssignForCalendar_IsTheMoleculeBoardRule(int actor, int moleculeId, int? jobTypeId, bool expected)
    {
        using var w = Create();
        using var req = w.As(actor);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.CanAssignForCalendarAsync(actor, moleculeId, jobTypeId)).Should().Be(expected);
    }

    // ================================ ResolveInstanceCompanyIdAsync ================================

    [Fact]
    public async Task Stamp_CompanyScopedType_IsTheTypesOwnDesk_WhoeverActs()
    {
        using var w = Create();
        using var req = w.As(M2Admin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StCompanyA2), M2Admin, EmpB2))
            .Should().Be(DeskA2);
    }

    [Fact]
    public async Task Stamp_MoleculeType_ActorsActiveDeskInsideTheMolecule_WinsOverTheAssignee()
    {
        using var w = Create();
        using var req = w.As(M1Admin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM1), M1Admin, EmpA2))
            .Should().Be(DeskA1, "the actor's own desk belongs to the molecule, so it is stamped (unchanged from today)");
    }

    [Fact]
    public async Task Stamp_SwitchedMultiDeskMember_StampsTheActiveDesk_NotTheLoginDesk()
    {
        using var w = Create();
        using var req = w.As(MultiDesk, switchedDesk: DeskA2);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM1), MultiDesk, null))
            .Should().Be(DeskA2, "the switcher-aware active desk (ITenantResolver) is stamped, not the login-claim desk DeskA1");
    }

    [Fact]
    public async Task Stamp_ActorWhoIsNotTheRequestUser_UsesTheActorsHomeDesk()
    {
        using var w = Create();
        using var req = w.As(MultiDesk, switchedDesk: DeskA2);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM1), M1Admin, null))
            .Should().Be(DeskA1, "the request's switched desk belongs to the request user, not to another actor");
    }

    [Fact]
    public async Task Stamp_WithoutAnHttpContext_UsesTheActorsHomeDesk()
    {
        using var w = Create();
        var services = new ServiceCollection();
        var accessor = new HttpContextAccessor();
        services.AddSingleton<IHttpContextAccessor>(accessor);
        services.AddSingleton<ITenantResolver>(new TenantResolver(accessor));
        services.AddSingleton(w.Db);
        services.AddSingleton<IGrantService>(w.Grants);
        RegisterShiftAssignScope(services);
        using var sp = services.BuildServiceProvider();
        var scope = sp.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM1), MultiDesk, null))
            .Should().Be(DeskA1);
    }

    [Fact]
    public async Task Stamp_ClaimDeskOutsideTheMolecule_AssigneesHomeDeskInsideIt_IsStamped()
    {
        using var w = Create();
        using var req = w.As(AreaAdmin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM2), AreaAdmin, EmpB2))
            .Should().Be(DeskB2, "the actor's desk (DeskA1) is outside Molecule 2 — today's mis-stamp — so the assignee's desk is used");
    }

    [Fact]
    public async Task Stamp_ClaimDeskOutsideTheMolecule_NoAssignee_FallsBackToTheLowestIdNonHeadquartersDesk()
    {
        using var w = Create();
        using var req = w.As(AreaAdmin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM2), AreaAdmin, null))
            .Should().Be(DeskB1, "HqM2 has the lowest id but headquarters desks are excluded from Justice (R78)");
    }

    [Fact]
    public async Task Stamp_ActorAndAssigneeBothOutsideTheMolecule_FallsBack()
    {
        using var w = Create();
        using var req = w.As(AreaAdmin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM2), AreaAdmin, EmpC))
            .Should().Be(DeskB1);
    }

    [Fact]
    public async Task Stamp_HeadquartersOnlyMolecule_FallsBackToItsLowestIdDesk()
    {
        using var w = Create();
        using var req = w.As(AreaAdmin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM5), AreaAdmin, null))
            .Should().Be(HqM5, "only when the molecule has no non-HQ desk is an HQ desk used");
    }

    [Fact]
    public async Task Stamp_AreaType_ActorsDeskAnywhereInTheArea_IsStamped_NotBoundToTheCreatorMolecule()
    {
        using var w = Create();
        using var req = w.As(M2Admin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StAreaWithMol), M2Admin, null))
            .Should().Be(DeskB1, "an area type is bounded by its area (Molecule 2 is in Area 1), not by the creator's Molecule 1");
    }

    [Fact]
    public async Task Stamp_AreaType_ActorOutsideTheArea_AssigneeInside_IsStamped()
    {
        using var w = Create();
        using var req = w.As(Project1Holder);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StAreaNoMol), Project1Holder, EmpB2))
            .Should().Be(DeskB2);
    }

    [Fact]
    public async Task Stamp_AreaType_ActorAndAssigneeOutsideTheArea_FallsBackToTheAreasLowestIdNonHqDesk()
    {
        using var w = Create();
        using var req = w.As(Project1Holder);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StAreaNoMol), Project1Holder, EmpP2))
            .Should().Be(DeskA1);
    }

    [Fact]
    public async Task Stamp_TypeWithNoScope_ResolvesToNoDesk()
    {
        using var w = Create();
        using var req = w.As(Admin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(NoScopeType(), Admin, EmpA1))
            .Should().BeNull("there is no scope to stamp inside; callers must refuse to create the instance");
    }

    [Fact]
    public async Task Stamp_MoleculeWithoutAnyDesk_ResolvesToNoDesk_EvenWhenActorAndAssigneeHaveDesks()
    {
        using var w = Create();
        using var req = w.As(Admin);
        var scope = req.Services.GetRequiredService<IShiftAssignScope>();

        (await scope.ResolveInstanceCompanyIdAsync(await TypeAsync(w, StM6), Admin, EmpA1))
            .Should().BeNull("no desk lies inside Molecule 6, and a desk outside it must never be defaulted");
    }
}
