using System.ComponentModel.DataAnnotations;

namespace ShiftManager.Models.Annotations;

/// <summary>
/// A user's last interaction mode (Regular / Quick Entry / Free Text) on one calendar, unique per
/// (<see cref="UserId"/>, <see cref="CalendarKey"/>). Stored on the server so a manager who works on several computers
/// finds the same mode; per-user isolation is automatic. NOT company-scoped, like <see cref="UserCalendarColumnWidth"/>
/// — it is a per-user UI preference, read only for its owner. Deleted with the user (Cascade).
/// </summary>
public class UserCalendarModePreference
{
    public int Id { get; set; }

    public int UserId { get; set; }

    /// <summary>An annotation CalendarKey (the scope key without the tab part, shared by All, tabs and both views —
    /// PDR-13) or the mode-only key "team:{desk}".</summary>
    [MaxLength(48)]
    public string CalendarKey { get; set; } = string.Empty;

    public CalendarInteractionMode Mode { get; set; }

    public DateTime UpdatedAt { get; set; }

    public AppUser User { get; set; } = null!;
}
