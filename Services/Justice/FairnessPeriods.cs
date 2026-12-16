namespace ShiftManager.Services;

/// <summary>
/// Period arithmetic of the Justice page (plan 4.5): resolving the request into one concrete date range, stepping to the
/// previous / next range, and resolving the second period of a comparison. Pure date maths: no clock (the caller passes
/// "today"), no database. Nothing here throws on a date at the edge of <see cref="DateOnly"/>; a step that would leave the
/// supported range answers null and a range end is clamped to <see cref="DateOnly.MaxValue"/>.
/// </summary>
public static class FairnessPeriods
{
    /// <summary>The longest range a custom period (or a custom comparison) may cover, in days.</summary>
    public const int MaxCustomDays = 92;

    /// <summary>
    /// Resolves a request. Week and two weeks start on <paramref name="from"/> or, without one, on the Sunday on or before
    /// today. A month starts on <paramref name="from"/> or the 1st of today's month and runs its start month's length
    /// (the calendar's own month view). <paramref name="to"/> matters for a custom range only; with no kind, both dates mean
    /// custom and a lone <paramref name="from"/> means the month from there.
    /// </summary>
    public static FairnessPeriod Resolve(FairnessPeriodKind? kind, DateOnly? from, DateOnly? to, DateOnly today)
    {
        var effective = kind ?? (from is not null && to is not null ? FairnessPeriodKind.Custom : FairnessPeriodKind.Month);

        switch (effective)
        {
            case FairnessPeriodKind.Week:
            {
                var start = from ?? SundayOnOrBefore(today);
                return new FairnessPeriod(FairnessPeriodKind.Week, start, AddDaysClamped(start, 6), false);
            }
            case FairnessPeriodKind.TwoWeeks:
            {
                var start = from ?? SundayOnOrBefore(today);
                return new FairnessPeriod(FairnessPeriodKind.TwoWeeks, start, AddDaysClamped(start, 13), false);
            }
            case FairnessPeriodKind.Custom when from is not null && to is not null:
            {
                var (end, capped) = CapRange(from.Value, to.Value);
                return new FairnessPeriod(FairnessPeriodKind.Custom, from.Value, end, capped);
            }
            default:
            {
                // Month, and a custom range with a missing date: the month from `from`, else the month of today.
                var start = from ?? new DateOnly(today.Year, today.Month, 1);
                return MonthFrom(start);
            }
        }
    }

    /// <summary>The range one step back: a week or two, a month (end recomputed), or a custom range's own length. Null at the edge of time.</summary>
    public static FairnessPeriod? Previous(FairnessPeriod period)
    {
        try
        {
            switch (period.Kind)
            {
                case FairnessPeriodKind.Week:
                    return new FairnessPeriod(period.Kind, period.From.AddDays(-7), period.To.AddDays(-7), false);
                case FairnessPeriodKind.TwoWeeks:
                    return new FairnessPeriod(period.Kind, period.From.AddDays(-14), period.To.AddDays(-14), false);
                case FairnessPeriodKind.Month:
                    return MonthFrom(period.From.AddMonths(-1));
                default:
                {
                    var length = LengthDays(period.From, period.To);
                    return new FairnessPeriod(period.Kind, period.From.AddDays(-length), period.From.AddDays(-1), false);
                }
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>The range one step forward; the mirror of <see cref="Previous"/>. Null at the edge of time.</summary>
    public static FairnessPeriod? Next(FairnessPeriod period)
    {
        try
        {
            switch (period.Kind)
            {
                case FairnessPeriodKind.Week:
                    return new FairnessPeriod(period.Kind, period.From.AddDays(7), period.To.AddDays(7), false);
                case FairnessPeriodKind.TwoWeeks:
                    return new FairnessPeriod(period.Kind, period.From.AddDays(14), period.To.AddDays(14), false);
                case FairnessPeriodKind.Month:
                {
                    var start = period.From.AddMonths(1);
                    return new FairnessPeriod(period.Kind, start, MonthEnd(start), false);
                }
                default:
                {
                    var length = LengthDays(period.From, period.To);
                    var start = period.To.AddDays(1);
                    return new FairnessPeriod(period.Kind, start, start.AddDays(length - 1), false);
                }
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// The second period of a comparison. <c>Previous</c> is what the page's previous arrow shows; <c>MonthEarlier</c> shifts
    /// both ends back one calendar month; <c>Custom</c> needs both dates and follows the same cap rules as the main range.
    /// With no kind, two dates mean custom (old links). Anything else, or a range that would leave the supported dates, is
    /// null: no comparison.
    /// </summary>
    public static FairnessCompare? ResolveCompare(FairnessCompareKind? kind, DateOnly? from, DateOnly? to, FairnessPeriod now)
    {
        var effective = kind ?? (from is not null && to is not null ? FairnessCompareKind.Custom : (FairnessCompareKind?)null);
        switch (effective)
        {
            case FairnessCompareKind.Previous:
            {
                var previous = Previous(now);
                return previous is null ? null : new FairnessCompare(FairnessCompareKind.Previous, previous.From, previous.To, false);
            }
            case FairnessCompareKind.MonthEarlier:
            {
                try
                {
                    // Months differ in length, so the shifted range can be longer than the original: hold it to the same
                    // 92-day cap as every other comparison range (plan 6.2 / 6.5) and say so.
                    var (end, capped) = CapRange(now.From.AddMonths(-1), now.To.AddMonths(-1));
                    return new FairnessCompare(FairnessCompareKind.MonthEarlier, now.From.AddMonths(-1), end, capped);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return null;
                }
            }
            case FairnessCompareKind.Custom when from is not null && to is not null:
            {
                var (end, capped) = CapRange(from.Value, to.Value);
                return new FairnessCompare(FairnessCompareKind.Custom, from.Value, end, capped);
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// The preset comparisons worth offering for <paramref name="now"/>: always the previous period, plus "a month earlier"
    /// when it is a different range (a calendar month from the 1st has the same range both ways, so it offers one).
    /// </summary>
    public static IReadOnlyList<FairnessCompareKind> CompareOptions(FairnessPeriod now)
    {
        var previous = ResolveCompare(FairnessCompareKind.Previous, null, null, now);
        var earlier = ResolveCompare(FairnessCompareKind.MonthEarlier, null, null, now);

        var options = new List<FairnessCompareKind>(2);
        if (previous is not null) options.Add(FairnessCompareKind.Previous);
        if (earlier is not null && (previous is null || previous.From != earlier.From || previous.To != earlier.To))
            options.Add(FairnessCompareKind.MonthEarlier);
        return options;
    }

    /// <summary>The number of days from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    public static int LengthDays(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber + 1;

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static DateOnly SundayOnOrBefore(DateOnly day) => AddDaysClamped(day, -(int)day.DayOfWeek);

    /// <summary>A calendar month view from <paramref name="start"/>: the start day plus the start month's length, minus one.</summary>
    private static FairnessPeriod MonthFrom(DateOnly start) => new(FairnessPeriodKind.Month, start, MonthEnd(start), false);

    private static DateOnly MonthEnd(DateOnly start)
        => AddDaysClamped(start, DateTime.DaysInMonth(start.Year, start.Month) - 1);

    /// <summary>A day later or earlier, held inside the supported dates instead of throwing.</summary>
    private static DateOnly AddDaysClamped(DateOnly day, int days)
    {
        var number = (long)day.DayNumber + days;
        number = Math.Clamp(number, DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber);
        return DateOnly.FromDayNumber((int)number);
    }

    /// <summary>An end before the start becomes the start day; more than 92 days is cut to 92 and reported.</summary>
    private static (DateOnly End, bool Capped) CapRange(DateOnly from, DateOnly to)
    {
        if (to < from) return (from, false);
        if (LengthDays(from, to) > MaxCustomDays) return (AddDaysClamped(from, MaxCustomDays - 1), true);
        return (to, false);
    }
}
