using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-04 fix round 1, follow-up to M-1 (controller): Chores, On-Call and Overview get the treatment the Shifts toolbar got - their
/// hand-built links keep the toggles and filters the page supports.
///
/// Before: the Chores and On-Call previous / next links carried the type filter but dropped Just mine (press "next week" with Just mine
/// on and everybody is back), and the Chores previous / next / Just mine links dropped the page-level chore-category filter (set by a
/// script that edits the URL, which the links then discarded; that filter belonged to the retired Justice drawer and is gone since B6, so
/// the Chores cases now pin Just mine and the type filter). Overview already carried everything its toolbar offers (type of users
/// filter and Just mine on previous / next / toggle) and is pinned here so it stays that way. Only what each page has is carried:
/// no toggle is added to a page that has none (Draft Mode is a separate mode of its own and is not touched).
///
/// Same technique as <see cref="ShiftsToolbarLinksKeepFiltersTests"/>: the pages cannot be rendered without their layout, so every
/// <c>href="?..."</c> of the page is read, its Razor expressions are evaluated for a known state by value tables, and the query string
/// the browser would receive is checked. An expression the table does not know FAILS the test (a new link form cannot slip through),
/// and so does <c>text@name</c>, which Razor's e-mail heuristic would print literally.
/// </summary>
public sealed class CalendarToolbarLinksKeepTogglesTests
{
    private const string ExpressionPattern =
        @"@\((?:[^()]|\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\))*\)" +
        @"|@[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*(?:\((?:[^()]|\([^()]*\))*\))?";

    private static readonly Regex Expression = new(ExpressionPattern, RegexOptions.Compiled);

    private static readonly Regex AnyHref = new($@"href=""(?<h>(?:[^""@]|(?:{ExpressionPattern}))*)""", RegexOptions.Compiled);

    private static string PageText(string page) => CssTestHelpers.ReadRepoFile("Pages", "Calendar", page + ".cshtml");

    /// <summary>The hand-built navigation links of the page: <c>href="?..."</c>.</summary>
    private static List<string> Links(string page) => AnyHref.Matches(PageText(page)).Select(m => m.Groups["h"].Value)
        .Where(h => h.StartsWith('?')).ToList();

    private static string Strip(string expression) => Regex.Replace(expression, @"\s+", "");

    /// <summary>The text a one-line parameter definition (<c>var name = cond ? "&amp;X=Y" : "";</c>) evaluates to; empty when the page defines none.</summary>
    private static string Definition(string page, string name, string condition, bool on, string? sample)
    {
        var m = Regex.Match(PageText(page), @"var " + name + @"\s*=\s*" + Regex.Escape(condition) + @"\s*\?\s*\$?""(?<t>[^""]*)""\s*:\s*""(?<f>[^""]*)""\s*;");
        if (!m.Success)
            return "";
        return on ? Regex.Replace(m.Groups["t"].Value, @"\{[^{}]+\}", sample ?? "") : m.Groups["f"].Value;
    }

    private static string Render(string template, IReadOnlyDictionary<string, string> values, List<string> problems)
    {
        var rendered = new StringBuilder();
        var last = 0;
        foreach (Match m in Expression.Matches(template))
        {
            var literal = template[last..m.Index];
            if (literal.Length > 0 && char.IsLetterOrDigit(literal[^1]) && !m.Value.StartsWith("@(", StringComparison.Ordinal))
                problems.Add("'" + literal[^Math.Min(literal.Length, 10)..] + m.Value + "' trips Razor's e-mail heuristic (text directly followed by @name renders literally); write @(name)");
            rendered.Append(literal);
            if (values.TryGetValue(Strip(m.Value), out var value))
                rendered.Append(value);
            else
                problems.Add("the expression " + m.Value + " is not one this test knows; teach it, so the link is checked");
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

    private static Dictionary<string, string> CommonValues(bool justMine, string just)
    {
        var v = new Dictionary<string, string>
        {
            ["@Model.PreviousStart"] = "2026-12-06",
            ["@Model.NextStart"] = "2026-12-20",
            ["@Model.StartDate.ToString(\"yyyy-MM-dd\")"] = "2026-12-13",
            ["@Model.ViewMode"] = "week",
            ["@(!Model.JustMine)"] = justMine ? "False" : "True",
            ["@Model.JustMine"] = justMine ? "True" : "False",
            ["@justParam"] = just,
            ["@(justParam)"] = just
        };
        return v;
    }

    /// <summary>Checks every link of the page for the state; returns what is wrong.</summary>
    private static List<string> Check(string page, Dictionary<string, string> values, bool justMine, IReadOnlyDictionary<string, string> filters)
    {
        var failures = new List<string>();
        foreach (var template in Links(page))
        {
            var problems = new List<string>();
            var href = Render(template, values, problems);
            var label = template.Length > 80 ? template[..80] + "..." : template;
            failures.AddRange(problems.Select(p => label + ": " + p));

            var q = Query(href);
            foreach (var pair in q.Where(p => p.Value.Count > 1))
                failures.Add(label + ": " + pair.Key + " is written twice (" + string.Join(", ", pair.Value) + ")");

            var flips = template.Contains("JustMine=@(!Model.JustMine)", StringComparison.Ordinal);
            var expected = flips ? !justMine : justMine;
            if (Effective(q, "JustMine") != expected)
                failures.Add(label + ": JustMine would be " + Effective(q, "JustMine") + " after the click, expected " + expected + "  [" + href + "]");

            foreach (var (key, value) in filters)
            {
                var carried = q.TryGetValue(key, out var found) ? found[0] : "";
                if (carried != value)
                    failures.Add(label + ": " + key + " would be '" + carried + "', expected '" + value + "'  [" + href + "]");
            }
        }
        return failures;
    }

    // ---- Chores ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Chores_HasItsThreeLinks_AndDefinesJustParam_AndNoLongerTheCategoryFilter()
    {
        Links("Chores").Should().HaveCount(3, "previous, next and Just mine");
        var page = PageText("Chores");
        page.Should().Contain("var justParam", "Chores carries Just mine through one justParam string, as the Shifts toolbar does");
        // The category filter was only ever the Justice drawer's (B6 of the Justice redesign removed the page property and its link string).
        page.Should().NotContain("catParam").And.NotContain("ChoreCategoryFilter", "the page-level chore-category filter is gone");
        // whole words: the model still reads UserChoreCategories (the roster) and the category service for the grouped rows
        var model = CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Chores.cshtml.cs");
        Regex.IsMatch(model, @"\bChoreCategoryFilter\b").Should().BeFalse("the model no longer binds the filter");
        Regex.IsMatch(model, @"\bChoreCategories\b").Should().BeFalse("and no longer loads a category list for the page");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Chores_EveryLink_KeepsJustMineAndTheTypeFilter(bool justMine, bool typeFilter)
    {
        var just = Definition("Chores", "justParam", "Model.JustMine", justMine, null);
        var values = CommonValues(justMine, just);
        values["@Model.MoleculeId"] = "1";
        values["@Model.ChoreTypeFilter"] = typeFilter ? "3" : "";
        var filters = new Dictionary<string, string> { ["MoleculeId"] = "1", ["ChoreTypeFilter"] = typeFilter ? "3" : "" };

        Check("Chores", values, justMine, filters).Should().BeEmpty("every Chores link must keep what the page has (JustMine=" + justMine + ", type filter=" + typeFilter + ")");
    }

    // ---- On-Call --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void OnCall_HasItsThreeLinks_AndDefinesJustParam()
    {
        Links("OnCall").Should().HaveCount(3, "previous, next and Just mine");
        PageText("OnCall").Should().Contain("var justParam");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnCall_EveryLink_KeepsJustMineAndTheDutyTypeFilter(bool justMine)
    {
        var just = Definition("OnCall", "justParam", "Model.JustMine", justMine, null);
        var values = CommonValues(justMine, just);
        values["@Model.AreaId"] = "1";
        values["@Model.DutyTypeFilter"] = "3";
        var filters = new Dictionary<string, string> { ["AreaId"] = "1", ["DutyTypeFilter"] = "3" };

        Check("OnCall", values, justMine, filters).Should().BeEmpty("every On-Call link must keep what the page has (JustMine=" + justMine + ")");
    }

    // ---- Overview (characterization: it already carries everything) -----------------------------------------------------------

    [Fact]
    public void Overview_HasItsThreeLinks()
    {
        Links("Overview").Should().HaveCount(3, "previous, next and Just mine");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Overview_EveryLink_KeepsJustMineAndTheUsersFilter(bool justMine)
    {
        var values = CommonValues(justMine, "");
        values["@Model.UsersFilter"] = "active";
        var filters = new Dictionary<string, string> { ["UsersFilter"] = "active" };

        Check("Overview", values, justMine, filters).Should().BeEmpty("every Overview link must keep what the page has (JustMine=" + justMine + ")");
    }
}
