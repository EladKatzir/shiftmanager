namespace ShiftManager.Models;

/// <summary>
/// A category that belongs to ONE <see cref="ShiftTab"/> only (the tab's "own" category), next to the molecule's shared
/// <see cref="ShiftCategory"/> list. It is a pure VIEW grouping: the shift types the tab picked and put in it
/// (<see cref="ShiftTabShiftType.TabGroupId"/>) are drawn under its heading on the By Shift calendar of that tab.
/// It carries NO eligibility: who may be assigned still hangs on <c>ShiftType.CategoryId</c> / <c>UserShiftCategory</c>, and a shift type
/// in an own category is simply an explicit pick of the tab, so the tab's shift-type set (<c>TabShowsShiftType</c>) is unchanged.
/// Deleting the tab deletes its own categories; deleting an own category leaves its shift types on the tab, ungrouped.
/// </summary>
public class ShiftTabGroup
{
    public const int MaxPerTab = 12;
    public const int MaxNameLength = 60;

    public int Id { get; set; }
    public int ShiftTabId { get; set; }
    /// <summary>Single-language display name (the same convention as the shared categories).</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Strict #RRGGBB or null (see <c>ColorUtilities.SanitizeHexColor</c>); drawn only as a small dot / accordion accent.</summary>
    public string? Color { get; set; }
    public int SortOrder { get; set; }

    // Navigation
    public ShiftTab ShiftTab { get; set; } = null!;
}
