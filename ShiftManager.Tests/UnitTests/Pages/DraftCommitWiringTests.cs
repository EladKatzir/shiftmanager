using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-06: how the draft staging UI is wired into the pages.
/// <list type="bullet">
/// <item>The two scripts are linked by the assets partial only (so never with the switch off), once, in order.</item>
/// <item><see cref="DraftCommitClientHook"/>: nothing is written into a page's commit handler unless the page is in a draft
/// and the switch is on — or the switch is off and the CALLER'S OWN active draft still holds staged annotations (NT-56).
/// The three pages write its members glued to existing lines, so a null member leaves the base bytes.</item>
/// <item>Strings: every key the two scripts read exists in both resx files (Hebrew is Hebrew, same placeholders), is in the
/// switch-guarded allowlist block and nowhere else, and the in-script English fallback is the resx English text.</item>
/// <item>CSS: one delimited UI-06 block before the LEG-01 section, logical properties only, no literal colours.</item>
/// </list>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class DraftCommitWiringTests
{
    private const string Assets = "~/Pages/Shared/_CalendarModeAssets.cshtml";
    private static readonly string[] Scripts = { "calendar-clash-dialog.js", "calendar-draft-commit.js" };

    private readonly RazorPartialRenderer _renderer;

    public DraftCommitWiringTests(RazorPartialRenderer renderer) => _renderer = renderer;

    // ---- the scripts ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_BothScriptsAreLinkedOnce_CacheBusted_TheDialogFirst_AfterTheNotesPanel()
    {
        var html = await _renderer.RenderAsync(Assets, new AnnotationConfig
        {
            ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true, UserId = 7
        });

        foreach (var script in Scripts)
            Regex.Matches(html, "<script src=\"/js/" + Regex.Escape(script) + "\\?v=[^\"]+\"></script>").Should().HaveCount(1, script);
        var notes = html.IndexOf("calendar-cell-notes.js", StringComparison.Ordinal);
        var dialog = html.IndexOf("calendar-clash-dialog.js", StringComparison.Ordinal);
        var commit = html.IndexOf("calendar-draft-commit.js", StringComparison.Ordinal);
        dialog.Should().BeGreaterThan(notes);
        commit.Should().BeGreaterThan(dialog, "the commit flow hands the earlier scripts their draft hooks when it loads");
    }

    [Fact]
    public async Task SwitchOff_TheAssetsPartialWritesNothing()
    {
        (await _renderer.RenderAsync<AnnotationConfig?>(Assets, null)).Should().BeEmpty();
    }

    [Fact]
    public void OnlyTheAssetsPartial_LinksTheScripts()
    {
        var root = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages");
        foreach (var script in Scripts)
        {
            Directory.EnumerateFiles(root, "*.cshtml", SearchOption.AllDirectories)
                .Where(file => File.ReadAllText(file).Contains("src=\"~/js/" + script + "\"", StringComparison.Ordinal))
                .Select(Path.GetFileName)
                .Should().Equal("_CalendarModeAssets.cshtml");
        }
    }

    // ---- the pages' commit handlers ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Shifts", "/Calendar/Table?handler=CommitDraft", "draftPost('CommitDraft'")]
    [InlineData("Chores", "/Calendar/Chores?handler=CommitChoreDraft", "draftPost('CommitChoreDraft'")]
    [InlineData("OnCall", "/Calendar/OnCall?handler=CommitDraft", "draftPost('CommitDraft'")]
    public void EachPage_BuildsTheHookForItsOwnHandler_AndWritesItsMembersGluedToTheExistingLines(string page, string url, string post)
    {
        var text = CssTestHelpers.ReadRepoFile("Pages", "Calendar", page + ".cshtml");

        text.Should().Contain("DraftCommitClientHook.BuildAsync(HttpContext, modeConfig, Model.DraftMode ? Model.ActiveDraftId : null,");
        text.Should().Contain("\"" + url + "\", Localizer[\"DraftCommit_NotPublished\"].Value");
        // Glued (no white space of its own), so a null member leaves the line as it was.
        text.Should().Contain("                    @(draftCommitHook.Commit)var resp = await " + post);
        text.Should().Contain("issues = data.issues || [];@(draftCommitHook.NotPublishedCheck)");
        text.Should().Contain("i.message); });@(draftCommitHook.NotPublishedLine)");
        Regex.Matches(text, @"@\(draftCommitHook\.").Should().HaveCount(3);
    }

    [Fact]
    public void OnShifts_TheHandOver_ComesAfterTheOffTabDisclosure()
    {
        var text = CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Shifts.cshtml");

        text.IndexOf("@(draftCommitHook.Commit)", StringComparison.Ordinal)
            .Should().BeGreaterThan(text.IndexOf("draftPost('DraftOffTabCount'", StringComparison.Ordinal),
                "the commit applies every staged cell: the off-tab count is disclosed before any commit flow starts");
    }

    // ---- the hook ---------------------------------------------------------------------------------------------------

    private static HttpContext Http(int userId, IDraftAnnotationStaging? staging)
    {
        var services = new ServiceCollection();
        if (staging is not null)
            services.AddSingleton(staging);
        return new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
        };
    }

    private static Task<DraftCommitClientHook> BuildAsync(HttpContext http, AnnotationConfig? config, int? draftId) =>
        DraftCommitClientHook.BuildAsync(http, config, draftId, "/Calendar/Table?handler=CommitDraft",
            "{0} notes weren't <published>", "Return \"home\"");

    [Fact]
    public async Task SwitchOn_InADraft_TheHandlerHandsTheCommitOver_AndNothingElseIsWritten()
    {
        var config = new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true, UserId = 7, DraftSessionId = 12 };

        var hook = await BuildAsync(Http(7, null), config, 12);

        var js = hook.Commit!.ToString()!;
        js.Should().StartWith("if (window.CalendarDraftCommit) { await window.CalendarDraftCommit.commit({ commitUrl: \"/Calendar/Table?handler=CommitDraft\"");
        js.Should().Contain("payload: { draftSessionId: parseInt(commitBtn.dataset.draftId) }").And.Contain("exitUrl: exitDraftUrl()")
            .And.Contain("button: commitBtn").And.EndWith("return; } ");
        hook.NotPublishedCheck.Should().BeNull();
        hook.NotPublishedLine.Should().BeNull();
    }

    [Fact]
    public async Task NotInADraft_NothingIsWritten_SwitchOnOrOff()
    {
        var config = new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true, UserId = 7 };

        (await BuildAsync(Http(7, null), config, null)).Should().Be(DraftCommitClientHook.None);
        (await BuildAsync(Http(7, null), null, null)).Should().Be(DraftCommitClientHook.None);
        (await BuildAsync(Http(7, null), null, 0)).Should().Be(DraftCommitClientHook.None);
    }

    [Fact]
    public async Task SwitchOff_ADraftWithoutStagedAnnotations_WritesNothing_SoThePageKeepsItsBaseBytes()
    {
        using var kit = await DraftAnnotationTestKit.CreateAsync();
        var session = await kit.AddSessionAsync(W.PMoleculeAdmin);
        using var caller = kit.World.As(W.PMoleculeAdmin);

        (await BuildAsync(Http(W.PMoleculeAdmin, kit.Staging(caller)), null, session)).Should().Be(DraftCommitClientHook.None);
        // No staging service at all (a host that does not register it): nothing, and no failure.
        (await BuildAsync(Http(W.PMoleculeAdmin, null), null, session)).Should().Be(DraftCommitClientHook.None);
    }

    [Fact]
    public async Task SwitchOff_TheCallersOwnDraftWithStagedAnnotations_AddsTheNotPublishedLine_ForTheOwnerOnly()
    {
        using var kit = await DraftAnnotationTestKit.CreateAsync();
        var session = await kit.AddSessionAsync(W.PMoleculeAdmin);
        await kit.StageFreeTextAsync(session, H.Slot(H.ShiftsM1, W.AlhutMorning), "staged while the switch was on", W.PMoleculeAdmin);

        using (var owner = kit.World.As(W.PMoleculeAdmin))
        {
            var hook = await BuildAsync(Http(W.PMoleculeAdmin, kit.Staging(owner)), null, session);

            hook.Commit.Should().BeNull("with the switch off the page's own commit flow runs");
            var check = hook.NotPublishedCheck!.ToString()!;
            check.Should().StartWith(" var annotationsNotPublishedLine = data.annotationsNotPublished > 0 ? ");
            check.Should().Contain(".replace('{0}', data.annotationsNotPublished)");
            check.Should().Contain("window.FeedbackModal.show('warning', annotationsNotPublishedLine").And.Contain("exitDraftUrl()");
            check.Should().NotContain("<published>").And.NotContain("weren't").And.NotContain("\"home\"",
                "the localized texts are written as escaped JavaScript string literals");
            check.Should().Contain("\\u003Cpublished\\u003E").And.Contain("weren\\u0027t");
            hook.NotPublishedLine!.ToString().Should().Be(" if (annotationsNotPublishedLine) lines.push(annotationsNotPublishedLine);");
        }

        using (var other = kit.World.As(W.PLead))
        {
            (await BuildAsync(Http(W.PLead, kit.Staging(other)), null, session)).Should().Be(DraftCommitClientHook.None,
                "another user's session says nothing, not even that it holds staged notes");
        }
    }

    [Fact]
    public async Task SwitchOff_AnInactiveSession_WritesNothing()
    {
        using var kit = await DraftAnnotationTestKit.CreateAsync();
        var session = await kit.AddSessionAsync(W.PMoleculeAdmin);
        await kit.StageFreeTextAsync(session, H.Slot(H.ShiftsM1, W.AlhutMorning), "left behind", W.PMoleculeAdmin);
        var row = await kit.World.Db.DraftSessions.FindAsync(session);
        row!.Status = DraftSessionStatus.Discarded;
        await kit.World.Db.SaveChangesAsync();
        kit.World.Db.ChangeTracker.Clear();
        using var caller = kit.World.As(W.PMoleculeAdmin);

        (await BuildAsync(Http(W.PMoleculeAdmin, kit.Staging(caller)), null, session)).Should().Be(DraftCommitClientHook.None);
    }

    // ---- strings -----------------------------------------------------------------------------------------------------

    /// <summary>Keys this task added.</summary>
    private static readonly string[] NewKeys =
    {
        "Annotation_DraftChangedLive",
        "DraftClash_Title", "DraftClash_Intro", "DraftClash_Again", "DraftClash_Live", "DraftClash_Draft", "DraftClash_KeepLive",
        "DraftClash_UseDraft", "DraftClash_Empty", "DraftClash_NoteDeleted", "DraftClash_NoteGone", "DraftClash_DraftDeletes",
        "DraftClash_KeepLiveOnly", "DraftClash_KindFreeText", "DraftClash_KindNote",
        "DraftCommit_SaveFirst", "DraftCommit_Unknown", "DraftCommit_AnnotationUnauthorized", "DraftCommit_AnnotationRejected",
        "DraftCommit_NotPublished",
        "CellNotes_DraftAdd", "CellNotes_DraftEdit", "CellNotes_DraftDelete"
    };

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file))
            .Root!.Elements("data")
            .GroupBy(d => (string)d.Attribute("name")!)
            .ToDictionary(g => g.Key, g => (string)g.Last().Element("value")!);

    /// <summary>The keys the commit script reads through <c>t('Key', 'fallback')</c>, with their fallbacks.</summary>
    private static Dictionary<string, string> CommitScriptKeys() =>
        Regex.Matches(CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-draft-commit.js"), @"\bt\('(?<key>[A-Za-z_0-9]+)', '(?<text>(?:[^'\\]|\\.)*)'\)")
            .ToDictionary(m => m.Groups["key"].Value, m => Regex.Unescape(m.Groups["text"].Value));

    /// <summary>The keys of the dialog's FALLBACK table (every key it reads), with their fallbacks.</summary>
    private static Dictionary<string, string> DialogKeys()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-clash-dialog.js");
        var table = Regex.Match(js, @"var FALLBACK = \{(?<body>[\s\S]*?)\};").Groups["body"].Value;
        var keys = Regex.Matches(table, @"(?<key>[A-Za-z_0-9]+): '(?<text>(?:[^'\\]|\\.)*)'")
            .ToDictionary(m => m.Groups["key"].Value, m => Regex.Unescape(m.Groups["text"].Value));
        // Every t('...') of the dialog is a key of the table.
        foreach (Match m in Regex.Matches(js, @"\bt\('(?<key>[A-Za-z_0-9]+)'\)"))
            keys.Should().ContainKey(m.Groups["key"].Value);
        return keys;
    }

    [Fact]
    public void TheScripts_ReadTheKeysTheyAreKnownToNeed()
    {
        CommitScriptKeys().Keys.Should().Contain(new[]
        {
            "DraftCommit_SaveFirst", "DraftCommit_Unknown", "DraftCommit_NotPublished", "DraftCommit_AnnotationUnauthorized",
            "DraftCommit_AnnotationRejected", "Draft_CommitPartialMessage", "Draft_ReturnToLive", "Calendar_Error_DraftInactive"
        });
        DialogKeys().Keys.Should().Contain(new[] { "DraftClash_Title", "DraftClash_KeepLive", "DraftClash_UseDraft", "Draft_Commit", "Cancel" });
        DialogKeys().Count.Should().Be(16);
    }

    [Fact]
    public void EveryNewKey_ExistsOnceInBothResxFiles_AtTheEnd_WithAHebrewTextAndTheSamePlaceholders()
    {
        var en = Resx("SharedResources.resx");
        var he = Resx("SharedResources.he-IL.resx");
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var names = XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file)).Root!.Elements("data")
                .Select(d => (string)d.Attribute("name")!).ToList();
            foreach (var key in NewKeys)
                names.Count(n => n == key).Should().Be(1, $"{key} in {file}");
        }

        foreach (var key in NewKeys)
        {
            en[key].Should().NotBeNullOrWhiteSpace(key);
            Regex.IsMatch(he[key], "[\u0590-\u05FF]").Should().BeTrue($"{key}: the Hebrew text is Hebrew");
            he[key].Should().NotBe(en[key], key);
            Regex.Matches(he[key], @"\{\d\}").Select(m => m.Value).Should().Equal(Regex.Matches(en[key], @"\{\d\}").Select(m => m.Value), key);
        }
    }

    [Fact]
    public void TheEnglishFallbacksInTheScripts_AreTheResxEnglishTexts()
    {
        var en = Resx("SharedResources.resx");

        foreach (var (key, text) in CommitScriptKeys().Concat(DialogKeys()))
            en[key].Should().Be(text, $"{key}: the in-script fallback and the resx say the same thing");
    }

    [Fact]
    public void TheAllowlist_HasEveryKeyTheScriptsRead_InsideTheSwitchGuardedBlock_AndTheNewOnesNowhereElse()
    {
        var text = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_LocalizationScript.cshtml");
        var guardAt = text.IndexOf("@if (await AnnotationFeature.IsEnabledAsync())", StringComparison.Ordinal);
        guardAt.Should().BeGreaterThan(0);
        var blockEnd = text.IndexOf("</text>", guardAt, StringComparison.Ordinal);
        var inside = text[guardAt..blockEnd];
        var outside = text[..guardAt] + text[blockEnd..];

        foreach (var key in CommitScriptKeys().Keys.Concat(DialogKeys().Keys).Distinct())
        {
            Regex.Matches(text, "\"" + key + "\": @Html\\.Raw\\(System\\.Text\\.Json\\.JsonSerializer\\.Serialize\\(Localizer\\[\"" + key + "\"\\]\\.Value\\)\\),?")
                .Should().HaveCount(1, $"{key} is in window.AppLocalizer exactly once");
        }
        foreach (var key in NewKeys.Where(k => k != "Annotation_DraftChangedLive"))
        {
            inside.Should().Contain("\"" + key + "\": @Html.Raw(", $"{key} is in the guarded block");
            outside.Should().NotContain("\"" + key + "\"", "the new keys exist only while the switch is on");
        }
    }

    // ---- CSS ---------------------------------------------------------------------------------------------------------

    private static string Ui06Block()
    {
        var css = CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");
        var start = css.IndexOf("   UI-06: draft staging", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the block has its own header");
        var end = css.IndexOf("   LEG-01: legacy day notes", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start, "the block sits before the LEG-01 section");
        Regex.Matches(css, "UI-06: draft staging").Should().HaveCount(1, "ONE block");
        return css[start..end];
    }

    [Fact]
    public void TheStylesheetBlock_IsOneDelimitedBlock_WithLogicalPropertiesOnly_AndNoLiteralColours()
    {
        var block = Ui06Block();
        var rules = Regex.Replace(block, @"/\*[\s\S]*?\*/", string.Empty);

        foreach (var selector in new[] { ".cal-annot__draft--live-changed", ".cal-note__draft", ".cal-clash-backdrop", ".cal-clash {", ".cal-clash__choice", ".cal-clash__footer" })
            rules.Should().Contain(selector);
        Regex.IsMatch(rules, @"(?<![-\w])(left|right|margin-left|margin-right|padding-left|padding-right|border-left|border-right|text-align:\s*(left|right))\b")
            .Should().BeFalse("logical properties only: the dialog is used in RTL");
        Regex.IsMatch(rules, @"#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\(").Should().BeFalse("theme tokens only");
        foreach (Match z in Regex.Matches(rules, @"z-index:\s*(?<v>[^;]+);"))
            z.Groups["v"].Value.Should().StartWith("calc(var(--z-modal, 1050) + ", "above the page's modals, never a literal layer");
        // Every rule that sets a background sets its text colour too (dark-on-dark is the recurring bug class).
        foreach (Match rule in Regex.Matches(rules, @"(?<sel>[^{}]+)\{(?<body>[^{}]*)\}"))
        {
            var body = rule.Groups["body"].Value;
            if (Regex.IsMatch(body, @"(?<![-\w])background:") && !rule.Groups["sel"].Value.Contains("backdrop", StringComparison.Ordinal))
                Regex.IsMatch(body, @"(?<![-\w])color:").Should().BeTrue($"{rule.Groups["sel"].Value.Trim()} sets a background, so it sets its text colour");
        }
    }
}
