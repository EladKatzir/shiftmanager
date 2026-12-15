using System.Security.Claims;
using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Navigation;

/// <summary>
/// Builds the per-user domain-hub navigation by deriving each node's visibility from its
/// destination page's authorization policy (P2 — visibility == access). This is the only
/// navigation; the legacy sidebar and the FF_NEW_NAV gate were retired at ship.
/// </summary>
public interface INavigationService
{
    /// <summary>
    /// The navigation tree filtered to what this user may see (groups with no visible child are dropped). With
    /// <paramref name="applyHideRules"/> (the default) the Owner's sidebar hide rules (R167) are applied as well: hidden items
    /// are not listed, but nothing about authorization changes - a hidden page still opens by its URL. Pass <c>false</c> for a
    /// surface that must show everything the user may reach (Help -> Navigation, Q3).
    /// </summary>
    Task<IReadOnlyList<NavNode>> GetVisibleNavAsync(ClaimsPrincipal user, bool applyHideRules = true);

    /// <summary>Flat list of every visible, route-bearing node — for the Ctrl-K command palette. Honours the hide rules.</summary>
    Task<IReadOnlyList<NavNode>> GetVisibleLeavesAsync(ClaimsPrincipal user);
}
