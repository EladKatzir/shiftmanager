using System.Globalization;
using FluentAssertions;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// G7 — the exact-number formats of R12 (plan §4.4): invariant digits whatever <c>CurrentCulture</c> is
/// (every case runs under a comma-decimal one), the sign decided after rounding (never "-0.0" / "+0%"),
/// away-from-zero midpoints, parts rounded on their own, and hours = minutes ÷ 60.
/// </summary>
public class FairnessFormatTests
{
    private const string Minus = "−";
    private const string Dash = "—";

    /// <summary>Runs <paramref name="act"/> with a comma-decimal <c>CurrentCulture</c> and the given UI culture; restores both.</summary>
    private static void Under(string uiCulture, Action act, string currentCulture = "de-DE")
    {
        var culture = CultureInfo.CurrentCulture;
        var ui = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(currentCulture);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(uiCulture);
            act();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = ui;
        }
    }

    // ---- Total cell: "9 = 6 + 3" ------------------------------------------------------------------------------

    [Theory]
    [InlineData(FairnessUnit.Shifts, 6, 3, "9 = 6 + 3")]
    [InlineData(FairnessUnit.Minutes, 480, 270, "12.5 = 8.0 + 4.5")]
    [InlineData(FairnessUnit.Minutes, 20, 20, "0.7 = 0.3 + 0.3")]   // each part rounded on its own; the total stays exact (40 min = 0.67 h)
    public void TotalCell_ShowsTotalEqualsDonePlusPlanned(FairnessUnit unit, double done, double planned, string expected)
    {
        Under("en-US", () => FairnessFormat.TotalCell((decimal)done, (decimal)planned, unit).Should().Be(expected));
        Under("he-IL", () => FairnessFormat.TotalCell((decimal)done, (decimal)planned, unit).Should().Be(expected));
    }

    [Fact]
    public void Number_IsAWholeNumberForShiftsAndDays_AndHoursWithOneDecimalForMinutes()
    {
        Under("en-US", () =>
        {
            FairnessFormat.Number(9m, FairnessUnit.Shifts).Should().Be("9");
            FairnessFormat.Number(0m, FairnessUnit.Days).Should().Be("0");
            FairnessFormat.Number(750m, FairnessUnit.Minutes).Should().Be("12.5");
            FairnessFormat.Number(0m, FairnessUnit.Minutes).Should().Be("0.0");
            FairnessFormat.Count(4).Should().Be("4");
        });
    }

    // ---- Average / per person / fair share: one decimal --------------------------------------------------------

    [Theory]
    [InlineData(FairnessUnit.Shifts, 6.25, "6.3")]     // midpoint: away from zero
    [InlineData(FairnessUnit.Shifts, 6.0, "6.0")]
    [InlineData(FairnessUnit.Shifts, 3.65, "3.7")]     // desk L per person (73 / 20)
    [InlineData(FairnessUnit.Minutes, 250.0, "4.2")]   // 4.1666 h
    public void Average_IsOneDecimalWithAnInvariantPoint(FairnessUnit unit, double value, string expected)
    {
        Under("en-US", () => FairnessFormat.Average((decimal)value, unit).Should().Be(expected));
        Under("he-IL", () => FairnessFormat.Average((decimal)value, unit).Should().Be(expected));
    }

    // ---- Difference: signed, one decimal, the sign after rounding -----------------------------------------------

    [Theory]
    [InlineData(FairnessUnit.Shifts, 2.7, "+2.7")]
    [InlineData(FairnessUnit.Shifts, -3.0, Minus + "3.0")]
    [InlineData(FairnessUnit.Shifts, 2.25, "+2.3")]     // away from zero
    [InlineData(FairnessUnit.Shifts, -2.25, Minus + "2.3")]
    [InlineData(FairnessUnit.Shifts, -0.0167, "0.0")]   // 6 against 361 / 60: rounds to zero -> no sign, never "-0.0"
    public void SignedDifference_IsSignedOneDecimal_AndZeroPrintsWithoutASign(FairnessUnit unit, double value, string expected)
    {
        Under("en-US", () => FairnessFormat.SignedDifference((decimal)value, unit).Should().Be(expected));
        Under("he-IL", () => FairnessFormat.SignedDifference((decimal)value, unit).Should().Be(expected));
    }

    // ---- Percent ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(12.5, "+13%")]                  // Percent(9, 8): midpoint away from zero
    [InlineData(-12.5, Minus + "13%")]          // Percent(7, 8)
    [InlineData(42.857, "+43%")]
    [InlineData(-8.75, Minus + "9%")]           // desk L under By size
    [InlineData(-0.277, "0%")]                  // rounds to zero: no sign
    [InlineData(null, Dash)]                    // no expected -> an em dash
    public void Percent_IsASignedWholeNumber_OrADashWhenThereIsNoExpected(double? value, string expected)
    {
        decimal? pct = value is null ? null : (decimal)value.Value;

        Under("en-US", () => FairnessFormat.Percent(pct).Should().Be(expected));
        Under("he-IL", () => FairnessFormat.Percent(pct).Should().Be(expected));
    }

    // ---- Change (then -> now) -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(FairnessUnit.Shifts, 3.0, "+3")]       // a change of whole numbers stays whole
    [InlineData(FairnessUnit.Days, -5.0, Minus + "5")]
    [InlineData(FairnessUnit.Minutes, 90.0, "+1.5")]   // hours with one decimal
    public void SignedChange_IsWholeForCounts_AndOneDecimalHoursForMinutes(FairnessUnit unit, double value, string expected)
    {
        Under("en-US", () => FairnessFormat.SignedChange((decimal)value, unit).Should().Be(expected));
    }

    // ---- Sentences ----------------------------------------------------------------------------------------------

    [Fact]
    public void ValueText_IsTheAverageFormatPlusTheHoursUnit_WhileTheChipKeepsFormatHours()
    {
        Under("en-US", () =>
        {
            FairnessFormat.ValueText(6.0m, FairnessUnit.Shifts).Should().Be("6.0");
            FairnessFormat.ValueText(6.25m, FairnessUnit.Shifts).Should().Be("6.3");
            FairnessFormat.ValueText(750m, FairnessUnit.Minutes).Should().Be("12.5h");
            // "Above the average (8.0h): Dana (+8h)": the value keeps ".0", the chip drops it.
            FairnessFormat.ValueText(480m, FairnessUnit.Minutes).Should().Be("8.0h");
            FairnessMath.ChipText(480m, FairnessUnit.Minutes).Should().Be("+8h");
        });
        Under("he-IL", () =>
        {
            FairnessFormat.ValueText(6.0m, FairnessUnit.Shifts).Should().Be("6.0");
            FairnessFormat.ValueText(750m, FairnessUnit.Minutes).Should().Be("12.5ש׳");
            FairnessMath.ChipText(480m, FairnessUnit.Minutes).Should().Be("+8ש׳");
        });
    }

    // ---- Culture independence ----------------------------------------------------------------------------------

    [Fact]
    public void EveryFigure_IsTheSameUnderCommaDecimalAndRightToLeftCultures()
    {
        string Render() => string.Join("|",
            FairnessFormat.TotalCell(480m, 270m, FairnessUnit.Minutes),
            FairnessFormat.Average(6.25m, FairnessUnit.Shifts),
            FairnessFormat.SignedDifference(2.7m, FairnessUnit.Shifts),
            FairnessFormat.SignedDifference(-3m, FairnessUnit.Shifts),
            FairnessFormat.Percent(43m),
            FairnessFormat.Percent(null),
            FairnessFormat.Percent(FairnessMath.Percent(9m, 8m)),    // +12.5% -> +13%: midpoints round away from zero
            FairnessFormat.Percent(FairnessMath.Percent(7m, 8m)),    // -12.5% -> -13%
            FairnessFormat.SignedChange(90m, FairnessUnit.Minutes));

        string reference = "";
        Under("en-US", () => reference = Render(), currentCulture: "en-US");
        reference.Should().Contain("|+13%|" + Minus + "13%|");

        foreach (var (ui, current) in new[] { ("en-US", "fr-FR"), ("he-IL", "de-DE"), ("he-IL", "he-IL"), ("en-US", "ar-SA") })
        {
            string actual = "";
            Under(ui, () => actual = Render(), current);
            actual.Should().Be(reference, $"UI {ui}, culture {current}");
        }
    }
}
