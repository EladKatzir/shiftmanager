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

    /// <summary>
    /// "Covers N people" for each of <paramref name="rules"/>, in the same order, with ONE SQL command however many rules there
    /// are (the rule list showed one query per rule). Each count is exactly what <see cref="CountCoveredUsersAsync"/> gives for
    /// that rule (same matching rule, active people of every desk, counts only). No rules: no query.
    /// </summary>
    Task<IReadOnlyList<int>> CountCoveredUsersForRulesAsync(IReadOnlyList<SidebarHideRule> rules);

    // ---- Writes and the editor's reads (PT-20). Only the Owner-only rules page (Grant:AdminAccess) calls these. ----

    /// <summary>Every rule with its items, by name. Rule tables are global (no tenant filter).</summary>
    Task<IReadOnlyList<SidebarHideRule>> ListRulesAsync();

    /// <summary>One rule with its items, or null.</summary>
    Task<SidebarHideRule?> GetRuleAsync(int ruleId);

    /// <summary>
    /// Creates or replaces a rule after validating it: a name (1..120 characters after trimming), positive filter ids, keys of at
    /// most 128 characters, at least one item, and NONE of <see cref="NavTreeFilter.NeverHideKeys"/> (a hub that merely holds a
    /// never-hide page is accepted: the filter keeps the protected pages). A refused save writes nothing. The creator is stamped on
    /// create only; an update keeps it and moves <c>UpdatedAt</c>. Does not write the audit row: the caller does.
    /// </summary>
    Task<SidebarRuleSaveResult> SaveRuleAsync(SidebarRuleInput input, int? actingUserId);

    /// <summary>Deletes a rule and its items; returns what was deleted (for the audit row), or null when there is no such rule.</summary>
    Task<SidebarRuleSnapshot?> DeleteRuleAsync(int ruleId);
}
