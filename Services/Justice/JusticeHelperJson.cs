using System.Globalization;

namespace ShiftManager.Services;

/// <summary>
/// What the three calendar hosts (Shifts, Chores, On-call) share when they answer the drawer's candidate helper (plan 10, 4.9 and 6.3):
/// the period of the numbers and the JSON the drawer reads. One place, so the three hosts cannot print a number three ways. Every figure is
/// formatted with <see cref="FairnessFormat"/> (invariant digits); the only text that is localized is the preview's two sentences.
/// </summary>
internal static class JusticeHelperJson
{
    /// <summary>
    /// The period the helper measures over: the drawer's <paramref name="from"/> / <paramref name="to"/> when BOTH are given (sanitized and
    /// capped like every custom range), else the calendar's own visible range. The calendar's range is the page's
    /// <c>CalculateDateRange()</c> (local date), never a UTC date; <paramref name="today"/> only matters for a missing end.
    /// </summary>
    public static FairnessPeriod Period(DateOnly? from, DateOnly? to, DateOnly calendarFrom, DateOnly calendarTo, DateOnly today)
        => from is not null && to is not null
            ? FairnessPeriods.Resolve(FairnessPeriodKind.Custom, from, to, today)
            : FairnessPeriods.Resolve(FairnessPeriodKind.Custom, calendarFrom, calendarTo, today);

    /// <summary>The wire token of a flag: <c>none</c>, <c>over</c>, <c>under</c>.</summary>
    public static string FlagToken(FlagDirection flag) => flag switch
    {
        FlagDirection.Over => "over",
        FlagDirection.Under => "under",
        _ => "none",
    };

    private static string Suffix(FairnessUnit unit)
        => unit != FairnessUnit.Minutes ? string.Empty
            : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("he", StringComparison.OrdinalIgnoreCase) ? "ש׳" : "h";

    /// <summary>A total ("7", "12.5h").</summary>
    public static string TotalLabel(decimal value, FairnessUnit unit) => FairnessFormat.Number(value, unit) + Suffix(unit);

    /// <summary>An average ("6.2", "12.5h").</summary>
    public static string AverageLabel(decimal value, FairnessUnit unit) => FairnessFormat.Average(value, unit) + Suffix(unit);

    /// <summary>A signed difference from the average, with the real minus sign U+2212 ("+2.7", "−3.0", "−1.5h").</summary>
    public static string DifferenceLabel(decimal value, FairnessUnit unit) => FairnessFormat.SignedDifference(value, unit) + Suffix(unit);

    /// <summary>One entry of <c>candidates[]</c>. <paramref name="warnings"/> are already in their final form (localized text for shifts, keys for the others).</summary>
    public static object Candidate(RankedCandidate c, IEnumerable<string> warnings) => new
    {
        userId = c.UserId,
        displayName = c.DisplayName,
        avatarUrl = c.AvatarUrl,
        total = c.Total,
        totalLabel = TotalLabel(c.Total, c.Unit),
        average = c.Average,
        averageLabel = AverageLabel(c.Average, c.Unit),
        difference = c.Difference,
        differenceLabel = DifferenceLabel(c.Difference, c.Unit),
        flag = FlagToken(c.Flag),
        inPool = c.InPool,
        isHardBlocked = c.Eligibility.IsHardBlocked,
        warnings = warnings.ToList(),
    };

    /// <summary>One entry of <c>hardBlocked[]</c>.</summary>
    public static object Blocked(RankedCandidate c) => new
    {
        userId = c.UserId,
        displayName = c.DisplayName,
        avatarUrl = c.AvatarUrl,
        hardBlockReason = c.Eligibility.HardBlockReason,
        inPool = c.InPool,
    };

    /// <summary>
    /// The preview payload. <paramref name="localize"/> turns a resource key into its text; the two sentences keep their arrows in the resource
    /// ("Total {0} → {1}"). The average sentence is replaced by "not counted in this average" when the work will not enter the group's average
    /// (a shift or chore of someone outside it).
    /// </summary>
    public static object Preview(ImpactPreviewViewModel p, string kind, Func<string, string> localize)
    {
        var outside = !p.InPool && kind != "onduty";
        var total = string.Format(CultureInfo.CurrentCulture, localize("Justice_Panel_TotalNow"),
            TotalLabel(p.TotalBefore, p.Unit), TotalLabel(p.TotalAfter, p.Unit));
        var average = outside
            ? localize("Justice_Panel_OutsideAverage")
            : string.Format(CultureInfo.CurrentCulture, localize("Justice_Panel_AverageNow"),
                AverageLabel(p.AverageBefore, p.Unit), AverageLabel(p.AverageAfter, p.Unit));
        return new
        {
            totalBefore = p.TotalBefore,
            totalAfter = p.TotalAfter,
            averageBefore = p.AverageBefore,
            averageAfter = p.AverageAfter,
            totalText = total,
            averageText = average,
            flagAfter = FlagToken(p.FlagAfter),
            chipAfter = p.FlagAfter == FlagDirection.None ? string.Empty : FairnessMath.ChipText(p.DifferenceAfter, p.Unit),
            inPool = p.InPool,
        };
    }
}
