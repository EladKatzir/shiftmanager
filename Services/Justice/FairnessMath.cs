using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// The pure maths of the Justice tables (plan 4.4): the average, the expected figure of a group row under a basis, the
/// percent, the flag rule, the cells of the Shifts breakdown, the chip text, the summary sentence data and the bar scale.
/// Everything works on RAW base units (shifts, days, or chore MINUTES); nothing here knows a database, a clock or a
/// resource file. Rounding for display lives in <see cref="FairnessFormat"/>.
/// </summary>
public static class FairnessMath
{
    /// <summary>The rule of thumb behind every tag: at least this share of the expected figure...</summary>
    private const decimal FlagShare = 0.25m;

    /// <summary>...and at least this many people for a table or a group to be tagged at all.</summary>
    private const int MinPeopleForFlags = 4;

    /// <summary>...and at least two groups before a group table compares anything.</summary>
    private const int MinGroupsForFlags = 2;

    /// <summary>Most names a sentence lists on each side; the rest is a "more" count.</summary>
    private const int MaxMentions = 3;

    /// <summary>Per-person average: sum over people, 0 for nobody (never a division by zero).</summary>
    public static decimal Average(decimal sum, int people) => people > 0 ? sum / people : 0m;

    /// <summary>
    /// The expected (fair-share) figure of a group row, raw. <see cref="FairnessBasis.BySize"/>: the level total scaled by
    /// the group's share of the level's people. <see cref="FairnessBasis.EqualShare"/>: the level total over the groups that
    /// have people. A group without eligible people expects nothing under either basis.
    /// </summary>
    public static decimal Expected(FairnessBasis basis, decimal levelTotal, int levelPeople, int groupsWithPeople, int groupPeople)
    {
        if (groupPeople <= 0) return 0m;
        return basis == FairnessBasis.EqualShare
            ? (groupsWithPeople > 0 ? levelTotal / groupsWithPeople : 0m)
            : (levelPeople > 0 ? levelTotal * groupPeople / levelPeople : 0m);
    }

    /// <summary>(Total - Expected) over Expected, in percent; null when nothing was expected.</summary>
    public static decimal? Percent(decimal total, decimal expected)
        => expected == 0m ? null : (total - expected) / expected * 100m;

    /// <summary>The smallest raw gap that can be tagged: two shifts, two days or sixty minutes.</summary>
    public static decimal MinUnits(FairnessUnit unit) => unit == FairnessUnit.Minutes ? 60m : 2m;

    /// <summary>Tables with fewer than four counted people print numbers but no tags; a group table also needs two groups.</summary>
    public static bool FlagsEnabled(bool isGroupTable, int countedPeople, int groupsWithPeople)
        => countedPeople >= MinPeopleForFlags && (!isGroupTable || groupsWithPeople >= MinGroupsForFlags);

    /// <summary>
    /// Over / Under when the raw gap is at least a quarter of the expected figure AND at least <see cref="MinUnits"/>.
    /// No tag when the table has tags switched off or nothing was expected.
    /// </summary>
    public static FlagDirection Flag(decimal total, decimal expected, FairnessUnit unit, bool enabled)
    {
        if (!enabled || expected <= 0m) return FlagDirection.None;
        var difference = total - expected;
        var size = Math.Abs(difference);
        if (size < FlagShare * expected || size < MinUnits(unit)) return FlagDirection.None;
        return difference > 0m ? FlagDirection.Over : FlagDirection.Under;
    }

    /// <summary>A group row's tag: <see cref="Flag"/> withheld for a group of fewer than four eligible people.</summary>
    public static FlagDirection GroupFlag(decimal total, decimal expected, FairnessUnit unit, bool tableFlagsEnabled, int groupPeople)
        => Flag(total, expected, unit, tableFlagsEnabled && groupPeople >= MinPeopleForFlags);

    /// <summary>
    /// One breakdown cell of a PERSON row: the expected figure is the bucket's level total over ALL counted people
    /// (not over the people who hold a shift of that bucket).
    /// </summary>
    public static FairnessCell PersonCell(ShiftBucket bucket, int done, int planned, decimal bucketLevelTotal, int countedPeople, bool flagsEnabled)
    {
        var total = done + planned;
        var expected = Average(bucketLevelTotal, countedPeople);
        return new FairnessCell(bucket, done, planned, expected, total - expected,
            Flag(total, expected, FairnessUnit.Shifts, flagsEnabled));
    }

    /// <summary>One breakdown cell of a GROUP row (a desk): the bucket's expected figure under the table's basis.</summary>
    public static FairnessCell GroupCell(ShiftBucket bucket, int done, int planned, FairnessBasis basis, decimal bucketLevelTotal,
        int levelPeople, int groupsWithPeople, int groupPeople, bool tableFlagsEnabled)
    {
        var total = done + planned;
        var expected = Expected(basis, bucketLevelTotal, levelPeople, groupsWithPeople, groupPeople);
        return new FairnessCell(bucket, done, planned, expected, total - expected,
            GroupFlag(total, expected, FairnessUnit.Shifts, tableFlagsEnabled, groupPeople));
    }

    /// <summary>
    /// The signed chip next to a figure: "+4", "-3" (U+2212), hours for minutes ("+1.5h"). Shifts and days round away from
    /// zero; the sign is decided AFTER rounding so a value that rounds to zero carries none.
    /// </summary>
    public static string ChipText(decimal difference, FairnessUnit unit)
    {
        if (unit == FairnessUnit.Minutes)
        {
            var minutes = (int)Math.Min(int.MaxValue, Math.Round(Math.Abs(difference), 0, MidpointRounding.AwayFromZero));
            var text = DurationFormat.FormatHours(minutes);
            return minutes == 0 ? text : Sign(difference) + text;
        }

        var whole = Math.Round(difference, 0, MidpointRounding.AwayFromZero);
        if (whole == 0m) return "0";
        return Sign(whole) + Math.Abs(whole).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Sign(decimal value) => value < 0m ? "−" : "+";

    /// <summary>
    /// The sentence data of a table: which kind it is (checked in order), and the named outliers on each side. A row is an
    /// outlier when it carries a tag; the biggest gaps come first, ties keep the table's order, and each side lists at most
    /// three names plus a count of the rest.
    /// </summary>
    public static FairnessSummary Summarize(IReadOnlyList<FairnessRow> rows, int countedPeople, int groupsWithPeople, decimal levelTotal, bool isGroupTable)
    {
        FairnessSummary Plain(FairnessSummaryKind kind) => new(kind, [], [], 0, 0);

        if (countedPeople <= 0) return Plain(FairnessSummaryKind.NoPeople);
        if (levelTotal <= 0m) return Plain(FairnessSummaryKind.NoWork);
        if (countedPeople < MinPeopleForFlags) return Plain(FairnessSummaryKind.TooFew);
        if (isGroupTable && groupsWithPeople < MinGroupsForFlags) return Plain(FairnessSummaryKind.OneGroup);

        var over = rows.Where(r => r.Flag == FlagDirection.Over).OrderByDescending(r => r.Difference).ToList();
        var under = rows.Where(r => r.Flag == FlagDirection.Under).OrderBy(r => r.Difference).ToList();
        if (over.Count == 0 && under.Count == 0) return Plain(FairnessSummaryKind.Even);

        return new FairnessSummary(
            FairnessSummaryKind.Outliers,
            over.Take(MaxMentions).Select(r => new FairnessMention(r.Name, r.Difference)).ToList(),
            under.Take(MaxMentions).Select(r => new FairnessMention(r.Name, r.Difference)).ToList(),
            Math.Max(0, over.Count - MaxMentions),
            Math.Max(0, under.Count - MaxMentions));
    }

    /// <summary>
    /// The longest bar of a table: the biggest total or expected tick among the rows given (the caller adds the greyed
    /// rows, which share the scale), never below 1 so an all-zero level still draws.
    /// </summary>
    public static decimal ScaleMax(IEnumerable<FairnessRow> rows)
    {
        var max = 1m;
        foreach (var row in rows)
            max = Math.Max(max, Math.Max(row.Total, row.Expected));
        return max;
    }
}
