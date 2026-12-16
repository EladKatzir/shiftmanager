using System.Globalization;

namespace ShiftManager.Services;

/// <summary>
/// The exact-number formats of the Justice tables (plan 4.4, R12). Every digit is written with
/// <see cref="CultureInfo.InvariantCulture"/> so the page, the drawer and the CSV print the same text whatever the
/// server or the user culture is; midpoints round away from zero; a sign is decided after rounding, so nothing prints
/// "-0.0" or "+0%". Chore minutes are shown as hours (minutes / 60). The only culture-aware part is the hours unit of
/// <see cref="ValueText"/> ("h" / the Hebrew letter), which follows the UI culture like <see cref="DurationFormat"/>.
/// </summary>
public static class FairnessFormat
{
    private const string MinusSign = "−";
    private const string Dash = "—";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The figure a total cell shows for one value: a whole number for shifts and days, hours (one decimal) for minutes.</summary>
    public static string Number(decimal value, FairnessUnit unit)
        => unit == FairnessUnit.Minutes
            ? Round1(value / 60m).ToString("0.0", Inv)
            : Math.Round(value, 0, MidpointRounding.AwayFromZero).ToString("0", Inv);

    /// <summary>"9 = 6 + 3" / "12.5 = 8.0 + 4.5": the total, then the done part, then the planned part, each rounded on its own.</summary>
    public static string TotalCell(decimal done, decimal planned, FairnessUnit unit)
        => $"{Number(done + planned, unit)} = {Number(done, unit)} + {Number(planned, unit)}";

    /// <summary>An average, a per-person figure or a fair share: one decimal, in hours for minutes.</summary>
    public static string Average(decimal value, FairnessUnit unit)
        => Round1(unit == FairnessUnit.Minutes ? value / 60m : value).ToString("0.0", Inv);

    /// <summary>A difference from the expected figure: signed, one decimal, hours for minutes ("+2.7", "-3.0", "0.0").</summary>
    public static string SignedDifference(decimal value, FairnessUnit unit)
        => SignedOneDecimal(unit == FairnessUnit.Minutes ? value / 60m : value);

    /// <summary>A change between two periods: whole and signed for shifts and days, hours with one decimal for minutes.</summary>
    public static string SignedChange(decimal value, FairnessUnit unit)
    {
        if (unit == FairnessUnit.Minutes) return SignedOneDecimal(value / 60m);
        var whole = Math.Round(value, 0, MidpointRounding.AwayFromZero);
        if (whole == 0m) return "0";
        return (whole < 0m ? MinusSign : "+") + Math.Abs(whole).ToString("0", Inv);
    }

    /// <summary>A signed whole percent ("+13%", "-9%", "0%"), or an em dash when nothing was expected.</summary>
    public static string Percent(decimal? percent)
    {
        if (percent is null) return Dash;
        var whole = Math.Round(percent.Value, 0, MidpointRounding.AwayFromZero);
        if (whole == 0m) return "0%";
        return (whole < 0m ? MinusSign : "+") + Math.Abs(whole).ToString("0", Inv) + "%";
    }

    /// <summary>A plain count ("4").</summary>
    public static string Count(int count) => count.ToString("0", Inv);

    /// <summary>
    /// A figure inside a sentence: <see cref="Average"/>'s format, plus the hours unit for minutes ("12.5h", Hebrew "12.5" + the
    /// Hebrew hours letter). The chip beside it uses <see cref="FairnessMath.ChipText"/>, which drops a trailing ".0".
    /// </summary>
    public static string ValueText(decimal value, FairnessUnit unit)
    {
        var text = Average(value, unit);
        if (unit != FairnessUnit.Minutes) return text;
        return text + (IsHebrew ? "ש׳" : "h");
    }

    private static bool IsHebrew
        => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("he", StringComparison.OrdinalIgnoreCase);

    private static decimal Round1(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    private static string SignedOneDecimal(decimal value)
    {
        var rounded = Round1(value);
        if (rounded == 0m) return "0.0";
        return (rounded < 0m ? MinusSign : "+") + Math.Abs(rounded).ToString("0.0", Inv);
    }
}
