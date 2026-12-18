using System.Text.RegularExpressions;

namespace ShiftManager.Services;

/// <summary>
/// Shared color-handling utilities. Extracted 2026-04-15 from duplicate private helpers
/// in ChoreTypes and DutyTypes admin pages; the AreaCalendarPalette page also needs this.
/// </summary>
public static class ColorUtilities
{
    private static readonly Regex HexColorRegex = new(@"^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    /// <summary>
    /// Accepts a user-supplied color string and returns it only if it matches strict
    /// <c>#RRGGBB</c>. Prevents CSS injection in <c>style=""</c> attributes.
    /// Returns <c>null</c> for null/empty/invalid input.
    /// </summary>
    public static string? SanitizeHexColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color)) return null;
        var trimmed = color.Trim();
        return HexColorRegex.IsMatch(trimmed) ? trimmed : null;
    }

    private const string TextOnBlack = "#000000";
    private const string TextOnWhite = "#FFFFFF";

    /// <summary>The WCAG 2.x linearised value of every 8-bit channel level (one <c>Math.Pow</c> per level, computed once).</summary>
    private static readonly double[] LinearChannel = BuildLinearChannelTable();

    private static double[] BuildLinearChannelTable()
    {
        var table = new double[256];
        for (var v = 0; v < table.Length; v++)
        {
            var c = v / 255.0;
            table[v] = c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return table;
    }

    /// <summary>
    /// WCAG 2.x relative luminance of a strict <c>#RRGGBB</c> colour (0 = black, 1 = white):
    /// <c>0.2126 R + 0.7152 G + 0.0722 B</c> over the linearised channels. Throws for a value
    /// <see cref="SanitizeHexColor"/> rejects: a wrong number would be worse than a refusal.
    /// </summary>
    public static double RelativeLuminance(string hex)
    {
        var clean = SanitizeHexColor(hex) ?? throw new ArgumentException("Expected a #RRGGBB colour.", nameof(hex));
        var r = ChannelAt(clean, 1);
        var g = ChannelAt(clean, 3);
        var b = ChannelAt(clean, 5);
        return 0.2126 * LinearChannel[r] + 0.7152 * LinearChannel[g] + 0.0722 * LinearChannel[b];
    }

    private static int ChannelAt(string hex, int start)
        => int.Parse(hex.AsSpan(start, 2), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>WCAG contrast ratio of two strict <c>#RRGGBB</c> colours: <c>(Lmax + 0.05) / (Lmin + 0.05)</c>, 1 to 21, the same both ways round.</summary>
    public static double ContrastRatio(string a, string b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>
    /// The text colour for a shift type painted with <paramref name="hex"/>: <c>"#000000"</c> or <c>"#FFFFFF"</c>, whichever has the higher
    /// contrast on it, or <c>null</c> when the value is not a strict <c>#RRGGBB</c> (<see cref="SanitizeHexColor"/>). Black wins when
    /// <c>(L + 0.05) / 0.05 &gt;= 1.05 / (L + 0.05)</c>, so a tie goes to black; that is <c>L &gt;= sqrt(0.0525) - 0.05 = 0.179129</c>.
    /// The two contrasts multiply to 21, so the better one is always at least sqrt(21) = 4.5826 : 1, for every one of the 16.7 million
    /// colours. The fill and its text do not depend on the theme. Mirrored by <c>wwwroot/js/shift-type-colors.js</c> (same fixture).
    /// </summary>
    public static string? ReadableTextOn(string? hex)
    {
        var clean = SanitizeHexColor(hex);
        if (clean is null) return null;
        var l = RelativeLuminance(clean);
        return (l + 0.05) / 0.05 >= 1.05 / (l + 0.05) ? TextOnBlack : TextOnWhite;
    }
}
