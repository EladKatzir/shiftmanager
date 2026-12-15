using ShiftManager.Models;

namespace ShiftManager.Pages.Owner;

/// <summary>
/// PT-05: what one row of the Blueprints shift-type table needs. The row lives in the page-local partial
/// <c>_ShiftTypeRow.cshtml</c> (so a render test can reach it, like <c>_ShiftCategoryRow</c>); the page builds the view model
/// with <see cref="BlueprintsModel.RowViewModelFor"/>, so the markup never decides who may edit - the page answers it once per row
/// with the same check the POST handlers use.
/// </summary>
public sealed class ShiftTypeRowViewModel
{
    /// <summary>The shift type of the row (navigation properties Area / Molecule / Company / JobType loaded).</summary>
    public ShiftType ShiftType { get; init; } = null!;

    /// <summary>
    /// True when the viewer may edit this shift type (name, times, flags): the answer of the edit check the Edit / Delete handlers
    /// apply. When false the row renders read-only: no Edit name / Edit time / Delete button and the flag checkboxes disabled.
    /// </summary>
    public bool CanEdit { get; init; }

    /// <summary>
    /// PT-06: false for the built-in status types (HOME, HOME_AM, HOME_PM, OFFLINE): the row offers no Delete button for them, because
    /// the server never deletes them. (Whether a custom type is in use is answered by the dialog's usage check, per desk-wide counts.)
    /// </summary>
    public bool CanDelete { get; init; } = true;

    /// <summary>The name of the shift type in the viewer's language (company override, resx, then the bilingual columns).</summary>
    public string LocalizedName { get; init; } = string.Empty;

    /// <summary>PT-07: true when "Hide from my calendar" is available (the annotations switch is on); the row then offers the toggle and the badge.</summary>
    public bool DeskHideEnabled { get; init; }

    /// <summary>PT-07: true when the viewer's current desk hides this shift type from its Shifts calendars (the badge; the toggle then offers "show").</summary>
    public bool IsHiddenForDesk { get; init; }

    /// <summary>The molecule the page is showing (the category picker is offered only for rows of this molecule).</summary>
    public int? SelectedMoleculeId { get; init; }

    /// <summary>Whether the viewer may manage shift categories of <see cref="SelectedMoleculeId"/>.</summary>
    public bool CanManageCategories { get; init; }

    /// <summary>The shift categories of <see cref="SelectedMoleculeId"/>.</summary>
    public IReadOnlyList<ShiftCategory> Categories { get; init; } = Array.Empty<ShiftCategory>();
}
