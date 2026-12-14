using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// FX-6: the objectively wrong strings of the HE-1 review (RED rows), fixed without choosing any term the review left to
/// the owner (C42: on-call / chore / palette / discard / moderator names, plural vs singular for the whole feature).
/// RED 1 (<c>QuickEntry_DutyGroup</c>, "Day Shifts" next to "כונניות") is NOT fixed here: both values are written by
/// <c>_LocalizationScript.cshtml</c> with the switch off too, so any change moves the pinned switch-off bytes of every page
/// (<c>LocalizationScriptSwitchTests</c>), and the on-call wording is an owner decision (C42).
/// The tests pin what is objectively checkable: a count that reads right for 1 and for many, no hyphen glued to a
/// Hebrew name, one form of address inside one message, English and Hebrew naming the same thing, and a release note
/// that quotes the labels the user interface really shows.
/// </summary>
public sealed class Fx6HebrewWordingTests
{
    private static string Root => CssTestHelpers.LocateRepoRoot();

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Load(Path.Combine(Root, "Resources", file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "", StringComparer.Ordinal);

    private static readonly Dictionary<string, string> En = Resx("SharedResources.resx");
    private static readonly Dictionary<string, string> He = Resx("SharedResources.he-IL.resx");

    // ---- count agreement (RED 2-4): the number is a figure after a label, never a bare "{0} people / אנשים" --------

    [Theory]
    [InlineData("CalendarNotify_Sent")]
    [InlineData("CalendarNotify_Partial")]
    [InlineData("DraftCommit_NotPublished")]
    public void ACount_ReadsRightForOneAndForMany_InBothLanguages(string key)
    {
        // "{0} people", "{0} אנשים", "{0} הערות" and "ל-{1}" all break at a count of 1 (or end on a bare number).
        Regex.IsMatch(En[key], @"\{\d\}\s+(people|draft notes|notes)\b").Should().BeFalse($"{key} EN has a counted noun");
        Regex.IsMatch(He[key], @"\{\d\}\s+(אנשים|הערות)").Should().BeFalse($"{key} HE has a counted noun");
        Regex.IsMatch(He[key], @"ל-\{\d\}").Should().BeFalse($"{key} HE must not end a phrase on a bare number");
        Regex.Matches(En[key], @"\{\d\}").Select(m => m.Value).Distinct().Should()
            .BeEquivalentTo(Regex.Matches(He[key], @"\{\d\}").Select(m => m.Value).Distinct(), $"{key}: same placeholders");
    }

    // ---- RED 5: no hyphen before a placeholder that holds a Hebrew calendar name ----------------------------------

    [Fact]
    public void TheNotifyMessage_HasNoHyphenBeforeTheCalendarName()
    {
        // {1} is the calendar (and tab) name in the recipient's language: a Hebrew word.
        Regex.IsMatch(He["CalendarNotify_Message"], @"[-־]\{1\}").Should().BeFalse();
        He["CalendarNotify_Message"].Should().Contain("{1}").And.Contain("{2}").And.Contain("{3}").And.Contain("{0}");
    }

    // ---- RED 6-8: one form of address inside one message ---------------------------------------------------------

    // The imperatives of these messages are the plural ones (תמשיכו, תתבקשו, התחברו), pinned by CellNotesHebrewTextTests since
    // UI-04 fix round 1 (U-9), and the feature's own strings use the plural about twice as often as the singular. So the stray
    // singular forms (שלך, שערכת, שהקלדת) went plural; the app-wide choice of the form of address stays the owner's (C42).
    private static readonly string[] SingularMarkers = { "שלך", "שערכת", "שהקלדת", "התחבר", "תמשיך", "תתבקש", "שמור" };
    private static readonly string[] PluralMarkers = { "שלכם", "שערכתם", "שהקלדתם", "התחברו", "תמשיכו", "תתבקשו", "שמרו" };

    private static int Hits(string value, string[] markers) =>
        markers.Count(m => Regex.IsMatch(value, @"(?<![\u05D0-\u05EA])" + m + @"(?![\u05D0-\u05EA])"));

    [Theory]
    [InlineData("CellNotes_ChangedElsewhere")]
    [InlineData("CellNotes_ConfirmDiscardMessage")]
    [InlineData("CellNotes_SignedOut")]
    [InlineData("CellNotes_ErrSignedOut")]
    [InlineData("CellNotes_ToastSignedOut")]
    public void AMessage_UsesOneFormOfAddress_ThePluralItsImperativesAlreadyUse(string key)
    {
        var value = He[key];
        Hits(value, SingularMarkers).Should().Be(0, $"{key} must not mix a singular form into a plural message: {value}");
        Hits(value, PluralMarkers).Should().BeGreaterThan(0, $"{key} keeps the plural address: {value}");
    }

    [Fact]
    public void NoNewStringOfTheFeature_MixesSingularAndPluralAddress()
    {
        var prefixes = new[] { "CellNotes_", "FreeText_", "CalendarNotify_", "Annotation_", "DraftClash_", "DraftCommit_", "CalendarMode_" };
        var keys = He.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToList();
        keys.Should().NotBeEmpty();
        var mixed = keys.Where(k => Hits(He[k], SingularMarkers) > 0 && Hits(He[k], PluralMarkers) > 0).ToList();
        mixed.Should().BeEmpty("one message addresses the reader in one form");
    }

    // ---- RED 9 + the gender slip ------------------------------------------------------------------------------------

    [Fact]
    public void TheSavedLabel_IsALabel_NotTheCommandSaveNow()
    {
        He["FreeText_StoredNow"].Should().NotBe("שמור כעת", "that reads as the command 'Save now'");
        He["FreeText_StoredNow"].Should().Be("השמור כעת");
    }

    [Fact]
    public void TheCommandPaletteQuestion_AgreesInGender()
    {
        He["Help_FAQ_CommandPalette_Q"].Should().Be("מהו לוח הפקודות?", "לוח is masculine");
    }

    [Fact]
    public void TheJsFallbacks_OfTheReworkedCounts_MatchTheResx()
    {
        var notify = File.ReadAllText(Path.Combine(Root, "wwwroot", "js", "calendar-annotation-notify.js"));
        notify.Should().Contain("L.CalendarNotify_Sent || '" + En["CalendarNotify_Sent"] + "'");
        notify.Should().Contain("L.CalendarNotify_Partial || '" + En["CalendarNotify_Partial"] + "'");
        var commit = File.ReadAllText(Path.Combine(Root, "wwwroot", "js", "calendar-draft-commit.js"));
        commit.Should().Contain("t('DraftCommit_NotPublished', '" + En["DraftCommit_NotPublished"] + "')");
    }

    // ---- release notes: the terms of the user interface -------------------------------------------------------------

    private static string ReleaseNotesHe =>
        File.ReadAllText(Path.Combine(Root, "docs", "notes-excel", "release", "RELEASE_NOTES.he.md"));

    [Theory]
    [InlineData("מקצה", "the role is 'משבץ' (Role_Assigner)")]
    [InlineData("מקצים", "the role is 'משבץ' (Role_Assigner)")]
    [InlineData("מנחים", "the UI says 'מנהלי הלוח'")]
    [InlineData("טיהור", "the UI says 'מחיקת נתונים' / 'ניקוי'")]
    [InlineData("\"חשיפה\"", "the button is 'הצג מפתח'")]
    [InlineData("כתיבת הערות סקירה", "the grant is 'הערות לוח תקציר'")]
    [InlineData("הלוח עודכן", "the title is 'לוח השנה עודכן'")]
    [InlineData("עם התווית \"הלוח הזה\"", "no such label")]
    [InlineData("\"הוספת הערת יום\"", "the button is 'הוסף הערת יום'")]
    public void TheHebrewReleaseNotes_DoNotUseATermTheUserInterfaceDoesNotShow(string term, string why)
    {
        ReleaseNotesHe.Should().NotContain(term, why);
    }

    [Fact]
    public void TheHebrewReleaseNotes_QuoteLabelsThatExistInTheHebrewResx()
    {
        var notes = ReleaseNotesHe;
        var labels = new[]
        {
            He["Grant_WriteOverviewNotes"], He["Grant_AssignShifts"], He["Grant_AssignChores"], He["QuickEntry_AddDayNote"],
            He["ApiKey_RevealButton"], He["Annotation_ReloadPrompt_Title"], He["Role_Assigner"], He["FreeText_Level_SharedCalendar"]
        };
        foreach (var label in labels)
            notes.Should().Contain("\"" + label + "\"", $"the notes quote the real label '{label}'");
        notes.Should().Contain("מנהלי הלוח");
        notes.Should().Contain("מחיקת נתונים");
    }
}
