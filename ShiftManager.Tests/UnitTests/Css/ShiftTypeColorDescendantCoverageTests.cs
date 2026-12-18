using System.Globalization;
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
/// Three more checks read the real markup (a small tag walker, not a flat class set):
/// (1) an INK class must never sit INSIDE an OWN-SURFACE element: it would paint the surface's own text in the ink of the OUTER fill
/// (white on a white button), and no class that sits inside an own surface may take the ink in the page's item rules; (2) a class
/// that is used inside the surface and declares an <c>opacity</c> or a <c>filter</c> of its own would fade the ink below the contrast
/// the colour was chosen for, so it must be reviewed (listed as revealing to full opacity on hover, with the rule that does it);
/// (3) the nesting is read per page (the Day item's Manage button is an own surface; Month and Week have only a bare link).
/// Classes the hometype session adds (sub-label, qualification chips) are not known to this test: it will flag them when they land.
/// </summary>
public sealed class ShiftTypeColorDescendantCoverageTests
{
    private static readonly Regex ClassAttribute = new("class=\"(?<v>[^\"]*)\"", RegexOptions.Compiled);

    /// <summary>One start or end tag; an attribute value may hold '&gt;' only inside quotes.</summary>
    private static readonly Regex Tag = new("<(?<close>/)?(?<name>[A-Za-z][\\w-]*)(?<attrs>(?:[^<>\"']|\"[^\"]*\"|'[^']*')*)>", RegexOptions.Compiled);

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "br", "hr", "img", "input", "meta", "link", "col", "area", "base", "embed", "source", "track", "wbr",
    };

    private static readonly string[] Markers = { ".chip-type-colored", "[data-type-colored]", ".shift-type-colored" };

    // the lists of each surface (fields, not array literals at the call: the arrays never change)
    private static readonly string[] NameCellInk = { "excel-calendar__row-sublabel", "excel-calendar__row-grip" };
    private static readonly string[] NameCellOwnSurface = { "company-badge" };
    private static readonly string[] GripRevealsOnHover = { "excel-calendar__row-grip" };
    private static readonly string[] ChipInk = { "excel-calendar__assignment-note" };
    private static readonly string[] ChipOwnSurface =
    {
        "excel-calendar__remove-btn", "excel-calendar__trainee-remove-btn", "excel-calendar__add-trainee-btn",
        "excel-calendar__trainee-cube", "cal-ctx-ind",
    };
    private static readonly string[] WorkerCubeOwnSurface = { "excel-calendar__remove-btn" };
    private static readonly string[] MonthWeekInk = { "item-icon", "item-title", "item-assignee", "item-time", "item-staffing", "item-manage-link", "manage-icon" };
    private static readonly string[] DeleteCross = { "btn-delete-item" };
    private static readonly string[] ManageLinkRevealsOnHover = { "item-manage-link" };
    private static readonly string[] DayInk = { "item-icon", "item-title", "item-assignee", "item-time", "item-staffing", "item-description", "detail-label", "detail-value" };
    private static readonly string[] DayOwnSurface = { "trainee-badge", "btn", "btn-secondary", "btn-danger" }; // (btn-sm only sizes: no colour of its own)
    private static readonly string[] ManageButtonAncestors = { "item-actions", "btn", "btn-secondary", "btn-sm" };

    /// <summary>One element of a markup region: its own classes and the classes of every ancestor inside the region.</summary>
    private sealed record Occurrence(IReadOnlyList<string> Classes, IReadOnlyList<string> AncestorClasses);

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

    private static IEnumerable<string> ClassTokens(string attributes)
    {
        foreach (Match m in ClassAttribute.Matches(attributes))
            foreach (var token in m.Groups["v"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                if (!token.Contains('@') && Regex.IsMatch(token, @"^[A-Za-z][\w-]*$")) yield return token;
    }

    private static HashSet<string> ClassesIn(string region) => new(ClassTokens(WithoutRazorExpressions(region)), StringComparer.Ordinal);

    /// <summary>
    /// Every element of the region with the classes of its ancestors inside the region. A closing tag pops back to the nearest open element of the
    /// same name (and is ignored when there is none: a region may start or end inside a branch), a self-closing or void tag pushes nothing.
    /// </summary>
    private static List<Occurrence> Occurrences(string region)
    {
        var result = new List<Occurrence>();
        var stack = new List<(string Name, string[] Classes)>();
        foreach (Match m in Tag.Matches(WithoutRazorExpressions(region)))
        {
            var name = m.Groups["name"].Value.ToLowerInvariant();
            if (m.Groups["close"].Success)
            {
                var at = stack.FindLastIndex(e => e.Name == name);
                if (at >= 0) stack.RemoveRange(at, stack.Count - at);
                continue;
            }
            var attributes = m.Groups["attrs"].Value;
            var classes = ClassTokens(attributes).ToArray();
            result.Add(new Occurrence(classes, stack.SelectMany(e => e.Classes).ToList()));
            if (!attributes.TrimEnd().EndsWith('/') && !VoidTags.Contains(name)) stack.Add((name, classes));
        }
        return result;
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

    private static bool Mentions(CssRule r, string cls) => Regex.IsMatch(r.Selector, @"\." + Regex.Escape(cls) + @"(?![\w-])");

    private static bool HasColourDeclaration(IEnumerable<CssRule> rules, string cls) => rules.Any(r => r.Has("color") && Mentions(r, cls));

    private static bool HasOwnBackground(IEnumerable<CssRule> rules, string cls) =>
        rules.Any(r => (r.Has("background") || r.Has("background-color") || r.Has("background-image")) && Mentions(r, cls));

    private static double? OpacityOf(CssRule r) =>
        r.Get("opacity") is { } v && double.TryParse(v.Replace("!important", string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>A rule for the class that fades it: an opacity below 1, or any filter other than none.</summary>
    private static bool HasDimming(IEnumerable<CssRule> rules, string cls) =>
        rules.Any(r => Mentions(r, cls) && (OpacityOf(r) is < 1 || (r.Get("filter") is { } f && f.Replace("!important", string.Empty).Trim() != "none")));

    /// <summary>A rule for the class on :hover / :focus that brings it to full opacity.</summary>
    private static bool RevealsFully(IEnumerable<CssRule> rules, string cls) =>
        rules.Any(r => Mentions(r, cls) && (r.Selector.Contains(":hover") || r.Selector.Contains(":focus")) && OpacityOf(r) == 1);

    private static bool TakesInk(IEnumerable<CssRule> ours, string cls, string[] markers) =>
        ours.Any(r => markers.Any(r.Selector.Contains) && r.Get("color") == "var(--stc-ink)" && Mentions(r, cls));

    private static void AssertCovered(string surface, HashSet<string> used, IReadOnlyList<Occurrence> occurrences, string[] ink, string[] ownSurface, string[] otherKinds,
                                      string[] revealsOnHover, List<CssRule> loaded, string[]? markers = null)
    {
        markers ??= Markers;
        var ours = OurCss();
        var listed = ink.Concat(ownSurface).Concat(otherKinds).ToList();
        listed.Should().OnlyHaveUniqueItems("{0}: a class is in exactly one list", surface);
        listed.Where(c => !used.Contains(c)).Should().BeEmpty("{0}: every listed class is really used inside the element (no stale entry)", surface);

        // an element inside an OWN-SURFACE element takes the colours of that surface, so a class whose every use is nested that way needs no ink of its own
        bool InOwn(Occurrence o) => o.AncestorClasses.Intersect(ownSurface).Any();
        var nestedOnly = used.Where(c => { var uses = occurrences.Where(o => o.Classes.Contains(c)).ToList(); return uses.Count > 0 && uses.All(InOwn); }).ToHashSet();

        var needing = used.Where(c => HasColourDeclaration(loaded, c) && !nestedOnly.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        needing.Where(c => !listed.Contains(c)).Should().BeEmpty(
            "{0}: these classes inside the element have a text colour of their own and are in NO list (INK: gets --stc-ink; OWN-SURFACE: an opaque background of its own)", surface);

        foreach (var cls in ink)
            TakesInk(ours, cls, markers).Should().BeTrue("{0}: '{1}' is listed as INK, so shift-type-colors.css gives it color: var(--stc-ink) under a coloured surface", surface, cls);
        foreach (var cls in ownSurface)
            HasOwnBackground(loaded.Concat(ours), cls).Should().BeTrue("{0}: '{1}' is listed as OWN-SURFACE, so it must declare a background of its own", surface, cls);

        // (1) nesting: the ink of the outer fill on the text of an inner surface that has its own background is white on white (or black on black)
        var inkInOwn = occurrences.Where(o => o.Classes.Intersect(ink).Any() && InOwn(o))
            .Select(o => $"'{string.Join(' ', o.Classes)}' inside '{string.Join(' ', o.AncestorClasses.Intersect(ownSurface))}'").ToList();
        inkInOwn.Should().BeEmpty("{0}: an INK class must not sit inside an OWN-SURFACE element (it would take the outer ink on the inner surface's own background)", surface);
        var nested = occurrences.Where(InOwn).SelectMany(o => o.Classes).Distinct().ToList();
        nested.Where(c => TakesInk(ours, c, markers)).Should().BeEmpty(
            "{0}: a class that sits inside an own-surface element must not be given color: var(--stc-ink) by the item rules (its text takes the surface's own colour)", surface);

        // (2) opacity / filter: a class that fades itself fades the ink on the fill below the guaranteed contrast
        var dimmed = used.Where(c => !ownSurface.Contains(c) && !otherKinds.Contains(c) && !nestedOnly.Contains(c) && HasDimming(loaded, c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        dimmed.Where(c => !revealsOnHover.Contains(c)).Should().BeEmpty(
            "{0}: these classes inside the element declare an opacity or a filter of their own (contrast is only guaranteed at opacity 1): reset it in shift-type-colors.css or list it as revealing on hover", surface);
        foreach (var cls in revealsOnHover)
        {
            used.Should().Contain(cls, "{0}: '{1}' (revealing on hover) is really used", surface, cls);
            HasDimming(loaded, cls).Should().BeTrue("{0}: '{1}' is listed as revealing on hover, so a rule must hide it (no stale entry)", surface, cls);
            RevealsFully(loaded.Concat(ours), cls).Should().BeTrue("{0}: '{1}' is hidden until hover, so a :hover / :focus rule must bring it to opacity 1 (at less the ink loses contrast)", surface, cls);
        }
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
        // the hometype sub-label: its class is written through a variable by the partial's code block (a user row gets a modifier and a tooltip), so the markup
        // reader cannot see it; the base class is always on that element, and the modifier shares the element, so one entry covers both
        var rowPartial = CalendarRow();
        rowPartial.Should().Contain("excel-calendar__row-sublabel excel-calendar__row-sublabel--hometype");
        rowPartial.Should().Contain("? \"excel-calendar__row-sublabel excel-calendar__row-sublabel--hometype\"");
        rowPartial.Should().Contain("<span class=\"@subLabelClass\"");
        used.Add("excel-calendar__row-sublabel");
        // The qualification chip (excel-calendar__row-chips > user-chip user-chip--qual, an own opaque surface) and the label-content modifier are written only
        // for a USER row (row.Qualification is set only on user rows), and a user row has no shift-type colour (TypeColor is set only on shift-type rows), so they
        // never sit inside a coloured name cell: nothing to list for them here.

        AssertCovered("name cell", used, Occurrences(region),
            ink: NameCellInk,
            ownSurface: NameCellOwnSurface,
            otherKinds: Array.Empty<string>(),
            // hidden until the row is hovered (calendar.css: opacity 0, .7 on hover); the colour file brings it to 1 on hover
            revealsOnHover: GripRevealsOnHover,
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

        AssertCovered("chip", used, Occurrences(region),
            ink: ChipInk,
            ownSurface: ChipOwnSurface,
            otherKinds: Array.Empty<string>(),
            revealsOnHover: Array.Empty<string>(),
            LoadedCss("Pages/Calendar/Shifts.cshtml"));
    }

    [Fact]
    public void TheWorkerCube_CoversEveryDescendantWithAColour()
    {
        var region = Between(CalendarRow(), "<span class=\"excel-calendar__worker-cube\">", "<span class=\"excel-calendar__trainee-cube\">");
        var used = ClassesIn(region);

        AssertCovered("worker cube", used, Occurrences(region),
            ink: ChipInk,
            ownSurface: WorkerCubeOwnSurface,
            otherKinds: Array.Empty<string>(),
            revealsOnHover: Array.Empty<string>(),
            LoadedCss("Pages/Calendar/Shifts.cshtml"));
    }

    /// <summary>One Month / Week / Day item: its page, the class of its root, and the lists of its descendants (read per page: the nesting differs).</summary>
    private sealed record ItemPage(string Page, string ItemClass, string[] Ink, string[] OwnSurface, string[] OtherKinds, string[] RevealsOnHover);

    [Fact]
    public void TheMonthWeekDayItem_CoversEveryDescendantWithAColour()
    {
        // Month and Week: the Manage link is a bare <a class="item-manage-link"> (no surface of its own, hidden until the item is hovered) and the delete cross
        // is rendered for chores and on-duty items only: a shift item (the only coloured kind) never has it.
        var pages = new[]
        {
            new ItemPage("Month", "calendar-item", MonthWeekInk, Array.Empty<string>(), DeleteCross, ManageLinkRevealsOnHover),
            new ItemPage("Week", "calendar-item", MonthWeekInk, Array.Empty<string>(), DeleteCross, ManageLinkRevealsOnHover),
            // Day: the Manage button is <a class="btn btn-secondary btn-sm"> (site.css gives it its own surface and text) with the icon INSIDE it, so the
            // icon is not ink: its SVG strokes with currentColor, and the outer ink on the button's own light surface would make it vanish
            new ItemPage("Day", "day-item", DayInk, DayOwnSurface, Array.Empty<string>(), Array.Empty<string>()),
        };

        foreach (var p in pages)
        {
            var regions = DivRegions(CssTestHelpers.ReadRepoFile("Pages", "Calendar", p.Page + ".cshtml"), p.ItemClass).ToList();
            regions.Should().NotBeEmpty("{0} renders items", p.Page);
            var used = new HashSet<string>(regions.SelectMany(ClassesIn), StringComparer.Ordinal);

            AssertCovered(p.Page + " item", used, regions.SelectMany(Occurrences).ToList(), p.Ink, p.OwnSurface, p.OtherKinds, p.RevealsOnHover,
                LoadedCss($"Pages/Calendar/{p.Page}.cshtml"), new[] { $".{p.ItemClass}.shift-type-colored" });
        }
    }

    [Fact]
    public void TheNestingReader_SeesAnInkClassInsideAnOwnSurface_ANegativeControl()
    {
        // the reader is what makes the Day icon visible to the test: prove it on a fixed snippet shaped like the Day item's Manage button
        var occurrences = Occurrences("<div class=\"item-actions\"><a href=\"x\" class=\"btn btn-secondary btn-sm\"><span class=\"manage-icon\"><icon name=\"settings\" /></span><span>Manage</span></a></div>");

        var icon = occurrences.Single(o => o.Classes.Contains("manage-icon"));
        icon.AncestorClasses.Should().Contain(ManageButtonAncestors);
        occurrences.Single(o => o.Classes.Contains("btn")).AncestorClasses.Should().NotContain("btn", "an element is not its own ancestor");
        occurrences.Single(o => o.Classes.Contains("item-actions")).AncestorClasses.Should().BeEmpty("the root of the snippet has no ancestor");
    }
}
