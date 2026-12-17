using ShiftManager.Services;

namespace ShiftManager.Pages.Shared.Justice;

/// <summary>An option of a scope picker (molecule or area). <see cref="Name"/> is the localized display name.</summary>
public sealed record JusticeScopeOption(int Id, string Name, bool Selected);

/// <summary>
/// The model of <c>_JusticeTabs.cshtml</c> (plan 10, section 5.1): one built <see cref="FairnessView"/> plus what the shell needs
/// around it. The same partial serves the full page (<see cref="ForDrawer"/> false) and the drawer (true).
/// </summary>
public sealed class JusticeTabsViewModel
{
    /// <summary>The built tab.</summary>
    public required FairnessView View { get; init; }

    /// <summary>True for the 380 px drawer (compact rows, fragment links, no scope pickers, no CSV).</summary>
    public required bool ForDrawer { get; init; }

    /// <summary>The only builder of links (and of the hidden fields of the forms).</summary>
    public required JusticeUrls Urls { get; init; }

    /// <summary>Where-to-focus items: drawer, and only on the host's own tab.</summary>
    public IReadOnlyList<FocusItem> Focus { get; init; } = [];

    /// <summary>On-call: the viewer's own area is not the viewed one, so the list says "gaps are listed for your own area only" instead of an empty state.</summary>
    public bool FocusOwnAreaOnly { get; init; }

    /// <summary><c>shifts|chores|onduty</c> (the calendar kind the drawer was opened from); null on the full page.</summary>
    public string? HostKind { get; init; }

    /// <summary>Shifts molecule picker (full page).</summary>
    public IReadOnlyList<JusticeScopeOption> MoleculeOptions { get; init; } = [];

    /// <summary>Chores / On-call area picker (full page).</summary>
    public IReadOnlyList<JusticeScopeOption> AreaOptions { get; init; } = [];

    /// <summary>The viewer has no molecule or area to look at here: the shell says so and draws nothing else.</summary>
    public bool NoScope { get; init; }
}

/// <summary>The model of <c>_JusticeTable.cshtml</c>: one table of the view, drawn full width or as the drawer's compact rows.</summary>
public sealed record JusticeTableModel(FairnessView View, FairnessTable Table, bool ForDrawer, JusticeUrls Urls);
