namespace ShiftManager.Services;

/// <summary>
/// The pure merge of a comparison (plan 4.2, R11): the "now" view with the "then" figures laid beside it. Tables are
/// matched by <see cref="FairnessTable.Id"/> and rows by <see cref="FairnessRow.DomId"/> (never by position or by name,
/// so two people with one name cannot be swapped), looking in both the counted and the greyed rows of the "then" table.
/// A row with nothing in the other period counts 0 there; a row only the "then" view has is dropped. Flags, the summary and
/// the bar scale stay exactly those of the "now" period.
/// </summary>
public static class FairnessCompareMerge
{
    public static FairnessView Merge(FairnessView now, FairnessView then, FairnessCompare compare)
    {
        var thenTables = new Dictionary<string, FairnessTable>(StringComparer.Ordinal);
        foreach (var table in then.Tables)
            thenTables.TryAdd(table.Id, table);

        var tables = now.Tables.Select(table =>
        {
            thenTables.TryGetValue(table.Id, out var other);
            return MergeTable(table, other, compare);
        }).ToList();

        return now with { Query = now.Query with { Compare = compare }, Tables = tables };
    }

    private static FairnessTable MergeTable(FairnessTable now, FairnessTable? then, FairnessCompare compare)
    {
        var thenRows = new Dictionary<string, FairnessRow>(StringComparer.Ordinal);
        if (then is not null)
            foreach (var row in then.Rows.Concat(then.NotCounted))
                thenRows.TryAdd(row.DomId, row);

        FairnessRow Attach(FairnessRow row)
        {
            if (thenRows.TryGetValue(row.DomId, out var other))
                return row with { Then = new FairnessRowThen(other.Total, other.Expected, row.Total - other.Total, other.Breakdown) };

            // Nothing in the other period: 0 there, so the change is the whole of this period.
            var zeros = row.Breakdown.Select(c => new FairnessCell(c.Bucket, 0, 0, 0m, 0m, FlagDirection.None)).ToList();
            return row with { Then = new FairnessRowThen(0m, 0m, row.Total, zeros) };
        }

        // A table the "then" view lacks counts 0 there; an equal share exists only where this table has one.
        var tableThen = then is null
            ? new FairnessTableThen(compare, 0m, 0m, now.EqualShare is null ? null : 0m)
            : new FairnessTableThen(compare, then.LevelTotal, then.Average, then.EqualShare);

        return now with
        {
            Rows = now.Rows.Select(Attach).ToList(),
            NotCounted = now.NotCounted.Select(Attach).ToList(),
            Then = tableThen,
        };
    }
}
