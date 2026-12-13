using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// UI-02-FX2: CSS guards for the two defects of the cell controls' reserves that the UI-02 browser re-run found after UI-02-FX.
///
/// <para><b>AF-1.</b> R128 / R131 reserved the room of the expand control (inline-start) and of the touch pencil (inline-end) with a
/// padding on <c>.cal-annot__text</c>, which is a <c>&lt;bdi&gt;</c>: an element with <c>dir="auto"</c> takes the direction of its OWN text,
/// so <c>padding-inline-start</c> resolved against the text's direction while the absolute controls sit at the edge the GRID's direction
/// names. The two agree only when the text and the page run the same way: in a Hebrew page with an English note (and the other way round)
/// the reserve landed on the wrong side and the control sat on the text. The reserve now lives on <c>.cal-annot</c> (a plain div that takes
/// the grid's direction, as the buttons do), so it can never be on the other side; these tests model the four combinations of page and text
/// direction from the real markup and stylesheet.</para>
///
/// <para><b>AF-2.</b> The F2 reserve (the inherited line keeps clear of the pencil) was written for the week and day cells only (the month
/// cell's controls are not absolute, it was thought), but the month's pencil is absolute too, and on a coarse pointer it is always visible:
/// it overlapped the inherited line by 13.75 px. The compact variant gets the same arithmetic with ITS cell padding.</para>
///
/// <para>Like the other CSS guards these read the stylesheets as text; <c>calendar.css</c> is read, never changed.</para>
/// </summary>
public class CalendarAnnotationFx2StylesTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string css) => CommentRegex.Replace(css, "");

    private static string Annotations => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css"));

    private static string Calendar => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"));

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    private static string Partial => CssTestHelpers.ReadRepoFile("Pages", "Shared", "Components", "ExcelCalendarTable", "_CellAnnotation.cshtml");

    /// <summary>One style rule with the <c>@media</c> condition around it ("" at the top level).</summary>
    private sealed record Rule(string Media, string Selector, string Body)
    {
        public string? Declared(string property)
        {
            var all = Regex.Matches(Body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
            return all.Count == 0 ? null : all[^1].Groups["v"].Value.Trim();
        }

        public IEnumerable<string> Properties => Regex.Matches(Body, @"(?<![\w-])([a-z-]+)\s*:").Select(m => m.Groups[1].Value);
    }

    private static List<Rule> Rules(string css)
    {
        var rules = new List<Rule>();
        void Walk(string text, string media)
        {
            var i = 0;
            while (i < text.Length)
            {
                var open = text.IndexOf('{', i);
                if (open < 0) break;
                var head = text[i..open].Trim();
                var depth = 1;
                var j = open + 1;
                while (j < text.Length && depth > 0)
                {
                    if (text[j] == '{') depth++;
                    else if (text[j] == '}') depth--;
                    j++;
                }
                var body = text[(open + 1)..(j - 1)];
                if (head.StartsWith("@media", StringComparison.Ordinal))
                    Walk(body, Regex.Replace(head[6..].Trim(), @"\s+", " "));
                else if (!head.StartsWith('@'))
                {
                    foreach (var selector in SplitSelectors(head))
                        rules.Add(new Rule(media, selector, body));
                }
                i = j;
            }
        }
        Walk(css, "");
        return rules;
    }

    private static IEnumerable<string> SplitSelectors(string list)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            if (list[i] == '(') depth++;
            else if (list[i] == ')') depth--;
            else if (list[i] == ',' && depth == 0)
            {
                yield return Regex.Replace(list[start..i].Trim(), @"\s+", " ");
                start = i + 1;
            }
        }
        yield return Regex.Replace(list[start..].Trim(), @"\s+", " ");
    }

    private static Rule One(List<Rule> rules, string selector, string media = "")
    {
        var found = rules.Where(r => r.Selector == selector && r.Media == media).ToList();
        found.Should().NotBeEmpty($"a rule for '{selector}'{(media.Length > 0 ? " in @media " + media : "")} must exist");
        return new Rule(media, selector, string.Join("\n", found.Select(r => r.Body)));
    }

    /// <summary>The value of <paramref name="property"/> in the coarse-pointer rule of <paramref name="selector"/> when it has one, else in its base rule.</summary>
    private static string? Effective(List<Rule> rules, string selector, string property)
    {
        var coarse = rules.Where(r => r.Selector == selector && r.Media == "(pointer: coarse)").Select(r => r.Declared(property)).LastOrDefault(v => v != null);
        return coarse ?? rules.Where(r => r.Selector == selector && r.Media == "").Select(r => r.Declared(property)).LastOrDefault(v => v != null);
    }

    private static int Px(string? value)
    {
        value.Should().NotBeNull();
        if (value == "0") return 0;
        var m = Regex.Match(value!, @"^(?<n>-?\d+(?:\.\d+)?)px$");
        m.Success.Should().BeTrue($"'{value}' must be a px length");
        return (int)double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
    }

    private static int SpaceToken(string name)
    {
        var m = Regex.Match(Tokens, Regex.Escape(name) + @":\s*(?<r>[\d.]+)rem");
        m.Success.Should().BeTrue($"{name} must be a rem token");
        return (int)(double.Parse(m.Groups["r"].Value, CultureInfo.InvariantCulture) * 16);
    }

    private const int Gap = 2;

    private const string Cell = ".cal-annot:not(.cal-annot--header):not(.cal-annot--compact)";
    private const string ContainerWithExpand = Cell + ":has(> .cal-annot__expand:not([hidden]))";
    private const string ContainerWithPencil = Cell + ":has(> .cal-annot__edit)";
    private const string InheritedOfPencil = ContainerWithPencil + " > .cal-annot--inherited";
    private const string CompactInheritedOfPencil = ".cal-annot--compact:has(> .cal-annot__edit) > .cal-annot--inherited";

    // ================================================================================================================================
    // AF-1: the reserve is on the side of the control, whatever the direction of the text
    // ================================================================================================================================

    private enum Dir { Ltr, Rtl }

    private static string Physical(Dir direction, string logical) => (direction, logical) switch
    {
        (Dir.Ltr, "inline-start") => "left",
        (Dir.Ltr, "inline-end") => "right",
        (Dir.Rtl, "inline-start") => "right",
        (Dir.Rtl, "inline-end") => "left",
        _ => throw new ArgumentOutOfRangeException(nameof(logical), logical, null)
    };

    /// <summary>The element a class is drawn on in the CELL variant of the partial (the last branch), as its tag.</summary>
    private static string TagOf(string cssClass)
    {
        var partial = Partial;
        if (cssClass == "cal-annot")
        {
            // the container is the one element whose class list is built in the partial (`@containerClass`)
            var container = Regex.Matches(partial, @"<(?<tag>[a-z]+) class=""@containerClass""").Select(m => m.Groups["tag"].Value).Distinct().ToList();
            container.Should().HaveCount(1);
            return container[0];
        }
        var cellBranch = Regex.Matches(partial, @"\r?\nelse\r?\n\{").Last();
        var branch = partial[cellBranch.Index..];
        var tags = Regex.Matches(branch, @"<(?<tag>[a-z]+)\b[^>]*\bclass=""[^""]*(?<![\w-])" + Regex.Escape(cssClass) + @"(?![\w-])[^""]*""")
            .Select(m => m.Groups["tag"].Value).Distinct().ToList();
        tags.Should().HaveCount(1, $"'{cssClass}' is drawn by exactly one kind of element in the cell variant");
        return tags[0];
    }

    /// <summary>
    /// The direction an element RESOLVES to. <c>&lt;bdi&gt;</c> is the one element here with an implicit <c>dir="auto"</c>: it takes the direction
    /// of its text (HTML: the bdi element, "dir=auto" by default). Every other element takes it from the grid, as the absolute buttons do.
    /// </summary>
    private static Dir Resolved(string tag, Dir page, Dir text) => tag == "bdi" ? text : page;

    /// <summary>The class an element of a rule's subject carries first: <c>.cal-annot:not(...):has(...)</c> -> <c>cal-annot</c>.</summary>
    private static string SubjectClass(string selector)
    {
        var depth = 0;
        var cut = 0;
        for (var i = 0; i < selector.Length; i++)
        {
            var c = selector[i];
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (depth == 0 && (c is ' ' or '>' or '+' or '~')) cut = i + 1;
        }
        return Regex.Match(selector[cut..], @"\.(?<c>[\w-]+)").Groups["c"].Value;
    }

    private static bool IsInlineReserve(string property) =>
        property is "padding-inline-start" or "padding-inline-end" or "margin-inline-start" or "margin-inline-end";

    /// <summary>Every rule that reserves inline room for the expand control or the pencil, with the control and the side it is for.</summary>
    private static List<(Rule Rule, string Property, string Control, string Side)> ReserveRules(List<Rule> rules)
    {
        var found = new List<(Rule, string, string, string)>();
        foreach (var rule in rules)
        {
            var control = rule.Selector.Contains(":has(> .cal-annot__expand", StringComparison.Ordinal) ? "cal-annot__expand"
                : rule.Selector.Contains(":has(> .cal-annot__edit", StringComparison.Ordinal) ? "cal-annot__edit" : null;
            if (control is null) continue;
            foreach (var property in rule.Properties.Where(IsInlineReserve).Distinct())
                found.Add((rule, property, control, property.EndsWith("-start", StringComparison.Ordinal) ? "inline-start" : "inline-end"));
        }
        return found;
    }

    [Fact]
    public void TheModel_SeesTheBug_ABdiCarrierIsOnTheWrongSideExactlyWhenTheTextAndThePageRunOppositeWays()
    {
        // the negative control of the model below: the OLD carrier was the <bdi>
        TagOf("cal-annot__text").Should().Be("bdi", "the preview is isolated in a <bdi> (bidi isolation is kept: the text's own direction is right for the text)");
        TagOf("cal-annot__expand").Should().Be("button");

        var wrong = new List<(Dir Page, Dir Text)>();
        foreach (var page in new[] { Dir.Ltr, Dir.Rtl })
            foreach (var text in new[] { Dir.Ltr, Dir.Rtl })
                if (Physical(Resolved("bdi", page, text), "inline-start") != Physical(Resolved("button", page, text), "inline-start"))
                    wrong.Add((page, text));

        wrong.Should().BeEquivalentTo(new[] { (Dir.Ltr, Dir.Rtl), (Dir.Rtl, Dir.Ltr) });
    }

    [Fact]
    public void EveryReserve_IsOnTheSamePhysicalSideAsItsControl_ForEveryPageDirectionAndEveryTextDirection()
    {
        var rules = Rules(Annotations);
        var reserves = ReserveRules(rules);
        reserves.Should().NotBeEmpty();

        var failures = new List<string>();
        foreach (var (rule, property, control, side) in reserves)
        {
            var inset = One(rules, "." + control).Declared("inset-" + side);
            inset.Should().NotBeNull($"the control .{control} is positioned by its inset-{side}");
            var carrierTag = TagOf(SubjectClass(rule.Selector));
            var controlTag = TagOf(control);
            foreach (var page in new[] { Dir.Ltr, Dir.Rtl })
                foreach (var text in new[] { Dir.Ltr, Dir.Rtl })
                {
                    var reserved = Physical(Resolved(carrierTag, page, text), side);
                    var controlSide = Physical(Resolved(controlTag, page, text), side);
                    if (reserved != controlSide)
                        failures.Add($"{(rule.Media.Length > 0 ? "@media " + rule.Media + " " : "")}{rule.Selector} {{ {property} }} reserves the {reserved} side, " +
                                     $".{control} sits on the {controlSide} side (page {page}, text {text})");
                }
        }

        failures.Should().BeEmpty("a reserve on an element that takes the direction of the TEXT lands on the wrong side in a mixed page");
        // the carriers that are left: the container (text and inherited line, start side and the coarse end side) and the inherited
        // line itself (the fine end side, and the month cell)
        reserves.Select(r => SubjectClass(r.Rule.Selector)).Distinct().Should().BeEquivalentTo(new[] { "cal-annot", "cal-annot--inherited" });
    }

    [Fact]
    public void NoRule_ReservesOnTheBdiOfThePreview()
    {
        // the <bdi> keeps isolating its text (the text's own direction is what makes it read right); only the container reserves
        var offenders = Rules(Annotations)
            .Where(r => SubjectClass(r.Selector) == "cal-annot__text")
            .SelectMany(r => r.Properties.Where(p => Regex.IsMatch(p, @"^(padding|margin)")).Select(p => r.Selector + " { " + p + " }"))
            .ToList();

        offenders.Should().BeEmpty();
    }

    [Fact]
    public void NothingSetsTheDirectionOfTheLayer_AndThePartialPutsNoDirAttributeOnTheCarriers()
    {
        // a `direction` (or a dir attribute) on the container or on a control would make "the grid's direction" mean something else
        Rules(Annotations)
            .Where(r => Regex.IsMatch(SubjectClass(r.Selector), @"^(cal-annot|cal-notes-marker|cal-ctx-ind)") && r.Properties.Contains("direction"))
            .Select(r => r.Selector).Should().BeEmpty();

        var cellBranch = Partial[Regex.Matches(Partial, @"\r?\nelse\r?\n\{").Last().Index..];
        Regex.IsMatch(cellBranch, @"\sdir=").Should().BeFalse("no element of the cell variant sets its own direction; <bdi> keeps its implicit auto");
        Partial.Should().Contain("<bdi class=\"cal-annot__text\">@text</bdi>", "the preview stays a bdi: the markup (and its byte budget) is unchanged");
    }

    [Fact]
    public void TheContainerReserve_IsExactlyTheControlsInsetPlusSizePlusGapMinusTheCellPadding_AndNotReservedTwice()
    {
        var rules = Rules(Annotations);
        var cellPadding = SpaceToken("--space-2");
        var expand = One(rules, ".cal-annot__expand");
        var pencil = One(rules, ".cal-annot__edit");
        var expandInset = Px(expand.Declared("inset-inline-start"));
        var pencilInset = Px(pencil.Declared("inset-inline-end"));
        var expandFine = Px(expand.Declared("min-inline-size"));
        var expandCoarse = Px(One(rules, ".cal-annot__expand", "(pointer: coarse)").Declared("min-inline-size"));
        var pencilFine = Px(pencil.Declared("min-inline-size"));
        var pencilCoarse = Px(One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("min-inline-size"));

        // inline-start (the expand control): the container carries it, for the text AND the inherited line; the inherited line adds nothing
        Px(One(rules, ContainerWithExpand).Declared("padding-inline-start")).Should().Be(expandInset + expandFine + Gap - cellPadding, "fine: 2 + 16 + 2 - 8 = 12");
        Px(One(rules, ContainerWithExpand, "(pointer: coarse)").Declared("padding-inline-start")).Should().Be(expandInset + expandCoarse + Gap - cellPadding, "coarse: 2 + 20 + 2 - 8 = 16");
        rules.Where(r => r.Selector.Contains(":has(> .cal-annot__expand", StringComparison.Ordinal) && SubjectClass(r.Selector) == "cal-annot--inherited")
            .Should().BeEmpty("the inherited line is inside the padded container: a margin of its own would reserve twice");

        // inline-end (the pencil), fine pointer: the pencil shows on hover only (R131 accepted the overlap with the preview), so only the
        // inherited line keeps clear, with its own margin; the container (hence the preview) reserves nothing
        rules.Where(r => r.Selector == ContainerWithPencil && r.Media == "" && r.Properties.Any(IsInlineReserve)).Should().BeEmpty();
        Px(One(rules, InheritedOfPencil).Declared("margin-inline-end")).Should().Be(pencilInset + pencilFine + Gap - cellPadding, "fine: 2 + 16 + 2 - 8 = 12");

        // inline-end, coarse pointer: the pencil is always visible, so the container reserves (the preview AND the inherited line end
        // before it), and the inherited line's own margin is reset: the effective reserve of both is the arithmetic, once
        var coarseEnd = pencilInset + pencilCoarse + Gap - cellPadding;
        var container = Px(One(rules, ContainerWithPencil, "(pointer: coarse)").Declared("padding-inline-end"));
        container.Should().Be(coarseEnd, "coarse: 2 + 20 + 2 - 8 = 16");
        (container + Px(Effective(rules, InheritedOfPencil, "margin-inline-end"))).Should().Be(coarseEnd, "the inherited line is inside the padded container: 16 + 16 would be a double reserve");
    }

    [Fact]
    public void TheContainerReserve_OnlyNarrowsTheLines_ItNeverChangesARowsHeight()
    {
        var rules = Rules(Annotations);

        // an inline padding / margin only: the preview still clamps at two lines and the inherited line is one nowrap line
        foreach (var selector in new[] { ContainerWithExpand, ContainerWithPencil })
            foreach (var media in selector == ContainerWithExpand ? new[] { "", "(pointer: coarse)" } : new[] { "(pointer: coarse)" })
            {
                var found = rules.Where(r => r.Selector == selector && r.Media == media).ToList();
                found.Should().NotBeEmpty($"the reserve rule of {selector} {media} exists (the pencil of a writer reserves on a coarse pointer only)");
                foreach (var rule in found)
                    rule.Properties.Should().OnlyContain(p => p == "padding-inline-start" || p == "padding-inline-end", $"{selector} {media}");
            }

        foreach (var rule in rules.Where(r => r.Selector == InheritedOfPencil || r.Selector == CompactInheritedOfPencil))
            rule.Properties.Should().OnlyContain(p => p == "margin-inline-end", rule.Selector);

        One(rules, ".cal-annot__text").Declared("-webkit-line-clamp").Should().Be("2");
    }

    [Fact]
    public void TheContainerReserve_AppliesOnlyWhileTheExpandControlIsShownAndAbsolute_AndOnlyToACell()
    {
        // :not([hidden]) (a hidden control covers nothing); not the header band (its expand is a flex item); not the month variant (its
        // expand is static, in flow). :has() is what lets the reserve follow the control: without it (Chrome < 105, Firefox < 121) the
        // rules are dropped as a whole and the layer looks as it did before UI-02-FX - nothing breaks.
        ContainerWithExpand.Should().Contain(":has(> .cal-annot__expand:not([hidden]))").And.Contain(":not(.cal-annot--header)").And.Contain(":not(.cal-annot--compact)");
        ContainerWithPencil.Should().Contain(":has(> .cal-annot__edit)").And.Contain(":not(.cal-annot--header)").And.Contain(":not(.cal-annot--compact)");
        Rules(Annotations).Where(r => r.Selector.Contains("cal-annot__expand", StringComparison.Ordinal) && r.Selector.Contains(":has(", StringComparison.Ordinal))
            .Where(r => r.Properties.Any(IsInlineReserve))
            .Select(r => r.Selector).Distinct().Should().BeEquivalentTo(new[] { ContainerWithExpand });
    }

    // ================================================================================================================================
    // AF-2: the month cell's always-visible touch pencil keeps clear of the inherited line
    // ================================================================================================================================

    [Fact]
    public void InTheMonthView_TheInheritedLineEndsBeforeThePencil_OnEitherPointer()
    {
        var rules = Rules(Annotations);
        var calendar = Rules(Calendar);

        // the month cell's padding is --space-1 (4 px), not the week cell's 8 px: the F2 arithmetic with ITS padding
        One(calendar, ".excel-calendar--compact .excel-calendar__cell").Declared("padding").Should().Be("var(--space-1)");
        var padding = SpaceToken("--space-1");
        padding.Should().Be(4);

        var inset = Px(One(rules, ".cal-annot__edit").Declared("inset-inline-end"));
        var fine = inset + Px(One(rules, ".cal-annot__edit").Declared("min-inline-size")) + Gap - padding;
        var coarse = inset + Px(One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("min-inline-size")) + Gap - padding;

        Px(One(rules, CompactInheritedOfPencil).Declared("margin-inline-end")).Should().Be(fine, "fine: 2 + 16 + 2 - 4 = 16");
        Px(One(rules, CompactInheritedOfPencil, "(pointer: coarse)").Declared("margin-inline-end")).Should().Be(coarse, "coarse: 2 + 20 + 2 - 4 = 20");

        // the month pencil is placed as the week one is (no compact override of its box), so the same inset and sizes apply
        rules.Where(r => r.Selector.Contains("cal-annot__edit", StringComparison.Ordinal) && r.Selector.Contains("compact", StringComparison.Ordinal)
                         && SubjectClass(r.Selector) == "cal-annot__edit" && !r.Selector.Contains("cal-annot--header", StringComparison.Ordinal))
            .Should().BeEmpty("a compact override of the pencil's box would change the arithmetic");
    }

    [Fact]
    public void InTheMonthView_ThePencilAndTheInheritedLineLeaveTheGap_AndTheDotStillFits()
    {
        var rules = Rules(Annotations);
        var calendar = Rules(Calendar);

        // geometry in the cell's padding box (inline coordinates from the inline-start edge): the column is 60 px, the cell's border 1 px per side
        One(calendar, ".excel-calendar--compact .excel-calendar__header-day").Declared("min-width").Should().Be("60px");
        var border = Px(Regex.Match(One(calendar, ".excel-calendar__cell").Declared("border")!, @"^(\d+px)").Groups[1].Value);
        var box = 60 - 2 * border;
        var padding = SpaceToken("--space-1");
        var content = box - 2 * padding;
        var inset = Px(One(rules, ".cal-annot__edit").Declared("inset-inline-end"));
        var dot = Px(One(rules, ".cal-annot__dot").Declared("inline-size")) + 2 + Px(One(rules, ".cal-annot__dot").Declared("margin-inline-end"));

        foreach (var media in new[] { "", "(pointer: coarse)" })
        {
            var size = Px(media.Length == 0 ? One(rules, ".cal-annot__edit").Declared("min-inline-size") : One(rules, ".cal-annot__edit", media).Declared("min-inline-size"));
            var margin = Px(One(rules, CompactInheritedOfPencil, media).Declared("margin-inline-end"));
            var pencilStart = box - inset - size;
            var lineEnd = padding + content - margin;

            (pencilStart - lineEnd).Should().BeGreaterThanOrEqualTo(Gap, $"the line ends at {lineEnd}, the pencil starts at {pencilStart} ({(media.Length == 0 ? "fine" : "coarse")})");
            (content - margin).Should().BeGreaterThanOrEqualTo(dot, "the dot of the inherited line still fits beside the reserve");
        }
    }
}
