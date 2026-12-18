namespace ShiftManager.Pages.Owner;

/// <summary>
/// Plan 11 A1: what the live colour preview (<c>_ShiftColorPreview.cshtml</c>) needs to know about the page it sits in: an id prefix for its own
/// elements and the ids of the inputs it reads. The create form names every input (the preview follows the name and the time as they are
/// typed); the edit dialog names only the picker and the "No color" box (the dialog writes the row's name and time into the preview itself).
/// Every value is a literal of the page, never data.
/// </summary>
public sealed class ShiftColorPreviewViewModel
{
    /// <summary>Prefix of the ids of the preview's own elements (<c>create</c> or <c>edit</c>).</summary>
    public string IdPrefix { get; init; } = string.Empty;

    /// <summary>Id of the colour picker the preview follows.</summary>
    public string ColorInputId { get; init; } = string.Empty;

    /// <summary>Id of the "No color" checkbox the preview follows.</summary>
    public string NoneInputId { get; init; } = string.Empty;

    /// <summary>Id of the English-name input, or null when the dialog supplies the name.</summary>
    public string? NameEnInputId { get; init; }

    /// <summary>Id of the Hebrew-name input, or null when the dialog supplies the name.</summary>
    public string? NameHeInputId { get; init; }

    /// <summary>Id of the start-time input, or null when the dialog supplies the time.</summary>
    public string? StartInputId { get; init; }

    /// <summary>Id of the end-time input, or null when the dialog supplies the time.</summary>
    public string? EndInputId { get; init; }
}
