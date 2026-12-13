using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-04 fix round 1 (U-9): the wording rules of the Cell Notes Hebrew text, pinned so a later edit cannot bring the old forms back.
/// <list type="bullet">
/// <item>No gender-slash forms (<c>התחבר/י</c>, <c>הכותב/ת</c>): the UI addresses the reader in the plural imperative (<c>התחברו</c>)
/// and refers to people neutrally (<c>מי שכתב את ההערה</c>), as the rest of the redesign does.</item>
/// <item>A text that is still in the open editor "stays here" (<c>נשאר כאן</c>); it is not "saved" (<c>נשמר</c>) - saved means on the
/// server, which is the opposite of what these messages say (UI-03b's wording).</item>
/// <item>A Free Text is masculine (a text), a Cell Note feminine (a note): the Free Text history labels are the masculine verbs.</item>
/// <item>The one server-only string (the row fallback) exists in both languages and is NOT handed to the browser.</item>
/// </list>
/// </summary>
public sealed class CellNotesHebrewTextTests
{
    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file))
            .Root!.Elements("data")
            .GroupBy(d => (string)d.Attribute("name")!)
            .ToDictionary(g => g.Key, g => (string)g.Last().Element("value")!);

    private static readonly Dictionary<string, string> He = Resx("SharedResources.he-IL.resx");
    private static readonly Dictionary<string, string> En = Resx("SharedResources.resx");

    private static IEnumerable<KeyValuePair<string, string>> CellNotes() =>
        He.Where(p => p.Key.StartsWith("CellNotes_", StringComparison.Ordinal));

    [Fact]
    public void NoCellNotesHebrewText_UsesAGenderSlashForm()
    {
        var offenders = CellNotes()
            .Where(p => Regex.IsMatch(p.Value, @"[א-ת]/[א-ת]"))
            .Select(p => p.Key + " => " + p.Value)
            .ToList();

        offenders.Should().BeEmpty("the Hebrew text addresses people in the plural imperative or neutrally, never with a slash");
    }

    [Theory]
    [InlineData("CellNotes_ErrSignedOut")]
    [InlineData("CellNotes_ErrForbidden")]
    [InlineData("CellNotes_ErrFailed")]
    [InlineData("CellNotes_ErrUnavailable")]
    [InlineData("CellNotes_Gone")]
    public void AMessageAboutTextStillInTheEditor_SaysItStaysHere_NotThatItWasSaved(string key)
    {
        He[key].Should().Contain("נשאר כאן", key);
        He[key].Should().NotContain("נשמר", key);
    }

    [Theory]
    [InlineData("CellNotes_SignedOut", "התחברו")]
    [InlineData("CellNotes_ToastSignedOut", "התחברו")]
    [InlineData("CellNotes_ErrSignedOut", "התחברו")]
    [InlineData("CellNotes_ErrFailed", "נסו")]
    [InlineData("CellNotes_ChangedElsewhere", "תתבקשו")]
    [InlineData("CellNotes_CellGone", "העתיקו")]
    [InlineData("CellNotes_ConfirmDiscardMessage", "תמשיכו")]
    [InlineData("CellNotes_DeletedHidden", "למי שכתב את ההערה")]
    [InlineData("CellNotes_RevModeratorDeleted", "מנהלי הלוח")]
    [InlineData("CellNotes_ConfirmDeleteOther", "מי שכתב אותה")]
    public void TheFormerSlashTexts_NowUseThePluralImperativeOrANeutralPhrase(string key, string expected)
    {
        He[key].Should().Contain(expected, key);
    }

    [Fact]
    public void TheFreeTextHistoryLabels_AreMasculine_AndTheEnglishOnesArePlainVerbs()
    {
        He["CellNotes_FtRevCreated"].Should().Be("נוצר");
        He["CellNotes_FtRevEdited"].Should().Be("נערך");
        He["CellNotes_FtRevCleared"].Should().Be("נוקה");
        He["CellNotes_FtRevRestored"].Should().Be("שוחזר");
        He["CellNotes_FtRevUnknown"].Should().Be("שונה");
        En["CellNotes_FtRevCreated"].Should().Be("Created");
        En["CellNotes_FtRevUnknown"].Should().Be("Changed");
    }

    [Fact]
    public void TheRowFallback_ExistsInBothLanguages_AndIsServerOnly()
    {
        En["CellNotes_RowUnavailable"].Should().NotBeNullOrWhiteSpace();
        He["CellNotes_RowUnavailable"].Should().MatchRegex("[א-ת]");
        var allowlist = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_LocalizationScript.cshtml");
        allowlist.Should().NotContain("CellNotes_RowUnavailable", "the fallback is composed on the server; the browser is never given it");
        CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-cell-notes.js").Should().NotContain("CellNotes_RowUnavailable");
    }
}
