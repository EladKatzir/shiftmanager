using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.Models.Annotations;
using Xunit;
using ShiftManager.ViewComponents;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-03a: how the protocol script (<c>wwwroot/js/calendar-annotations.js</c>: edit guard, save queue, live patcher)
/// reaches the five calendar pages, and the strings it shows.
/// <list type="bullet">
/// <item>It is linked by <c>_CalendarModeAssets.cshtml</c>, which every calendar page already includes and which writes
/// NOTHING for a null model (switch off) — so no page file changes and the switch-off pages stay byte-identical.</item>
/// <item>Script order (05 §9): calendar-annotations.js before calendar-modes.js.</item>
/// <item>The reload prompt's strings exist in both languages and reach the client only while the switch is on.</item>
/// </list>
/// The protocol logic itself is unit-tested in Node (<c>node --test tests/js/</c>).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarAnnotationProtocolWiringTests
{
    private const string Assets = "~/Pages/Shared/_CalendarModeAssets.cshtml";
    private const string LocalizationScript = "~/Pages/Shared/_LocalizationScript.cshtml";

    private static readonly string[] ReloadPromptKeys =
    {
        "Annotation_ReloadPrompt_Title", "Annotation_ReloadPrompt_Message",
        "Annotation_ReloadPrompt_Reload", "Annotation_ReloadPrompt_Later"
    };

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private readonly RazorPartialRenderer _renderer;

    public CalendarAnnotationProtocolWiringTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static AnnotationConfig Config() => new()
    {
        ScopeKey = "shifts:1:1",
        CalendarKey = "shifts:1:1",
        TabId = null,
        Enabled = true,
        UserId = 51,
        Mode = CalendarInteractionMode.Regular,
        FreeTextModeAvailable = true,
        QuickEntryAvailable = true,
        CanAssign = true,
        LegacyChoreNoteMode = false,
        DraftSessionId = null
    };

    // ---- script inclusion ----------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOff_TheAssetsPartialWritesNothing()
    {
        var html = await _renderer.RenderAsync<AnnotationConfig?>(Assets, null);

        html.Should().BeEmpty("with the switch off the calendar pages are byte-identical: no script tag, no whitespace");
    }

    [Fact]
    public async Task SwitchOn_TheProtocolScriptIsLinked_CacheBusted_BeforeTheModeScript()
    {
        var html = await _renderer.RenderAsync(Assets, Config());

        var scripts = Regex.Matches(html, "<script src=\"/js/([a-z-]+)\\.js\\?v=[^\"]+\"></script>")
            .Select(m => m.Groups[1].Value)
            .ToList();
        // UI-04: calendar-cell-notes.js is the last of the partial's scripts (05 order: ... freetext-editor -> cell-notes).
        // UI-05: calendar-annotation-access.js after them (it only calls the others, at call time).
        // LEG-04: calendar-annotation-notify.js after that (the panel looks its global up when the Notify button is pressed).
        // UI-06: then the commit clash dialog and draft staging + the commit flow (they hand the earlier scripts their draft hooks).
        scripts.Should().Equal(new[] { "calendar-annotations", "calendar-modes", "calendar-freetext-editor", "calendar-annotation-expand", "calendar-cell-notes",
                "calendar-annotation-access", "calendar-annotation-notify", "calendar-clash-dialog", "calendar-draft-commit" },
            "05 §9 script order: calendar-annotations.js first; each linked once, with asp-append-version");
    }

    [Theory]
    [InlineData("Shifts")]
    [InlineData("Chores")]
    [InlineData("OnCall")]
    [InlineData("Overview")]
    [InlineData("Team")]
    public void EveryCalendarPage_IncludesTheAssetsPartial_AfterItsRefreshAndQuickEntryScripts(string page)
    {
        var text = CssTestHelpers.ReadRepoFile("Pages", "Calendar", page + ".cshtml");

        var inlineEdit = text.IndexOf("~/js/calendar-inline-edit.js", StringComparison.Ordinal);
        var quickEntry = text.IndexOf("~/js/calendar-quick-entry.js", StringComparison.Ordinal);
        var assets = text.IndexOf("<partial name=\"_CalendarModeAssets\"", StringComparison.Ordinal);
        inlineEdit.Should().BeGreaterThan(0);
        quickEntry.Should().BeGreaterThan(inlineEdit);
        assets.Should().BeGreaterThan(quickEntry, "the guard is looked up at call time by both scripts");
        text.Should().NotContain("~/js/calendar-annotations.js",
            "the script is linked only through the switch-guarded partial, never directly by a page");
        _renderer.CanFindPartialFrom("/Calendar/" + page, "_CalendarModeAssets").Should().BeTrue();
    }

    [Fact]
    public void NoOtherPageOrLayout_LinksTheProtocolScript()
    {
        var root = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages");
        var linking = Directory.EnumerateFiles(root, "*.cshtml", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("src=\"~/js/calendar-annotations.js\"", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file))
            .ToList();

        linking.Should().Equal("_CalendarModeAssets.cshtml");
    }

    // ---- strings -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SharedResources.resx")]
    [InlineData("SharedResources.he-IL.resx")]
    public void TheReloadPromptKeys_ExistOnceInEachLanguage_WithAValue(string file)
    {
        var names = XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file)).Root!.Elements("data")
            .ToLookup(e => (string)e.Attribute("name")!, e => (string?)e.Element("value"));

        foreach (var key in ReloadPromptKeys)
        {
            names[key].Should().HaveCount(1, "{0} is defined exactly once in {1}", key, file);
            names[key].Single().Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void TheHebrewReloadPrompt_IsTranslated()
    {
        string Value(string file, string key) => (string)XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file)).Root!
            .Elements("data").Single(e => (string)e.Attribute("name")! == key).Element("value")!;

        foreach (var key in ReloadPromptKeys)
        {
            var hebrew = Value("SharedResources.he-IL.resx", key);
            hebrew.Should().NotBe(Value("SharedResources.resx", key));
            hebrew.Should().MatchRegex("[֐-׿]", "{0} is Hebrew text", key);
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task WithTheSwitchOff_NoReloadPromptKeyReachesTheClient(string culture)
    {
        var html = await RenderLocalizationAsync(switchOn: false, CultureInfo.GetCultureInfo(culture));

        foreach (var key in ReloadPromptKeys)
            html.Should().NotContain(key);
    }

    [Fact]
    public async Task WithTheSwitchOn_TheReloadPromptKeysReachTheClient_InTheRequestLanguage()
    {
        var english = await RenderLocalizationAsync(switchOn: true, English);
        var hebrew = await RenderLocalizationAsync(switchOn: true, Hebrew);

        foreach (var key in ReloadPromptKeys)
        {
            Regex.Matches(english, "\"" + key + "\":").Should().HaveCount(1);
            Regex.Matches(hebrew, "\"" + key + "\":").Should().HaveCount(1);
        }
        english.Should().Contain("\"Annotation_ReloadPrompt_Reload\": \"Reload now\"");
        hebrew.Should().NotContain("\"Annotation_ReloadPrompt_Reload\": \"Reload now\"");
    }

    [Fact]
    public async Task TheSwitchIsLeftOffAfterTheTests()
    {
        await RenderLocalizationAsync(switchOn: true, English);

        using var scope = _renderer.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<IAnnotationFeature>().IsEnabledAsync())
            .Should().BeFalse("the shared host's flag must be restored for the other tests of the collection");
    }

    // ---- the script itself (static rules; behaviour is covered by the Node tests) --------------------------------

    [Fact]
    public void TheProtocolScript_UsesNoNativeDialog_AndBuildsNoMarkup()
    {
        var js = Regex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotations.js"),
            @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);

        Regex.IsMatch(js, @"(?<![.\w])(alert|confirm|prompt)\s*\(").Should().BeFalse("no native dialog: FeedbackModal only");
        js.Should().Contain("modal.confirm('info'", "the reload prompt is a FeedbackModal");
        js.Should().NotContain("innerHTML").And.NotContain("insertAdjacentHTML").And.NotContain("outerHTML")
            .And.NotContain("document.write").And.NotContain("eval(",
                "the patcher swaps the server-rendered fragment parsed by DOMParser; JS never builds annotation markup");
        js.Should().Contain("credentials: 'same-origin'").And.Contain("'X-Requested-With': 'XMLHttpRequest'");
    }

    [Fact]
    public void TheProtocolScript_IsExportedForNode_ThroughAGuard_AndIsInertWithoutTheSwitch()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotations.js");

        js.Should().Contain("typeof module !== 'undefined' && module.exports");
        js.Should().Contain("getAttribute('data-calendar-modes') === 'on'");
    }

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
