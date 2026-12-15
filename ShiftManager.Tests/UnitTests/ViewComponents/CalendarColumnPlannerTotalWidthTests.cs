using FluentAssertions;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// PT-03 (playtest O2, third finding; owner answer Q13 = A): the weekly-total column's default width.
///
/// Its header "סה"כ משמרות" (<c>white-space: nowrap</c>) measured 101 px wide (scrollWidth) in a 80 px column, so the text was clipped
/// ("סה"כ משמ"). The default was raised to 112 px, then (controller decision D13, from the lane-2 browser check of batch 1) to 116 px:
/// at 112 px the Hebrew label still spilled 1.4 px into the cell padding whenever the table was not stretched (a window narrower than
/// about 1340 px), because the label needs 89.41 px of text plus 24 px of padding = 114 px at least, and font metrics differ by
/// machine, hence the margin. Only the DEFAULT changes: a width the user saved still wins (the planner looks the saved width up by
/// key), and the column count invariant of <c>CalendarColumnPlannerTests</c> is not touched.
/// </summary>
public sealed class CalendarColumnPlannerTotalWidthTests
{
    /// <summary>The smallest column width that holds the Hebrew header text, measured in the browser (text 89.41 px + 2 x 12 px padding, rounded up; lane-2 check of batch 1).</summary>
    private const int MeasuredHeaderNeedPx = 114;

    private static List<DateOnly> Days(int n) =>
        Enumerable.Range(0, n).Select(i => new DateOnly(2026, 12, 13).AddDays(i)).ToList();

    private static readonly Dictionary<string, int> NoSaved = new();

    [Fact]
    public void DefaultTotalWidth_Fits_TheHeaderText()
    {
        CalendarColumnPlanner.DefaultTotalWidth.Should().BeGreaterThanOrEqualTo(116, "D13: the measured minimum is 114 px, and font metrics differ by machine");
        CalendarColumnPlanner.DefaultTotalWidth.Should().BeGreaterThan(MeasuredHeaderNeedPx, "the header text must not be clipped at the default width");
    }

    [Fact]
    public void WithNothingSaved_TheTotalColumn_UsesTheDefaultTotalWidth_AndCarriesItAsItsResetWidth()
    {
        var plan = CalendarColumnPlanner.Build(Days(7), hasShiftCount: true, isCompact: false, NoSaved);

        var total = plan[^1];
        total.Key.Should().Be("total");
        total.Width.Should().BeGreaterThanOrEqualTo(112);
        total.Width.Should().Be(CalendarColumnPlanner.DefaultTotalWidth);
        total.DefaultWidth.Should().Be(CalendarColumnPlanner.DefaultTotalWidth, "double-click-to-reset restores the default from data-default-width");
    }

    [Fact]
    public void ACompactMonthGrid_GivesTheTotalColumnTheSameDefault()
    {
        var plan = CalendarColumnPlanner.Build(Days(30), hasShiftCount: true, isCompact: true, NoSaved);

        plan[^1].Width.Should().Be(CalendarColumnPlanner.DefaultTotalWidth);
    }

    [Fact]
    public void ASavedTotalWidth_StillWins_OverTheNewDefault()
    {
        var saved = new Dictionary<string, int> { ["total"] = 95 };

        var plan = CalendarColumnPlanner.Build(Days(7), hasShiftCount: true, isCompact: false, saved);

        var total = plan[^1];
        total.Width.Should().Be(95, "a width the user dragged to is theirs");
        total.DefaultWidth.Should().Be(CalendarColumnPlanner.DefaultTotalWidth);
    }

    [Fact]
    public void TheColumnCount_IsUnchanged()
    {
        CalendarColumnPlanner.Build(Days(7), hasShiftCount: true, isCompact: false, NoSaved).Should().HaveCount(7 + 1 + 1);
        CalendarColumnPlanner.Build(Days(7), hasShiftCount: false, isCompact: false, NoSaved).Should().HaveCount(7 + 1);
    }

    [Fact]
    public void WithoutAShiftCountColumn_NoTotalColumnIsPlanned()
    {
        CalendarColumnPlanner.Build(Days(7), hasShiftCount: false, isCompact: false, NoSaved)
            .Should().NotContain(c => c.Key == "total");
    }
}
