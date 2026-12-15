using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Navigation;

/// <inheritdoc />
public class NavigationService : INavigationService
{
    private readonly IAuthorizationService _authz;
    private readonly IFeatureFlagService _flags;
    private readonly ICurrentUserService _currentUser;
    private readonly ISidebarRuleService _rules;

    public NavigationService(
        IAuthorizationService authz,
        IFeatureFlagService flags,
        ICurrentUserService currentUser,
        ISidebarRuleService rules)
    {
        _authz = authz;
        _flags = flags;
        _currentUser = currentUser;
        _rules = rules;
    }

    private int? UserIdOrNull => _currentUser.IsAuthenticated ? _currentUser.UserId : null;

    // PT-21: the layout asks for the visible navigation twice in one request - the sidebar (GetVisibleNavAsync) and the command
    // palette's data block (GetVisibleLeavesAsync) - and every policy node costs a grant evaluation. This service is scoped
    // (one per request), so the last answer is kept for the SAME caller (the same ClaimsPrincipal object) and the SAME
    // applyHideRules value and served again; anything else is evaluated afresh. Nothing outlives the request.
    private ClaimsPrincipal? _memoUser;
    private bool _memoApplyHideRules;
    private IReadOnlyList<NavNode>? _memoTree;

    public async Task<IReadOnlyList<NavNode>> GetVisibleNavAsync(ClaimsPrincipal user, bool applyHideRules = true)
    {
        if (_memoTree is not null && ReferenceEquals(_memoUser, user) && _memoApplyHideRules == applyHideRules)
            return _memoTree;

        // Sidebar hide rules (R167): the keys hidden for the CURRENT user (the same identity the grant handler authorizes).
        // Nobody signed in has no rules; a caller that wants the full map of what the user may reach (Help -> Navigation)
        // asks without them and no query is sent.
        var hiddenKeys = applyHideRules && UserIdOrNull is int userId
            ? await _rules.GetHiddenKeysForUserAsync(userId)
            : NoHiddenKeys;

        // The one filter step: flag -> hidden key -> children -> empty-hub drop -> the page's own policy.
        var tree = await NavTreeFilter.FilterAsync(
            NavRegistry.Root,
            node => AuthorizedAsync(user, node),
            flag => _flags.IsEnabled(flag, UserIdOrNull, _currentUser.CompanyId),
            hiddenKeys);

        _memoUser = user;
        _memoApplyHideRules = applyHideRules;
        _memoTree = tree;
        return tree;
    }

    public async Task<IReadOnlyList<NavNode>> GetVisibleLeavesAsync(ClaimsPrincipal user)
    {
        var tree = await GetVisibleNavAsync(user);
        var leaves = new List<NavNode>();
        void Walk(IEnumerable<NavNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.Route is not null) leaves.Add(n);
                Walk(n.ChildNodes);
            }
        }
        Walk(tree);
        return leaves;
    }

    private static readonly IReadOnlySet<string> NoHiddenKeys = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The core of P2: visibility is the page's OWN policy result, not a re-implemented check.
    /// Null policy == "any authenticated user" (the AuthorizeFolder("/") default).
    /// </summary>
    private async Task<bool> AuthorizedAsync(ClaimsPrincipal user, NavNode node)
    {
        if (node.Policy is null)
            return user.Identity?.IsAuthenticated == true;

        var result = await _authz.AuthorizeAsync(user, node.Policy);
        return result.Succeeded;
    }
}
