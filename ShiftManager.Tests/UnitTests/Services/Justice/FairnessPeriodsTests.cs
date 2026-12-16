using System.Globalization;
using FluentAssertions;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// Period resolution, the 92-day cap, prev / next and the compare presets (plan §4.5, golden data G4).
/// "Today" is Wed 2026-12-16 unless a case says otherwise. Pure date maths: no database, no clock.
/// </summary>
public class FairnessPeriodsTests
{
    private static readonly DateOnly Today = new(2026, 12, 16);

    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static FairnessPeriod P(FairnessPeriodKind kind, string from, string to, bool capped = false)
        => new(kind, D(from), D(to), capped);

    // ---- Resolve: defaults and the four kinds ------------------------------------------------------------------

    [Fact]
    public void Resolve_NoKindAndNoDates_IsTheWholeCurrentMonth()
    {
        var p = FairnessPeriods.Resolve(null, null, null, Today);

        p.Should().Be(P(FairnessPeriodKind.Month, "2026-12-01", "2026-12-31"));
    }

    [Fact]
    public void Resolve_Week_WithAFromKeepsThatDay()
    {
        // The drawer passes the calendar's StartDate as-is: a Wednesday stays a Wednesday.
        FairnessPeriods.Resolve(FairnessPeriodKind.Week, D("2026-12-16"), null, Today)
            .Should().Be(P(FairnessPeriodKind.Week, "2026-12-16", "2026-12-22"));
    }

    [Fact]
    public void Resolve_Week_WithoutAFromStartsOnTheSundayOnOrBeforeToday()
    {
        FairnessPeriods.Resolve(FairnessPeriodKind.Week, null, null, Today)
            .Should().Be(P(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19"));
        // Today is itself a Sunday.
        FairnessPeriods.Resolve(FairnessPeriodKind.Week, null, null, D("2026-12-13"))
            .Should().Be(P(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19"));
    }

    [Fact]
    public void Resolve_TwoWeeks_IsFourteenDaysFromTheStart()
    {
        FairnessPeriods.Resolve(FairnessPeriodKind.TwoWeeks, D("2026-12-13"), null, Today)
            .Should().Be(P(FairnessPeriodKind.TwoWeeks, "2026-12-13", "2026-12-26"));
        FairnessPeriods.Resolve(FairnessPeriodKind.TwoWeeks, null, null, Today)
            .Should().Be(P(FairnessPeriodKind.TwoWeeks, "2026-12-13", "2026-12-26"));
    }

    [Fact]
    public void Resolve_Month_FromTheFirstIsTheCalendarMonth()
    {
        FairnessPeriods.Resolve(FairnessPeriodKind.Month, D("2026-12-01"), null, Today)
            .Should().Be(P(FairnessPeriodKind.Month, "2026-12-01", "2026-12-31"));
        FairnessPeriods.Resolve(FairnessPeriodKind.Month, D("2028-02-01"), null, Today)
            .Should().Be(P(FairnessPeriodKind.Month, "2028-02-01", "2028-02-29"));
    }

    [Fact]
    public void Resolve_Month_FromMidMonth_IsTheCalendarsOwnMonthView()
    {
        // The calendar's month view from Dec 14 shows Dec 14 .. Jan 13 (start + days-in-start-month - 1).
        FairnessPeriods.Resolve(FairnessPeriodKind.Month, D("2026-12-14"), null, Today)
            .Should().Be(P(FairnessPeriodKind.Month, "2026-12-14", "2027-01-13"));
    }

    // ---- Calendar view -> drawer period (§4.5 table) -----------------------------------------------------------

    [Theory]
    [InlineData(FairnessPeriodKind.Week, "2026-12-13", "2026-12-13", "2026-12-19")]       // calendar week
    [InlineData(FairnessPeriodKind.TwoWeeks, "2026-12-13", "2026-12-13", "2026-12-26")]   // calendar 2 weeks
    [InlineData(FairnessPeriodKind.Month, "2026-12-01", "2026-12-01", "2026-12-31")]      // calendar month
    [InlineData(FairnessPeriodKind.Week, "2026-12-16", "2026-12-16", "2026-12-22")]       // calendar "next 7" (today..+6) is sent as period=week&from=StartDate
    public void Resolve_MatchesTheCalendarsExactDays(FairnessPeriodKind kind, string startDate, string from, string to)
    {
        var p = FairnessPeriods.Resolve(kind, D(startDate), null, Today);

        (p.From, p.To).Should().Be((D(from), D(to)));
        p.Kind.Should().Be(kind);
        p.WasCapped.Should().BeFalse();
    }

    // ---- Custom ------------------------------------------------------------------------------------------------

    [Fact]
    public void Resolve_Custom_92DaysIsKept()
    {
        var p = FairnessPeriods.Resolve(FairnessPeriodKind.Custom, D("2026-10-01"), D("2026-12-31"), Today);

        p.Should().Be(P(FairnessPeriodKind.Custom, "2026-10-01", "2026-12-31"));
        FairnessPeriods.LengthDays(p.From, p.To).Should().Be(92);
        p.WasCapped.Should().BeFalse();
    }

    [Fact]
    public void Resolve_Custom_93DaysIsCappedAt92_AndSaysSo()
    {
        var p = FairnessPeriods.Resolve(FairnessPeriodKind.Custom, D("2026-09-30"), D("2026-12-31"), Today);

        p.Should().Be(P(FairnessPeriodKind.Custom, "2026-09-30", "2026-12-30", capped: true));
        FairnessPeriods.LengthDays(p.From, p.To).Should().Be(92);
    }

    [Fact]
    public void Resolve_Custom_ToBeforeFrom_UsesTheFromDay()
    {
        FairnessPeriods.Resolve(FairnessPeriodKind.Custom, D("2026-12-10"), D("2026-12-01"), Today)
            .Should().Be(P(FairnessPeriodKind.Custom, "2026-12-10", "2026-12-10"));
    }

    [Fact]
    public void Resolve_Custom_MissingTo_IsTheMonthFromFrom_AndMissingFrom_IsTheMonthOfToday()
    {
        FairnessPeriods.Resolve(FairnessPeriodKind.Custom, D("2026-12-14"), null, Today)
            .Should().Be(P(FairnessPeriodKind.Month, "2026-12-14", "2027-01-13"));
        FairnessPeriods.Resolve(FairnessPeriodKind.Custom, null, D("2026-12-20"), Today)
            .Should().Be(P(FairnessPeriodKind.Month, "2026-12-01", "2026-12-31"));
    }

    [Fact]
    public void Resolve_NoKind_FromAndTo_IsCustom()
    {
        // Old /Admin/Analytics?from=...&to=... links keep working.
        FairnessPeriods.Resolve(null, D("2026-11-03"), D("2026-11-20"), Today)
            .Should().Be(P(FairnessPeriodKind.Custom, "2026-11-03", "2026-11-20"));
    }

    [Fact]
    public void Resolve_NoKind_OnlyFrom_IsTheMonthFromFrom()
    {
        FairnessPeriods.Resolve(null, D("2026-12-14"), null, Today)
            .Should().Be(P(FairnessPeriodKind.Month, "2026-12-14", "2027-01-13"));
    }

    [Theory]
    [InlineData(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19")]
    [InlineData(FairnessPeriodKind.TwoWeeks, "2026-12-13", "2026-12-26")]
    [InlineData(FairnessPeriodKind.Month, "2026-12-01", "2026-12-31")]
    public void Resolve_ToIsIgnoredForWeekTwoWeeksAndMonth(FairnessPeriodKind kind, string from, string expectedTo)
    {
        var p = FairnessPeriods.Resolve(kind, D(from), D("2026-12-03"), Today);

        p.To.Should().Be(D(expectedTo));
    }

    [Fact]
    public void Resolve_ClampsAnEndBeyondDateOnlyMax_WithoutThrowing()
    {
        FairnessPeriods.Resolve(FairnessPeriodKind.Month, D("9999-12-31"), null, Today)
            .Should().Be(P(FairnessPeriodKind.Month, "9999-12-31", "9999-12-31"));
        FairnessPeriods.Resolve(FairnessPeriodKind.Week, D("9999-12-29"), null, Today)
            .To.Should().Be(DateOnly.MaxValue);
        FairnessPeriods.Resolve(FairnessPeriodKind.Week, D("0001-01-01"), null, Today)
            .Should().Be(P(FairnessPeriodKind.Week, "0001-01-01", "0001-01-07"));
    }

    // ---- Prev / next -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19", "2026-12-06", "2026-12-12", "2026-12-20", "2026-12-26")]
    [InlineData(FairnessPeriodKind.TwoWeeks, "2026-12-13", "2026-12-26", "2026-11-29", "2026-12-12", "2026-12-27", "2027-01-09")]
    [InlineData(FairnessPeriodKind.Month, "2026-12-01", "2026-12-31", "2026-11-01", "2026-11-30", "2027-01-01", "2027-01-31")]    // AddMonths, end recomputed
    [InlineData(FairnessPeriodKind.Custom, "2026-12-10", "2026-12-20", "2026-11-29", "2026-12-09", "2026-12-21", "2026-12-31")]   // 11 days: moves by its own length
    public void PreviousAndNext_KeepTheKind_AndMoveByTheKindsStep(FairnessPeriodKind kind, string from, string to,
        string prevFrom, string prevTo, string nextFrom, string nextTo)
    {
        var p = P(kind, from, to);

        FairnessPeriods.Previous(p).Should().Be(P(kind, prevFrom, prevTo));
        FairnessPeriods.Next(p).Should().Be(P(kind, nextFrom, nextTo));
    }

    [Fact]
    public void Previous_FromTheFirstDayOfTime_IsNull_WithoutThrowing()
    {
        FairnessPeriods.Previous(P(FairnessPeriodKind.Week, "0001-01-01", "0001-01-07")).Should().BeNull();
        FairnessPeriods.Previous(P(FairnessPeriodKind.Month, "0001-01-01", "0001-01-31")).Should().BeNull();
    }

    [Fact]
    public void Next_FromTheLastDayOfTime_IsNull_WithoutThrowing()
    {
        FairnessPeriods.Next(P(FairnessPeriodKind.Week, "9999-12-25", "9999-12-31")).Should().BeNull();
        FairnessPeriods.Next(P(FairnessPeriodKind.Month, "9999-12-01", "9999-12-31")).Should().BeNull();
    }

    // ---- Compare presets ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19", "2026-12-06", "2026-12-12")]
    [InlineData(FairnessPeriodKind.TwoWeeks, "2026-12-13", "2026-12-26", "2026-11-29", "2026-12-12")]
    [InlineData(FairnessPeriodKind.Month, "2026-12-01", "2026-12-31", "2026-11-01", "2026-11-30")]
    [InlineData(FairnessPeriodKind.Custom, "2026-12-10", "2026-12-20", "2026-11-29", "2026-12-09")]
    public void ResolveCompare_Previous_IsWhatThisPagesPreviousArrowShows(FairnessPeriodKind kind, string from, string to,
        string cmpFrom, string cmpTo)
    {
        var now = P(kind, from, to);

        var compare = FairnessPeriods.ResolveCompare(FairnessCompareKind.Previous, null, null, now);

        compare.Should().Be(new FairnessCompare(FairnessCompareKind.Previous, D(cmpFrom), D(cmpTo), false));
        var arrow = FairnessPeriods.Previous(now)!;
        (compare!.From, compare.To).Should().Be((arrow.From, arrow.To));
    }

    [Fact]
    public void ResolveCompare_MonthEarlier_ShiftsBothEndsBackOneMonth()
    {
        // Week Dec 13-19 -> Nov 13-19.
        FairnessPeriods.ResolveCompare(FairnessCompareKind.MonthEarlier, null, null,
                P(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19"))
            .Should().Be(new FairnessCompare(FairnessCompareKind.MonthEarlier, D("2026-11-13"), D("2026-11-19"), false));

        // Months differ in length: Dec 14 - Mar 15 (92 days) shifted back is Nov 14 - Feb 15 (94 days), so it is held to the 92-day cap.
        var long92 = P(FairnessPeriodKind.Custom, "2026-12-14", "2027-03-15");
        var capped = FairnessPeriods.ResolveCompare(FairnessCompareKind.MonthEarlier, null, null, long92);
        FairnessPeriods.LengthDays(long92.From, long92.To).Should().Be(92);
        capped.Should().Be(new FairnessCompare(FairnessCompareKind.MonthEarlier, D("2026-11-14"), D("2027-02-13"), true));
        FairnessPeriods.LengthDays(capped!.From, capped.To).Should().Be(92);
    }

    [Fact]
    public void ResolveCompare_MonthEarlier_ClampsMarch31ToTheEndOfFebruary()
    {
        // Custom 2027-03-31..2027-04-06 -> 2027-02-28..2027-03-06 (DateOnly.AddMonths clamps the day).
        FairnessPeriods.ResolveCompare(FairnessCompareKind.MonthEarlier, null, null,
                P(FairnessPeriodKind.Custom, "2027-03-31", "2027-04-06"))
            .Should().Be(new FairnessCompare(FairnessCompareKind.MonthEarlier, D("2027-02-28"), D("2027-03-06"), false));
    }

    [Fact]
    public void ResolveCompare_MonthEarlier_OnALeapDay_IsAOneDayRange()
    {
        // Custom 2028-03-29..2028-03-31: Mar 29 - 1 month = Feb 29 exactly, Mar 31 clamps to Feb 29.
        var compare = FairnessPeriods.ResolveCompare(FairnessCompareKind.MonthEarlier, null, null,
            P(FairnessPeriodKind.Custom, "2028-03-29", "2028-03-31"));

        compare.Should().Be(new FairnessCompare(FairnessCompareKind.MonthEarlier, D("2028-02-29"), D("2028-02-29"), false));
        FairnessPeriods.LengthDays(compare!.From, compare.To).Should().Be(1);
    }

    [Fact]
    public void CompareOptions_AWeekOffersBothPresets()
    {
        FairnessPeriods.CompareOptions(P(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19"))
            .Should().Equal(FairnessCompareKind.Previous, FairnessCompareKind.MonthEarlier);
    }

    [Fact]
    public void ResolveCompare_Custom_IsCappedAt92Days_LikeTheMainRange()
    {
        var now = P(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19");

        var kept = FairnessPeriods.ResolveCompare(FairnessCompareKind.Custom, D("2026-09-01"), D("2026-12-01"), now);   // 92 days
        var capped = FairnessPeriods.ResolveCompare(FairnessCompareKind.Custom, D("2026-08-31"), D("2026-12-01"), now); // 93 days
        var backwards = FairnessPeriods.ResolveCompare(FairnessCompareKind.Custom, D("2026-12-10"), D("2026-12-01"), now);

        kept.Should().Be(new FairnessCompare(FairnessCompareKind.Custom, D("2026-09-01"), D("2026-12-01"), false));
        capped.Should().Be(new FairnessCompare(FairnessCompareKind.Custom, D("2026-08-31"), D("2026-11-30"), true));
        backwards.Should().Be(new FairnessCompare(FairnessCompareKind.Custom, D("2026-12-10"), D("2026-12-10"), false));
    }

    [Fact]
    public void ResolveCompare_Custom_WithADateMissing_IsNoComparison()
    {
        var now = P(FairnessPeriodKind.Week, "2026-12-13", "2026-12-19");

        FairnessPeriods.ResolveCompare(FairnessCompareKind.Custom, D("2026-12-01"), null, now).Should().BeNull();
        FairnessPeriods.ResolveCompare(FairnessCompareKind.Custom, null, D("2026-12-05"), now).Should().BeNull();
        FairnessPeriods.ResolveCompare(FairnessCompareKind.Custom, null, null, now).Should().BeNull();
        // No cmp at all and only one date: nothing either.
        FairnessPeriods.ResolveCompare(null, D("2026-12-01"), null, now).Should().BeNull();
        FairnessPeriods.ResolveCompare(null, null, null, now).Should().BeNull();
    }

    [Fact]
    public void ResolveCompare_NoCmpWithBothDates_IsCustom_SoOldLinksKeepWorking()
    {
        // Old /Admin/Analytics?cmpFrom=...&cmpTo=... links.
        FairnessPeriods.ResolveCompare(null, D("2026-11-01"), D("2026-11-30"), P(FairnessPeriodKind.Month, "2026-12-01", "2026-12-31"))
            .Should().Be(new FairnessCompare(FairnessCompareKind.Custom, D("2026-11-01"), D("2026-11-30"), false));
    }

    [Fact]
    public void LengthDays_GivesTheValuesOfTheLengthNote()
    {
        // Custom 2027-03-01..03-31 against a month earlier (02-01..02-28): "31 vs 28 days".
        var now = P(FairnessPeriodKind.Custom, "2027-03-01", "2027-03-31");
        var then = FairnessPeriods.ResolveCompare(FairnessCompareKind.MonthEarlier, null, null, now)!;
        FairnessPeriods.LengthDays(now.From, now.To).Should().Be(31);
        FairnessPeriods.LengthDays(then.From, then.To).Should().Be(28);

        // The leap-day case: "3 vs 1 days".
        var leap = P(FairnessPeriodKind.Custom, "2028-03-29", "2028-03-31");
        var leapThen = FairnessPeriods.ResolveCompare(FairnessCompareKind.MonthEarlier, null, null, leap)!;
        FairnessPeriods.LengthDays(leap.From, leap.To).Should().Be(3);
        FairnessPeriods.LengthDays(leapThen.From, leapThen.To).Should().Be(1);
    }

    // ---- Which presets are offered ---------------------------------------------------------------------------

    [Fact]
    public void CompareOptions_AMonthFromTheFirst_OffersOnlyPreviousPeriod()
    {
        // Dec 1-31: previous = Nov 1-30 and the same dates a month earlier = Nov 1-30: one option.
        FairnessPeriods.CompareOptions(P(FairnessPeriodKind.Month, "2026-12-01", "2026-12-31"))
            .Should().Equal(FairnessCompareKind.Previous);
    }

    [Fact]
    public void CompareOptions_AMonthFrom2027_01_31_OffersBoth_BecauseTheRangesDiffer()
    {
        var now = FairnessPeriods.Resolve(FairnessPeriodKind.Month, D("2027-01-31"), null, Today);

        var prev = FairnessPeriods.ResolveCompare(FairnessCompareKind.Previous, null, null, now)!;
        var earlier = FairnessPeriods.ResolveCompare(FairnessCompareKind.MonthEarlier, null, null, now)!;

        (prev.From, prev.To).Should().Be((D("2026-12-31"), D("2027-01-30")));
        (earlier.From, earlier.To).Should().Be((D("2026-12-31"), D("2027-02-02")));
        FairnessPeriods.CompareOptions(now).Should().Equal(FairnessCompareKind.Previous, FairnessCompareKind.MonthEarlier);
    }
}
