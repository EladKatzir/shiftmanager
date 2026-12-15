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
        if (!int.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
            return false;

        var accessible = await grants.GetAccessibleMoleculeIdsForGrantAsync(userId, grantKey);
        return accessible.Contains(moleculeId);
    }
}
