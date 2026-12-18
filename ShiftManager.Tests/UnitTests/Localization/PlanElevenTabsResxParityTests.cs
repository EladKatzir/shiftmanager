using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// Plan 11, C1 (calendar-tab gaps): every key the batch adds exists in BOTH resx files, non-empty, with a Hebrew value that is not
/// a copy of the English one and never calls a desk a company. Kept in its own file, apart from the A1 / A2 / B3 rows, so the
/// batches merge without a conflict. The two Help answers the batch rewrites are checked here as well.
/// </summary>
public sealed class PlanElevenTabsResxParityTests
{
    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "", StringComparer.Ordinal);

    private static readonly Dictionary<string, string> En = Resx("SharedResources.resx");
    private static readonly Dictionary<string, string> He = Resx("SharedResources.he-IL.resx");

    [Theory]
    [InlineData("Tabs_AlwaysOnNote")]
    [InlineData("Tabs_MoveEarlier")]
    [InlineData("Tabs_MoveLater")]
    [InlineData("Tabs_Hide")]
    [InlineData("Tabs_Show")]
    [InlineData("Tabs_HiddenBadge")]
    [InlineData("Tabs_DeleteConfirmNotes")]
    [InlineData("AuditEntity_ShiftTab")]
    public void TheKey_IsInBothLanguages_TranslatedAndWithoutTheCompanyWord(string key)
    {
        En.Should().ContainKey(key);
        He.Should().ContainKey(key);
        En[key].Should().NotBeNullOrWhiteSpace($"{key} EN");
        He[key].Should().NotBeNullOrWhiteSpace($"{key} HE");
        He[key].Should().NotBe(En[key], $"{key} HE is a translation, not a copy");
        He[key].Should().NotContain("חברה").And.NotContain("חברות", $"{key} HE: Company is דסק");
    }

    [Fact]
    public void TheDeleteNotesSentence_TakesTheCountAsItsOnlyPlaceholder()
    {
        En["Tabs_DeleteConfirmNotes"].Should().Contain("{0}").And.NotContain("{1}");
        He["Tabs_DeleteConfirmNotes"].Should().Contain("{0}").And.NotContain("{1}");
    }

    [Fact]
    public void TheTwoRewrittenHelpAnswers_NoLongerSayWhatIsNotTrueAnyMore()
    {
        // "Tabs ... cannot be reordered" (moving and hiding exist now) and "Area-wide shift types created in another molecule cannot
        // be put on a tab yet" (they can, when they belong to the molecule's area).
        En["Help_FAQ_ManageTabs_A"].Should().NotContain("cannot be reordered").And.Contain(En["Tabs_Hide"]).And.Contain(En["Tabs_Show"]);
        He["Help_FAQ_ManageTabs_A"].Should().NotContain("אי אפשר לשנות את הסדר").And.Contain(He["Tabs_Hide"]).And.Contain(He["Tabs_Show"]);

        En["Help_FAQ_TabsShiftTypes_A"].Should().NotContain("cannot be put on a tab yet");
        He["Help_FAQ_TabsShiftTypes_A"].Should().NotContain("עדיין אי אפשר לשייך ללשונית");

        // the always-on rows are described as they are rendered (a disabled box with the note - never "greyed out and cannot be unticked": that is
        // wrong in Create mode and on a tab that shows everything), and the By User claim is gone
        En["Help_FAQ_TabsShiftTypes_A"].Should().Contain("disabled box").And.Contain(En["Tabs_AlwaysOnNote"]).And.Contain("their tick cannot be changed")
            .And.NotContain("greyed out").And.NotContain(En["ByUser"])
            .And.Contain("show only on that molecule's calendar");
        He["Help_FAQ_TabsShiftTypes_A"].Should().Contain("תיבה לא פעילה").And.Contain(He["Tabs_AlwaysOnNote"]).And.Contain("אי אפשר לשנות את הסימון שלהן")
            .And.NotContain("באפור").And.NotContain(He["ByUser"])
            .And.Contain("מוצגים רק בלוח של אותה מולקולה");
    }
}
