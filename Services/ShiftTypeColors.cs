using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// Plan 11 (A.3.1): the one place that says which shift types may carry a user-chosen colour and what that colour is.
/// Only a CUSTOM shift type (key <c>CUSTOM_...</c>, whether made in Blueprints or from a Schedule Table in molecule mode) is ever
/// painted; HOME, OFFLINE, the built-in keys and the Tech types render exactly as before, whatever <c>RowColor</c> they carry
/// (the seed writes one for HOME and for the Tech types, and they must stay out of the new colouring). The colour lives in the
/// existing <see cref="ShiftType.RowColor"/> column (no migration) and reaches any inline style only through this class.
/// </summary>
public static class ShiftTypeColors
{
    /// <summary>The key prefix <c>OnPostCreateShiftTypeAsync</c> and the molecule-mode Schedule Table give a type made by a user.</summary>
    private const string CustomKeyPrefix = "CUSTOM_";

    /// <summary>Whether <paramref name="shiftType"/> is one a user made (and so one that may carry a colour).</summary>
    public static bool IsCustom(ShiftType shiftType)
    {
        ArgumentNullException.ThrowIfNull(shiftType);
        return shiftType.Key.StartsWith(CustomKeyPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The colour of a custom shift type as an upper-case strict <c>#RRGGBB</c>, or <c>null</c> when the type is not custom, has no
    /// colour, or holds a value <see cref="ColorUtilities.SanitizeHexColor"/> rejects (the caller then renders it the old way).
    /// </summary>
    public static string? CustomColor(ShiftType shiftType)
        => IsCustom(shiftType) ? ColorUtilities.SanitizeHexColor(shiftType.RowColor)?.ToUpperInvariant() : null;

    /// <summary>The text colour for a shift painted with <paramref name="hex"/>: <c>#000000</c> or <c>#FFFFFF</c>, or <c>null</c> when it is not a strict <c>#RRGGBB</c>.</summary>
    public static string? TextOn(string? hex) => ColorUtilities.ReadableTextOn(hex);
}
