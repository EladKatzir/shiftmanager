using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11 (A2): a coloured surface (the name cell, the chip, the worker cube, a Month/Week/Day item) has its own text colour, and
/// every element inside it that declares a text colour of its own would otherwise keep the colour it has on the plain surface (a muted
/// grey on a black fill). So every class used inside the element in its markup file that has a <c>color</c> declaration in any CSS the
/// page loads must be in exactly ONE list: INK (it takes <c>--stc-ink</c> from the coloured surface) or OWN-SURFACE (it has an opaque
/// background of its own, with its own pair). The third list names markup that exists in the file but is never inside a COLOURED
/// surface (another item kind). A class added to the markup later, or a colour declared for a class later, fails here.
/// Classes the hometype session adds (sub-label, qualification chips) are not known to this test: it will flag them when they land.
/// </summary>
public sealed class ShiftTypeColorDescendantCoverageTests
{
    private static readonly Regex ClassAttribute = new("class=\"(?<v>[^\"]*)\"", RegexOptions.Compiled);

    private static readonly string[] Markers = { ".chip-type-colored", "[data-type-colored]", ".shift-type-colored" };

    /// <summary>CSS every page loads: all of wwwroot/css (the min files and the design tokens excluded) EXCEPT the file under test.</summary>
    private static List<CssRule> LoadedCss(params string[] pagesWithStyleBlocks)
    {
        var dir = Path.Combine(CssTestHelpers.LocateRepoRoot(), "wwwroot", "css");
        var rules = new List<CssRule>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.css"))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".min.css", StringComparison.OrdinalIgnoreCase) || name is "tokens.css" or "shift-type-colors.css") continue;
            rules.AddRange(CssRuleReader.Parse(File.ReadAllText(file)));
        }
        foreach (var page in pagesWithStyleBlocks)
            rules.AddRange(CssRuleReader.ParseStyleBlocks(CssTestHelpers.ReadRepoFile(page.Split('/'))));
        // print rules are the print block's business; the HOME and commitment chips are never coloured (the grid never marks them), so a rule that
        // needs .chip-home / .chip-commitment (calendar.css gives their name and time their own colours) never applies inside a coloured surface
        return rules.Where(r => !r.InPrint && !r.Selector.Contains(".chip-home") && !r.Selector.Contains(".chip-commitment")).ToList();
    }

    private static List<CssRule> OurCss() => CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "shift-type-colors.css")).Where(r => !r.InPrint).ToList();

    /// <summary>Removes every Razor <c>@( ... )</c> expression (balanced), so a ternary's quotes cannot end a class attribute early.</summary>
    private static string WithoutRazorExpressions(string markup)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < markup.Length; i++)
        {
            if (markup[i] == '@' && i + 1 < markup.Length && markup[i + 1] == '(')
            {
                var depth = 0;
                for (; i < markup.Length; i++)
                {
                    if (markup[i] == '(') depth++;
                    else if (markup[i] == ')' && --depth == 0) break;
                }
                continue;
            }
            sb.Append(markup[i]);
        }
        return sb.ToString();
    }

    private static HashSet<string> ClassesIn(string region)
    {
        var classes = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in ClassAttribute.Matches(WithoutRazorExpressions(region)))
            foreach (var token in m.Groups["v"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                if (!token.Contains('@') && Regex.IsMatch(token, @"^[A-Za-z][\w-]*$")) classes.Add(token);
        return classes;
    }

    private static string Between(string text, string start, string end)
    {
        var s = text.IndexOf(start, StringComparison.Ordinal);
        s.Should().BeGreaterThanOrEqualTo(0, "the markup contains '{0}'", start);
        var e = text.IndexOf(end, s + start.Length, StringComparison.Ordinal);
        e.Should().BeGreaterThan(s, "the region starting at '{0}' ends with '{1}'", start, end);
        return text.Substring(s + start.Length, e - s - start.Length);
    }

    /// <summary>The inner markup of every <c>&lt;div class="{prefix}...</c> (opening tag excluded), by matching &lt;div&gt; against &lt;/div&gt;.</summary>
    private static IEnumerable<string> DivRegions(string text, string prefix)
    {
        var from = 0;
        while (true)
        {
            var start = text.IndexOf("<div class=\"" + prefix, from, StringComparison.Ordinal);
            if (start < 0) yield break;
            var openEnd = text.IndexOf("itemTypeStyle\">", start, StringComparison.Ordinal);
            openEnd.Should().BeGreaterThan(start, "the item's opening tag ends with style=\"@itemTypeStyle\">");
            var bodyStart = openEnd + "itemTypeStyle\">".Length;
            var depth = 1;
            var i = bodyStart;
            while (depth > 0 && i < text.Length)
            {
                var nextOpen = text.IndexOf("<div", i, StringComparison.Ordinal);
                var nextClose = text.IndexOf("</div>", i, StringComparison.Ordinal);
                if (nextClose < 0) break;
                if (nextOpen >= 0 && nextOpen < nextClose) { depth++; i = nextOpen + 4; }
                else { depth--; i = nextClose + 6; if (depth == 0) { yield return text.Substring(bodyStart, nextClose - bodyStart); } }
            }
            from = i;
        }
    }

    private static bool HasColourDeclaration(IEnumerable<CssRule> rules, string cls) =>
        rules.Any(r => r.Has("color") && Regex.IsMatch(r.Selector, @"\." + Regex.Escape(cls) + @"(?![\w-])"));

    private static bool HasOwnBackground(IEnumerable<CssRule> rules, string cls) =>
        rules.Any(r => (r.Has("background") || r.Has("background-color") || r.Has("background-image")) && Regex.IsMatch(r.Selector, @"\." + Regex.Escape(cls) + @"(?![\w-])"));

    private static bool TakesInk(IEnumerable<CssRule> ours, string cls) =>
        ours.Any(r => Markers.Any(r.Selector.Contains) && r.Get("color") == "var(--stc-ink)" && Regex.IsMatch(r.Selector, @"\." + Regex.Escape(cls) + @"(?![\w-])"));

    private static void AssertCovered(string surface, HashSet<string> used, string[] ink, string[] ownSurface, string[] otherKinds, List<CssRule> loaded)
    {
        var ours = OurCss();
        var listed = ink.Concat(ownSurface).Concat(otherKinds).ToList();
        listed.Should().OnlyHaveUniqueItems("{0}: a class is in exactly one list", surface);
        listed.Where(c => !used.Contains(c)).Should().BeEmpty("{0}: every listed class is really used inside the element (no stale entry)", surface);

        var needing = used.Where(c => HasColourDeclaration(loaded, c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        needing.Where(c => !listed.Contains(c)).Should().BeEmpty(
            "{0}: these classes inside the element have a text colour of their own and are in NO list (INK: gets --stc-ink; OWN-SURFACE: an opaque background of its own)", surface);

        foreach (var cls in ink)
            TakesInk(ours, cls).Should().BeTrue("{0}: '{1}' is listed as INK, so shift-type-colors.css gives it color: var(--stc-ink) under a coloured surface", surface, cls);
        foreach (var cls in ownSurface)
            HasOwnBackground(loaded.Concat(ours), cls).Should().BeTrue("{0}: '{1}' is listed as OWN-SURFACE, so it must declare a background of its own", surface, cls);
    }

    private static string CalendarRow() => CssTestHelpers.ReadRepoFile("Pages", "Shared", "Components", "ExcelCalendarTable", "_CalendarRow.cshtml");

    [Fact]
    public void TheNameCell_CoversEveryDescendantWithAColour()
    {
        var region = Between(CalendarRow(), "<td class=\"excel-calendar__row-label\">", "</td>");
        var used = ClassesIn(region);
        // the grip is injected by wwwroot/js/calendar-row-reorder.js (line 180: grip.className = 'excel-calendar__row-grip') as the cell's first child
        CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-row-reorder.js").Should().Contain("grip.className = 'excel-calendar__row-grip'");
        used.Add("excel-calendar__row-grip");

        AssertCovered("name cell", used,
            ink: new[] { "excel-calendar__row-sublabel", "excel-calendar__row-grip" },
            ownSurface: new[] { "company-badge" },
            otherKinds: Array.Empty<string>(),
            LoadedCss("Pages/Calendar/Shifts.cshtml"));
    }

    [Fact]
    public void TheChip_CoversEveryDescendantWithAColour()
    {
        var markup = CalendarRow();
        // from the two-cube branch to the end of the chip: the HOME branch before it (chip-icon / chip-label / chip-time) belongs to a chip that is never coloured
        var region = Between(markup, "else if (hasTrainee)", "@chipIndicator</div>");
        var used = ClassesIn(region);
        // @chipIndicator is a variable holding the pencil button, defined earlier in the same file
        markup.Should().Contain("cal-ctx-ind");
        used.Add("cal-ctx-ind");

        AssertCovered("chip", used,
            ink: new[] { "excel-calendar__assignment-note" },
            ownSurface: new[]
            {
                "excel-calendar__remove-btn", "excel-calendar__trainee-remove-btn", "excel-calendar__add-trainee-btn",
                "excel-calendar__trainee-cube", "cal-ctx-ind",
            },
            otherKinds: Array.Empty<string>(),
            LoadedCss("Pages/Calendar/Shifts.cshtml"));
    }

    [Fact]
    public void TheWorkerCube_CoversEveryDescendantWithAColour()
    {
        var region = Between(CalendarRow(), "<span class=\"excel-calendar__worker-cube\">", "<span class=\"excel-calendar__trainee-cube\">");
        var used = ClassesIn(region);

        AssertCovered("worker cube", used,
            ink: new[] { "excel-calendar__assignment-note" },
            ownSurface: new[] { "excel-calendar__remove-btn" },
            otherKinds: Array.Empty<string>(),
            LoadedCss("Pages/Calendar/Shifts.cshtml"));
    }

    [Fact]
    public void TheMonthWeekDayItem_CoversEveryDescendantWithAColour()
    {
        // the five item sites of the three pages (Month 2, Week 2, Day 1), with the page style blocks of all three
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (page, itemClass) in new[] { ("Month", "calendar-item"), ("Week", "calendar-item"), ("Day", "day-item") })
        {
            var regions = DivRegions(CssTestHelpers.ReadRepoFile("Pages", "Calendar", page + ".cshtml"), itemClass).ToList();
            regions.Should().NotBeEmpty("{0} renders items", page);
            used.UnionWith(regions.SelectMany(ClassesIn));
        }

        AssertCovered("Month/Week/Day item", used,
            ink: new[]
            {
                "item-icon", "item-title", "item-assignee", "item-time", "item-staffing", "item-description",
                "detail-label", "detail-value", "item-manage-link", "manage-icon",
            },
            ownSurface: new[] { "trainee-badge", "btn", "btn-secondary", "btn-danger" }, // (btn-sm only sizes: no colour of its own)
            // the delete cross is rendered for chores and on-duty items only: a shift item (the only coloured kind) never has it
            otherKinds: new[] { "btn-delete-item" },
            LoadedCss("Pages/Calendar/Month.cshtml", "Pages/Calendar/Week.cshtml", "Pages/Calendar/Day.cshtml"));
    }
}
