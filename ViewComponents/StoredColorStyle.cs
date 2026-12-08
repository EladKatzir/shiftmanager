using ShiftManager.Services;

namespace ShiftManager.ViewComponents;

/// <summary>
/// The render-time guard for a stored color that is pasted into an inline <c>style</c> (P0-01b), next to
/// <see cref="ExcelCalendarChipStyle"/> (P0-01, the same guard for a chip's role).
///
/// A row color, group color, duty-type color and the like are free-form strings in the database: until P0-01b several
/// admin pages stored whatever was typed, and the stored value is later written into <c>style="..."</c>. Razor
/// HTML-encodes it, so it cannot break out of the attribute, but it can still inject further declarations
/// (<c>red; outline: 4px dashed</c>). <see cref="Declaration"/> reuses the strict <c>#RRGGBB</c> sanitizer
/// (<see cref="ColorUtilities.SanitizeHexColor"/>, no new regex), so the only value that can ever reach a declaration
/// is a strict <c>#RRGGBB</c>; anything else, including a legacy row, yields <c>null</c>, and the sink renders its
/// existing fallback (its default color where it had one, otherwise no inline color).
///
/// <para><b>Which idiom to use.</b> Use <see cref="Declaration"/> when the sink has NO fallback color: an invalid value
/// simply produces no declaration (the row's <c>--row-color</c>, the admin swatch). When the sink
/// HAS a fallback color, write <c>SanitizeHexColor(x) ?? "&lt;literal&gt;"</c> (or <c>SanitizeHexColor(x) is { } c</c>)
/// yourself: the fallback is a literal of the page (<c>#888</c>, <c>#6B7280</c>) that must not pass through the sanitizer,
/// which would reject a 3-digit hex, and <see cref="Declaration"/> has no place to put it.</para>
/// </summary>
public static class StoredColorStyle
{
    /// <summary>
    /// <c>"{property}: #RRGGBB"</c> when <paramref name="color"/> is a strict <c>#RRGGBB</c> (surrounding whitespace is
    /// ignored), otherwise <c>null</c> - for null, blank and every other string, whatever it contains.
    ///
    /// <para><paramref name="property"/> is the CSS property or custom property of the call site
    /// (<c>"--row-color"</c>, <c>"background-color"</c>); it is always a literal in the markup, never data.</para>
    /// </summary>
    public static string? Declaration(string property, string? color)
    {
        var hex = ColorUtilities.SanitizeHexColor(color);
        return hex is null ? null : $"{property}: {hex}";
    }
}
