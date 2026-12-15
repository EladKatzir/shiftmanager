using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Navigation;

/// <summary>
/// Sidebar hide rules (R167, PT-19): which navigation items are hidden for a person. A rule hides; the union of every rule that
/// matches the person is hidden, minus the never-hide pages (<see cref="NavTreeFilter.NeverHideKeys"/>). Matching uses the
/// person's role template, job type, HOME desk and that desk's molecule (Q4 = A), never the desk the switcher shows.
/// Cosmetic only: nothing here changes what a person is authorized to open.
/// </summary>
public interface ISidebarRuleService
{
    /// <summary>
    /// The LocKeys hidden for <paramref name="userId"/>. ONE SQL command per user per request: the person's tuple and every rule
    /// are matched in a single query, and the result is cached for the rest of the (scoped) service's life, so the sidebar, the
    /// command palette and any second navigation call in a request cost one query between them. If the query fails the result
    /// is empty (the full sidebar) and the error is logged: hiding is cosmetic and must never take the layout of every page down.
    /// Reads the person's own row across the desk filter (their home desk is not the viewed desk when they switch desks).
    /// </summary>
    Task<IReadOnlySet<string>> GetHiddenKeysForUserAsync(int userId);

    /// <summary>
    /// The LocKeys a person with exactly these four values would have hidden (the "preview as user" and the rule editor's
    /// what-if). One query, not cached; the same matching as <see cref="GetHiddenKeysForUserAsync"/>.
    /// </summary>
    Task<IReadOnlySet<string>> GetHiddenKeysForTupleAsync(int? roleTemplateId, int? jobTypeId, int? moleculeId, int? deskId);

    /// <summary>
    /// How many ACTIVE people the filters of <paramref name="rule"/> cover, across every desk (the "covers N people" header of
    /// the rules editor). The rule need not be saved. Counts people of all desks, so callers must be Owner-only pages
    /// (<c>Grant:AdminAccess</c>); it returns a number, never a person.
    /// </summary>
    Task<int> CountCoveredUsersAsync(SidebarHideRule rule);
}
