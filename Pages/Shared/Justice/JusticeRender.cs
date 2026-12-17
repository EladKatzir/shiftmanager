using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;
using Microsoft.Extensions.Localization;
using ShiftManager.Models;
using ShiftManager.Services;

// The namespace follows the folder (Pages/Shared/Justice), as every page partial's namespace does (ShiftManager.Pages.Shared is already one);
// CA1716 flags the word "Shared" for consumers in other languages, and nothing here is consumed from Visual Basic.
[assembly: SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Scope = "namespace", Target = "~N:ShiftManager.Pages.Shared.Justice",
    Justification = "The namespace mirrors the Pages/Shared/Justice folder like the existing ShiftManager.Pages.Shared; it is not consumed from Visual Basic.")]

namespace ShiftManager.Pages.Shared.Justice;

/// <summary>
/// The figures of one Justice table row as the text a person reads (plan 10, section 4.4 "Exact-number formats", R12). The full page prints
/// them in <c>data-fair-col</c> cells; the drawer prints the same strings in its compact lines, so a number can never differ between the two.
/// Everything here is <see cref="FairnessFormat"/> (invariant digits), never a culture-aware ToString.
/// </summary>
internal static class JusticeCells
{
    public const string Dash = "—";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A grey row: not counted in the average (people level), or a group without eligible people. It prints its real totals and dashes elsewhere.</summary>
    public static bool IsMuted(FairnessRow row, bool inNotCounted) => inNotCounted || (row.Kind != FairnessRowKind.Person && row.People == 0);

    /// <summary>The hours letter of a chore figure inside a compact sentence ("h" / the Hebrew letter); empty for shifts and days.</summary>
    public static string UnitSuffix(FairnessUnit unit)
        => unit != FairnessUnit.Minutes ? string.Empty : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("he", StringComparison.OrdinalIgnoreCase) ? "ש׳" : "h";

    public static string Total(FairnessRow row, FairnessUnit unit) => FairnessFormat.TotalCell(row.Done, row.Planned, unit);

    public static string People(FairnessRow row) => FairnessFormat.Count(row.People);

    public static string Then(FairnessRow row, FairnessUnit unit) => row.Then is null ? Dash : FairnessFormat.Number(row.Then.Total, unit);

    public static string Change(FairnessRow row, FairnessUnit unit) => row.Then is null ? Dash : FairnessFormat.SignedChange(row.Then.Change, unit);

    public static string ThenPerPerson(FairnessRow row, FairnessUnit unit)
        => row.Then is null || row.People <= 0 ? Dash : FairnessFormat.Average(row.Then.Total / row.People, unit);

    public static string Count(FairnessRow row) => row.ItemCount is { } n ? FairnessFormat.Count(n) : Dash;

    public static string PerPerson(FairnessRow row, FairnessUnit unit, bool muted) => muted || row.People <= 0 ? Dash : FairnessFormat.Average(row.PerPerson, unit);

    public static string Expected(FairnessRow row, FairnessUnit unit, bool muted) => muted ? Dash : FairnessFormat.Average(row.Expected, unit);

    public static string Difference(FairnessRow row, FairnessUnit unit, bool muted) => muted ? Dash : FairnessFormat.SignedDifference(row.Difference, unit);

    public static string Percent(FairnessRow row, bool muted) => muted ? Dash : FairnessFormat.Percent(row.DifferencePercent);

    /// <summary>The count of one time-range column; a row without a breakdown (a grey desk) prints a dash, a missing cell a zero.</summary>
    public static string Bucket(FairnessRow row, ShiftBucket bucket, bool muted)
    {
        if (muted && row.Breakdown.Count == 0) return Dash;
        var cell = row.Breakdown.FirstOrDefault(c => c.Bucket == bucket);
        return FairnessFormat.Count(cell?.Total ?? 0);
    }

    /// <summary>A raw invariant number for a <c>data-sort-*</c> attribute; the sort reads it, never the displayed text.</summary>
    public static string Raw(decimal value) => value.ToString("0.######", Inv);

    /// <summary>The raw sort value of a column, or an empty string when the row has none (a blank sorts last).</summary>
    public static string SortValue(string col, FairnessRow row, bool muted)
    {
        switch (col)
        {
            case "name": return row.Name;
            case "total": return Raw(row.Total);
            case "then": return row.Then is null ? string.Empty : Raw(row.Then.Total);
            case "change": return row.Then is null ? string.Empty : Raw(row.Then.Change);
            case "people": return Raw(row.People);
            case "perperson": return muted || row.People <= 0 ? string.Empty : Raw(row.PerPerson);
            case "thenperperson": return row.Then is null || row.People <= 0 ? string.Empty : Raw(row.Then.Total / row.People);
            case "count": return row.ItemCount is { } n ? Raw(n) : string.Empty;
            case "expected": return muted ? string.Empty : Raw(row.Expected);
            case "diff": return muted ? string.Empty : Raw(row.Difference);
            case "pct": return muted || row.DifferencePercent is null ? string.Empty : Raw(row.DifferencePercent.Value);
            default:
                if (col.StartsWith("b-", StringComparison.Ordinal) && Enum.TryParse<ShiftBucket>(col[2..], ignoreCase: true, out var bucket))
                    return muted && row.Breakdown.Count == 0 ? string.Empty : Raw(row.Breakdown.FirstOrDefault(c => c.Bucket == bucket)?.Total ?? 0);
                return string.Empty;
        }
    }

    /// <summary>The share of the bar scale, 0 to 100 with one decimal, written with the invariant culture (a comma here would break the CSS).</summary>
    public static string BarPercent(decimal part, decimal scale)
    {
        var share = scale <= 0m ? 0m : Math.Min(100m, Math.Max(0m, part / scale * 100m));
        return Math.Round(share, 1, MidpointRounding.AwayFromZero).ToString("0.0", Inv);
    }

    public static string BucketColumn(ShiftBucket bucket) => "b-" + bucket.ToString().ToLowerInvariant();

    /// <summary>The text of a numeric cell by its <c>data-fair-col</c> key (everything except the Total cell, which has its own markup).</summary>
    public static string Text(string col, FairnessRow row, FairnessUnit unit, bool muted)
    {
        switch (col)
        {
            case "people": return People(row);
            case "then": return Then(row, unit);
            case "change": return Change(row, unit);
            case "thenperperson": return ThenPerPerson(row, unit);
            case "count": return Count(row);
            case "perperson": return PerPerson(row, unit, muted);
            case "expected": return Expected(row, unit, muted);
            case "diff": return Difference(row, unit, muted);
            case "pct": return Percent(row, muted);
            default:
                return col.StartsWith("b-", StringComparison.Ordinal) && Enum.TryParse<ShiftBucket>(col[2..], ignoreCase: true, out var bucket)
                    ? Bucket(row, bucket, muted)
                    : string.Empty;
        }
    }

    /// <summary>The breakdown cell of a bucket, or null when the row has none for it.</summary>
    public static FairnessCell? BucketCell(FairnessRow row, ShiftBucket bucket) => row.Breakdown.FirstOrDefault(c => c.Bucket == bucket);

    /// <summary>The unit name of the table's <c>data-fair-unit</c>.</summary>
    public static string UnitName(FairnessUnit unit) => unit switch { FairnessUnit.Minutes => "hours", FairnessUnit.Days => "days", _ => "shifts" };
}

/// <summary>One column of a table: its <c>data-fair-col</c> key, its localized header and (breakdown columns) its time range.</summary>
internal sealed record JusticeCol(string Key, string Header, ShiftBucket? Bucket = null)
{
    public bool IsBreakdown => Bucket.HasValue;
}

/// <summary>The column list of a table (plan 10, section 5.3 "Columns per table"). The same list heads the full-page table and sets the compare columns.</summary>
internal static class JusticeColumns
{
    public static IReadOnlyList<JusticeCol> Build(FairnessTable table, FairnessTab tab, JusticeText t)
    {
        var group = table.RowKind != FairnessRowKind.Person;
        var compare = table.Then is not null;
        var chores = tab == FairnessTab.Chores;
        var onCall = tab == FairnessTab.OnCall;

        var cols = new List<JusticeCol> { new("name", t.T("Name")) };
        if (group && !onCall) cols.Add(new JusticeCol("people", chores ? t.T("Justice_Col_ChoreDoers") : t.T("Justice_Col_Eligible")));
        cols.Add(new JusticeCol("total", table.Unit switch { FairnessUnit.Minutes => t.T("Justice_Col_Hours"), FairnessUnit.Days => t.T("Justice_Col_Days"), _ => t.T("Total") }));
        if (compare)
        {
            cols.Add(new JusticeCol("then", t.T("Justice_Col_Then")));
            cols.Add(new JusticeCol("change", t.T("Justice_Col_Change")));
            if (group && !onCall) cols.Add(new JusticeCol("thenperperson", t.T("Justice_Col_ThenPerPerson")));
        }
        if (chores) cols.Add(new JusticeCol("count", t.T("Justice_Col_ChoreCount")));
        if (group && !onCall) cols.Add(new JusticeCol("perperson", chores ? t.T("Justice_Col_PerPerson") : t.T("Justice_Col_PerPersonCount")));
        cols.Add(new JusticeCol("expected", group ? t.T("Justice_Col_FairShare") : onCall ? t.T("Justice_Col_AverageDays") : t.T("Justice_Average")));
        cols.Add(new JusticeCol("diff", t.T("Justice_Col_Difference")));
        cols.Add(new JusticeCol("pct", t.T("Justice_Col_Percent")));
        foreach (var bucket in table.BreakdownColumns)
            cols.Add(new JusticeCol(JusticeCells.BucketColumn(bucket), t.BucketLabel(bucket), bucket));
        return cols;
    }
}

/// <summary>
/// HTML a Razor view may write MORE THAN ONCE (the compare caption is written above the table and again inside its caption element).
/// <see cref="HtmlContentBuilder"/> is a content container, and Razor's buffered writer MOVES a container into the page buffer, which
/// leaves it empty; this wrapper is not a container, so the page buffer keeps a reference and every write copies the content.
/// </summary>
internal sealed class JusticeHtml : IHtmlContent
{
    private readonly IHtmlContent _inner;

    public JusticeHtml(IHtmlContent inner) => _inner = inner;

    public void WriteTo(TextWriter writer, HtmlEncoder encoder) => _inner.WriteTo(writer, encoder);
}

/// <summary>
/// The text of the Justice partials: localized strings with their placeholders filled by pre-built, already-safe fragments. A literal part
/// of a template is HTML-encoded when the content is written, a name is always a <c>&lt;bdi&gt;</c> and a number always sits in a
/// <c>dir="ltr"</c> span. Nothing here calls <c>Html.Raw</c> on a name or any other text a user could type.
/// </summary>
internal sealed class JusticeText
{
    private static readonly Regex Placeholder = new(@"\{(\d+)\}", RegexOptions.Compiled);

    private readonly IStringLocalizer _localizer;

    public JusticeText(IStringLocalizer localizer) => _localizer = localizer;

    public static bool IsHebrew => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("he", StringComparison.OrdinalIgnoreCase);

    /// <summary>The localized template or text of a key.</summary>
    public string T(string key) => _localizer[key].Value;

    /// <summary>A key whose template has placeholders, filled with PLAIN strings (the result is a string: write it with the usual encoding).</summary>
    public string Plain(string key, params string[] args)
        => Placeholder.Replace(T(key), m =>
        {
            var index = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return index < args.Length ? args[index] : string.Empty;
        });

    /// <summary>A key whose template has placeholders, filled with fragments (each <c>{n}</c> is replaced by <c>args[n]</c>).</summary>
    public IHtmlContent Fmt(string key, params IHtmlContent[] args)
    {
        var template = T(key);
        var builder = new HtmlContentBuilder();
        var position = 0;
        foreach (Match match in Placeholder.Matches(template))
        {
            if (match.Index > position) builder.Append(template[position..match.Index]);
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (index < args.Length) builder.AppendHtml(args[index]);
            position = match.Index + match.Length;
        }
        if (position < template.Length) builder.Append(template[position..]);
        return new JusticeHtml(builder);
    }

    /// <summary>A figure: its own left-to-right span, so a Hebrew or Arabic line cannot reorder its digits, signs or parentheses.</summary>
    public static IHtmlContent Ltr(string text) => new JusticeHtml(Wrap("<span dir=\"ltr\">", text, "</span>"));

    /// <summary>A name: isolated, so its direction never changes the order of the text next to it.</summary>
    public static IHtmlContent Bdi(string text) => new JusticeHtml(Wrap("<bdi>", text, "</bdi>"));

    private static HtmlContentBuilder Wrap(string open, string text, string close)
    {
        var builder = new HtmlContentBuilder();
        builder.AppendHtml(open);
        builder.Append(text);
        builder.AppendHtml(close);
        return builder;
    }

    // ---- conditional attributes -----------------------------------------------------------------------------------------
    // Razor omits a null-valued attribute EXCEPT a data-* one, which it writes as data-x="". These helpers write an attribute only when
    // it applies; the names are constants and the values are encoded, so nothing a user typed is ever written raw.

    /// <summary>A valueless attribute (<c>data-justice-fragment-link</c>) when <paramref name="on"/>, else nothing.</summary>
    public static IHtmlContent Flag(string name, bool on) => on ? new HtmlString(name) : HtmlString.Empty;

    /// <summary><c>name="value"</c> with the value HTML-encoded, or nothing when the value is null.</summary>
    public static IHtmlContent Attr(string name, string? value)
        => value is null ? HtmlString.Empty : new HtmlString(name + "=\"" + HtmlEncoder.Default.Encode(value) + "\"");

    /// <summary>The attributes of a drillable full-page row (<c>tabindex</c> and <c>data-drill-href</c>), or nothing for a row that is not one.</summary>
    public static IHtmlContent Drill(string? href)
        => href is null ? HtmlString.Empty : new HtmlString("tabindex=\"0\" data-drill-href=\"" + HtmlEncoder.Default.Encode(href) + "\"");

    /// <summary>One <c>data-sort-{key}</c> attribute per column, with the raw invariant value the client sort reads.</summary>
    public static IHtmlContent SortAttrs(IEnumerable<string> keys, Func<string, string> value)
    {
        var builder = new StringBuilder();
        foreach (var key in keys)
            builder.Append("data-sort-").Append(key).Append("=\"").Append(HtmlEncoder.Default.Encode(value(key))).Append("\" ");
        return new HtmlString(builder.ToString());
    }

    /// <summary>The display text of a <see cref="FairnessName"/>: the resource key wins; else the Hebrew text under a Hebrew UI; else the text.</summary>
    public string Name(FairnessName? name)
    {
        if (name is null) return string.Empty;
        if (!string.IsNullOrEmpty(name.ResourceKey)) return T(name.ResourceKey);
        if (IsHebrew && !string.IsNullOrEmpty(name.TextHe)) return name.TextHe;
        return name.Text ?? string.Empty;
    }

    /// <summary>A date for a caption or a chip ("1 Dec 2026"), in the page culture.</summary>
    public static string Date(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.CurrentCulture);

    public string BucketLabel(ShiftBucket bucket) => bucket switch
    {
        ShiftBucket.Morning => T("ShiftType_MORNING"),
        ShiftBucket.Afternoon => T("ShiftType_AFTERNOON"),
        ShiftBucket.Middle => T("ShiftType_MIDDLE"),
        ShiftBucket.Night => T("ShiftType_NIGHT"),
        _ => T("Justice_Bucket_Other"),
    };

    // ---- sentences ---------------------------------------------------------------------------------------------------

    /// <summary>The sentences above a table (plan 4.4): one for a plain kind, up to two (above / below) for the outliers.</summary>
    public IReadOnlyList<IHtmlContent> Sentences(FairnessTable table, FairnessTab tab)
    {
        var summary = table.Summary;
        var group = table.RowKind != FairnessRowKind.Person;
        var unit = table.Unit;
        switch (summary.Kind)
        {
            case FairnessSummaryKind.NoPeople:
                if (tab == FairnessTab.OnCall && table.Rows.Count == 0 && table.NotCounted.Count == 0)
                    return [Fmt("Justice_OnCall_EmptyPool", Bdi(Name(table.Title)))];
                return [tab == FairnessTab.Chores ? Fmt("Justice_NoChoreDoers") : Fmt("Justice_Summary_NoPeople")];
            case FairnessSummaryKind.NoWork: return [Fmt("Justice_Summary_NoWork")];
            case FairnessSummaryKind.TooFew: return [Fmt("Justice_Summary_TooFew", Ltr(FairnessFormat.Count(table.CountedPeople)))];
            case FairnessSummaryKind.OneGroup: return [Fmt("Justice_Summary_OneGroup")];
            case FairnessSummaryKind.Even:
                return [group ? Fmt("Justice_Summary_Even_Group") : Fmt("Justice_Summary_Even", Ltr(FairnessFormat.ValueText(table.Average, unit)))];
            default:
                var sentences = new List<IHtmlContent>(2);
                if (summary.Over.Count > 0)
                {
                    var list = Mentions(summary.Over, summary.MoreOver, unit);
                    sentences.Add(group ? Fmt("Justice_Summary_Over_Group", list) : Fmt("Justice_Summary_Over", Ltr(FairnessFormat.ValueText(table.Average, unit)), list));
                }
                if (summary.Under.Count > 0)
                {
                    var list = Mentions(summary.Under, summary.MoreUnder, unit);
                    sentences.Add(group ? Fmt("Justice_Summary_Under_Group", list) : Fmt("Justice_Summary_Under", Ltr(FairnessFormat.ValueText(table.Average, unit)), list));
                }
                return sentences;
        }
    }

    /// <summary>"Dana (+4), Avi (+3), and 2 more": each name in a bdi, each chip in an ltr span.</summary>
    private HtmlContentBuilder Mentions(IReadOnlyList<FairnessMention> mentions, int more, FairnessUnit unit)
    {
        var builder = new HtmlContentBuilder();
        for (var i = 0; i < mentions.Count; i++)
        {
            if (i > 0) builder.Append(", ");
            builder.AppendHtml(Bdi(mentions[i].Name));
            builder.Append(" (");
            builder.AppendHtml(Ltr(FairnessMath.ChipText(mentions[i].Difference, unit)));
            builder.Append(")");
        }
        if (more > 0)
        {
            builder.Append(", ");
            builder.AppendHtml(Fmt("Justice_Summary_AndMore", Ltr(FairnessFormat.Count(more))));
        }
        return builder;
    }

    // ---- the compare caption ------------------------------------------------------------------------------------------

    /// <summary>"Compared with 1 Nov 2026–30 Nov 2026: Average then 4.5 → now 6.0" (group tables: per person under By size, fair share under Equal share).</summary>
    public IHtmlContent? CompareCaption(FairnessTable table)
    {
        var then = table.Then;
        if (then is null) return null;
        var group = table.RowKind != FairnessRowKind.Person;
        var unit = table.Unit;
        IHtmlContent line;
        if (!group) line = Fmt("Justice_Compare_AverageCaption", Ltr(FairnessFormat.Average(then.Average, unit)), Ltr(FairnessFormat.Average(table.Average, unit)));
        else if (table.Basis == FairnessBasis.EqualShare)
            line = Fmt("Justice_Compare_FairShareCaption", Ltr(FairnessFormat.Average(then.EqualShare ?? 0m, unit)), Ltr(FairnessFormat.Average(table.EqualShare ?? 0m, unit)));
        else line = Fmt("Justice_Compare_PerPersonCaption", Ltr(FairnessFormat.Average(then.Average, unit)), Ltr(FairnessFormat.Average(table.Average, unit)));

        var builder = new HtmlContentBuilder();
        builder.AppendHtml(Fmt("Justice_Compare_Active", Ltr(Date(then.Period.From)), Ltr(Date(then.Period.To))));
        builder.Append(": ");
        builder.AppendHtml(line);
        return new JusticeHtml(builder);
    }

    // ---- compact lines ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Line 2 of a compact row: the exact numbers in one sentence-like line (plan 5.2), every figure in its own ltr span. A grey row prints
    /// its totals only. <c>Shifts person: "9 = 6 + 3 · avg 6.3 · +2.7 (+43%)"</c>; <c>desk: "12 people · 30 = 22 + 8 · 2.5 each · fair share 27.0 · +3.0 (+11%)"</c>.
    /// </summary>
    public IHtmlContent CompactNumbers(FairnessRow row, FairnessTable table, FairnessTab tab, bool muted)
    {
        var unit = table.Unit;
        var suffix = JusticeCells.UnitSuffix(unit);
        var group = row.Kind != FairnessRowKind.Person;
        var builder = new HtmlContentBuilder();
        var first = true;

        void Part(IHtmlContent part)
        {
            if (!first) builder.Append(" · ");
            builder.AppendHtml(part);
            first = false;
        }

        if (group) Part(Fmt("Justice_Short_People", Ltr(JusticeCells.People(row))));

        var total = JusticeCells.Total(row, unit) + suffix;
        if (tab == FairnessTab.OnCall) Part(Fmt("Justice_Short_Days", Ltr(total)));
        else if (tab == FairnessTab.Chores && row.ItemCount is { } items)
        {
            var part = new HtmlContentBuilder();
            part.AppendHtml(Ltr(total));
            part.Append(" ");
            part.AppendHtml(Fmt("Justice_Short_Chores", Ltr(FairnessFormat.Count(items))));
            Part(part);
        }
        else Part(Ltr(total));

        if (muted) return new JusticeHtml(builder);

        if (group)
        {
            if (row.People > 0)
                Part(Fmt("Justice_Short_Each", Ltr(FairnessFormat.Average(row.PerPerson, unit) + suffix)));
            Part(Fmt("Justice_Short_FairShare", Ltr(FairnessFormat.Average(row.Expected, unit) + suffix)));
        }
        else
        {
            Part(Fmt("Justice_Short_Avg", Ltr(FairnessFormat.Average(row.Expected, unit) + suffix)));
        }

        // the difference and its percent travel in ONE ltr span, so the parentheses cannot flip in a Hebrew line
        Part(Ltr(FairnessFormat.SignedDifference(row.Difference, unit) + suffix + " (" + FairnessFormat.Percent(row.DifferencePercent) + ")"));
        return new JusticeHtml(builder);
    }

    /// <summary>
    /// Line 3 of a compact row in compare mode: <c>then 28 → now 35 (+7)</c> (Hebrew: <c>קודם 28 ← עכשיו 35 (+7)</c>), and for a group row
    /// the then-per-person figure after it, so the drawer carries every figure of the full page's compare columns.
    /// </summary>
    public IHtmlContent? CompareLine(FairnessRow row, FairnessTable table, FairnessTab tab)
    {
        if (row.Then is null) return null;
        var unit = table.Unit;
        var suffix = JusticeCells.UnitSuffix(unit);
        var builder = new HtmlContentBuilder();
        builder.AppendHtml(Fmt("Justice_Compare_Line",
            Ltr(FairnessFormat.Number(row.Then.Total, unit) + suffix),
            Ltr(FairnessFormat.Number(row.Total, unit) + suffix),
            Ltr(FairnessFormat.SignedChange(row.Then.Change, unit) + suffix)));
        if (row.Kind != FairnessRowKind.Person && tab != FairnessTab.OnCall && row.People > 0)
        {
            builder.Append(" · ");
            builder.Append(T("Justice_Col_ThenPerPerson") + " ");
            builder.AppendHtml(Ltr(FairnessFormat.Average(row.Then.Total / row.People, unit) + suffix));
        }
        return new JusticeHtml(builder);
    }
}
