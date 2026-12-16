using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// Hand-built <see cref="FairnessView"/> pieces for the B1 pure tests (no database). Totals, averages, flags, the
/// summary and the scale are derived through <see cref="FairnessMath"/>, so a table here is what a builder would
/// hand back. This helper holds no test cases.
/// </summary>
internal static class FairnessTestData
{
    public static readonly DateOnly Today = new(2026, 12, 16);

    public static readonly FairnessPeriod December =
        new(FairnessPeriodKind.Month, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), false);

    public static FairnessQuery Query(
        FairnessTab tab = FairnessTab.Shifts,
        FairnessPeriod? period = null,
        FairnessCompare? compare = null,
        FairnessBasis basis = FairnessBasis.BySize)
        => new(tab, period ?? December, MoleculeId: 1, JobTypeId: null, AreaId: 1, Chores: null,
            Basis: basis, Compare: compare);

    public static FairnessCell Cell(ShiftBucket bucket, int done, int planned, decimal expected = 0m)
        => new(bucket, done, planned, expected, done + planned - expected, FlagDirection.None);

    public static FairnessRow PersonRow(int userId, string name, decimal done, decimal planned, decimal average,
        FlagDirection flag = FlagDirection.None, IReadOnlyList<FairnessCell>? breakdown = null,
        FairnessRowThen? then = null)
    {
        var total = done + planned;
        return new FairnessRow($"p{userId}", null, userId, FairnessRowKind.Person, name, null, done, planned,
            1, null, average, total - average, FairnessMath.Percent(total, average), flag,
            breakdown ?? [], [], false, false, null, then);
    }

    public static FairnessRow GroupRow(string domId, int id, FairnessRowKind kind, string name, decimal done,
        decimal planned, int people, decimal expected, FlagDirection flag = FlagDirection.None,
        IReadOnlyList<FairnessCell>? breakdown = null, string? exportKey = null, FairnessRowThen? then = null)
    {
        var total = done + planned;
        return new FairnessRow(domId, exportKey, id, kind, name, null, done, planned, people, null, expected,
            total - expected, FairnessMath.Percent(total, expected), flag, breakdown ?? [], [], false, false, null, then);
    }

    /// <summary>One person per (name, total) pair, all of it "done"; the table average and the flags come from <see cref="FairnessMath"/>.</summary>
    public static FairnessTable PersonTable(string id, FairnessUnit unit, params (int UserId, string Name, decimal Total)[] people)
    {
        var sum = people.Sum(p => p.Total);
        var average = FairnessMath.Average(sum, people.Length);
        var enabled = FairnessMath.FlagsEnabled(false, people.Length, people.Length);
        var rows = people
            .Select(p => PersonRow(p.UserId, p.Name, p.Total, 0m, average,
                FairnessMath.Flag(p.Total, average, unit, enabled)))
            .ToList();
        return Table(id, unit, FairnessRowKind.Person, rows, isGroupTable: false);
    }

    /// <summary>Completes a table from its rows the way a builder does (levels, averages, flags switch, summary, scale).</summary>
    public static FairnessTable Table(string id, FairnessUnit unit, FairnessRowKind rowKind,
        IReadOnlyList<FairnessRow> rows, bool isGroupTable, IReadOnlyList<FairnessRow>? notCounted = null,
        FairnessBasis basis = FairnessBasis.BySize, FairnessTableThen? then = null)
    {
        var levelTotal = rows.Sum(r => r.Total);
        var counted = rows.Sum(r => r.People);
        var groups = isGroupTable ? rows.Count(r => r.People > 0) : counted;
        var enabled = FairnessMath.FlagsEnabled(isGroupTable, counted, groups);
        var all = notCounted is null ? rows : rows.Concat(notCounted).ToList();
        return new FairnessTable(id, new FairnessName(null, id, null), unit, rowKind, [], rows,
            notCounted ?? [], 0, false, levelTotal, counted, groups, FairnessMath.Average(levelTotal, counted),
            isGroupTable && groups > 0 ? levelTotal / groups : null, isGroupTable, basis, enabled,
            FairnessMath.ScaleMax(all), FairnessMath.Summarize(rows, counted, groups, levelTotal, isGroupTable), then);
    }

    public static FairnessView View(FairnessQuery q, params FairnessTable[] tables)
        => new(q, new FairnessName(null, "scope", null), tables, [], [], false);
}
