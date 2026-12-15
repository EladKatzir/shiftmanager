using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Models.Annotations;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-03b: how the Free Text editor (<c>wwwroot/js/calendar-freetext-editor.js</c>) and its draft store
/// (<c>wwwroot/js/calendar-annotation-drafts.js</c>) reach the pages, the strings they show and the static rules their
/// sources keep.
/// <list type="bullet">
/// <item>The editor is linked by <c>_CalendarModeAssets.cshtml</c> right after the mode router (05 §9 script order); the
/// partial still writes nothing for a null model (switch off).</item>
/// <item>Every string exists in both languages and reaches the client only while the switch is on.</item>
/// <item>Z-order table (05 §9): the overlay, the tray and the expand popover sit on <c>calc(var(--z-fixed) + 1)</c> —
/// above the page chrome, below every dialog; never a literal.</item>
/// </list>
/// The behaviour is unit-tested in Node (<c>node --test tests/js/</c>: freetext-pure, freetext-editor).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class FreeTextEditorWiringTests
{
    private const string Assets = "~/Pages/Shared/_CalendarModeAssets.cshtml";
    private const string LocalizationScript = "~/Pages/Shared/_LocalizationScript.cshtml";

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private readonly RazorPartialRenderer _renderer;

    public FreeTextEditorWiringTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static string EditorJs => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-freetext-editor.js");
    private static string DraftsJs => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-drafts.js");
    private static string Css => CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");

    private static string WithoutComments(string js) =>
        Regex.Replace(js, @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);

    /// <summary>Every AppLocalizer key the editor script reads: t('Key', ...) and the [key, fallback] tables.</summary>
    private static IReadOnlyList<string> KeysUsedByTheEditor() =>
        Regex.Matches(EditorJs, @"'(FreeText_[A-Za-z_]+)'").Select(m => m.Groups[1].Value).Distinct().OrderBy(k => k).ToList();

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file))
            .Root!.Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);

    // ---- script inclusion ----------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOff_TheAssetsPartialStillWritesNothing()
    {
        (await _renderer.RenderAsync<AnnotationConfig?>(Assets, null)).Should().BeEmpty();
    }

    [Fact]
    public async Task SwitchOn_TheEditorIsLinkedOnce_CacheBusted_AfterTheProtocolAndTheRouter()
    {
        var html = await _renderer.RenderAsync(Assets, new AnnotationConfig
        {
            ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", TabId = null, Enabled = true, UserId = 51,
            QuickEntryAvailable = true, CanAssign = true, LegacyChoreNoteMode = false, DraftSessionId = null
        });

        var scripts = Regex.Matches(html, "<script src=\"/js/([a-z-]+)\\.js\\?v=[^\"]+\"></script>")
            .Select(m => m.Groups[1].Value).ToList();
        scripts.Should().ContainSingle(s => s == "calendar-freetext-editor");
        scripts.IndexOf("calendar-freetext-editor").Should().BeGreaterThan(scripts.IndexOf("calendar-annotations"),
            "the editor is built on the protocol's readCell / openings");
        scripts.IndexOf("calendar-freetext-editor").Should().BeGreaterThan(scripts.IndexOf("calendar-modes"),
            "it registers its activation with the router");
    }

    // ---- strings -------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryStringOfTheEditor_ExistsInBothLanguages_AndIsTranslated()
    {
        var keys = KeysUsedByTheEditor();
        keys.Count.Should().BeGreaterThan(40);
        var english = Resx("SharedResources.resx");
        var hebrew = Resx("SharedResources.he-IL.resx");

        foreach (var key in keys)
        {
            english.Should().ContainKey(key);
            hebrew.Should().ContainKey(key);
            english[key].Should().NotBeNullOrWhiteSpace();
            Regex.IsMatch(hebrew[key], "[֐-׿]").Should().BeTrue("{0} must be Hebrew in he-IL", key);
            Regex.Matches(hebrew[key], @"\{\d\}").Select(m => m.Value).Should()
                .BeEquivalentTo(Regex.Matches(english[key], @"\{\d\}").Select(m => m.Value), "{0}: the same placeholders", key);
        }
    }

    [Fact]
    public void TheEnglishFallbacksInTheScript_AreTheEnglishResources()
    {
        var english = Resx("SharedResources.resx");
        var pairs = Regex.Matches(EditorJs, @"'(FreeText_[A-Za-z_]+)',\s*'((?:[^'\\]|\\.)*)'");
        pairs.Count.Should().BeGreaterThan(40);

        foreach (Match pair in pairs)
        {
            english[pair.Groups[1].Value].Should().Be(pair.Groups[2].Value.Replace("\\'", "'"),
                "the fallback of {0} is shown only when the allowlist is missing: it must not say something else", pair.Groups[1].Value);
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task WithTheSwitchOff_NoEditorStringReachesTheClient(string culture)
    {
        var html = await RenderLocalizationAsync(switchOn: false, CultureInfo.GetCultureInfo(culture));

        html.Should().NotContain("FreeText_").And.NotContain("UI-03b");
    }

    [Fact]
    public async Task WithTheSwitchOn_EveryEditorStringReachesTheClient_Once_InTheRequestLanguage()
    {
        var english = await RenderLocalizationAsync(switchOn: true, English);
        var hebrew = await RenderLocalizationAsync(switchOn: true, Hebrew);

        foreach (var key in KeysUsedByTheEditor())
        {
            Regex.Matches(english, "\"" + key + "\":").Should().HaveCount(1, key);
            Regex.Matches(hebrew, "\"" + key + "\":").Should().HaveCount(1, key);
        }
        english.Should().Contain("\"FreeText_KeepMine\": \"Keep mine\"");
        hebrew.Should().NotContain("\"FreeText_KeepMine\": \"Keep mine\"");
        foreach (var shared in new[] { "Save", "Cancel", "Close" })
            Regex.IsMatch(english, "\"" + shared + "\":").Should().BeTrue("the editor reuses the existing {0} string", shared);
    }

    // ---- the scripts (static rules; behaviour is covered by the Node tests) --------------------------------------

    [Fact]
    public void TheScripts_UseNoNativeDialog_BuildNoMarkup_AndKeepNoGlobalCounter()
    {
        foreach (var js in new[] { WithoutComments(EditorJs), WithoutComments(DraftsJs) })
        {
            Regex.IsMatch(js, @"(?<![.\w])(alert|confirm|prompt)\s*\(").Should().BeFalse("no native dialog: FeedbackModal / Toast only");
            js.Should().NotContain("innerHTML").And.NotContain("insertAdjacentHTML").And.NotContain("outerHTML")
                .And.NotContain("document.write").And.NotContain("eval(", "user text reaches the DOM through textContent / value only");
            js.Should().NotContain("__calendarRefreshCount", "R123");
            js.Should().NotContain("beforeunload", "the protocol script arms the unload warning itself: no second listener");
            js.Should().NotContain("enqueueSave", "the editor saves only through the opening readCell gave it");
        }
        WithoutComments(EditorJs).Should().Contain("modal.confirm('warning'", "discarding recovered text asks through a FeedbackModal");
    }

    [Fact]
    public void TheScripts_AreExportedForNode_ThroughAGuard_AndTheEditorIsInertWithoutTheSwitch()
    {
        EditorJs.Should().Contain("typeof module !== 'undefined' && module.exports");
        DraftsJs.Should().Contain("typeof module !== 'undefined' && module.exports");
        EditorJs.Should().Contain("getAttribute('data-calendar-modes') !== 'on'");
    }

    [Fact]
    public void TheEditor_LooksUpOtherModulesAtCallTime_AndCallsTheOptionalOnesOnlyWhenPresent()
    {
        var js = WithoutComments(EditorJs);

        js.Should().Contain("typeof o.expand.nameControl === 'function'", "the expand module names the shared pencil when it can (Node: 'limit 8')");
        js.Should().Contain("expand: window.CalendarAnnotationExpand", "looked up when the pencil is shown, never at load");
        Regex.Matches(js, @"placeSharedPencil\(\{").Should().HaveCount(1, "the wiring shows the pencil only through the tested rule");
        js.Should().Contain("typeof notes.addNote === 'function'", "Shift+F2 belongs to UI-04: absent until it is merged");
        js.Should().Contain("window.CalendarAnnotationDrafts || null");
        Regex.IsMatch(js, @"var\s+\w+\s*=\s*window\.CalendarModes\s*;\s*\n\s*var\s+\w+\s*=\s*window\.CalendarAnnotations").Should().BeFalse();
    }

    [Fact]
    public void KeyboardPeriodNavigation_GoesThroughTheGuard_AndIsUnchangedWithoutIt()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-keyboard-nav.js");

        js.Should().Contain("if (guard && typeof guard.navigate === 'function') guard.navigate(anchor.href);");
        js.Should().Contain("else window.location.assign(anchor.href);");
    }

    // ---- z-order table and colours -------------------------------------------------------------------------------

    private static string EditorBlock()
    {
        var css = Css;
        var begin = css.IndexOf("UI-03b: the Free Text editor (calendar-freetext-editor.js) — BEGIN", StringComparison.Ordinal);
        var end = css.IndexOf("UI-03b: the Free Text editor — END", StringComparison.Ordinal);
        begin.Should().BeGreaterThan(0, "the editor's styles are one delimited block");
        end.Should().BeGreaterThan(begin);
        return Regex.Replace(css[begin..end], @"/\*.*?\*/", "", RegexOptions.Singleline);
    }

    private static IEnumerable<(string Selector, string Body)> Rules(string css)
    {
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            foreach (var selector in m.Groups["sel"].Value.Split(','))
                yield return (Regex.Replace(selector.Trim(), @"\s+", " "), m.Groups["body"].Value);
        }
    }

    [Theory]
    [InlineData(".cal-ft-editor")]
    [InlineData(".cal-ft-tray")]
    [InlineData(".cal-annot-popover")]
    public void TheOverlayTier_IsOneStepAboveThePageChrome_BelowEveryDialog_NeverALiteral(string selector)
    {
        var css = Regex.Replace(Css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        var rule = Rules(css).First(r => r.Selector == selector);

        Regex.Match(rule.Body, @"z-index\s*:\s*([^;]+);").Groups[1].Value.Trim().Should().Be("calc(var(--z-fixed) + 1)");
    }

    [Fact]
    public void TheEditorBlock_UsesNoLiteralZIndex_NoPhysicalSides_AndNoHardCodedColour()
    {
        var block = EditorBlock();

        foreach (Match z in Regex.Matches(block, @"z-index\s*:\s*([^;]+);"))
            z.Groups[1].Value.Trim().Should().Be("calc(var(--z-fixed) + 1)");
        Regex.IsMatch(block, @"(?<![\w-])(left|right|margin-left|margin-right|padding-left|padding-right|border-left|border-right)\s*:")
            .Should().BeFalse("logical properties only (RTL)");
        Regex.IsMatch(block, @"text-align\s*:\s*(left|right)").Should().BeFalse();
        Regex.IsMatch(block, @"#[0-9a-fA-F]{3,8}\b|rgba?\(").Should().BeFalse("theme tokens only: they hold in light and dark");
    }

    [Fact]
    public void EverySurfaceOfTheEditor_ThatSetsABackground_AlsoSetsItsTextColour()
    {
        foreach (var (selector, body) in Rules(EditorBlock()))
        {
            if (!Regex.IsMatch(body, @"(?<![\w-])background(-color)?\s*:")) continue;
            Regex.IsMatch(body, @"(?<![\w-])color\s*:\s*var\(--text\)").Should().BeTrue(
                "{0} sets a background, so it states a readable text colour for it (light and dark)", selector);
        }
    }

    [Fact]
    public void TextOnTheSoftPanelSurface_UsesTheFullTextColour()
    {
        // Fix round 1, U-m3: --text-muted on --surface-soft is under 4.5:1 in the light theme.
        var label = Rules(EditorBlock()).Single(r => r.Selector == ".cal-ft-editor__quote-label");

        Regex.Match(label.Body, @"(?<![\w-])color\s*:\s*([^;]+);").Groups[1].Value.Trim().Should().Be("var(--text)");
    }

    // ---- fix round 1: keyboard reach, announcements, click scope (the rules themselves are Node-tested) ---------

    [Fact]
    public void TheWiring_UsesTheTestedRules_ForKeys_Announcements_ClickScope_AndPlacement()
    {
        var js = WithoutComments(EditorJs);

        // PT-08: the context is built first (the arrows add empty / composing / rtl to it); the three fields of U-I1 / R136 are unchanged.
        js.Should().Contain("var ctx = { fullscreen: fullscreen, alert: !alertEl.hidden, panel: !panelEl.hidden };").And.Contain("var act = keyAction(e, ctx);",
            "U-I1 / R136: Tab cycles inside the editor only while the failure notice or a panel shows, or full screen");
        js.Should().Contain("actionsEl.appendChild(lockable(button('cal-ft-editor__btn cal-ft-editor__btn--primary cal-ft-editor__save'",
            "N1: Save is locked like the other buttons, with the focus rescue");
        js.Should().NotContain("save.disabled =");
        js.Should().Contain("lockButtons(overlay.querySelectorAll('[data-ft-lock]')");
        js.Should().Contain("if (was && focusAfterClose(reason, hadFocus) === 'host') focusHost(was.cell);");
        js.Should().Contain("runtime.normalizeText(text)", "N4: the runtime's .NET-Trim mirror, not a second table");
        WithoutComments(CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotations.js")).Should().Contain("api.normalizeText = normalizeText;");
        js.Should().Contain("else if (act.action === 'focus') focusStep(act.dir === 'prev');");
        js.Should().Contain("nextFocusIndex(list.indexOf(document.activeElement), list.length, backwards)");
        js.Should().Contain("var signature = renderSignatures(model);", "U-I2: a region is rebuilt only when its own content changes");
        js.Should().Contain("if (ignoresCellClick(e.target, typeof window.getSelection === 'function' ? window.getSelection() : null)) return;",
            "U-I3: chips, legacy notes and a text selection are left alone, before any preventDefault");
        js.Should().Contain("overlay.style.maxHeight = place.maxHeight + 'px';", "U-I4");
        js.Should().Contain("viewport: { top: 0, bottom: window.innerHeight }");
    }

    [Fact]
    public void TheFailureNoticeAndThePanels_AreAlertRegions_AndTheEditorNeverClaimsToBeModal()
    {
        var js = WithoutComments(EditorJs);

        Regex.Matches(js, @"\.setAttribute\('role', 'alert'\)").Should().HaveCount(2, "the failure notice and the conflict / recovery / tray panel");
        js.Should().Contain("alertEl.setAttribute('role', 'alert')").And.Contain("panelEl.setAttribute('role', 'alert')");
        js.Should().NotContain("aria-modal", "U-m2: the page behind is not inert, so the editor does not say it is modal");
        js.Should().NotContain("counterEl.setAttribute('aria-live'", "the counter does not speak on every keystroke");
    }

    [Fact]
    public void PageShortcuts_AreStoppedOnlyForTheEditorsOwnTextarea()
    {
        var js = WithoutComments(EditorJs);

        js.Should().Contain("if (textarea && e.target === textarea && isPageShortcut(e)) {", "U-m4: other fields keep today's behaviour");
        js.Should().NotContain("isPageShortcut(e) && isTyping(e.target)");
    }

    [Fact]
    public void TheSharedDialogStyles_WereNotTouched_ByTheEditorsTier()
    {
        // C2 decision (task-UI-03b-report.md): the z-order table is met by placing the editor's own surfaces BELOW the
        // dialogs, so components.css keeps its rules. This pins the tokens the table relies on.
        var tokens = CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

        int Token(string name) => int.Parse(Regex.Match(tokens, name + @"\s*:\s*(\d+)\s*;").Groups[1].Value, CultureInfo.InvariantCulture);
        (Token("--z-fixed") + 1).Should().BeLessThan(Token("--z-modal-backdrop"), "every dialog covers the editor");
        (Token("--z-fixed") + 1).Should().BeGreaterThan(Token("--z-sticky-corner"), "the editor covers the sticky grid chrome");
        Token("--z-toast").Should().BeGreaterThan(Token("--z-modal"));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private async Task<string> RenderLocalizationAsync(bool switchOn, CultureInfo culture)
    {
        await SetSwitchAsync(switchOn);
        try
        {
            return await _renderer.RenderAsync<object?>(LocalizationScript, null, culture);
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
