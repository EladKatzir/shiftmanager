namespace ShiftManager.Services.Navigation;

/// <summary>
/// One sidebar hide rule as the Owner's editor posts it (PT-20). <see cref="Id"/> null = a new rule; otherwise the rule to
/// replace. A null filter means "all". <see cref="NavKeys"/> are <c>NavNode.LocKey</c> values; blanks and duplicates are
/// dropped, unknown keys (no longer in the registry) are kept as given.
/// </summary>
public sealed record SidebarRuleInput(
    int? Id,
    string? Name,
    int? RoleTemplateId,
    int? JobTypeId,
    int? MoleculeId,
    int? DeskCompanyId,
    IReadOnlyList<string>? NavKeys);

/// <summary>An immutable copy of a stored rule: what the audit log records before and after a change.</summary>
public sealed record SidebarRuleSnapshot(
    int Id,
    string Name,
    int? RoleTemplateId,
    int? JobTypeId,
    int? MoleculeId,
    int? DeskCompanyId,
    IReadOnlyList<string> NavKeys);

/// <summary>Why a save did not happen, or <see cref="Saved"/>.</summary>
public enum SidebarRuleSaveStatus
{
    Saved,

    /// <summary>The rule to update no longer exists (another Owner deleted it).</summary>
    NotFound,

    NameRequired,
    NameTooLong,

    /// <summary>A filter id is not a positive whole number.</summary>
    BadFilter,

    KeyTooLong,

    /// <summary>The set contains a page no rule may hide (<see cref="NavTreeFilter.NeverHideKeys"/>); <c>RefusedKeys</c> lists them.</summary>
    NeverHideKey,

    /// <summary>A rule that hides nothing is meaningless; delete the rule instead.</summary>
    NoItems,
    /// <summary>A key that is neither a navigation key of the registry nor already stored on the rule being updated (M-1).</summary>
    UnknownKey,
}

/// <summary>The outcome of <see cref="ISidebarRuleService.SaveRuleAsync"/>. A refused save changed nothing.</summary>
public sealed record SidebarRuleSaveResult(
    SidebarRuleSaveStatus Status,
    SidebarRuleSnapshot? Before = null,
    SidebarRuleSnapshot? After = null,
    IReadOnlyList<string>? RefusedKeys = null)
{
    public bool Saved => Status == SidebarRuleSaveStatus.Saved;
}
