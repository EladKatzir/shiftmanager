using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-04 fix round 1, M-1 (review of batch 2): once "Just mine" works on the default By Shift view, the toolbar's own links must not
/// lose it. Every hand-built link of the Shifts page (previous / next week, By Shift / By Person, every tab pill, Capacity mode, Just
/// mine - the toggle in the toolbar and the one in the filter dialog) carried only the molecule, job type, date, view, mode,
/// distribution lists and tab: pressing "next week" with Just mine on showed everyone again, and Just mine and Capacity mode could not
/// both be on from the UI (each toggle link dropped the other).
///
/// The page cannot be rendered here without its layout (the repo's technique for Shifts.cshtml is a source pin, see
/// <c>CalendarToggleConsumptionTests</c>), so the test reads every <c>href</c> of the page's links, evaluates its Razor expressions
/// for a known model state (a small evaluator over the exact expression texts the page uses) and reads back the query string the
/// browser would receive. An expression the evaluator does not know FAILS the test, so a new link form cannot slip through unchecked.
/// It also fails a <c>shift@name</c> form: Razor's e-mail heuristic renders that literally (the comment above the By Shift link of
/// the page explains how that once left the calendar stuck).
/// </summary>
public sealed class ShiftsToolbarLinksKeepFiltersTests
{
    private static string Page => CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Shifts.cshtml");

    private const string DlSample = "&DistributionListIds=3%2C4";
    private const string TabSample = "&Tab=5";

    /// <summary>One Razor expression of an attribute value: explicit <c>@(...)</c> (three levels of parentheses) or implicit <c>@a.b.c</c> with an optional call.</summary>
    private const string ExpressionPattern =
        @"@\((?:[^()]|\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\))*\)" +
        @"|@[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*(?:\((?:[^()]|\([^()]*\))*\))?";

    private static readonly Regex Expression = new(ExpressionPattern, RegexOptions.Compiled);

    /// <summary>Every <c>href</c> of the page; <see cref="Links"/> keeps the ones the toolbar and the tab strip build by hand: <c>href="?MoleculeId=..."</c> and <c>href="@(tabBaseQ)&amp;Tab=..."</c>.</summary>
    /// <remarks>An expression may hold quotes (<c>ToString("yyyy-MM-dd")</c>), so the value is read as literal characters and whole expressions.</remarks>
    private static readonly Regex AnyHref = new($@"href=""(?<h>(?:[^""@]|(?:{ExpressionPattern}))*)""", RegexOptions.Compiled);

    private static List<string> Links() => AnyHref.Matches(Page).Select(m => m.Groups["h"].Value)
        .Where(h => h.StartsWith("?MoleculeId=", StringComparison.Ordinal) || h.StartsWith("@(tabBaseQ)", StringComparison.Ordinal))
        .ToList();

    private sealed record State(bool JustMine, bool Capacity, string Mode, string Just, string Cap)
    {
        public string Dl => DlSample;
        public string Tab => TabSample;
    }

    /// <summary>The text <c>justParam</c> / <c>capParam</c> evaluate to, read from their definitions in the page (empty when the page has none).</summary>
    private static (string Just, string Cap) Params(bool justMine, bool capacity)
    {
        string Of(string name, string model, bool on)
        {
            var m = Regex.Match(Page, @"var " + name + @"\s*=\s*Model\." + model + @"\s*\?\s*""(?<t>[^""]*)""\s*:\s*""(?<f>[^""]*)""\s*;");
            return m.Success ? (on ? m.Groups["t"].Value : m.Groups["f"].Value) : "";
        }
        return (Of("justParam", "JustMine", justMine), Of("capParam", "CapacityMode", capacity));
    }

    private static string Strip(string expression) => Regex.Replace(expression, @"\s+", "");

    /// <summary>Evaluates one Razor expression; null = unknown to this evaluator.</summary>
    private static string? Evaluate(string expression, State s)
    {
        return Strip(expression) switch
        {
            "@Model.MoleculeId" => "1",
            "@Model.JobTypeId" => "2",
            "@Model.PreviousStart" => "2026-12-06",
            "@Model.NextStart" => "2026-12-20",
            "@Model.StartDate.ToString(\"yyyy-MM-dd\")" => "2026-12-13",
            "@Model.ViewMode" => "week",
            "@Model.Mode" => s.Mode,
            "@(!Model.JustMine)" => s.JustMine ? "False" : "True",
            "@(!Model.CapacityMode)" => s.Capacity ? "False" : "True",
            "@((!Model.JustMine).ToString().ToLowerInvariant())" => s.JustMine ? "false" : "true",
            "@dlParam" or "@(dlParam)" => s.Dl,
            "@tabParam" or "@(tabParam)" => s.Tab,
            "@justParam" or "@(justParam)" => s.Just,
            "@capParam" or "@(capParam)" => s.Cap,
            "@t.Id" => "7",
            _ => null
        };
    }

    /// <summary>The <c>tabBaseQ</c> interpolated string, evaluated (the tab pills append <c>&amp;Tab=</c> to it).</summary>
    private static string TabBase(State s, List<string> problems)
    {
        var m = Regex.Match(Page, @"var tabBaseQ = \$""(?<q>[^""]*)"";");
        if (!m.Success)
        {
            problems.Add("the tab strip no longer defines tabBaseQ as an interpolated string; update this test");
            return "";
        }
        return Regex.Replace(m.Groups["q"].Value, @"\{(?<e>[^{}]+)\}", e =>
        {
            switch (e.Groups["e"].Value)
            {
                case "Model.MoleculeId": return "1";
                case "Model.JobTypeId": return "2";
                case "Model.StartDate:yyyy-MM-dd": return "2026-12-13";
                case "Model.ViewMode": return "week";
                case "Model.Mode": return s.Mode;
                case "dlParam": return s.Dl;
                case "tabParam": return s.Tab;
                case "justParam": return s.Just;
                case "capParam": return s.Cap;
                default:
                    problems.Add("tabBaseQ uses {" + e.Groups["e"].Value + "}, which this test does not know");
                    return "";
            }
        });
    }

    /// <summary>The href a browser would get, or null with problems recorded.</summary>
    private static string? Render(string template, State s, List<string> problems)
    {
        var rendered = new System.Text.StringBuilder();
        var last = 0;
        foreach (Match m in Expression.Matches(template))
        {
            var literal = template[last..m.Index];
            if (literal.Length > 0 && char.IsLetterOrDigit(literal[^1]) && !m.Value.StartsWith("@(", StringComparison.Ordinal))
                problems.Add("'" + literal[^Math.Min(literal.Length, 10)..] + m.Value + "' trips Razor's e-mail heuristic (text directly followed by @name renders literally); write @(name)");
            rendered.Append(literal);
            if (m.Value == "@(tabBaseQ)")
                rendered.Append(TabBase(s, problems));
            else
            {
                var value = Evaluate(m.Value, s);
                if (value == null)
                    problems.Add("the expression " + m.Value + " is not one this test knows; teach it, so the link is checked");
                rendered.Append(value ?? "");
            }
            last = m.Index + m.Length;
        }
        rendered.Append(template[last..]);
        return rendered.ToString();
    }

    private static Dictionary<string, List<string>> Query(string href)
    {
        var q = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var pair in href.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (!q.TryGetValue(kv[0], out var values))
                q[kv[0]] = values = new List<string>();
            values.Add(kv.Length > 1 ? kv[1] : "");
        }
        return q;
    }

    private static bool Effective(Dictionary<string, List<string>> q, string key) =>
        q.TryGetValue(key, out var values) && string.Equals(values[0], "true", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void JustParamAndCapParam_AreDefinedNextToDlParam_AndWriteTheValueTheServerBinds()
    {
        var page = Page;
        var dl = page.IndexOf("var dlParam", StringComparison.Ordinal);
        var just = page.IndexOf("var justParam", StringComparison.Ordinal);
        var cap = page.IndexOf("var capParam", StringComparison.Ordinal);

        dl.Should().BeGreaterThan(0);
        just.Should().BeGreaterThan(0, "the toolbar carries Just mine through one justParam string, like dlParam carries the distribution lists");
        cap.Should().BeGreaterThan(0, "the toolbar carries Capacity mode through one capParam string");
        Math.Abs(just - dl).Should().BeLessThan(1500, "justParam sits next to dlParam");
        Math.Abs(cap - dl).Should().BeLessThan(1500, "capParam sits next to dlParam");

        Params(justMine: true, capacity: false).Just.Should().Be("&JustMine=True");
        Params(justMine: false, capacity: false).Just.Should().BeEmpty("with Just mine off nothing is added (the default stays out of the URL)");
        Params(justMine: false, capacity: true).Cap.Should().Be("&CapacityMode=True");
        Params(justMine: false, capacity: false).Cap.Should().BeEmpty();
    }

    [Fact]
    public void TheLinksOfThePage_AreAllFound()
    {
        var hrefs = Links();

        // previous, next, By Shift, By Person, Capacity, Just mine, the filter dialog's Just mine, the "All" tab pill, one pill per tab
        hrefs.Count.Should().BeGreaterThanOrEqualTo(9, "every hand-built link of the toolbar and the tab strip is checked here; found:\n" + string.Join("\n", hrefs));
        hrefs.Count(h => h.StartsWith("@(tabBaseQ)", StringComparison.Ordinal)).Should().Be(2, "the tab strip has the All pill and the per-tab pill");
        hrefs.Count(h => h.Contains("JustMine=@", StringComparison.Ordinal)).Should().Be(2, "the toolbar toggle and the filter dialog toggle");
        hrefs.Count(h => h.Contains("CapacityMode=@(!Model.CapacityMode)", StringComparison.Ordinal)).Should().Be(1);
    }

    [Theory]
    [InlineData(false, false, "shift")]
    [InlineData(true, false, "shift")]
    [InlineData(false, true, "shift")]
    [InlineData(true, true, "shift")]
    [InlineData(false, false, "user")]
    [InlineData(true, false, "user")]
    [InlineData(false, true, "user")]
    [InlineData(true, true, "user")]
    public void EveryLink_KeepsJustMineAndCapacityMode_AndTheTogglesFlipOnlyTheirOwn(bool justMine, bool capacity, string mode)
    {
        var (just, cap) = Params(justMine, capacity);
        var state = new State(justMine, capacity, mode, just, cap);
        var failures = new List<string>();

        foreach (var template in Links())
        {
            var problems = new List<string>();
            var href = Render(template, state, problems);
            var label = template.Length > 90 ? template[..90] + "..." : template;
            failures.AddRange(problems.Select(p => label + ": " + p));
            if (href == null)
                continue;

            var q = Query(href);
            foreach (var key in new[] { "JustMine", "CapacityMode", "DistributionListIds", "MoleculeId", "JobTypeId" })
                if (q.TryGetValue(key, out var values) && values.Count > 1)
                    failures.Add(label + ": " + key + " is written twice (" + string.Join(", ", values) + ")");

            var flipsJust = template.Contains("JustMine=@(!Model.JustMine)", StringComparison.Ordinal)
                || template.Contains("JustMine=@((!Model.JustMine)", StringComparison.Ordinal);
            var flipsCap = template.Contains("CapacityMode=@(!Model.CapacityMode)", StringComparison.Ordinal);

            if (Effective(q, "JustMine") != (flipsJust ? !justMine : justMine))
                failures.Add(label + ": JustMine would be " + Effective(q, "JustMine") + " after the click, expected " + (flipsJust ? !justMine : justMine) + "  [" + href + "]");
            if (Effective(q, "CapacityMode") != (flipsCap ? !capacity : capacity))
                failures.Add(label + ": CapacityMode would be " + Effective(q, "CapacityMode") + " after the click, expected " + (flipsCap ? !capacity : capacity) + "  [" + href + "]");
            if (!q.ContainsKey("DistributionListIds"))
                failures.Add(label + ": the distribution-list selection is lost  [" + href + "]");
            if (!q.ContainsKey("Mode"))
                failures.Add(label + ": no Mode  [" + href + "]");
        }

        failures.Should().BeEmpty("every toolbar link must carry both filters (state: JustMine=" + justMine + ", CapacityMode=" + capacity + ", Mode=" + mode + ")");
    }
}
