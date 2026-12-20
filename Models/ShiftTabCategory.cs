namespace ShiftManager.Models;

/// <summary>
/// Assigns a <see cref="ShiftCategory"/> to a <see cref="ShiftTab"/>: the tab shows every shift type of that category (now and later).
/// A VIEW setting only: a tab never narrows who may be assigned, which still hangs on <c>ShiftType.CategoryId</c> / <c>UserShiftCategory</c>.
/// "No rows and no shift-type picks for a tab" means "no restriction" (all shift types), exactly like <see cref="ShiftTabShiftType"/>.
/// Composite key <c>(ShiftTabId, ShiftCategoryId)</c>; both FKs cascade-delete.
/// </summary>
public class ShiftTabCategory
{
    public int ShiftTabId { get; set; }
    public int ShiftCategoryId { get; set; }

    // Navigation
    public ShiftTab ShiftTab { get; set; } = null!;
    public ShiftCategory ShiftCategory { get; set; } = null!;
}
