using ShiftManager.Services;

namespace ShiftManager.ViewComponents;

/// <summary>
/// Decides what, if anything, of a calendar chip's free-form <see cref="ExcelCalendarAssignment.Role"/> may reach
/// the chip's markup (P0-01, DEF-E).
///
/// <c>Role</c> is a string with three legitimate shapes — a role token (<c>chore</c>, <c>duty</c>,
/// <c>text-entry</c>, <c>overview-note</c>, <c>shift</c>), a strict <c>#RRGGBB</c> colour (a shift type's row colour,
/// a chore/duty type's colour), or null — but until P0-01 the on-call page also filled it with the duty's free-text
/// note, and the row partial pasted it into <c>style="--_role-color: {Role}"</c>. These helpers are the render-time
/// guard (defense in depth, in addition to the writers no longer putting free text in <c>Role</c>): they reuse the
/// strict <see cref="ColorUtilities.SanitizeHexColor"/>, so nothing that is not exactly <c>#RRGGBB</c> can ever be
/// emitted into a <c>style</c> attribute.
/// </summary>
public static class ExcelCalendarChipStyle
{
    /// <summary>
    /// The role tokens that <c>calendar.css</c> selects on (<c>[data-role-color="chore"]</c> and so on, including the
    /// <c>.overview-calendar</c> variants). They are matched exactly: attribute-value selectors are case-sensitive.
    /// </summary>
    private static readonly HashSet<string> RoleTokens = new(StringComparer.Ordinal)
    {
        "chore", "duty", "text-entry", "overview-note", "shift",
    };

    /// <summary>
    /// The inline-style declaration that carries a chip's colour: <c>"--_role-color: #RRGGBB"</c> when
    /// <paramref name="role"/> is a strict <c>#RRGGBB</c> (surrounding whitespace is ignored), otherwise
    /// <c>null</c> — for a token, for blank, and for any other string, whatever it contains.
    /// </summary>
    public static string? SafeRoleColorStyle(string? role)
    {
        var hex = ColorUtilities.SanitizeHexColor(role);
        return hex is null ? null : $"--_role-color: {hex}";
    }

    /// <summary>
    /// The value for the chip's <c>data-role-color</c> attribute: the role itself when it is one of the CSS role
    /// tokens or a strict <c>#RRGGBB</c> (a hex chip needs a non-empty attribute to get its coloured start border),
    /// otherwise <see cref="string.Empty"/>.
    /// </summary>
    public static string SafeRoleColorAttribute(string? role)
    {
        if (role is not null && RoleTokens.Contains(role))
            return role;
        return ColorUtilities.SanitizeHexColor(role) ?? string.Empty;
    }
}
