namespace ShiftManager.Pages.Owner.Hub;

/// <summary>
/// What the rules editor shows (PT-20), built by <see cref="SidebarRulesModel"/> and rendered by the partial
/// <c>_SidebarRulesEditor.cshtml</c>. Navigation titles, "All", "Unknown" and every message are resource KEYS here and are
/// translated by the view in the request's culture; only dynamic data (rule names, person and desk names) is text.
/// </summary>
public sealed class SidebarRulesViewModel
{
    /// <summary>Every stored rule, for the list.</summary>
    public IReadOnlyList<SidebarRuleRow> Rules { get; init; } = Array.Empty<SidebarRuleRow>();

    /// <summary>The rule on the editor: the one being edited, or a blank new one.</summary>
    public SidebarRuleEditor Editor { get; init; } = new();

    public IReadOnlyList<FilterOption> RoleTemplates { get; init; } = Array.Empty<FilterOption>();
    public IReadOnlyList<FilterOption> JobTypes { get; init; } = Array.Empty<FilterOption>();
    public IReadOnlyList<FilterOption> Molecules { get; init; } = Array.Empty<FilterOption>();
    public IReadOnlyList<FilterOption> Desks { get; init; } = Array.Empty<FilterOption>();

    /// <summary>Resource key of the message shown when a save was refused; null = none.</summary>
    public string? ErrorKey { get; init; }

    /// <summary>For a refused save that names items (the never-hide pages): their LocKeys, translated by the view.</summary>
    public IReadOnlyList<string> ErrorItemKeys { get; init; } = Array.Empty<string>();
}

/// <summary>One option of a filter select.</summary>
public sealed record FilterOption(int Id, string Text);

/// <summary>How a filter of a stored rule reads: all, a named target, or an id whose target no longer exists.</summary>
public enum FilterTextKind
{
    All,
    Named,
    Unknown,
}

/// <summary>A filter of a stored rule, ready to show. <see cref="Text"/> is set for <see cref="FilterTextKind.Named"/>.</summary>
public readonly record struct FilterText(FilterTextKind Kind, string? Text);

/// <summary>One line of the rule list.</summary>
public sealed class SidebarRuleRow
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public FilterText Role { get; init; }
    public FilterText Job { get; init; }
    public FilterText Molecule { get; init; }
    public FilterText Desk { get; init; }
    public int ItemCount { get; init; }

    /// <summary>How many active people the rule covers (across every desk).</summary>
    public int Covers { get; init; }

    /// <summary>Display name of the person who first saved the rule; null when that person no longer exists (shown as unknown).</summary>
    public string? CreatorName { get; init; }
}

/// <summary>The rule on the editor.</summary>
public sealed class SidebarRuleEditor
{
    public int? RuleId { get; init; }
    public bool IsNew => RuleId is null;
    public string Name { get; init; } = string.Empty;
    public int? RoleTemplateId { get; init; }
    public int? JobTypeId { get; init; }
    public int? MoleculeId { get; init; }
    public int? DeskCompanyId { get; init; }

    /// <summary>How many active people the filters cover (the header "covers N people").</summary>
    public int Covers { get; init; }

    /// <summary>Every node of the navigation registry, in display order, with the rule's choices.</summary>
    public IReadOnlyList<SidebarTreeEntry> Tree { get; init; } = Array.Empty<SidebarTreeEntry>();

    /// <summary>Stored keys that are no longer in the registry (listed as "unknown item", kept when the rule is saved).</summary>
    public IReadOnlyList<string> UnknownKeys { get; init; } = Array.Empty<string>();
}

/// <summary>One node of the registry on the editor's tree.</summary>
public sealed class SidebarTreeEntry
{
    /// <summary>The node's <c>LocKey</c>: the item's identity, the title's resource key and the value posted for it.</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>The parent node's key; empty for a top-level node.</summary>
    public string ParentKey { get; init; } = string.Empty;

    /// <summary>0 = top level, 1 = a hub's child, 2 = a subgroup's child.</summary>
    public int Depth { get; init; }

    public bool IsGroup { get; init; }
    public string? Route { get; init; }

    /// <summary>Home, the rules page and the <c>Grant:AdminAccess</c> pages: shown, disabled, never posted.</summary>
    public bool NeverHide { get; init; }

    /// <summary>A hub or subgroup that holds a never-hide page: it can be hidden, but its protected pages stay.</summary>
    public bool PartlyHideable { get; init; }

    /// <summary>The rule hides this node.</summary>
    public bool Checked { get; init; }
}
