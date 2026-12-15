using System.Security.Claims;
using ShiftManager.Services;

namespace ShiftManager.Extensions;

/// <summary>
/// The "is this molecule inside the caller's grant scope" check that admin POST handlers which act on an id must repeat after the page
/// policy has passed (the policy only says the caller holds the grant somewhere, not for which molecule).
/// </summary>
public static class GrantScopeExtensions
{
    /// <summary>
    /// True when <paramref name="moleculeId"/> is one of the molecules the signed-in user may act on for <paramref name="grantKey"/>
    /// (<see cref="IGrantService.GetAccessibleMoleculeIdsForGrantAsync"/>: the grant's project, area, molecule or company scope, expanded
    /// to molecules). Fails closed: no user-id claim, no grant or an empty scope all answer false.
    /// </summary>
    public static async Task<bool> CoversMoleculeAsync(this IGrantService grants, ClaimsPrincipal user, string grantKey, int moleculeId)
    {
        var accessible = await grants.ManageableMoleculeIdsAsync(user, grantKey);
        return accessible.Contains(moleculeId);
    }

    /// <summary>
    /// D3: the molecules the signed-in user may act on for <paramref name="grantKey"/> (empty when there is no user-id claim or no grant).
    /// The POST guards ask <see cref="CoversMoleculeAsync"/> about one molecule; the GET lists of the same pages are filtered with this set,
    /// so what a page shows and what its handlers accept are the same scope.
    /// </summary>
    public static async Task<List<int>> ManageableMoleculeIdsAsync(this IGrantService grants, ClaimsPrincipal user, string grantKey)
    {
        if (!int.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
            return new List<int>();

        return await grants.GetAccessibleMoleculeIdsForGrantAsync(userId, grantKey);
    }
}
