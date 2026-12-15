using System.ComponentModel.DataAnnotations;

namespace ShiftManager.Models.Navigation;

/// <summary>
/// One navigation item hidden by a <see cref="SidebarHideRule"/>. The item is identified by <see cref="NavNode.LocKey"/> (PD-2):
/// unique across the whole registry (pinned by <c>NavRegistryLocKeyTests</c>) and stable, because a stored rule keeps the key.
/// A hub or subgroup key hides everything below it. A key that is no longer in the registry is kept as stored and ignored when
/// the sidebar is built (the editor shows it as "unknown item"). Unique per (<see cref="RuleId"/>, <see cref="NavKey"/>); the
/// rows are deleted with their rule.
/// </summary>
public class SidebarHideRuleItem
{
    public int Id { get; set; }

    public int RuleId { get; set; }

    [MaxLength(128)]
    public string NavKey { get; set; } = string.Empty;

    public SidebarHideRule Rule { get; set; } = null!;
}
