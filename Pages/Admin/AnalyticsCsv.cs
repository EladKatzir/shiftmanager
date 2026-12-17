using System.Globalization;
using System.Text;
using ShiftManager.Models;
using ShiftManager.Pages.Shared.Justice;
using ShiftManager.Services;

namespace ShiftManager.Pages.Admin;

/// <summary>
/// The Justice CSV export (plan 10, section 9.2). It prints the SAME built <see cref="FairnessView"/> the page and the drawer draw, so a number can
/// never differ between the three: every figure is a <see cref="FairnessFormat"/> string (invariant digits, one decimal where the page has one), made
/// plain for a spreadsheet: a plain "-" for a negative (never U+2212), no "+" and no "%" sign, and an EMPTY cell where the page shows an em dash.
/// Headers are English whatever the UI language is; names are what the screen shows, and the last column of the group tables is the English key.
/// Every text cell goes through <see cref="AnalyticsModel.CsvText"/> (the OWASP formula guard) and nothing else writes a user-entered string.
/// </summary>
internal static class AnalyticsCsv
{
    private const string Nl = "\r\n";
    private const string Dash = "—";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary><c>Justice_{Tab}[_Desks]_{from}_{to}[_{BySize|EqualShare}][_vs_{cmpFrom}_{cmpTo}].csv</c>; the basis only names a file whose table has one.</summary>
    public static string FileName(FairnessView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var query = view.Query;
        var name = new StringBuilder("Justice_").Append(query.Tab);
        if (query.Tab == FairnessTab.Shifts && query.Rows == FairnessRowsMode.Desks && query.DeskId is null) name.Append("_Desks");
        name.Append('_').Append(query.Period.From.ToString("yyyyMMdd", Inv)).Append('_').Append(query.Period.To.ToString("yyyyMMdd", Inv));
        var basisTable = view.Tables.FirstOrDefault(t => t.BasisApplies);
        if (basisTable is not null) name.Append('_').Append(basisTable.Basis == FairnessBasis.EqualShare ? "EqualShare" : "BySize");
        if (query.Compare is { } compare)
            name.Append("_vs_").Append(compare.From.ToString("yyyyMMdd", Inv)).Append('_').Append(compare.To.ToString("yyyyMMdd", Inv));
        return name.Append(".csv").ToString();
    }

    /// <summary>The whole file: a header block, one blank line, then the table (On-call: every duty type in one table with a Duty type column).</summary>
    public static string Build(FairnessView view, Func<FairnessName?, string> name, DateTimeOffset generatedUtc)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(name);
        var query = view.Query;
        var csv = new StringBuilder();

        csv.Append("Justice Report").Append(Nl);
        csv.Append("Generated,").Append(generatedUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm", Inv)).Append(" UTC").Append(Nl);
        csv.Append("Tab,").Append(query.Tab).Append(Nl);

        if (query.Tab == FairnessTab.Shifts)
        {
            var rows = query.DeskId is not null
                ? AnalyticsModel.CsvText("People of " + name(view.Tables.Count > 0 ? view.Tables[0].Title : null))
                : query.Rows == FairnessRowsMode.Desks ? "Desks" : "People";
            csv.Append("Rows,").Append(rows).Append(Nl);
        }

        csv.Append("Scope,").Append(AnalyticsModel.CsvText(name(view.ScopeName))).Append(Nl);

        if (query.Tab == FairnessTab.Shifts && query.JobTypeId is { } jobTypeId)
        {
            var jobType = view.JobTypeOptions.FirstOrDefault(o => o.Id == jobTypeId)?.Name;
            csv.Append("Job type,").Append(AnalyticsModel.CsvText(string.IsNullOrWhiteSpace(jobType) ? "#" + jobTypeId.ToString(Inv) : jobType)).Append(Nl);
        }
        else if (query.Tab == FairnessTab.Chores && view.Breadcrumb.Count > 0)
        {
            csv.Append("Path,").Append(AnalyticsModel.CsvText(string.Join(" / ", view.Breadcrumb.Select(c => name(c.Name))))).Append(Nl);
        }

        csv.Append("Period,").Append(Date(query.Period.From)).Append(',').Append(Date(query.Period.To)).Append(Nl);

        var basisTable = view.Tables.FirstOrDefault(t => t.BasisApplies);
        if (basisTable is not null) csv.Append("Basis,").Append(BasisText(basisTable.Basis)).Append(Nl);
        if (query.Compare is { } compare) csv.Append("Compare,").Append(Date(compare.From)).Append(',').Append(Date(compare.To)).Append(Nl);

        // The level's per-person average (plan 9.2), the figure the table's Average / Expected columns are about. One table: "Average,<value>";
        // On-call (one table per duty type) and a Chores level with several tables name the table: "Average,<title>,<value>".
        if (query.Tab == FairnessTab.OnCall || view.Tables.Count > 1)
        {
            foreach (var table in view.Tables)
                csv.Append("Average,").Append(AnalyticsModel.CsvText(name(table.Title))).Append(',').Append(FairnessFormat.Average(table.Average, table.Unit)).Append(Nl);
        }
        else if (view.Tables.Count == 1)
        {
            csv.Append("Average,").Append(FairnessFormat.Average(view.Tables[0].Average, view.Tables[0].Unit)).Append(Nl);
        }

        csv.Append(Nl);

        switch (query.Tab)
        {
            case FairnessTab.Shifts:
                foreach (var table in view.Tables) ShiftsTable(csv, table);
                break;
            case FairnessTab.Chores:
                foreach (var table in view.Tables) ChoresTable(csv, table);
                break;
            default:
                OnCallTable(csv, view.Tables, name);
                break;
        }

        return csv.ToString();
    }

    // ---- Shifts ---------------------------------------------------------------------------------------------------------

    private static void ShiftsTable(StringBuilder csv, FairnessTable table)
    {
        var group = table.RowKind != FairnessRowKind.Person;
        var compare = table.Then is not null;

        var header = new List<string> { group ? "Desk" : "Name" };
        if (group) header.Add("Eligible"); else header.Add("Desk");
        header.AddRange(["Total", "Done", "Planned"]);
        if (compare)
        {
            header.AddRange(["Then", "Change"]);
            if (group) header.Add("Then per person");
        }
        if (group) header.AddRange(["Per person", "Basis", "Fair share"]); else header.Add("Average");
        header.AddRange(["Difference", "Percent", "Flag"]);
        foreach (var bucket in table.BreakdownColumns) header.Add(bucket.ToString());
        if (group) header.Add("Locked");
        header.Add("Key");
        Line(csv, header);

        foreach (var (row, notCounted) in AllRows(table))
        {
            var muted = JusticeCells.IsMuted(row, notCounted);
            var unit = table.Unit;
            var cells = new List<string> { AnalyticsModel.CsvText(row.Name) };
            if (group) cells.Add(FairnessFormat.Count(row.People)); else cells.Add(AnalyticsModel.CsvText(TagText(row)));
            cells.Add(FairnessFormat.Number(row.Total, unit));
            cells.Add(FairnessFormat.Number(row.Done, unit));
            cells.Add(FairnessFormat.Number(row.Planned, unit));
            if (compare)
            {
                cells.Add(ThenTotal(row, unit));
                cells.Add(Change(row, unit));
                if (group) cells.Add(ThenPerPerson(row, unit));
            }
            if (group)
            {
                cells.Add(PerPerson(row, unit, muted));
                cells.Add(table.BasisApplies ? BasisText(table.Basis) : string.Empty);
            }
            cells.Add(Expected(row, unit, muted));
            cells.Add(Difference(row, unit, muted));
            cells.Add(Percent(row, muted));
            cells.Add(Flag(row, muted));
            foreach (var bucket in table.BreakdownColumns) cells.Add(Bucket(row, bucket, muted));
            if (group) cells.Add(row.IsLocked ? "Yes" : "No");
            cells.Add(Key(row));
            Line(csv, cells);
        }
    }

    // ---- Chores ---------------------------------------------------------------------------------------------------------

    private static void ChoresTable(StringBuilder csv, FairnessTable table)
    {
        var group = table.RowKind != FairnessRowKind.Person;
        var compare = table.Then is not null;

        var header = new List<string> { "Name", "Kind", "People", "Hours", "Done hours", "Planned hours" };
        if (compare)
        {
            header.AddRange(["Then", "Change"]);
            if (group) header.Add("Then per person");
        }
        header.AddRange(["Chores", "Per person hours", "Basis", "Expected hours", "Difference hours", "Percent", "Flag", "Counted", "Key"]);
        Line(csv, header);

        foreach (var (row, notCounted) in AllRows(table))
        {
            var muted = JusticeCells.IsMuted(row, notCounted);
            var unit = table.Unit;
            var cells = new List<string>
            {
                AnalyticsModel.CsvText(row.Name),
                KindText(row.Kind),
                FairnessFormat.Count(row.People),
                FairnessFormat.Number(row.Total, unit),
                FairnessFormat.Number(row.Done, unit),
                FairnessFormat.Number(row.Planned, unit),
            };
            if (compare)
            {
                cells.Add(ThenTotal(row, unit));
                cells.Add(Change(row, unit));
                if (group) cells.Add(ThenPerPerson(row, unit));
            }
            cells.Add(row.ItemCount is { } count ? FairnessFormat.Count(count) : string.Empty);
            cells.Add(group ? PerPerson(row, unit, muted) : string.Empty);
            cells.Add(group && table.BasisApplies ? BasisText(table.Basis) : string.Empty);
            cells.Add(Expected(row, unit, muted));
            cells.Add(Difference(row, unit, muted));
            cells.Add(Percent(row, muted));
            cells.Add(Flag(row, muted));
            cells.Add(muted ? "No" : "Yes");
            cells.Add(Key(row));
            Line(csv, cells);
        }
    }

    // ---- On-call --------------------------------------------------------------------------------------------------------

    private static void OnCallTable(StringBuilder csv, IReadOnlyList<FairnessTable> tables, Func<FairnessName?, string> name)
    {
        var compare = tables.Any(t => t.Then is not null);
        var header = new List<string> { "Duty type", "Name", "Desk", "People", "Days", "Done", "Planned" };
        if (compare) header.AddRange(["Then", "Change", "Then per person"]);
        header.AddRange(["Per person", "Expected", "Difference", "Percent", "Flag", "In pool", "Locked", "Key"]);
        Line(csv, header);

        foreach (var table in tables)
        {
            var dutyType = AnalyticsModel.CsvText(name(table.Title));
            foreach (var (row, notCounted) in AllRows(table))
            {
                var person = row.Kind == FairnessRowKind.Person;
                var muted = JusticeCells.IsMuted(row, notCounted);
                var unit = table.Unit;
                var cells = new List<string>
                {
                    dutyType,
                    AnalyticsModel.CsvText(row.Name),
                    person ? AnalyticsModel.CsvText(TagText(row)) : string.Empty,
                    FairnessFormat.Count(row.People),
                    FairnessFormat.Number(row.Total, unit),
                    FairnessFormat.Number(row.Done, unit),
                    FairnessFormat.Number(row.Planned, unit),
                };
                if (compare)
                {
                    cells.Add(ThenTotal(row, unit));
                    cells.Add(Change(row, unit));
                    cells.Add(person ? string.Empty : ThenPerPerson(row, unit));
                }
                cells.Add(person ? string.Empty : PerPerson(row, unit, muted));
                cells.Add(Expected(row, unit, muted));
                cells.Add(Difference(row, unit, muted));
                cells.Add(Percent(row, muted));
                cells.Add(Flag(row, muted));
                cells.Add(person ? (notCounted ? "No" : "Yes") : string.Empty);
                cells.Add(row.IsLocked ? "Yes" : "No");
                cells.Add(Key(row));
                Line(csv, cells);
            }
        }
    }

    // ---- cells ----------------------------------------------------------------------------------------------------------

    private static IEnumerable<(FairnessRow Row, bool NotCounted)> AllRows(FairnessTable table)
        => table.Rows.Select(r => (r, false)).Concat(table.NotCounted.Select(r => (r, true)));

    private static void Line(StringBuilder csv, IEnumerable<string> cells) => csv.Append(string.Join(',', cells)).Append(Nl);

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", Inv);

    private static string BasisText(FairnessBasis basis) => basis == FairnessBasis.EqualShare ? "Equal share" : "By size";

    private static string KindText(FairnessRowKind kind) => kind switch
    {
        FairnessRowKind.JobType => "Job type",
        FairnessRowKind.Molecule => "Molecule",
        FairnessRowKind.Desk => "Desk",
        _ => "Person",
    };

    /// <summary>The desk tag of a person row as the screen shows it (resource key, Hebrew text under a Hebrew UI, else the text).</summary>
    private static string TagText(FairnessRow row)
    {
        var tag = row.Tag;
        if (tag is null) return string.Empty;
        var hebrew = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("he", StringComparison.OrdinalIgnoreCase);
        if (hebrew && !string.IsNullOrEmpty(tag.TextHe)) return tag.TextHe;
        return tag.Text ?? string.Empty;
    }

    private static string Key(FairnessRow row) => string.IsNullOrEmpty(row.ExportKey) ? string.Empty : AnalyticsModel.CsvText(row.ExportKey);

    private static string Flag(FairnessRow row, bool muted)
        => muted ? string.Empty : row.Flag switch { FlagDirection.Over => "Over", FlagDirection.Under => "Under", _ => string.Empty };

    private static string PerPerson(FairnessRow row, FairnessUnit unit, bool muted)
        => muted || row.People <= 0 ? string.Empty : FairnessFormat.Average(row.PerPerson, unit);

    private static string Expected(FairnessRow row, FairnessUnit unit, bool muted) => muted ? string.Empty : FairnessFormat.Average(row.Expected, unit);

    private static string Difference(FairnessRow row, FairnessUnit unit, bool muted) => muted ? string.Empty : Plain(FairnessFormat.SignedDifference(row.Difference, unit));

    private static string Percent(FairnessRow row, bool muted)
        => muted || row.DifferencePercent is null ? string.Empty : Plain(FairnessFormat.Percent(row.DifferencePercent)).TrimEnd('%');

    private static string ThenTotal(FairnessRow row, FairnessUnit unit) => row.Then is null ? string.Empty : FairnessFormat.Number(row.Then.Total, unit);

    private static string Change(FairnessRow row, FairnessUnit unit) => row.Then is null ? string.Empty : Plain(FairnessFormat.SignedChange(row.Then.Change, unit));

    private static string ThenPerPerson(FairnessRow row, FairnessUnit unit)
        => row.Then is null || row.People <= 0 ? string.Empty : FairnessFormat.Average(row.Then.Total / row.People, unit);

    /// <summary>One time-range count; a grey row without a breakdown leaves the cell empty.</summary>
    private static string Bucket(FairnessRow row, ShiftBucket bucket, bool muted)
    {
        if (muted && row.Breakdown.Count == 0) return string.Empty;
        return FairnessFormat.Count(row.Breakdown.FirstOrDefault(c => c.Bucket == bucket)?.Total ?? 0);
    }

    /// <summary>A page figure as a spreadsheet number: the minus is ASCII, there is no plus, and the em dash is an empty cell.</summary>
    private static string Plain(string text)
    {
        if (text == Dash) return string.Empty;
        var plain = text.Replace("−", "-", StringComparison.Ordinal);
        return plain.StartsWith('+') ? plain[1..] : plain;
    }
}
