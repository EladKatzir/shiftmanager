using System.Globalization;
using System.Text;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// PT-22 (O9a): the one way to write a reference to a person, a shift type, a shift instance or a desk into an audit
/// description, so that a row reads "Assigned טליה קניאל (618) to אחמש בוקר 2026-12-15 (121)" and not "Assigned user 662 to
/// shift instance 126".
///
/// The form is <c>"{name} ({id})"</c>; when the name is null or blank (the thing was deleted, or the call site could not
/// load it) it is <c>"#{id} (deleted)"</c>. A shift instance is <c>"{shiftName} {yyyy-MM-dd} ({id})"</c>.
///
/// Pure functions of what the call site has already loaded: no query, no culture (ids and dates are always formatted with
/// the invariant culture, Gregorian ISO), no localisation (an audit row is written once and read by people in either
/// language, so the NAME shown is whatever the call site has, normally the localised one). The text is only trimmed and
/// flattened to one line; it is not encoded (the audit pages encode at render time and the CSV export escapes it).
/// </summary>
public static class AuditText
{
    /// <summary>"{displayName} ({id})", or "#{id} (deleted)".</summary>
    public static string Person(int id, string? displayName) => Named(id, displayName);

    /// <summary>"{name} ({id})", or "#{id} (deleted)".</summary>
    public static string ShiftType(int id, string? localizedName) => Named(id, localizedName);

    /// <summary>"{shiftName} {yyyy-MM-dd} ({id})", "{shiftName} ({id})" without a date, or "#{id} (deleted)".</summary>
    public static string Instance(int id, string? shiftName, DateOnly? date)
    {
        var name = Clean(shiftName);
        if (name.Length == 0)
            return Deleted(id);

        return date is { } d
            ? string.Create(CultureInfo.InvariantCulture, $"{name} {d:yyyy-MM-dd} ({id})")
            : string.Create(CultureInfo.InvariantCulture, $"{name} ({id})");
    }

    /// <summary>"{name} ({id})", or "#{id} (deleted)".</summary>
    public static string Desk(int id, string? name) => Named(id, name);

    /// <summary>PT-25b: any other named record (a department, a program, a store, a template, a rule): "{name} ({id})", or
    /// "#{id} (deleted)".</summary>
    public static string Entity(int id, string? name) => Named(id, name);

    /// <summary>"{name} ({id})", or "#{id} (deleted)".</summary>
    public static string Molecule(int id, string? name) => Named(id, name);

    /// <summary>PT-26: a record that has no name column (an assignment, a grant, a link row): "#{id}". Not <see cref="Entity"/> with a
    /// null name: that form reads "#{id} (deleted)", which would be wrong for a row that was just added.</summary>
    public static string Unnamed(int id) => string.Create(CultureInfo.InvariantCulture, $"#{id}");

    /// <summary>A time-off request in one phrase, e.g. "Vacation 2026-05-01..2026-05-03" (one day: "Vacation 2026-05-01").
    /// The type is the enum's name; the reason, the "day at" label and every other free text a person typed stay out.</summary>
    public static string TimeOff(TimeOffType type, DateOnly start, DateOnly end)
        => start == end
            ? string.Create(CultureInfo.InvariantCulture, $"{type} {start:yyyy-MM-dd}")
            : string.Create(CultureInfo.InvariantCulture, $"{type} {start:yyyy-MM-dd}..{end:yyyy-MM-dd}");

    /// <summary>A chore type, e.g. "Kitchen (7)".</summary>
    public static string ChoreType(int id, string? name) => Named(id, name);

    /// <summary>A role template by its key, e.g. "BRDirector (5)".</summary>
    public static string RoleTemplate(int id, string? key) => Named(id, key);

    /// <summary>A grant type by its key, e.g. "EditChoreTypes (12)".</summary>
    public static string GrantType(int id, string? key) => Named(id, key);

    private static string Named(int id, string? name)
    {
        var clean = Clean(name);
        return clean.Length == 0
            ? Deleted(id)
            : string.Create(CultureInfo.InvariantCulture, $"{clean} ({id})");
    }

    private static string Deleted(int id) => string.Create(CultureInfo.InvariantCulture, $"#{id} (deleted)");

    /// <summary>Trims, and turns every run of white space or control characters (line breaks, tabs) into one space.</summary>
    private static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }
            builder.Append(c);
        }
        return builder.ToString();
    }
}
