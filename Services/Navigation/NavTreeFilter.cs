using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Navigation;

/// <summary>
/// THE one algorithm that turns the full navigation tree into what a person's sidebar shows (PT-19, R167). Order of the
/// checks, per node: feature flag, hidden key, children, empty-hub drop, then the page's own authorization policy. It is a set
/// of pure functions: authorization and flags come in as delegates, so the sidebar (<see cref="NavigationService"/>), the
/// command palette and the "preview as user" of the rules editor all run exactly this code with their own delegates.
///
/// <para><b>Hiding.</b> A key in <c>hiddenKeys</c> hides that node; a hidden hub or subgroup hides everything below it. Keys are
/// <see cref="NavNode.LocKey"/> values compared ordinally; a key that matches no node is ignored. Hiding is cosmetic and only
/// ever subtracts: it never makes a page visible, and a hidden node is not even asked for authorization.</para>
///
/// <para><b>The lockout guard (PD-2).</b> <see cref="IsNeverHide"/> nodes - Home, the rules page itself and every page behind
/// <c>Grant:AdminAccess</c> (the Owner's pages) - are never hidden, whatever the set says, so no rule can lock the Owner out of
/// the page that edits the rules. A hub or subgroup that holds one of them is not dropped by a hidden key either: its other
/// children are hidden, the protected ones stay (the hub still goes away when it ends up empty, for example for a viewer who
/// does not hold <c>AdminAccess</c>).</para>
///
/// <para>With an empty <c>hiddenKeys</c> the result equals the algorithm the sidebar used before rules existed
/// (<c>NavTreeFilterTests.WithAnEmptyHiddenSet_...</c> pins this against a copy of that algorithm).</para>
/// </summary>
public static class NavTreeFilter
{
    /// <summary>LocKey of Home.</summary>
    public const string HomeKey = "Nav2_Home";

    /// <summary>LocKey of the sidebar-rules page (Access hub, <c>/Owner/Hub/SidebarRules</c>).</summary>
    public const string RulesPageKey = "Nav2_SidebarRules";

    private const string AdminAccessPolicy = "Grant:AdminAccess";

    /// <summary>The LocKey of every never-hide node of the registry: Home, the rules page and every <c>Grant:AdminAccess</c> node.</summary>
    public static IReadOnlySet<string> NeverHideKeys { get; } = BuildNeverHideKeys();

    /// <summary>
    /// True for Home, the rules page and any node whose policy is <c>Grant:AdminAccess</c> (held only by the Owner template):
    /// the nodes no hide rule can remove.
    /// </summary>
    public static bool IsNeverHide(NavNode node) =>
        string.Equals(node.LocKey, HomeKey, StringComparison.Ordinal)
        || string.Equals(node.LocKey, RulesPageKey, StringComparison.Ordinal)
        || string.Equals(node.Policy, AdminAccessPolicy, StringComparison.Ordinal);

    /// <summary>
    /// Filters <paramref name="roots"/>: drops nodes whose flag is off, hidden nodes (see the type remarks), groups left with no
    /// visible child that are not clickable themselves, and nodes <paramref name="isAuthorized"/> refuses. Returns copies of
    /// the surviving groups carrying only their visible children; the input is not modified.
    /// </summary>
    /// <param name="roots">The full tree (normally <c>NavRegistry.Root</c>).</param>
    /// <param name="isAuthorized">The page's own policy result for a node (null policy = any signed-in user is the caller's call).</param>
    /// <param name="isFlagOn">Whether a feature flag is on for the viewer.</param>
    /// <param name="hiddenKeys">LocKeys to hide; empty = nothing hidden.</param>
    public static async Task<IReadOnlyList<NavNode>> FilterAsync(
        IReadOnlyList<NavNode> roots,
        Func<NavNode, Task<bool>> isAuthorized,
        Func<string, bool> isFlagOn,
        IReadOnlySet<string> hiddenKeys)
    {
        var result = new List<NavNode>();
        foreach (var root in roots)
        {
            var filtered = await FilterNodeAsync(root, underHiddenAncestor: false, isAuthorized, isFlagOn, hiddenKeys);
            if (filtered is not null) result.Add(filtered);
        }
        return result;
    }

    private static async Task<NavNode?> FilterNodeAsync(
        NavNode node,
        bool underHiddenAncestor,
        Func<NavNode, Task<bool>> isAuthorized,
        Func<string, bool> isFlagOn,
        IReadOnlySet<string> hiddenKeys)
    {
        // Feature-flag gate (e.g. Friends, Duty Rotations) - independent of authorization and of hiding.
        if (node.Flag is not null && !isFlagOn(node.Flag))
            return null;

        // The node is hidden when it, or an ancestor, is named - unless it is a never-hide node. Its descendants are hidden
        // whenever the node or an ancestor is named, whether or not the node itself is protected.
        var namedOrUnderNamed = underHiddenAncestor || hiddenKeys.Contains(node.LocKey);
        var hidden = namedOrUnderNamed && !IsNeverHide(node);

        if (node.IsGroup)
        {
            var visibleChildren = new List<NavNode>();
            foreach (var child in node.ChildNodes)
            {
                var fc = await FilterNodeAsync(child, namedOrUnderNamed, isAuthorized, isFlagOn, hiddenKeys);
                if (fc is not null) visibleChildren.Add(fc);
            }

            if (visibleChildren.Count > 0)
                return node with { Children = visibleChildren };

            // A group with its own route (clickable hub) survives if that route is authorized - and it is not hidden.
            if (!hidden && node.Route is not null && await isAuthorized(node))
                return node with { Children = Array.Empty<NavNode>() };

            return null; // empty hub - no visible children, not clickable -> dropped (no empty shells)
        }

        // Leaf: visible iff not hidden and authorized for its destination page's policy.
        if (hidden)
            return null;

        return await isAuthorized(node) ? node : null;
    }

    private static HashSet<string> BuildNeverHideKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal) { HomeKey, RulesPageKey };
        void Walk(IEnumerable<NavNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (IsNeverHide(n)) keys.Add(n.LocKey);
                Walk(n.ChildNodes);
            }
        }
        Walk(NavRegistry.Root);
        return keys;
    }
}
