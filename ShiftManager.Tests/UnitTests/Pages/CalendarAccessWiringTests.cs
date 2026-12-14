using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-05: how the touch and keyboard access module (<c>calendar-annotation-access.js</c>) is wired into the app. The script is
/// linked ONLY through the switch-guarded assets partial (with the switch off no page changes by a byte); every string it
/// reads exists in BOTH languages and in the switch-guarded block of <c>window.AppLocalizer</c> (and nowhere in it with the
/// switch off); it writes user text only as text; and its styles are one delimited block of
/// <c>calendar-annotations.css</c>, placed before the LEG-01 section. What the script DOES is proven by the Node tests
/// (<c>tests/js/annotation-access.test.js</c>, <c>touch-routing.test.js</c>, <c>keyboard-nav-router.test.js</c>).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarAccessWiringTests
{
    private const string Assets = "~/Pages/Shared/_CalendarModeAssets.cshtml";
    private const string Localization = "~/Pages/Shared/_LocalizationScript.cshtml";
    private const string ScriptName = "calendar-annotation-access.js";

    private readonly RazorPartialRenderer _renderer;

    public CalendarAccessWiringTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static AnnotationConfig Config() => new()
    {
        ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true, UserId = 7
    };

    private static string Script => CssTestHelpers.ReadRepoFile("wwwroot", "js", ScriptName);

    // ---- the script ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_TheScriptIsLinkedOnce_CacheBusted_AsTheLastOfThePartial()
    {
        var html = await _renderer.RenderAsync(Assets, Config());

        Regex.Matches(html, "<script src=\"/js/calendar-annotation-access\\.js\\?v=[^\"]+\"></script>").Should().HaveCount(1);
        html.IndexOf(ScriptName, StringComparison.Ordinal)
            .Should().BeGreaterThan(html.IndexOf("calendar-cell-notes.js", StringComparison.Ordinal),
                "it only calls the other modules (editor, notes, details), all looked up at call time");
    }

    [Fact]
    public async Task SwitchOff_TheAssetsPartialWritesNothing_SoNoPageGainsTheScript()
    {
        var html = await _renderer.RenderAsync<AnnotationConfig?>(Assets, null);

        html.Should().BeEmpty();
    }

    [Fact]
    public void OnlyTheAssetsPartial_LinksTheScript()
    {
        var root = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages");
        var linking = Directory.EnumerateFiles(root, "*.cshtml", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("src=\"~/js/" + ScriptName + "\"", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        linking.Should().Equal("_CalendarModeAssets.cshtml");
    }

    [Fact]
    public void TheScript_WritesTextOnlyAsText_AndUsesNoNativeDialog()
    {
        var js = Regex.Replace(Script, @"/\*.*?\*/", "", RegexOptions.Singleline);
        js = Regex.Replace(js, @"^\s*//.*$", "", RegexOptions.Multiline);

        foreach (var banned in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "alert(", "confirm(", "prompt(" })
            js.Should().NotContain(banned);
        js.Should().Contain("textContent");
        js.Should().NotContain("tabindex', '-1'", "every control this module adds is keyboard-reachable");
    }

    [Fact]
    public void TheScript_DoesNothingUnlessTheSwitchIsOn_AndLooksTheOtherModulesUpAtCallTime()
    {
        var js = Script;

        js.Should().Contain("document.documentElement.getAttribute('data-calendar-modes') !== 'on'");
        // Each module is read inside a function (at call time), never once at load: the script order may change.
        foreach (var global in new[] { "window.CalendarFreeTextEditor", "window.CalendarCellNotes", "window.CalendarAssignmentDetails", "window.CalendarAnnotations" })
            Regex.IsMatch(js, @"^\s{4}var \w+ = " + Regex.Escape(global), RegexOptions.Multiline)
                .Should().BeFalse($"{global} must not be captured at the top level of the module");
    }

    // ---- the consumers of the router and of this module ---------------------------------------------------------------

    [Fact]
    public void TheBottomSheet_AsksTheRouterOnlyWhileTheSwitchIsOn_AndCallsThisModuleAtCallTime()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-bottom-sheet.js");

        js.Should().Contain("getAttribute('data-calendar-modes') === 'on'");
        js.Should().Contain("routeFor(e, cell) !== 'sheet'");
        js.Should().Contain("window.CalendarAnnotationAccess");
        // FX-FINAL review minor 10 dropped the dead '.cal-annot-popover' (the popover is appended to the body, outside every cell); the four
        // controls inside a cell stay guarded (BottomSheetAnnotationGuardTests pins the list and the popover's place).
        js.Should().Contain("'.cal-notes-marker, .cal-annot__expand, .cal-annot__edit, .cal-ctx-ind'",
            "UI-02-FX2 AF-3: a tap on an annotation control never opens the sheet - unchanged");
    }

    [Fact]
    public void TheKeyboardNavigation_AsksTheRouterForEnter_OnlyWhileTheSwitchIsOn()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-keyboard-nav.js");

        js.Should().Contain("getAttribute('data-calendar-modes') === 'on'");
        js.Should().Contain("routeFor(e, cell)");
        js.Should().Contain("sessionStorage.removeItem(FOCUS_HINT_KEY)");
    }

    [Fact]
    public void TheRouter_KnowsATouchWithoutPointerEvents()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-modes.js");

        js.Should().Contain("typeof window.PointerEvent !== 'function'");
        js.Should().Contain("'touchstart'");
    }

    [Fact]
    public void TheFreeTextEditor_NamesItsTextBox_WithTheRowAndTheDate()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-freetext-editor.js");

        // 05 §15: the textarea's name is "Free text - {row}, {date}"; so far only the dialog around it carried the place.
        Regex.IsMatch(js, @"overlay\.setAttribute\('aria-label', label\);\s*textarea\.setAttribute\('aria-label', label\);")
            .Should().BeTrue("the dialog and its text box carry the same name, set together when the editor opens");
    }

    // ---- strings -----------------------------------------------------------------------------------------------------

    private static readonly Regex KeyRead = new(@"L\.(?<key>CalAccess_[A-Za-z0-9]+)\b", RegexOptions.Compiled);

    private static string[] ScriptKeys() =>
        KeyRead.Matches(Script).Select(m => m.Groups["key"].Value).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToArray();

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file))
            .Root!.Elements("data")
            .GroupBy(d => (string)d.Attribute("name")!)
            .ToDictionary(g => g.Key, g => (string)g.Last().Element("value")!);

    [Fact]
    public void TheScript_ReadsTheSixKeysItIsKnownToNeed()
    {
        ScriptKeys().Should().Equal("CalAccess_ChipHint", "CalAccess_Details", "CalAccess_EditFreeText", "CalAccess_Notes",
            "CalAccess_NotesCount", "CalAccess_SheetTitle");
    }

    [Fact]
    public void EveryKey_ExistsOnceInBothResxFiles_WithAHebrewTextThatIsNotTheEnglishOne()
    {
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var names = XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file)).Root!.Elements("data")
                .Select(d => (string)d.Attribute("name")!).ToList();
            names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).Should().BeEmpty($"{file} has no duplicate key");
            names.Count(n => n.StartsWith("CalAccess_", StringComparison.Ordinal)).Should().Be(ScriptKeys().Length, $"{file}: no unused key");
        }

        var en = Resx("SharedResources.resx");
        var he = Resx("SharedResources.he-IL.resx");
        foreach (var key in ScriptKeys())
        {
            en.Should().ContainKey(key);
            he.Should().ContainKey(key);
            en[key].Should().NotBeNullOrWhiteSpace(key);
            Regex.IsMatch(he[key], "[֐-׿]").Should().BeTrue($"{key}: the Hebrew text is Hebrew");
            he[key].Should().NotBe(en[key], key);
            Regex.Matches(he[key], @"\{\d\}").Select(m => m.Value).Should().Equal(Regex.Matches(en[key], @"\{\d\}").Select(m => m.Value),
                $"{key}: the same placeholders in both languages");
        }
    }

    [Fact]
    public void TheEnglishFallbacksInTheScript_AreTheResxEnglishTexts()
    {
        var en = Resx("SharedResources.resx");
        var fallbacks = Regex.Matches(Script, @"L\.(?<key>CalAccess_[A-Za-z0-9]+) \|\| '(?<text>(?:[^'\\]|\\.)*)'");

        fallbacks.Should().HaveCount(ScriptKeys().Length, "every key is read once, with a fallback");
        foreach (Match m in fallbacks)
            en[m.Groups["key"].Value].Should().Be(m.Groups["text"].Value.Replace("\\'", "'", StringComparison.Ordinal),
                $"{m.Groups["key"].Value}: the in-script fallback and the resx say the same thing");
    }

    [Fact]
    public void TheAllowlist_HasEveryScriptKey_InsideTheSwitchGuardedBlock_AndNowhereElse()
    {
        var text = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_LocalizationScript.cshtml");
        var guardAt = text.IndexOf("@if (await AnnotationFeature.IsEnabledAsync())", StringComparison.Ordinal);
        guardAt.Should().BeGreaterThan(0);
        var blockEnd = text.IndexOf("</text>", guardAt, StringComparison.Ordinal);
        var inside = text[guardAt..blockEnd];
        var outside = text[..guardAt] + text[blockEnd..];

        foreach (var key in ScriptKeys())
        {
            Regex.IsMatch(inside, "\"" + key + "\": @Html\\.Raw\\(System\\.Text\\.Json\\.JsonSerializer\\.Serialize\\(Localizer\\[\"" + key + "\"\\]\\.Value\\)\\),")
                .Should().BeTrue($"{key} is in the guarded block, shaped like every entry");
            outside.Should().NotContain("\"" + key + "\"", "the keys exist only while the switch is on");
        }
    }

    [Theory]
    [InlineData("en-US", "Text and notes", "Details: {0}")]
    [InlineData("he-IL", "טקסט והערות", "פרטים: {0}")]
    public async Task SwitchOn_TheKeysAreThere_LocalizedForTheViewer(string culture, string title, string details)
    {
        var html = await RenderLocalizationAsync(switchOn: true, CultureInfo.GetCultureInfo(culture));

        foreach (var key in ScriptKeys())
            html.Should().MatchRegex("\"" + key + "\": \"[^\"]+\"", "key '{0}' must be in window.AppLocalizer", key);
        html.Should().Contain("\"CalAccess_SheetTitle\": " + JsonSerializer.Serialize(title))
            .And.Contain("\"CalAccess_Details\": " + JsonSerializer.Serialize(details));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task SwitchOff_NoKeyOfThisModuleIsPresent(string culture)
    {
        var html = await RenderLocalizationAsync(switchOn: false, CultureInfo.GetCultureInfo(culture));

        html.Should().NotContain("CalAccess_");
    }

    // ---- styles --------------------------------------------------------------------------------------------------------

    private const string BlockBegin = "UI-05: touch and keyboard access (calendar-annotation-access.js) - BEGIN";
    private const string BlockEnd = "/* UI-05 - END */";

    private static string Css => CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");

    private static string Block
    {
        get
        {
            var css = Css;
            var from = css.IndexOf(BlockBegin, StringComparison.Ordinal);
            var to = css.IndexOf(BlockEnd, StringComparison.Ordinal);
            from.Should().BeGreaterThan(-1, "the UI-05 block has its own header");
            to.Should().BeGreaterThan(from, "the UI-05 block is closed by its END marker");
            var body = css[css.IndexOf("*/", from, StringComparison.Ordinal)..to];
            return Regex.Replace(body, @"/\*.*?\*/", "", RegexOptions.Singleline);
        }
    }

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

    private static string Declaration(string body, string property)
    {
        var matches = Regex.Matches(body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
        matches.Count.Should().BeGreaterThan(0, $"'{property}' must be declared");
        return matches[^1].Groups["v"].Value.Trim();
    }

    [Fact]
    public void TheBlock_IsOne_AndSitsAfterTheCellNotesBlock_BeforeTheLegacySections()
    {
        var css = Css;

        Regex.Matches(css, Regex.Escape(BlockBegin)).Should().HaveCount(1);
        Regex.Matches(css, Regex.Escape(BlockEnd)).Should().HaveCount(1);
        var begin = css.IndexOf(BlockBegin, StringComparison.Ordinal);
        begin.Should().BeGreaterThan(css.IndexOf("UI-04: the Cell Notes panel", StringComparison.Ordinal));
        css.IndexOf(BlockEnd, StringComparison.Ordinal).Should().BeLessThan(css.IndexOf("LEG-01: legacy day notes", StringComparison.Ordinal),
            "the controller merges the parallel branches keep-both: new blocks go before the LEG-01 section");
        css.Count(c => c == '{').Should().Be(css.Count(c => c == '}'), "the stylesheet stays balanced");
    }

    [Fact]
    public void TheBlock_NeedsNoImportant_NoPhysicalSide_NoLiteralColour_AndNoLayerOfItsOwn()
    {
        var block = Block;

        block.Should().NotContain("!important");
        Regex.IsMatch(block, @"(?<![\w-])(left|right)\s*:").Should().BeFalse("RTL-first: logical properties only");
        Regex.IsMatch(block, @"(?<![\w-])(margin|padding|border)-(left|right)").Should().BeFalse();
        Regex.IsMatch(block, @"text-align\s*:\s*(left|right)").Should().BeFalse();
        Regex.IsMatch(block, @"#[0-9A-Fa-f]{3,8}\b|rgba?\(").Should().BeFalse("colours come from the theme tokens (light and dark)");
        block.Should().NotContain("z-index", "the entries live inside the bottom sheet; the chips stay in the grid's own layer");
    }

    [Fact]
    public void ASheetEntry_IsATouchTarget_WithItsOwnTextColourOnItsOwnSurface()
    {
        var entry = Rule(Block, ".cal-access-sheet__btn");

        Declaration(entry, "min-block-size").Should().Be("44px", "the sheet is the touch surface: 44 px targets, as its other controls");
        Declaration(entry, "inline-size").Should().Be("100%");
        Declaration(entry, "background").Should().Be("var(--surface)");
        Declaration(entry, "color").Should().Be("var(--text)", "a coloured background always states its text colour (the contrast rule)");
        Declaration(entry, "text-align").Should().Be("start");
        Declaration(Rule(Block, ".cal-access-sheet__btn:focus-visible"), "outline").Should().StartWith("2px solid");
    }

    [Fact]
    public void AChipThatIsATabStop_ShowsItsFocus_AndTheHintIsHiddenFromSightOnly()
    {
        var block = Block;

        // The ring of a chip that is a tab stop is the app's own rule for every tab stop; the script gives the chip tabindex="0", which that
        // rule matches. This block declares nothing on a chip: UI-02-FX2 AF-4 (LegacyNoteDetailsStylesTests) forbids any border or outline
        // on a chip in the annotation stylesheet, and a rule keyed on the marker attribute would be one.
        var components = Regex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "components.css"), @"/\*.*?\*/", "", RegexOptions.Singleline);
        var ring = Regex.Match(components, @"\[tabindex\]:not\(\[tabindex=""-1""\]\):focus-visible\s*\{(?<body>[^}]*)\}");
        ring.Success.Should().BeTrue("the app's focus ring for tab stops is what shows a focused chip");
        ring.Groups["body"].Value.Should().MatchRegex(@"outline:\s*2px solid");
        Script.Should().Contain("setAttribute('tabindex', '0')");
        block.Should().NotContain("excel-calendar__assignment").And.NotContain("data-cal-access-stop");

        var hint = Rule(block, ".cal-access-hint");
        Declaration(hint, "position").Should().Be("absolute");
        Declaration(hint, "clip-path").Should().Be("inset(50%)");
        hint.Should().NotContain("display", "display:none would take the description away from a screen reader too");
    }

    [Fact]
    public void EveryClassTheScriptEmits_HasARuleInTheBlock()
    {
        var classes = Regex.Matches(Script, @"(?<![\w-])cal-access-[a-z0-9]+(?:__[a-z0-9]+)?(?![\w-])")
            .Select(m => m.Value).Where(c => c != "cal-access-stop" && c != "cal-access-index").Distinct().ToList();

        classes.Should().Contain(new[] { "cal-access-sheet", "cal-access-sheet__title", "cal-access-sheet__list", "cal-access-sheet__btn", "cal-access-hint" });
        var block = Block;
        foreach (var name in classes)
            Regex.IsMatch(block, @"\." + Regex.Escape(name) + @"(?![\w-])").Should().BeTrue($".{name} is styled in the UI-05 block");
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private async Task<string> RenderLocalizationAsync(bool switchOn, CultureInfo culture)
    {
        await SetSwitchAsync(switchOn);
        try
        {
            return await _renderer.RenderAsync<object?>(Localization, null, culture);
        }
        finally
        {
            if (switchOn)
                await SetSwitchAsync(false);
        }
    }

    private async Task SetSwitchAsync(bool on)
    {
        using var scope = _renderer.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IFeatureFlagService>()
            .SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, on);
    }
}
