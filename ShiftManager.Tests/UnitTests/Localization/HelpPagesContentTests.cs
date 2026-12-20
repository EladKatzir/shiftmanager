using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// PT-HELP (6.2.x): the in-app Help (/My/Help and its sub-pages) describes what the app does now. These tests pin that
/// (1) every text key a Help page uses exists, non-empty, in BOTH resx files; (2) the 6.2.0 topics (Free Text and notes,
/// modes, tab levels, Draft clashes, Legacy notes, tabs set-up, Hide from my calendar, Edit name, digest, sidebar rules,
/// housekeeping, backups) are answered on a Help page in both languages; (3) the answers quote the labels the UI really
/// shows (the same resx values), so a label rename makes the Help fail here instead of silently drifting; and (4) the
/// tab answers no longer describe the retired model (a "Main" tab, set-up in Blueprints, one tab per desk).
/// </summary>
public sealed class HelpPagesContentTests
{
    private static string Root => CssTestHelpers.LocateRepoRoot();

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Load(Path.Combine(Root, "Resources", file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "", StringComparer.Ordinal);

    private static readonly Dictionary<string, string> En = Resx("SharedResources.resx");
    private static readonly Dictionary<string, string> He = Resx("SharedResources.he-IL.resx");

    private static readonly string[] HelpPages =
        { "Help", "HelpCalendar", "HelpGettingStarted", "HelpNavigation", "HelpRoles", "HelpAdmin" };

    private static string PageSource(string page) => File.ReadAllText(Path.Combine(Root, "Pages", "My", page + ".cshtml"));

    private static HashSet<string> KeysUsedBy(string source) =>
        Regex.Matches(source, @"<loc\s+key=""(?<k>[^""]+)""|Localizer\[""(?<k>[^""]+)""\]")
            .Select(m => m.Groups["k"].Value).ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> AllHelpKeys =
        HelpPages.SelectMany(p => KeysUsedBy(PageSource(p))).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void EveryKeyAHelpPageUses_ExistsNonEmpty_InBothLanguages()
    {
        AllHelpKeys.Should().NotBeEmpty();
        var missing = AllHelpKeys.Where(k => !En.TryGetValue(k, out var e) || string.IsNullOrWhiteSpace(e)
            || !He.TryGetValue(k, out var h) || string.IsNullOrWhiteSpace(h)).ToList();
        missing.Should().BeEmpty("every Help text needs an English and a Hebrew value");
    }

    // The 6.2.0 topics: a question and an answer, used by a Help page, translated (Hebrew differs from English).
    [Theory]
    [InlineData("Help_FAQ_NotesWhat")]
    [InlineData("Help_FAQ_NotesWho")]
    [InlineData("Help_FAQ_NotesModes")]
    [InlineData("Help_FAQ_NotesKeys")]
    [InlineData("Help_FAQ_NotesTabLevels")]
    [InlineData("Help_FAQ_NotesHistory")]
    [InlineData("Help_FAQ_NotesDraft")]
    [InlineData("Help_FAQ_NotesLegacy")]
    [InlineData("Help_FAQ_NotesNotify")]
    [InlineData("Help_FAQ_TabsCreate")]
    [InlineData("Help_FAQ_TabsShiftTypes")]
    [InlineData("Help_FAQ_TabsCategories")]
    [InlineData("Help_FAQ_HideShiftType")]
    [InlineData("Help_FAQ_EditShiftTypeName")]
    [InlineData("Help_FAQ_ShiftTypeColor")]
    [InlineData("Help_FAQ_DailyDigest")]
    [InlineData("Help_Admin_SidebarRules")]
    [InlineData("Help_Admin_Housekeeping")]
    [InlineData("Help_Admin_Backups")]
    public void A620Topic_IsAnsweredOnAHelpPage_InBothLanguages(string stem)
    {
        foreach (var key in new[] { stem + "_Q", stem + "_A" })
        {
            AllHelpKeys.Should().Contain(key, $"{key} must be shown by a Help page");
            En.Should().ContainKey(key);
            He.Should().ContainKey(key);
            He[key].Should().NotBe(En[key], $"{key} must be translated");
            Regex.IsMatch(He[key], @"[֐-׿]").Should().BeTrue($"{key} HE must be Hebrew");
        }
    }

    // Justice redesign B6 (plan 9.4): the Justice Help. Beyond "a Help page shows it, in both languages" each answer must say what it is about
    // (the Justice answers name the two ideas the redesign is built on: comparing two periods and a group's fair share) and must quote the labels
    // the user really sees (the same resx values, in each language), so a renamed control fails here instead of leaving the Help describing a
    // button that is gone.
    private static readonly Dictionary<string, (string En, string He)[]> JusticeAnswerWords = new(StringComparer.Ordinal)
    {
        ["Help_Cal_Justice"] = [("compare", "השוואה"), ("fair share", "חלק הוגן")],
        ["Help_Admin_Justice"] = [("compare", "השוואה"), ("fair share", "חלק הוגן")],
        ["Help_Admin_OnCallPool"] = [("pool", "מאגר")],
    };

    private static readonly Dictionary<string, string[]> JusticeAnswerLabels = new(StringComparer.Ordinal)
    {
        ["Help_Cal_Justice"] =
        [
            "Justice_Panel_Button", "Justice_Tab_Shifts", "Justice_Tab_Chores", "Justice_Tab_OnCall", "Justice_Rows_People", "Justice_Rows_Desks",
            "Justice_Basis_BySize", "Justice_Basis_EqualShare", "Justice_Compare_Label", "Justice_Panel_WhereToFocus", "Justice_Panel_MakeItReal",
            "Justice_Panel_OpenFullView", "Week", "Justice_Period_TwoWeeks", "Month", "Custom",
        ],
        ["Help_Admin_Justice"] =
        [
            "Nav2_Insights", "Analytics", "Justice_Tab_Shifts", "Justice_Tab_Chores", "Justice_Tab_OnCall", "Week", "Justice_Period_TwoWeeks", "Month", "Custom",
            "Justice_Rows_People", "Justice_Rows_Desks", "Justice_FairnessBasis", "Justice_Basis_BySize", "Justice_Basis_EqualShare", "Justice_Compare_Label",
            "Justice_ExportCsv",
        ],
        ["Help_Admin_OnCallPool"] =
        [
            "Nav2_People", "Users_OnCallPool", "Edit", "Button_Save", "Justice_NotCounted_Label", "Users_OnCallPool_OfficerOnly", "Nav2_Insights",
        ],
    };

    [Theory]
    [InlineData("Help_Cal_Justice")]
    [InlineData("Help_Admin_Justice")]
    [InlineData("Help_Admin_OnCallPool")]
    public void A630Topic_IsAnsweredOnAHelpPage_InBothLanguages(string stem)
    {
        foreach (var key in new[] { stem + "_Q", stem + "_A" })
        {
            AllHelpKeys.Should().Contain(key, $"{key} must be shown by a Help page");
            En.Should().ContainKey(key);
            He.Should().ContainKey(key);
            He[key].Should().NotBe(En[key], $"{key} must be translated");
            Regex.IsMatch(He[key], @"[֐-׿]").Should().BeTrue($"{key} HE must be Hebrew");
        }

        var answer = stem + "_A";
        foreach (var (en, he) in JusticeAnswerWords[stem])
        {
            En[answer].Should().ContainEquivalentOf(en, $"{answer} EN must speak of \"{en}\"");
            He[answer].Should().Contain(he, $"{answer} HE must speak of \"{he}\"");
        }

        foreach (var label in JusticeAnswerLabels[stem])
        {
            En[answer].Should().Contain(En[label].Trim(), $"{answer} EN quotes the {label} label");
            He[answer].Should().Contain(He[label].Trim(), $"{answer} HE quotes the {label} label");
        }
    }

    // Review of B6 (fix round 1): the Help states what the table really does, in both languages. The calendar drawer's "tag" floor names all three units
    // (on-call as well as shifts and chores); the full page's tick sits at the fair share on a group row and at the average on a people row.
    [Theory]
    [InlineData("Help_Cal_Justice", "2 days of on-call", "יומיים של כוננויות")]
    [InlineData("Help_Admin_Justice", "a tick at the fair share on group rows and at the average on people rows", "בחלק ההוגן בשורות של קבוצות ובממוצע בשורות של אנשים")]
    public void A630Justice_StatesTheFloorAndTheTick_AsTheTableShipsThem(string stem, string en, string he)
    {
        En[stem + "_A"].Should().Contain(en, $"{stem}_A EN");
        He[stem + "_A"].Should().Contain(he, $"{stem}_A HE");
    }

    // Review of B6 (fix round 1): three Hebrew sentences of the Justice Help read as translations of the English. Each row names the calque that must
    // be gone and the natural wording that replaces it.
    [Theory]
    [InlineData("Help_Cal_Justice", "ביצע או תוכנן לו", "למי יש יותר, או פחות, עבודה שבוצעה או מתוכננת")]
    [InlineData("Help_Admin_Justice", "גורם לו לעקוב אחר", "קובע אותו לפי מספר האנשים")]
    [InlineData("Help_Admin_Justice", "פתחו את תובנות ▸ אנליטיקה לדף", "כדי להגיע לדף צדק המלא פתחו את")]
    public void A630Justice_HebrewReadsAsHebrew_NotAsATranslation(string stem, string calque, string natural)
    {
        He[stem + "_A"].Should().NotContain(calque, $"{stem}_A HE is a calque of the English");
        He[stem + "_A"].Should().Contain(natural, $"{stem}_A HE");
    }

    [Fact]
    public void TheNotesSection_IsOnTheHelpHub()
    {
        KeysUsedBy(PageSource("Help")).Should().Contain("Help_Section_Notes");
        En.Should().ContainKey("Help_Section_Notes");
        He.Should().ContainKey("Help_Section_Notes");
    }

    // The answers quote the labels the user sees: the same resx values (both languages), not a paraphrase.
    [Theory]
    [InlineData("Help_FAQ_NotesModes_A", "CalendarMode_Regular")]
    [InlineData("Help_FAQ_NotesModes_A", "QuickEntry_Toggle")]
    [InlineData("Help_FAQ_NotesModes_A", "CalendarMode_FreeText")]
    [InlineData("Help_FAQ_NotesModes_A", "CalAccess_EditFreeText")]
    [InlineData("Help_FAQ_NotesTabLevels_A", "FreeText_Level_Calendar")]
    [InlineData("Help_FAQ_NotesTabLevels_A", "CalendarTab_Group_ThisTab")]
    [InlineData("Help_FAQ_NotesTabLevels_A", "Calendar_Tab_All")]
    [InlineData("Help_FAQ_NotesHistory_A", "CellNotes_RestoreVersion")]
    [InlineData("Help_FAQ_NotesDraft_A", "DraftClash_KeepLive")]
    [InlineData("Help_FAQ_NotesDraft_A", "DraftClash_UseDraft")]
    [InlineData("Help_FAQ_NotesLegacy_A", "Annotation_LegacyNote")]
    [InlineData("Help_FAQ_NotesNotify_A", "CalendarNotify_Action")]
    [InlineData("Help_FAQ_NotesWho_A", "Grant_WriteOverviewNotes")]
    [InlineData("Help_FAQ_DraftMode_A", "Draft_Enter")]
    [InlineData("Help_FAQ_DraftMode_A", "Draft_Commit")]
    [InlineData("Help_FAQ_TabsCreate_A", "Nav2_Tabs")]
    [InlineData("Help_FAQ_TabsCreate_A", "Tabs_AddTab")]
    [InlineData("Help_FAQ_TabsCreate_A", "Tabs_NameEn")]
    [InlineData("Help_FAQ_TabsCreate_A", "Tabs_NameHe")]
    [InlineData("Help_FAQ_ManageTabs_A", "Grant_ManageCalendarTabs")]
    [InlineData("Help_FAQ_ManageTabs_A", "Tabs_Hide")]
    [InlineData("Help_FAQ_TabsShiftTypes_A", "Blueprints_HideFromMyCalendar")]
    [InlineData("Help_FAQ_TabsShiftTypes_A", "JustMine")]
    [InlineData("Help_FAQ_HideShiftType_A", "Blueprints_HideFromMyCalendar")]
    [InlineData("Help_FAQ_HideShiftType_A", "Blueprints_ShowOnMyCalendar")]
    [InlineData("Help_FAQ_EditShiftTypeName_A", "Blueprints_EditName")]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "Blueprints_EditColor")]
    [InlineData("Help_FAQ_Notifications_A", "NotifPrefs_Quiet")]
    [InlineData("Help_FAQ_Notifications_A", "NotifPrefs_Title")]
    [InlineData("Help_FAQ_DailyDigest_A", "My_Settings")]
    [InlineData("Help_Admin_SidebarRules_A", "Nav2_SidebarRules")]
    [InlineData("Help_Admin_SidebarRules_A", "SidebarRules_PreviewTitle")]
    [InlineData("Help_Admin_Housekeeping_A", "Nav2_Housekeeping")]
    [InlineData("Help_Admin_Backups_A", "Nav2_Backup")]
    [InlineData("Help_FAQ_ViewSchedule_A", "JustMine")]
    public void AnAnswer_QuotesTheUiLabel_InBothLanguages(string answerKey, string uiLabelKey)
    {
        En[answerKey].Should().Contain(En[uiLabelKey].Trim(), $"{answerKey} EN quotes the {uiLabelKey} label");
        He[answerKey].Should().Contain(He[uiLabelKey].Trim(), $"{answerKey} HE quotes the {uiLabelKey} label");
    }

    // The tab model changed in 2026-07 (molecule + job type views, set up on their own page, a desk on many tabs, a
    // synthetic "All" view): the old answers described a "Main" tab, set-up in Blueprints and one tab per desk.
    [Theory]
    [InlineData("Help_FAQ_WhatAreTabs_A")]
    [InlineData("Help_FAQ_SwitchTabs_A")]
    [InlineData("Help_FAQ_ManageTabs_A")]
    public void TheTabAnswers_NoLongerDescribeTheRetiredModel(string key)
    {
        En[key].Should().NotContain("Main").And.NotContain("at most one tab").And.NotContain("Blueprints, pick");
        He[key].Should().NotContain("ראשי").And.NotContain("לשונית אחת לכל היותר");
    }

    [Fact]
    public void TheTabsSection_HoldsTheSetUpAnswers_SoLeadsAndAssignersSeeThem()
    {
        // The Management section is shown to a few roles only; the people who manage tabs (Leads, Assigners) are not
        // all among them, so the tab set-up answers live in the Calendar Tabs section that everyone sees.
        var hub = PageSource("Help");
        var tabs = hub.IndexOf("Help_Section_Tabs", StringComparison.Ordinal);
        var next = hub.IndexOf("help-section__title", tabs, StringComparison.Ordinal);
        tabs.Should().BePositive();
        var section = next > 0 ? hub[tabs..next] : hub[tabs..];
        section.Should().Contain("Help_FAQ_ManageTabs_Q").And.Contain("Help_FAQ_TabsCreate_Q").And.Contain("Help_FAQ_TabsShiftTypes_Q");
    }

    // A Help text names a permission by its display name ("Manage On-Call"), never by its internal key (ManageOnDuty).
    [Fact]
    public void NoHelpText_ShowsAnInternalPermissionKey()
    {
        var seed = File.ReadAllText(Path.Combine(Root, "Data", "SeedData", "GrantTypeSeed.cs"));
        var grantKeys = Regex.Matches(seed, @"Key = ""(?<k>[A-Za-z]+)""").Select(m => m.Groups["k"].Value).ToHashSet(StringComparer.Ordinal);
        grantKeys.Should().Contain("ManageOnDuty");
        var offenders = AllHelpKeys
            .SelectMany(k => new[] { (k, En[k]), (k, He[k]) })
            .Where(x => grantKeys.Any(g => Regex.IsMatch(x.Item2, @"\b" + g + @"\b")))
            .Select(x => x.k).Distinct().ToList();
        offenders.Should().BeEmpty("users see the permission's display name, not its key");
    }

    // Hebrew "Company" is דסק: a Help text that speaks of desks / companies in English says דסק in Hebrew, never חברה / חברות.
    [Fact]
    public void NoHelpText_CallsADeskACompany_InHebrew()
    {
        var offenders = AllHelpKeys
            .Where(k => En.TryGetValue(k, out var e) && Regex.IsMatch(e, @"\b(desk|compan)", RegexOptions.IgnoreCase))
            .Where(k => !He[k].Contains("דסק", StringComparison.Ordinal)
                || Regex.IsMatch(He[k], @"(^|[\s""(])(ה|ל|מ|ב)?חבר(ה|ות)(\s|$|[.,;:)""])"))
            .ToList();
        offenders.Should().BeEmpty("Company is דסק in Hebrew");
    }
}
