using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// QA-02b1 gap X1 (NT-63, RD-03): an AREA-WIDE shift type — <c>Scope = Area</c>, <c>MoleculeId</c> NULL — is written by
/// the assigners the P0-09 rule names, and by nobody else:
/// <list type="bullet">
/// <item>a sibling molecule's assigner of the SAME area writes its slot (the type has no molecule, so the rule is the
/// area check, not the molecule check);</item>
/// <item>an assigner of ANOTHER area does not;</item>
/// <item>an AssignShifts row without any scope (a self-scoped, all-null row) never counts: not for the area-wide
/// type, not for a molecule type, whatever the job type of the type.</item>
/// </list>
/// Each rule is asserted twice, at the single rule (<see cref="IShiftAssignScope.CanAssignAsync"/>) and at the
/// annotation authorizer that delegates to it, so the two cannot drift. Real SQLite, the real role templates, the real
/// <see cref="ShiftAssignScope"/> (<see cref="CalendarAnnotationWorld"/>).
/// </summary>
public sealed class AreaWideShiftTypeAssignScopeTests : IAsyncLifetime
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public Task InitializeAsync() => _world.SeedPersonasAsync();

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private static readonly CalendarRef ShiftsM1 = CalendarRef.Shifts(W.Molecule1, W.Alhut);

    private static CellAnchor Slot(int shiftTypeId) => new(ShiftsM1, AnnotationAnchorKind.ShiftSlot, W.D, shiftTypeId);

    private async Task<ShiftType> TypeAsync(int id) =>
        await _world.Db.ShiftTypes.AsNoTracking().IgnoreQueryFilters().SingleAsync(t => t.Id == id);

    private async Task<bool> RuleAllowsAsync(int userId, int shiftTypeId)
    {
        var type = await TypeAsync(shiftTypeId);
        using var caller = _world.As(userId);
        var scope = new ShiftAssignScope(caller.Db, caller.Grants, caller.Tenant,
            new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = caller.Http });
        return await scope.CanAssignAsync(userId, type);
    }

    /// <summary>The Free Text slot write the endpoint would let through: the gate answered Ok and the rule allows it.</summary>
    private async Task<bool> AuthorizerAllowsSlotWriteAsync(int userId, int shiftTypeId)
    {
        using var caller = _world.As(userId);
        var gate = await W.Authorizer(caller).AuthorizeWriteAsync(Slot(shiftTypeId), userId);
        return gate.Status == AnnotationAccessStatus.Ok && gate.Permissions.CanWriteFreeText(Slot(shiftTypeId), gate.SubjectFacts);
    }

    [Fact]
    public async Task TheAreaWideTypesOfTheFixture_AreScopeAreaWithoutAMolecule()
    {
        foreach (var id in new[] { W.AreaAlhut, W.AreaShared })
        {
            var type = await TypeAsync(id);
            type.Scope.Should().Be(ShiftScope.Area);
            type.MoleculeId.Should().BeNull("an area-wide type belongs to no molecule");
            type.AreaId.Should().Be(W.Area1);
        }
    }

    [Theory]
    [InlineData(W.AreaAlhut)]
    [InlineData(W.AreaShared)]
    public async Task ASiblingMoleculeAssigner_OfTheSameArea_MayAssignAndWriteTheAreaWideSlot(int areaWideType)
    {
        // PSiblingAssigner holds AssignShifts on Molecule 2 only; the type belongs to Area 1 (no molecule), and Molecule 2
        // is a molecule of Area 1.
        (await RuleAllowsAsync(W.PSiblingAssigner, areaWideType)).Should().BeTrue("RD-03: a molecule inside the type's area counts");
        (await AuthorizerAllowsSlotWriteAsync(W.PSiblingAssigner, areaWideType)).Should().BeTrue(
            "the annotation authorizer delegates the slot to the same rule");
    }

    [Theory]
    [InlineData(W.AreaAlhut)]
    [InlineData(W.AreaShared)]
    public async Task AnAssignerOfAnotherArea_MayNotAssignOrWriteTheAreaWideSlot(int areaWideType)
    {
        // The Template-less persona is given AssignShifts on Molecule 7, which belongs to Area 2: an assigner, but of
        // another area than the type's.
        _world.RevokeAll(W.PTemplateless, "AssignShifts");
        _world.Grant(W.PTemplateless, "AssignShifts", moleculeId: W.Molecule7NoJobTypes);

        (await RuleAllowsAsync(W.PTemplateless, areaWideType)).Should().BeFalse("Molecule 7 is not inside Area 1");
        (await AuthorizerAllowsSlotWriteAsync(W.PTemplateless, areaWideType)).Should().BeFalse();

        // The positive control: the same grant DOES cover an area-wide type of ITS OWN area (Area 2).
        var ownAreaType = new ShiftType { Key = "QA_AREA2_WIDE", Scope = ShiftScope.Area, AreaId = W.Area2, MoleculeId = null };
        using var caller = _world.As(W.PTemplateless);
        var scope = new ShiftAssignScope(caller.Db, caller.Grants, caller.Tenant,
            new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = caller.Http });
        (await scope.CanAssignAsync(W.PTemplateless, ownAreaType)).Should().BeTrue("the grant's molecule lies inside Area 2");
    }

    [Fact]
    public async Task AnAreaGrant_OfAnotherArea_MayNotAssignTheAreaWideSlot()
    {
        _world.RevokeAll(W.PTemplateless, "AssignShifts");
        _world.Grant(W.PTemplateless, "AssignShifts", areaId: W.Area2);

        (await RuleAllowsAsync(W.PTemplateless, W.AreaAlhut)).Should().BeFalse();
        (await AuthorizerAllowsSlotWriteAsync(W.PTemplateless, W.AreaAlhut)).Should().BeFalse();
    }

    [Theory]
    [InlineData(W.AreaAlhut)]
    [InlineData(W.AreaShared)]
    [InlineData(W.AlhutMorning)]
    public async Task AnAllNullAssignShiftsRow_NeverCounts_ForAnAreaWideOrAMoleculeType(int shiftTypeId)
    {
        _world.RevokeAll(W.PTemplateless, "AssignShifts");
        _world.Grant(W.PTemplateless, "AssignShifts");           // no project, area, molecule, desk or company

        (await RuleAllowsAsync(W.PTemplateless, shiftTypeId)).Should().BeFalse("a self-scoped row is never an assign right");
        (await AuthorizerAllowsSlotWriteAsync(W.PTemplateless, shiftTypeId)).Should().BeFalse();

        // The control: the same person with a REAL scope (Molecule 1) is let through for all three types, so the helpers
        // do answer "allowed" for this persona and the refusals above come from the empty scope alone.
        _world.Grant(W.PTemplateless, "AssignShifts", moleculeId: W.Molecule1);
        (await RuleAllowsAsync(W.PTemplateless, shiftTypeId)).Should().BeTrue("Molecule 1 lies in Area 1, the area of the area-wide types");
        (await AuthorizerAllowsSlotWriteAsync(W.PTemplateless, shiftTypeId)).Should().BeTrue();
    }

    [Fact]
    public async Task ADeskGrantInsideTheArea_CoversTheAreaWideType_ButNotAnotherMoleculesType()
    {
        // A desk-scoped row of Desk 1 (a desk of Molecule 1 in Area 1): RD-03 lets a grant covering a desk inside the
        // type's area count for the area-wide type; it does not reach the type of a molecule the desk is not in.
        _world.RevokeAll(W.PTemplateless, "AssignShifts");
        _world.Grant(W.PTemplateless, "AssignShifts", companyId: W.Desk1);

        (await RuleAllowsAsync(W.PTemplateless, W.AreaAlhut)).Should().BeTrue(
            "a desk grant inside the type's area is a grant covering a desk inside it (RD-03)");
        (await AuthorizerAllowsSlotWriteAsync(W.PTemplateless, W.AreaAlhut)).Should().Be(
            await RuleAllowsAsync(W.PTemplateless, W.AreaAlhut), "the authorizer follows the one rule");
        (await RuleAllowsAsync(W.PTemplateless, W.M2Alhut)).Should().BeFalse("Desk 1 is not a desk of Molecule 2");
    }
}
