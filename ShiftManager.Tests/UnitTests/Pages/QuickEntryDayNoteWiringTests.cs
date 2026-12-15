using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// SH-03: the static rules of the Quick Entry "Add day note" change (the behaviour is Node-tested: tests/js/quickentry-daynote.test.js,
/// freetext-pending.test.js; the server gate is QuickAddDayNoteLegacyGateTests).
/// <list type="bullet">
/// <item>The pending-text panel of the Free Text editor (saved text and the suggested addition shown separately, Append / Replace /
/// Cancel) has its strings in both languages; Cancel reuses the existing <c>Cancel</c> string. The editor-wide tests already check that
/// every <c>FreeText_*</c> key of the script exists in both resx files, is translated and reaches the client once with the switch on.</item>
/// <item>Quick Entry looks up the editor, the notes panel and the annotation runtime when an item is picked (never at load), and the
/// legacy create stays behind the switch.</item>
/// <item>"Add day note" is offered by exactly one Quick Entry branch, which belongs to the Shifts calendar only: no other calendar
/// page or script posts <c>QuickAddDayNote</c>.</item>
/// <item>The old client's failure path (NT-66): a 400 from <c>QuickAddDayNote</c> shows the server's own message.</item>
/// </list>
/// </summary>
public sealed class QuickEntryDayNoteWiringTests
{
    private static readonly string[] PendingKeys =
    {
        "FreeText_Pending_Title", "FreeText_Pending_Addition", "FreeText_Pending_Append", "FreeText_Pending_Replace"
    };

    private static string EditorJs => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-freetext-editor.js");
    private static string QuickEntryJs => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-quick-entry.js");
    private static string InlineEditJs => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-inline-edit.js");

    private static string WithoutComments(string js) => Regex.Replace(js, @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file))
            .Root!.Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);

    // ---- strings -------------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePendingPanel_HasItsStrings_InBothLanguages_Translated_AndTheEditorUsesEach()
    {
        var english = Resx("SharedResources.resx");
        var hebrew = Resx("SharedResources.he-IL.resx");
        var js = EditorJs;

        foreach (var key in PendingKeys)
        {
            english.Should().ContainKey(key);
            hebrew.Should().ContainKey(key);
            english[key].Should().NotBeNullOrWhiteSpace();
            Regex.IsMatch(hebrew[key], "[֐-׿]").Should().BeTrue("{0} must be Hebrew in he-IL", key);
            js.Should().Contain("'" + key + "'", "the editor draws the panel with {0}", key);
        }
        english.Should().ContainKey("Cancel", "the panel's Cancel is the existing string, not a new key");
        english.Should().ContainKey("FreeText_StoredNow", "the saved side of the panel reuses the recovery panel's label");
    }

    [Theory]
    [InlineData("SharedResources.resx")]
    [InlineData("SharedResources.he-IL.resx")]
    public void ThePendingKeys_AreAppendedOnce_AtTheEndOfTheEnglishAndHebrewFiles_BeforeTheLegacyNoteBlock(string file)
    {
        var names = XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file))
            .Root!.Elements("data").Select(d => d.Attribute("name")!.Value).ToList();

        foreach (var key in PendingKeys)
            names.Count(n => n == key).Should().Be(1, "{0} exactly once in {1}", key, file);
        // was "within the last 12 entries": later work appends its own keys after these (playtest fixes, R175), so the pin is
        // now "each key once, all of them before the LegacyNote block"
        var legacy = names.IndexOf("LegacyNote_WrittenBy");
        foreach (var key in PendingKeys)
            names.IndexOf(key).Should().BeLessThan(legacy, "{0} stays before the LegacyNote block in {1}", key, file);
    }

    // ---- the editor's panel ------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePendingPanel_OffersAppendReplaceAndCancel_AsButtons_BuiltFromTextContentOnly()
    {
        var js = WithoutComments(EditorJs);

        js.Should().Contain("panel.type === 'pending'");
        js.Should().Contain("'pendingAppend'").And.Contain("'pendingReplace'");
        js.Should().Contain("case 'pendingAppend': controller.pendingAppend();").And.Contain("case 'pendingReplace': controller.pendingReplace();");
        js.Should().NotContain("innerHTML", "the suggestion is user text: textContent only");
        js.Should().Contain("pendingMode === 'ask'");
    }

    [Fact]
    public void TheEditor_IgnoresTheAutoRepeatOfEnter_OnItsTextareaAndOnItsButtons()
    {
        var js = WithoutComments(EditorJs);

        js.Should().Contain("act.action === 'ignore'", "the textarea: a held Enter that opened the editor must not save and move on");
        Regex.IsMatch(js, @"e\.key === 'Enter' && e\.repeat").Should().BeTrue(
            "the editor's buttons: a held Enter must not click the focused Append / Save button");
    }

    // ---- Quick Entry ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void QuickEntry_LooksUpTheEditorTheNotesPanelAndTheRuntime_WhenAnItemIsPicked_NeverAtLoad()
    {
        var js = WithoutComments(QuickEntryJs);

        Regex.IsMatch(js, @"^    var \w+ = window\.Calendar(FreeTextEditor|CellNotes|Annotations)\b", RegexOptions.Multiline)
            .Should().BeFalse("a top-level lookup runs at parse time: script order would decide whether the feature works");
        js.Should().Contain("window.CalendarFreeTextEditor").And.Contain("window.CalendarCellNotes").And.Contain("window.CalendarAnnotations");
        js.Should().Contain("pendingMode: 'ask'");
        js.Should().Contain("pendingText:");
    }

    [Fact]
    public void QuickEntry_KeepsTheLegacyCreateBehindTheSwitch_AndNeverPostsTheEndpointItself()
    {
        var js = WithoutComments(QuickEntryJs);

        js.Should().Contain("window.quickAddDayNote(", "the switch-off path is today's call");
        js.Should().NotContain("QuickAddDayNote", "the endpoint is posted by calendar-inline-edit.js only");
        Regex.Matches(js, @"modesOn\(\)").Count.Should().BeGreaterThan(5);
    }

    [Fact]
    public void TheDayNoteOption_IsOneBranchOfQuickEntry_ForTheShiftsCalendarOnly()
    {
        var js = WithoutComments(QuickEntryJs);

        Regex.Matches(js, @"type: 'day-note'").Should().HaveCount(1, "exactly one place builds the option");
        var branch = js.IndexOf("type: 'day-note'", StringComparison.Ordinal);
        js.Substring(Math.Max(0, branch - 600), 600).Should().Contain("isShiftsCalendar()");

        // No other calendar page or script reaches the legacy endpoint.
        var pages = Directory.GetFiles(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Calendar"), "*.cshtml*", SearchOption.AllDirectories);
        pages.Where(p => File.ReadAllText(p).Contains("QuickAddDayNote", StringComparison.Ordinal)).Should().BeEmpty();
        var scripts = Directory.GetFiles(Path.Combine(CssTestHelpers.LocateRepoRoot(), "wwwroot", "js"), "*.js")
            .Where(p => File.ReadAllText(p).Contains("QuickAddDayNote", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();
        scripts.Should().BeEquivalentTo(new[] { "calendar-inline-edit.js" });
    }

    // ---- the old client (NT-66) -------------------------------------------------------------------------------------------------

    [Fact]
    public void TheOldClient_ShowsTheServersOwnMessage_OnA400()
    {
        var js = WithoutComments(InlineEditJs);

        js.Should().Contain("showToast((bad && bad.message) || getErrorMessage('serverError'), 'error');",
            "NT-66: a cached script that still posts QuickAddDayNote tells the user what the gate answered");
        js.Should().Contain("fetch('/Api/Calendar/QuickAddDayNote'");
    }
}
