using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// Plan 11, C1 gap 8: Hebrew wording of the calendar tabs. Company is דסק (the off-tab warning said "מהחברות"), and the pill that
/// shows the whole calendar is "הכל" everywhere (two admin strings spelled it "הכול"). The exact Hebrew of every key C1 adds or
/// changes is pinned here, which the parity test (present, non-empty, different from English) cannot catch.
/// </summary>
public sealed class TabsHebrewWordingTests
{
    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "", StringComparer.Ordinal);

    private static readonly Dictionary<string, string> He = Resx("SharedResources.he-IL.resx");

    [Fact]
    public void NoTabsOrCalendarTabHebrewValue_CallsADeskACompany()
    {
        var tabKeys = He.Keys.Where(k => k.StartsWith("Tabs_", StringComparison.Ordinal) || k.StartsWith("CalendarTab_", StringComparison.Ordinal)).ToList();
        tabKeys.Should().NotBeEmpty();

        var offenders = tabKeys
            .Where(k => He[k].Contains("חברה", StringComparison.Ordinal) || He[k].Contains("חברות", StringComparison.Ordinal))
            .ToList();

        offenders.Should().BeEmpty("Company is דסק in Hebrew");
    }

    [Fact]
    public void TheAllPill_AndTheTwoAdminStringsAboutIt_AllSayHaKol()
    {
        He["Calendar_Tab_All"].Should().Be("הכל");
        foreach (var key in new[] { "Tabs_CoverageWarning", "Tabs_PreviewHint" })
        {
            He[key].Should().Contain("\"הכל\"", $"{key} names the pill the way the pill is spelled");
            He[key].Should().NotContain("הכול", $"{key} must not spell the pill another way");
        }
    }

    [Fact]
    public void TheTwoTabHelpAnswers_UseTheNaturalHebrewPhrasing()
    {
        var manage = He["Help_FAQ_ManageTabs_A"];
        manage.Should().Contain("למקום הקודם או למקום הבא ברצועה").And.NotContain("מוקדם או מאוחר יותר");

        var types = He["Help_FAQ_TabsShiftTypes_A"];
        types.Should().Contain("ברמת אזור ששייכים לאזור של המולקולה, גם אם").And.NotContain("אפילו אם");
        types.Should().Contain("בין סוגי משמרת בעלי אותו שם").And.NotContain("בין משמרות בעלות אותו שם");
    }

    [Fact]
    public void EveryNewOrChangedC1Key_HasItsExactHebrewText()
    {
        var expected = new Dictionary<string, string>
        {
            ["CalendarTab_OffTabWarning"] = "משתמש זה אינו מהדסקים של לשונית זו.",
            ["Tabs_AlwaysOnNote"] = "מוצג תמיד בכל הלשוניות",
            ["Tabs_MoveEarlier"] = "הזזה למקום הקודם",
            ["Tabs_MoveLater"] = "הזזה למקום הבא",
            ["Tabs_Hide"] = "הסתרה",
            ["Tabs_Show"] = "הצגה",
            ["Tabs_HiddenBadge"] = "מוסתרת",
            ["Tabs_DeleteConfirmNotes"] = "{0} הערות לוח שנכתבו בלשונית זו יישארו, לקריאה בלבד, בתצוגת הכל.",
            ["AuditAction_ShiftTabMoved"] = "לשונית הוזזה",
            ["AuditAction_ShiftTabHidden"] = "לשונית הוסתרה",
            ["AuditAction_ShiftTabShown"] = "לשונית הוצגה שוב",
            ["AuditAction_ShiftTabCreated"] = "לשונית נוצרה",
            ["AuditAction_ShiftTabUpdated"] = "לשונית עודכנה",
            ["AuditAction_ShiftTabDeleted"] = "לשונית נמחקה",
            ["AuditEntity_ShiftTab"] = "לשונית לוח",
        };

        foreach (var (key, text) in expected)
        {
            He.Should().ContainKey(key);
            He[key].Should().Be(text, key);
        }
    }
}
