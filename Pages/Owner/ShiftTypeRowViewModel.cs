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

    /// <summary>
    /// F-3: the CURRENT English name of the shift type (what the page resolves for en-US: company override, resx, then the bilingual
    /// columns): the "Edit name" dialog opens with it, so the field shows the name and not the resource key. Empty on a row without
    /// an Edit name button.
    /// </summary>
    public string CurrentNameEn { get; init; } = string.Empty;

    /// <summary>F-3: the CURRENT Hebrew name (as <see cref="CurrentNameEn"/>, for he-IL).</summary>
    public string CurrentNameHe { get; init; } = string.Empty;

    /// <summary>
    /// D24: true when renaming this type here would not change what the page shows (the system translation supplies its name), so the
    /// Edit name dialog says so up front and the server refuses the save. False for a custom type and for a company-scoped type
    /// with a name key (its company override wins over the translation).
    /// </summary>
    public bool NameIsBuiltIn { get; init; }

    /// <summary>PT-07: true when "Hide from my calendar" is available (the annotations switch is on); the row then offers the toggle and the badge.</summary>
    public bool DeskHideEnabled { get; init; }

    /// <summary>PT-07: true when the viewer's current desk hides this shift type from its Shifts calendars (the badge; the toggle then offers "show").</summary>
    public bool IsHiddenForDesk { get; init; }

    /// <summary>Plan 11 A1: true for a shift type a user made (key <c>CUSTOM_...</c>): the only kind that can carry a colour, so the row offers "Edit color" for it.</summary>
    public bool IsCustom { get; init; }

    /// <summary>Plan 11 A1: the colour of a custom shift type as an upper-case strict <c>#RRGGBB</c> (already sanitised), or null: no swatch, and an empty <c>data-color</c> on the button.</summary>
    public string? ColorHex { get; init; }

    /// <summary>The molecule the page is showing (the category picker is offered only for rows of this molecule).</summary>
    public int? SelectedMoleculeId { get; init; }

    /// <summary>Whether the viewer may manage shift categories of <see cref="SelectedMoleculeId"/>.</summary>
    public bool CanManageCategories { get; init; }

    /// <summary>The shift categories of <see cref="SelectedMoleculeId"/>.</summary>
    public IReadOnlyList<ShiftCategory> Categories { get; init; } = Array.Empty<ShiftCategory>();
}
