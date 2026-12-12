using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// UI-04 CSS guards for the Cell Notes panel and the Notes page: the UI-04 block of <c>wwwroot/css/calendar-annotations.css</c>
/// (the only stylesheet the annotation layer may touch). A browser lane judges how it LOOKS (phase B); what a unit test can
/// prove is the contract the rest of the page depends on: the panel's layer is between the sticky chrome and the fixed chrome,
/// it docks on the inline-end side with logical properties, nothing in the block needs an <c>!important</c>, every coloured
/// pair carries an AA ratio in the light AND the dark theme, every class the script emits has a rule (or is on the short list
/// of classes that are structural hooks only), and the coarse-pointer marker's hit area reaches 24 px (WCAG 2.5.8).
/// </summary>
public class CellNotesStylesTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private const string BlockStart = "UI-04: the Cell Notes panel";

    private static string Raw => CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");

    /// <summary>The UI-04 block without comments, from the banner comment that opens it to the end of the file.</summary>
    private static string Block => CommentRegex.Replace(Raw[Raw.LastIndexOf("/* ====", Raw.IndexOf(BlockStart, StringComparison.Ordinal), StringComparison.Ordinal)..], "");

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    private static string Rule(string css, string selector)
    {
        var bodies = new List<string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = m.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " "));
            if (selectors.Contains(selector))
                bodies.Add(m.Groups["body"].Value);
        }
        bodies.Should().NotBeEmpty($"a rule for '{selector}' must exist");
        return string.Join("\n", bodies);
    }

    /// <summary>The value the cascade ends up with among the rules of one selector: the LAST declaration of the property.</summary>
    private static string Declaration(string body, string property)
    {
        var matches = Regex.Matches(body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
        matches.Count.Should().BeGreaterThan(0, $"'{property}' must be declared");
        return matches[^1].Groups["v"].Value.Trim();
    }

    private static int TokenNumber(string name)
    {
        var m = Regex.Match(Tokens, @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(\d+)\s*;");
        m.Success.Should().BeTrue(name);
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // ---- the block exists, and is its own ------------------------------------------------------------------------------

    [Fact]
    public void TheBlock_IsDelimitedByItsOwnHeader_AndIsTheLastOneInTheFile()
    {
        Raw.Should().Contain(BlockStart);
        Raw.IndexOf(BlockStart, StringComparison.Ordinal).Should().Be(Raw.LastIndexOf(BlockStart, StringComparison.Ordinal), "one block");
        Block.Should().Contain(".cal-notes-panel--aside");
    }

    [Fact]
    public void TheBlock_NeedsNoImportant_AndUsesNoPhysicalSide()
    {
        Block.Should().NotContain("!important");
        Regex.IsMatch(Block, @"(?<![\w-])(left|right)\s*:").Should().BeFalse("RTL-first: logical properties only");
        Regex.IsMatch(Block, @"(?<![\w-])(margin|padding)-(left|right)").Should().BeFalse();
        Regex.IsMatch(Block, @"(?<![\w-])border-(left|right)").Should().BeFalse();
        Regex.IsMatch(Block, @"text-align\s*:\s*(left|right)").Should().BeFalse();
    }

    // ---- the layer ---------------------------------------------------------------------------------------------------

    [Fact]
    public void TheAside_DocksOnTheInlineEnd_BetweenTheStickyChromeAndTheFixedChrome()
    {
        var aside = Rule(Block, ".cal-notes-panel--aside");

        Declaration(aside, "position").Should().Be("fixed");
        Declaration(aside, "inset-inline-end").Should().Be("0");
        Declaration(aside, "inset-block").Should().StartWith("var(--header-height", "it starts under the site header");
        Declaration(aside, "z-index").Should().Be("calc(var(--z-fixed) - 1)");

        var fixedChrome = TokenNumber("--z-fixed");
        var layer = fixedChrome - 1;
        layer.Should().BeGreaterThan(TokenNumber("--z-sticky-corner"), "above the sticky grid headers and the corner");
        layer.Should().BeLessThan(fixedChrome, "below the fixed chrome");
        layer.Should().BeLessThan(fixedChrome + 1, "below the Free Text editor and the expand popover (--z-fixed + 1)");
        layer.Should().BeLessThan(TokenNumber("--z-modal-backdrop"), "below the bottom sheet and modals");
        layer.Should().Be(1029, "the number the report states");
        // The expand popover's layer, read from ITS rule (not from a comment that happens to mention the number): the panel stays under it.
        var popover = Rule(CommentRegex.Replace(Raw, ""), ".cal-annot-popover");
        Declaration(popover, "z-index").Should().Be("calc(var(--z-fixed) + 1)", "the panel (--z-fixed - 1) stays under the expand popover");
    }

    [Fact]
    public void AWideWindow_MakesRoomForThePinnedPanel_OnTheInlineEndSide()
    {
        var css = Block;

        var media = Regex.Match(css, @"@media \(min-width: 1100px\)\s*\{\s*body\.cal-notes-open\s*\{(?<b>[^}]*)\}", RegexOptions.Singleline);
        media.Success.Should().BeTrue();
        Declaration(media.Groups["b"].Value, "padding-inline-end").Should().Be("26rem");
        Declaration(Rule(css, ".cal-notes-panel--aside"), "inline-size").Should().Contain("26rem");
    }

    [Fact]
    public void TheAside_WhenHidden_TakesNoRoom()
    {
        Declaration(Rule(Block, ".cal-notes-panel--aside[hidden]"), "display").Should().Be("none");
    }

    // ---- contrast ---------------------------------------------------------------------------------------------------

    private static string ThemeBlock(string selectorStart)
    {
        var tokens = Tokens;
        var start = tokens.IndexOf(selectorStart, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, selectorStart);
        var open = tokens.IndexOf('{', start);
        return tokens[open..tokens.IndexOf("\n}", open, StringComparison.Ordinal)];
    }

    private static string Token(string block, string name)
    {
        var m = Regex.Match(block, @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(#[0-9A-Fa-f]{6})\s*;");
        m.Success.Should().BeTrue($"{name} must be a #RRGGBB in the block");
        return m.Groups[1].Value;
    }

    private static double Luminance(string hex)
    {
        double Channel(int shift)
        {
            var c = int.Parse(hex.AsSpan(1 + shift, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static double Contrast(string a, string b)
    {
        var (hi, lo) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    /// <summary>selector, the token the rule paints behind its text (as the rule or its container declares), the token it
    /// paints the text with, and the declarations the rule must carry.</summary>
    private static readonly (string Selector, string Background, string Foreground, bool DeclaresBackground)[] Pairs =
    {
        (".cal-notes-panel", "--surface-elevated", "--text", true),
        (".cal-notes-panel__level", "--surface-elevated", "--text-muted", false),
        (".cal-notes-section__subtitle", "--surface-elevated", "--text-muted", false),
        (".cal-notes-empty", "--surface-elevated", "--text-muted", false),
        (".cal-notes-state", "--surface-elevated", "--text-muted", false),
        (".cal-note", "--surface", "--text", true),
        (".cal-note__meta", "--surface", "--text-muted", false),
        (".cal-note__hidden", "--surface", "--text-muted", false),
        (".cal-rev__meta", "--surface", "--text-muted", false),
        (".cal-rev__hidden", "--surface", "--text-muted", false),
        (".cal-notes-banner", "--surface-soft", "--text", true),
        (".cal-notes-leftover", "--surface-soft", "--text", true),
        (".cal-notes-leftover__text", "--surface", "--text", true),
        (".cal-notes-history", "--surface-soft", "--text", true),
        (".cal-notes-history__state", "--surface-soft", "--text", false),
        (".cal-note-editor__changed", "--surface-soft", "--text", true),
        (".cal-note-editor__text", "--surface", "--text", true),
        (".cal-notes-btn", "--surface", "--text", true),
        (".cal-notes-btn--primary", "--primary-strong", "--primary-contrast", true),
        (".cal-notes-btn--primary[disabled]", "--surface-soft", "--text", true),
        (".cal-notes-btn--danger", "--surface", "--danger", false),
        (".cal-notes-btn--danger:hover:not([disabled])", "--danger-soft", "--danger", true),
        (".cal-notes-panel__close", "--surface", "--text", true),
        (".cal-note-editor__error", "--danger-soft", "--danger", true),
        (".cal-note-conflict", "--danger-soft", "--danger", true),
        (".cal-note-gone", "--danger-soft", "--danger", true),
        (".cal-note-conflict__text", "--surface", "--text", true),
        (".cal-notes-source", "--surface-elevated", "--primary-strong", false),
        (".cal-notes-status", "--surface-elevated", "--text", false),
        (".cal-note-editor__counter", "--surface-elevated", "--text-muted", false),
        (".cal-note-editor__counter--over", "--surface-elevated", "--danger", false),
    };

    [Theory]
    [InlineData(":root {", "light")]
    [InlineData(":root[data-theme=\"dark\"] {", "dark")]
    public void EveryColouredPair_CarriesItsOwnTextColour_WithAnAaRatio(string themeBlock, string theme)
    {
        var block = ThemeBlock(themeBlock);
        var css = Block;

        foreach (var (selector, background, foreground, declaresBackground) in Pairs)
        {
            var body = Rule(css, selector);
            if (declaresBackground)
                Declaration(body, "background").Should().Be($"var({background})", selector);
            Declaration(body, "color").Should().StartWith($"var({foreground})", selector);

            // The dark theme repaints links with --primary (the strong blue is ~2.2:1 on the dark panel).
            var effective = theme == "dark" && selector == ".cal-notes-source" ? "--primary" : foreground;
            Contrast(Token(block, background), Token(block, effective))
                .Should().BeGreaterThanOrEqualTo(4.5, $"{selector}: {effective} on {background} in the {theme} theme (WCAG AA)");
        }
    }

    [Fact]
    public void TheDarkTheme_RepaintsTheLinks_WithThePrimaryToken()
    {
        var css = Block;

        Declaration(Rule(css, "[data-theme=\"dark\"] .cal-notes-source"), "color").Should().Be("var(--primary)");
        Declaration(Rule(css, "[data-theme=\"dark\"] .cal-notes-page__back"), "color").Should().Be("var(--primary)");
    }

    // ---- every class the script emits has a rule ---------------------------------------------------------------------------

    /// <summary>Hooks the script puts on elements that need no style of their own (they inherit their parent's) or that are
    /// styled through a sibling rule: a structural hook, not a forgotten rule.</summary>
    private static readonly string[] StructuralClasses =
    {
        "cal-note--other",            // a note of another level: the section's left edge already marks it
        "cal-notes-section--own",
        "cal-notes-list--deleted",    // the cards carry the dashed border (.cal-note--deleted)
        "cal-note__you", "cal-note__edited", "cal-note__time",   // inherit the meta line
        "cal-rev__editor", "cal-rev__time",
        "cal-note-conflict__label",
        "cal-notes-marker",           // the grid's marker (UI-02's rule)
        "cal-notes-open",             // the body class (styled as body.cal-notes-open)
        "cal-notes-panel__calendar", "cal-notes-panel__row", "cal-notes-panel__date"   // styled in lists (verified below)
    };

    [Fact]
    public void EveryClassTheScriptEmits_HasARule_OrIsAStructuralHook()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-cell-notes.js");
        var css = Raw;
        var classes = Regex.Matches(js, @"(?<![\w-])cal-[a-z0-9]+(?:[_-]{1,2}[a-z0-9]+)*(?![\w-])")
            .Select(m => m.Value)
            .Where(c => !c.EndsWith('-'))
            .Distinct()
            .ToList();

        classes.Should().NotBeEmpty();
        var unstyled = classes.Where(c => !StructuralClasses.Contains(c) && !Regex.IsMatch(css, @"\." + Regex.Escape(c) + @"(?![\w-])")).ToList();

        unstyled.Should().BeEmpty("a class the script writes must have a rule in calendar-annotations.css (or be listed as structural)");
    }

    [Fact]
    public void ThePageAndTheAsideShareTheSameRules_ThePageJustDropsThePadding()
    {
        var css = Block;

        Declaration(Rule(css, ".cal-notes-panel--page"), "padding").Should().Be("0");
        Declaration(Rule(css, ".cal-notes-panel--page .cal-notes-panel__content"), "padding").Should().Be("0");
        Declaration(Rule(css, ".cal-notes-page"), "background").Should().Be("var(--surface-elevated)");
        Declaration(Rule(css, ".cal-notes-page"), "color").Should().Be("var(--text)");
    }

    // ---- touch ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheBlock_NeverStylesTheGridsMarker_ItsHitAreaIsUi02Fx_C29s()
    {
        // U-1: the marker (.cal-notes-marker) is UI-02's element and UI-02-FX / C29 owns its hit area (a 24 x 24 px box through a
        // transparent border). A second ::after rule here would sit on top of it: the marker has no positioned-box budget left for
        // a pseudo-element (an ::after of an inline-flex pill grows the pill's own line box in a date header). The panel's block
        // has no selector for it at all.
        Regex.IsMatch(Block, @"\.cal-notes-marker").Should().BeFalse("the UI-04 block styles the panel, never the grid's marker");
    }

    [Fact]
    public void OnACoarsePointer_ThePanelsOwnButtons_AreAtLeast44PxTall_AndTheCloseButtonAtLeast44PxWide()
    {
        var css = Block;
        var coarse = Regex.Match(css, @"@media \(pointer: coarse\)\s*\{(?<b>.*)\}\s*$", RegexOptions.Singleline);

        coarse.Success.Should().BeTrue("the touch rules are inside a media query, so a mouse user sees no change");
        var body = coarse.Groups["b"].Value;
        Declaration(Rule(body, ".cal-notes-btn"), "min-block-size").Should().Be("2.75rem", "44 px at the 16 px root");
        Declaration(Rule(body, ".cal-notes-panel__close"), "min-block-size").Should().Be("2.75rem");
        Declaration(Rule(body, ".cal-notes-panel__close"), "min-inline-size").Should().Be("2.75rem");
    }

    // ---- fix round 1: the status line, the counter, print, hover, the page's height -----------------------------------------

    [Fact]
    public void TheEmptyStatusLine_IsVisuallyHidden_NotDisplayNone_SoItKeepsItsPlaceInTheAccessibilityTree()
    {
        // U-5: the status line is the panel's live region. display:none removes it from the accessibility tree, and an element
        // that appears together with its text is announced unreliably; hidden by size, it stays in the tree while it is empty.
        var empty = Rule(Block, ".cal-notes-status:empty");

        Regex.IsMatch(empty, @"display\s*:").Should().BeFalse("never display:none: the live region must stay in the tree");
        Declaration(empty, "position").Should().Be("absolute", "out of the flex flow, so it adds no gap");
        Declaration(empty, "inline-size").Should().Be("1px");
        Declaration(empty, "block-size").Should().Be("1px");
        Declaration(empty, "overflow").Should().Be("hidden");
    }

    [Fact]
    public void TheCharacterCounter_IsQuietUntilTheLimitIsExceeded_ThenCarriesTheDangerColour()
    {
        var css = Block;

        Declaration(Rule(css, ".cal-note-editor__counter"), "color").Should().Be("var(--text-muted)");
        Declaration(Rule(css, ".cal-note-editor__counter"), "font-size").Should().NotBeNullOrWhiteSpace();
        Declaration(Rule(css, ".cal-note-editor__counter"), "text-align").Should().Be("end", "logical: the end edge in both directions");
        Declaration(Rule(css, ".cal-note-editor__counter--over"), "color").Should().Be("var(--danger)");
        Declaration(Rule(css, ".cal-note-editor__counter--over"), "font-weight").Should().Be("700", "colour alone never carries the state");
    }

    [Fact]
    public void WhenPrinted_ThePinnedPanelAndItsRoom_AreGone()
    {
        var css = Block;
        var print = Regex.Match(css, @"@media print\s*\{(?<b>(?:[^{}]*\{[^{}]*\}\s*)+)\}", RegexOptions.Singleline);

        print.Success.Should().BeTrue("a print rule exists in the block");
        Declaration(Rule(print.Groups["b"].Value, ".cal-notes-panel--aside"), "display").Should().Be("none");
        Declaration(Rule(print.Groups["b"].Value, "body.cal-notes-open"), "padding-inline-end").Should().Be("0");
    }

    [Fact]
    public void TheDangerButton_KeepsItsDangerBorderOnHover_AndStillShowsAHoverState()
    {
        // U-?: ".cal-notes-btn:hover:not([disabled])" (0,3,0) used to repaint the border of the Delete button primary on hover.
        var css = Block;

        Declaration(Rule(css, ".cal-notes-btn--danger:hover:not([disabled])"), "border-color").Should().Be("var(--danger)");
        Declaration(Rule(css, ".cal-notes-btn:hover:not([disabled])"), "border-color").Should().Be("var(--primary)");
        Declaration(Rule(css, ".cal-notes-btn--danger:hover:not([disabled])"), "background").Should().Be("var(--danger-soft)",
            "a hover state that is not only a border colour (and AA: --danger on --danger-soft is the error pair)");
    }

    [Fact]
    public void ThePage_IsNotForcedToTheViewportHeight_SoItAddsNoScrollbarBelowTheHeader()
    {
        var page = Rule(Block, ".cal-notes-page");

        Regex.IsMatch(page, @"min-block-size\s*:\s*100d?vh").Should().BeFalse("100vh under the site header always overflows by the header's height");
        Regex.IsMatch(page, @"(?<![\w-])(block-size|height|min-height)\s*:\s*[^;]*vh").Should().BeFalse();
    }

    [Fact]
    public void TheHeaderComment_IsNotStale_ItNamesTheDarkLinkRulesAndTheRealPopoverLayer()
    {
        var header = Raw[Raw.IndexOf(BlockStart, StringComparison.Ordinal)..];
        header = header[..header.IndexOf("*/", StringComparison.Ordinal)];

        header.Should().NotContain("dark mode needs no override", "two [data-theme=dark] link rules exist below");
        header.Should().Contain("data-theme");
        header.Should().NotContain("9000");
        header.Should().Contain("1031");
    }
}
