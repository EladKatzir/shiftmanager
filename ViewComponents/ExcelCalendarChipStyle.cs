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
/// strict <see cref="ColorUtilities.SanitizeHexColor"/> plus an exact-match whitelist of the five role tokens, so the
/// only values that can ever be emitted into a <c>style</c> attribute are a strict <c>#RRGGBB</c> or one of those five
/// fixed strings.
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
    /// The inline-style declaration for a chip's role: <c>"--_role-color: #RRGGBB"</c> when <paramref name="role"/> is
    /// a strict <c>#RRGGBB</c> (surrounding whitespace is ignored), <c>"--_role-color: {token}"</c> when it is one of
    /// the five CSS role tokens, otherwise <c>null</c> — for blank and for any other string, whatever it contains.
    ///
    /// <para>Tokens keep the variable on purpose, although <c>chore</c> is not a colour. The generic rule
    /// <c>.excel-calendar__assignment[data-role-color]:not([data-role-color=""])</c> (calendar.css ~4506,
    /// specificity 0,3,0) outranks the token rules (<c>[data-role-color="chore"]</c> and so on, 0,2,0) and draws
    /// <c>border-inline-start: 3px solid var(--_role-color, var(--border))</c>. With <c>--_role-color: chore</c> that
    /// declaration is invalid at computed-value time, so the start border computes to none; without the variable it
    /// would fall back to a visible grey <c>--border</c> and every token chip would change appearance. The value here
    /// is one of five compile-time constants from <see cref="RoleTokens"/>, never user data.</para>
    /// </summary>
    public static string? SafeRoleColorStyle(string? role)
    {
        if (role is not null && RoleTokens.Contains(role))
            return $"--_role-color: {role}";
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
