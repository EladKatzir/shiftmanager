using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Models.Annotations;
using ShiftManager.ViewComponents;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-01: the server half of the three-mode selector, rendered by the app's real view engine
/// (<see cref="RazorPartialRenderer"/>).
/// <list type="bullet">
/// <item><c>Pages/Shared/_CalendarModeSelector.cshtml</c> — the segmented control Regular / Quick Entry / Free Text and
/// the page configuration Quick Entry reads instead of the old toggle's attributes (05 §9 DOM contract);</item>
/// <item><c>Pages/Shared/_CalendarModeAssets.cshtml</c> — the new CSS and JS, linked with <c>asp-append-version</c>
/// (never through <c>site.css @import</c>).</item>
/// </list>
/// Both partials are what the calendar pages add; the pages pass the model
/// <see cref="ICalendarModeConfigBuilder"/> returns, which is null while the switch is off. The byte pins below are
/// what keeps every calendar page byte-identical with the switch off: both partials write NOTHING for a null model.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarModeSelectorRenderTests
{
    private const string Selector = "~/Pages/Shared/_CalendarModeSelector.cshtml";
    private const string Assets = "~/Pages/Shared/_CalendarModeAssets.cshtml";

    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private readonly RazorPartialRenderer _renderer;

    public CalendarModeSelectorRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static AnnotationConfig Config(
        CalendarInteractionMode mode = CalendarInteractionMode.Regular,
        bool freeText = true,
        bool quickEntry = true,
        bool canAssign = true,
        string scope = "shifts:1:1:tab2",
        string calendarKey = "shifts:1:1",
        int? tabId = 2,
        int? draftId = null) => new()
        {
            ScopeKey = scope,
            CalendarKey = calendarKey,
            TabId = tabId,
            Enabled = true,
            UserId = 51,
            Mode = mode,
            FreeTextModeAvailable = freeText,
            QuickEntryAvailable = quickEntry,
            CanAssign = canAssign,
            LegacyChoreNoteMode = false,
            DraftSessionId = draftId
        };

    private static string RootTag(string html)
    {
        var m = Regex.Match(html, "<div id=\"calendarModeSelector\"[^>]*>");
        m.Success.Should().BeTrue("the selector renders one root element carrying the page configuration");
        return m.Value;
    }

    private static string? Attr(string tag, string name)
    {
        var m = Regex.Match(tag, $"\\s{Regex.Escape(name)}=\"([^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    private static List<string> OptionTags(string html) =>
        Regex.Matches(html, "<button[^>]*data-calendar-mode-option=\"[^\"]*\"[^>]*>").Select(m => m.Value).ToList();

    private static string? OptionTag(string html, string mode) =>
        OptionTags(html).SingleOrDefault(t => Attr(t, "data-calendar-mode-option") == mode);

    // ---- switch off: byte pins -------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOff_TheSelectorWritesNothing()
    {
        var html = await _renderer.RenderAsync<AnnotationConfig?>(Selector, null);

        html.Should().BeEmpty("a calendar page with the switch off must stay byte-identical to the page before UI-01");
    }

    [Fact]
    public async Task SwitchOff_TheAssetsWriteNothing()
    {
        var html = await _renderer.RenderAsync<AnnotationConfig?>(Assets, null);

        html.Should().BeEmpty("no new stylesheet or script is linked while the switch is off");
    }

    [Fact]
    public async Task SwitchOff_InHebrew_BothPartialsStillWriteNothing()
    {
        (await _renderer.RenderAsync<AnnotationConfig?>(Selector, null, Hebrew)).Should().BeEmpty();
        (await _renderer.RenderAsync<AnnotationConfig?>(Assets, null, Hebrew)).Should().BeEmpty();
    }

    // ---- the page configuration (05 §9 DOM contract) ----------------------------------------------------------

    [Fact]
    public async Task TheRoot_CarriesThePageConfiguration_QuickEntryReadsInsteadOfTheToggle()
    {
        var html = await _renderer.RenderAsync(Selector, Config(CalendarInteractionMode.FreeText, draftId: 77));
        var root = RootTag(html);

        Attr(root, "data-scope").Should().Be("shifts:1:1:tab2", "the Mode endpoint stores a tab scope under its calendar");
        Attr(root, "data-calendar-key").Should().Be("shifts:1:1");
        Attr(root, "data-tab-id").Should().Be("2");
        Attr(root, "data-user-id").Should().Be("51");
        Attr(root, "data-mode").Should().Be("freeText", "the stored mode, by its 05 §6 wire name");
        Attr(root, "data-free-text-available").Should().Be("true");
        Attr(root, "data-quick-entry-available").Should().Be("true");
        Attr(root, "data-can-assign").Should().Be("true");
        Attr(root, "data-legacy-chore-note-mode").Should().Be("false");
        Attr(root, "data-draft-session-id").Should().Be("77");
        Attr(root, "role").Should().Be("radiogroup");
        Attr(root, "class").Should().Contain("cal-mode-selector");
    }

    [Fact]
    public async Task WithoutTabOrDraft_ThoseAttributesAreEmpty()
    {
        var html = await _renderer.RenderAsync(Selector, Config(scope: "chores:1", calendarKey: "chores:1", tabId: null, canAssign: false));
        var root = RootTag(html);

        Attr(root, "data-tab-id").Should().BeEmpty();
        Attr(root, "data-draft-session-id").Should().BeEmpty();
        Attr(root, "data-can-assign").Should().Be("false");
    }

    [Fact]
    public async Task AllThreeModes_AreOffered_InOrder_AsRadios()
    {
        var html = await _renderer.RenderAsync(Selector, Config());

        var options = OptionTags(html);
        options.Select(t => Attr(t, "data-calendar-mode-option")).Should().Equal("regular", "quickEntry", "freeText");
        options.Should().AllSatisfy(t =>
        {
            Attr(t, "type").Should().Be("button");
            Attr(t, "role").Should().Be("radio");
            Attr(t, "id").Should().BeNull("ids would be duplicated by the overflow sheet's clone (handlers are delegated)");
            Attr(t, "onclick").Should().BeNull("no inline handlers: the selector is driven by delegated listeners");
        });
    }

    [Theory]
    [InlineData(CalendarInteractionMode.Regular, "regular")]
    [InlineData(CalendarInteractionMode.QuickEntry, "quickEntry")]
    [InlineData(CalendarInteractionMode.FreeText, "freeText")]
    public async Task TheStoredMode_IsCheckedOnFirstPaint_NoFlicker(CalendarInteractionMode mode, string wire)
    {
        var html = await _renderer.RenderAsync(Selector, Config(mode));

        foreach (var tag in OptionTags(html))
        {
            var isIt = Attr(tag, "data-calendar-mode-option") == wire;
            Attr(tag, "aria-checked").Should().Be(isIt ? "true" : "false");
            Attr(tag, "tabindex").Should().Be(isIt ? "0" : "-1", "roving tabindex: one tab stop for the group");
        }
    }

    [Fact]
    public async Task FreeTextUnavailable_TheOptionIsNotRendered_AndAStoredFreeTextStartsInRegular()
    {
        var html = await _renderer.RenderAsync(Selector, Config(CalendarInteractionMode.FreeText, freeText: false));

        OptionTag(html, "freeText").Should().BeNull("NT-62: Free Text is hidden for a viewer without writable anchors");
        Attr(OptionTag(html, "regular")!, "aria-checked").Should().Be("true");
        Attr(RootTag(html), "data-mode").Should().Be("freeText", "the stored value is kept, never rewritten");
    }

    [Fact]
    public async Task QuickEntryUnavailable_TheOptionIsNotRendered()
    {
        var html = await _renderer.RenderAsync(Selector, Config(CalendarInteractionMode.QuickEntry, quickEntry: false));

        OptionTag(html, "quickEntry").Should().BeNull("NT-62: Quick Entry is hidden where today's toggle is absent");
        Attr(OptionTag(html, "regular")!, "aria-checked").Should().Be("true");
        Attr(RootTag(html), "data-mode").Should().Be("quickEntry");
    }

    [Fact]
    public async Task OnlyRegularLeft_TheGroupIsHidden_ButTheConfigurationStays()
    {
        var html = await _renderer.RenderAsync(Selector, Config(freeText: false, quickEntry: false));
        var root = RootTag(html);

        Regex.IsMatch(root, "\\shidden(\\s|>|=)").Should().BeTrue("a one-option segmented control is not offered");
        Attr(root, "data-scope").Should().Be("shifts:1:1:tab2");
    }

    [Fact]
    public async Task TwoOrMoreOptions_TheGroupIsVisible()
    {
        var html = await _renderer.RenderAsync(Selector, Config(freeText: false, quickEntry: true));

        Regex.IsMatch(RootTag(html), "\\shidden(\\s|>|=)").Should().BeFalse();
    }

    [Fact]
    public async Task TheQuickEntryOption_IsMarkedForFinePointersOnly()
    {
        // "Quick Entry iff today's toggle would render AND a fine pointer is present": the device half is the client's
        // (calendar-annotations.css hides the option without a fine pointer; calendar-modes.js computes the effective
        // mode), so the option carries a stable hook.
        var html = await _renderer.RenderAsync(Selector, Config());

        Attr(OptionTag(html, "quickEntry")!, "class").Should().Contain("cal-mode-selector__option--fine-pointer");
    }

    [Fact]
    public async Task English_LabelsAndMessages()
    {
        var html = WebUtility.HtmlDecode(await _renderer.RenderAsync(Selector, Config()));
        var root = RootTag(html);

        html.Should().Contain(">Regular<").And.Contain(">Quick Entry<").And.Contain(">Free Text<");
        Attr(root, "aria-label").Should().Be("Interaction mode");
        Attr(root, "data-msg-save-failed").Should().NotBeNullOrWhiteSpace();
        Attr(root, "data-msg-just-mine").Should().Be("Disable Just Mine to use Quick Entry");
    }

    [Fact]
    public async Task Hebrew_LabelsAndMessages_NoEnglishFallback()
    {
        var html = WebUtility.HtmlDecode(await _renderer.RenderAsync(Selector, Config(), Hebrew));
        var root = RootTag(html);

        html.Should().Contain(">רגיל<").And.Contain(">הקצאה מהירה<").And.Contain(">טקסט חופשי<");
        html.Should().NotContain(">Regular<").And.NotContain(">Free Text<");
        Attr(root, "aria-label").Should().Be("מצב עבודה");
        Attr(root, "data-msg-save-failed").Should().MatchRegex("[\u0590-\u05FF]", "the toast text is Hebrew");
        Attr(root, "data-msg-just-mine").Should().MatchRegex("[\u0590-\u05FF]");
    }

    [Fact]
    public async Task Team_RendersRegularAndQuickEntryOnly()
    {
        var team = Config(CalendarInteractionMode.QuickEntry, freeText: false, canAssign: false,
            scope: "team:3", calendarKey: "team:3", tabId: null);

        var html = await _renderer.RenderAsync(Selector, team);

        OptionTags(html).Select(t => Attr(t, "data-calendar-mode-option")).Should().Equal("regular", "quickEntry");
        Attr(RootTag(html), "data-scope").Should().Be("team:3");
    }

    [Fact]
    public async Task NoStorableCalendar_RendersAnEmptyScope()
    {
        var html = await _renderer.RenderAsync(Selector, Config(freeText: false, scope: "", calendarKey: "", tabId: null));

        Attr(RootTag(html), "data-scope").Should().BeEmpty("the client then changes the mode on this page without storing it");
    }

    // ---- the pages find both partials ------------------------------------------------------------------------

    [Theory]
    [InlineData("/Calendar/Shifts")]
    [InlineData("/Calendar/Chores")]
    [InlineData("/Calendar/OnCall")]
    [InlineData("/Calendar/Overview")]
    [InlineData("/Calendar/Team")]
    public void EveryCalendarPage_FindsBothPartials(string page)
    {
        _renderer.CanFindPartialFrom(page, "_CalendarModeSelector").Should().BeTrue();
        _renderer.CanFindPartialFrom(page, "_CalendarModeAssets").Should().BeTrue();
    }

    // ---- assets --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_TheAssetsLinkTheScripts_CacheBusted_AndTheStylesheetMovedToTheStylesSection()
    {
        var html = await _renderer.RenderAsync(Assets, Config());

        Regex.IsMatch(html, "<script src=\"/js/calendar-modes\\.js\\?v=[^\"]+\"></script>").Should().BeTrue();
        Regex.IsMatch(html, "<script src=\"/js/calendar-annotation-expand\\.js\\?v=[^\"]+\"></script>").Should().BeTrue();
        // UI-02: the stylesheet is linked from each page's @section Styles (_CalendarAnnotationStyles), in the head.
        html.Should().NotContain("<link", "the stylesheet is linked from the page's Styles section, not at the end of the body");

        var styles = await _renderer.RenderAsync("~/Pages/Shared/_CalendarAnnotationStyles.cshtml", Config());
        Regex.IsMatch(styles, "<link rel=\"stylesheet\" href=\"/css/calendar-annotations\\.css\\?v=[^\"]+\" />")
            .Should().BeTrue("new CSS goes into a directly linked, asp-append-version file (DEF-STALE)");
        (await _renderer.RenderAsync<AnnotationConfig?>("~/Pages/Shared/_CalendarAnnotationStyles.cshtml", null))
            .Should().BeEmpty("with the switch off the Styles section gains nothing");
    }
}
