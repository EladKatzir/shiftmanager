using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// L1 (release 6.3.0 open item): <see cref="ShiftTypeEditPolicy"/> asked the grant service for an Area-scope shift type with only the
/// type's area id, and <c>GrantService.MatchesAnyGrant</c>'s own-molecule fallback does not look at the area, so a holder of a
/// MOLECULE-scoped EditShiftTypes right (Lead, BRDirector, Director templates) could edit, rename, re-time, colour, hide or delete the
/// Area-scope shift types of ANY area. An Area-scope type is "cross-molecule, AreaAdmin-level management only": the edit now also
/// needs a grant that really reaches the type's area (an Area grant on that area, or a Project grant on the area's project). The
/// check can only take a yes away, never add one. Real SQLite, real grant service (ShiftAssignScopeWorld).
/// </summary>
public sealed class ShiftTypeEditPolicyAreaScopeTests : IDisposable
{
    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    private void GrantEdit(int userId, int? projectId = null, int? areaId = null, int? moleculeId = null, int? jobTypeId = null)
    {
        var type = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == "EditShiftTypes");
        if (!_world.Db.GrantTypes.Any(g => g.Id == type.Id))
            _world.Db.GrantTypes.Add(type);
        _world.Db.Grants.Add(new Grant
        {
            UserId = userId,
            GrantTypeId = type.Id,
            ProjectId = projectId,
            AreaId = areaId,
            MoleculeId = moleculeId,
            JobTypeId = jobTypeId,
            CanOwn = true
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task<bool> CanEditAsync(int userId, int shiftTypeId)
    {
        using var scope = _world.As(userId);
        var policy = new ShiftTypeEditPolicy(scope.Services.GetRequiredService<IGrantService>(), scope.Db,
            scope.Services.GetRequiredService<ITenantResolver>());
        var shiftType = await scope.Db.ShiftTypes.AsNoTracking().SingleAsync(s => s.Id == shiftTypeId);
        return (await policy.CanEditAsync(userId, shiftType)).Allowed;
    }

    // ---- the gap: a molecule-scoped holder must not edit an Area-scope type ---------------------------------------------

    [Theory]
    [InlineData(W.StAreaWithMol)]   // Area 1, created by a Molecule 1 user (the molecule id is only the creator's)
    [InlineData(W.StAreaNoMol)]     // Area 1
    [InlineData(W.StAreaShared)]    // Area 1, shared across job types
    [InlineData(W.StArea2)]         // Area 2 (the holder's molecule is in Area 1)
    public async Task AMoleculeScopedHolder_CannotEditAnAreaScopeType(int areaTypeId)
    {
        GrantEdit(W.M1Admin, moleculeId: W.Molecule1);

        (await CanEditAsync(W.M1Admin, areaTypeId)).Should().BeFalse(
            "a Molecule-scope grant does not reach an Area-scope shift type (AreaAdmin-level management only)");
    }

    [Fact]
    public async Task AMoleculeScopedHolder_StillEditsTheMoleculeScopeTypesOfTheirOwnMolecule()
    {
        GrantEdit(W.M1Admin, moleculeId: W.Molecule1);

        (await CanEditAsync(W.M1Admin, W.StM1)).Should().BeTrue("the molecule right is unchanged for molecule-scope types");
        (await CanEditAsync(W.M1Admin, W.StM2)).Should().BeFalse("another molecule's type stays refused (M-3, pinned elsewhere too)");
    }

    // ---- the grants that DO reach an area keep working --------------------------------------------------------------------

    [Theory]
    [InlineData(W.StAreaWithMol, true)]
    [InlineData(W.StAreaNoMol, true)]
    [InlineData(W.StAreaShared, true)]
    [InlineData(W.StArea2, false)]  // another area
    public async Task AnAreaGrantHolder_EditsTheTypesOfThatAreaOnly(int areaTypeId, bool allowed)
    {
        GrantEdit(W.AreaAdmin, areaId: W.Area1);

        (await CanEditAsync(W.AreaAdmin, areaTypeId)).Should().Be(allowed);
    }

    [Theory]
    [InlineData(W.StAreaNoMol)]     // Area 1 is in Project 1
    [InlineData(W.StArea2)]         // Area 2 is in Project 1
    public async Task AProjectGrantHolder_EditsTheAreaTypesOfAnAreaInThatProject(int areaTypeId)
    {
        GrantEdit(W.Project1Holder, projectId: W.Project1);

        (await CanEditAsync(W.Project1Holder, areaTypeId)).Should().BeTrue("a Project grant covers the areas of that project");
    }

    [Fact]
    public async Task AProjectGrantOfAnotherProject_DoesNotReachTheArea()
    {
        // Area 1 and Area 2 are in Project 1; a Project 2 grant (the holder's own desk is in Project 1) reaches neither.
        GrantEdit(W.ForeignProjectHolder, projectId: W.Project2);

        (await CanEditAsync(W.ForeignProjectHolder, W.StAreaNoMol)).Should().BeFalse();
        (await CanEditAsync(W.ForeignProjectHolder, W.StArea2)).Should().BeFalse();
    }

    [Fact]
    public async Task ASelfScopedGrant_NeverReachesAnAreaType()
    {
        GrantEdit(W.SelfHolder);

        (await CanEditAsync(W.SelfHolder, W.StAreaNoMol)).Should().BeFalse();
    }
}
