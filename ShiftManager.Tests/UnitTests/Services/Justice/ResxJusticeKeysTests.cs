using System.Xml.Linq;
using FluentAssertions;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// All resx work of the Justice redesign lands in B1 (plan section 5.6): the new keys and the value updates, both
/// languages, so no later batch edits the resx files except Help and the clean-up in B6. These are five plain facts, not a
/// theory per key, so the case count stays fixed. The <c>Help_*</c> rows of the table are pinned by
/// <c>HelpPagesContentTests</c> in B6 and are not here. EN / HE key parity and placeholder parity are checked for the whole
/// file by <c>LocalizationDriftTests</c>.
/// </summary>
public class ResxJusticeKeysTests
{
    /// <summary>The new keys of plan section 5.6 (everything but Help): key, English, Hebrew.</summary>
    private static readonly (string Key, string En, string He)[] NewKeys =
    {
        ("Justice_NoScope", "You have no molecule or area to view here.", "אין לך מולקולה או אזור לצפייה כאן."),
        ("Justice_Tab_Shifts", "Shifts", "משמרות"),
        ("Justice_Tab_Chores", "Chores", "תורנויות"),
        ("Justice_Tab_OnCall", "On-call", "כוננויות"),
        ("Justice_Tabs_Aria", "Justice views", "תצוגות צדק"),
        ("Justice_Period_TwoWeeks", "Two weeks", "שבועיים"),
        ("Justice_Period_Capped", "The range was shortened to {0} days.", "הטווח קוצר ל־{0} ימים."),
        ("Justice_Bucket_Other", "Other", "אחר"),
        ("Justice_Col_Hours", "Hours", "שעות"),
        ("Justice_Col_Days", "Days", "ימים"),
        ("Justice_Col_PerPerson", "Hours per person", "שעות לאדם"),
        ("Justice_Average", "Average", "ממוצע"),
        ("Justice_Col_AverageDays", "Average (days)", "ממוצע (ימים)"),
        ("Justice_TotalCell_Aria", "{0} in total: {1} done, {2} planned", "סה״כ {0}: {1} בוצעו, {2} מתוכננים"),
        ("Justice_Chip_Over_Aria", "{0} above the average", "{0} מעל הממוצע"),
        ("Justice_Chip_Under_Aria", "{0} below the average", "{0} מתחת לממוצע"),
        ("Justice_Chip_Over_Group_Aria", "{0} above its fair share", "{0} מעל החלק ההוגן"),
        ("Justice_Chip_Under_Group_Aria", "{0} below its fair share", "{0} מתחת לחלק ההוגן"),
        ("Justice_Summary_NoPeople", "No one to compare in this view.", "אין את מי להשוות בתצוגה זו."),
        ("Justice_Summary_TooFew", "Too few people to compare ({0}).", "מעט מדי אנשים להשוואה ({0})."),
        ("Justice_Summary_Even", "Everyone is close to the average ({0}).", "כולם קרובים לממוצע ({0})."),
        ("Justice_Summary_Over", "Above the average ({0}): {1}.", "מעל הממוצע ({0}): {1}."),
        ("Justice_Summary_Under", "Below the average ({0}): {1}.", "מתחת לממוצע ({0}): {1}."),
        ("Justice_Summary_AndMore", "and {0} more", "ועוד {0}"),
        ("Justice_Row_Expand_Aria", "Show details for {0}", "הצגת פירוט עבור {0}"),
        ("Justice_Row_ShiftTypes", "Shift types", "סוגי משמרות"),
        ("Justice_NoJobType", "No job type", "ללא סוג עבודה"),
        ("Justice_NotDoingChores", "Not doing chores ({0}) · not in the average", "לא משתתפים בתורנויות ({0}) · לא נכללים בממוצע"),
        ("Justice_NotDoingChores_Label", "Not doing chores", "לא משתתף/ת בתורנויות"),
        ("Justice_NoChoreDoers", "No one here does chores", "אף אחד כאן לא משתתף בתורנויות"),
        ("Justice_NotCounted", "Not counted ({0}) · switched off for this duty", "לא נספרים ({0}) · הוצאו מהמאגר של כוננות זו"),
        ("Justice_NotCounted_Label", "Switched off", "הוצא/ה מהמאגר"),
        ("Justice_OnCall_EmptyPool", "No one is in the pool for {0} yet. Assigning someone, or ticking them on the Users page, adds them.", "עדיין אין אף אחד במאגר של {0}. שיבוץ של מישהו, או סימון בדף המשתמשים, מוסיף אותו."),
        ("Justice_Level_JobTypes", "Job types", "סוגי עבודה"),
        ("Justice_Level_Molecules", "Molecules", "מולקולות"),
        ("Justice_Level_Desks", "Desks", "דסקים"),
        ("Justice_Breadcrumb_Aria", "Where you are", "מיקום נוכחי"),
        ("Justice_Breadcrumb_All", "All job types", "כל סוגי העבודה"),
        ("Justice_Panel_FewestFirst", "Fewest vs the average first", "הכי מעט ביחס לממוצע — ראשונים"),
        ("Justice_Panel_OutsideAverage", "Not counted in this average", "לא נכללים בממוצע הזה"),
        ("Justice_Panel_AverageNow", "Average {0} → {1}", "ממוצע {0} ← {1}"),
        ("Justice_Panel_TotalNow", "Total {0} → {1}", "סה״כ {0} ← {1}"),
        ("Justice_Panel_AfterThis", "after this", "אחרי השיבוץ"),
        ("Justice_Panel_FocusOwnArea", "Gaps are listed for your own area only.", "פערים מוצגים רק עבור האזור שלך."),
        ("Justice_LockedGroup_Label", "{0} people · you can't open this molecule", "{0} אנשים · אין לך גישה לפתוח מולקולה זו"),
        ("Justice_Rows_Label", "Show", "הצגה"),
        ("Justice_Rows_People", "People", "אנשים"),
        ("Justice_Rows_Desks", "Desks", "דסקים"),
        ("Justice_Rows_AllDesks", "All desks", "כל הדסקים"),
        ("Justice_Rows_DeskCaption", "People of {0}, compared with the whole molecule", "אנשי {0}, בהשוואה למולקולה כולה"),
        ("Justice_NoShiftDoers", "No one here does these shifts", "אף אחד כאן לא משובץ למשמרות אלה"),
        ("Justice_Basis_BySize_Help", "Each group's fair share follows its number of eligible people.", "החלק ההוגן של כל קבוצה נקבע לפי מספר האנשים שיכולים לבצע את העבודה בה."),
        ("Justice_Basis_EqualShare_Help", "Each group is expected to carry the same total, whatever its size.", "כל קבוצה צפויה לשאת אותו סך, בלי קשר לגודלה."),
        ("Justice_Basis_PersonNote", "Each row is one person, so everyone is compared with the same average.", "כל שורה היא אדם אחד, ולכן כולם מושווים לאותו ממוצע."),
        ("Justice_Col_Eligible", "Eligible people", "משתתפים"),
        ("Justice_Col_ChoreDoers", "Chore-doers", "משתתפים בתורנויות"),
        ("Justice_Col_ChoreCount", "Chores", "מספר תורנויות"),
        ("Justice_Col_PerPersonCount", "Per person", "לאדם"),
        ("Justice_Col_FairShare", "Fair share", "חלק הוגן"),
        ("Justice_Col_Difference", "Difference", "הפרש"),
        ("Justice_Col_Percent", "%", "%"),
        ("Justice_Col_Then", "Then", "קודם"),
        ("Justice_Col_Change", "Change", "שינוי"),
        ("Justice_Col_ThenPerPerson", "Then per person", "קודם לאדם"),
        ("Justice_SortBy", "Sort by", "מיון לפי"),
        ("Justice_Compare_Label", "Compare with", "השוואה עם"),
        ("Justice_Compare_None", "No comparison", "ללא השוואה"),
        ("Justice_Compare_Previous", "Previous period", "התקופה הקודמת"),
        ("Justice_Compare_MonthEarlier", "Same dates a month earlier", "אותם תאריכים חודש קודם"),
        ("Justice_Compare_Custom", "Custom dates", "תאריכים לבחירה"),
        ("Justice_Compare_Active", "Compared with {0}–{1}", "בהשוואה ל־{0}–{1}"),
        ("Justice_Compare_Clear", "Clear the comparison", "ביטול ההשוואה"),
        ("Justice_Compare_AverageCaption", "Average then {0} → now {1}", "ממוצע קודם {0} ← עכשיו {1}"),
        ("Justice_Compare_FairShareCaption", "Fair share then {0} → now {1}", "חלק הוגן קודם {0} ← עכשיו {1}"),
        ("Justice_Compare_PerPersonCaption", "Per person then {0} → now {1}", "לאדם קודם {0} ← עכשיו {1}"),
        ("Justice_Compare_Line", "then {0} → now {1} ({2})", "קודם {0} ← עכשיו {1} ({2})"),
        ("Justice_Compare_LengthNote", "The two periods differ in length ({0} vs {1} days); totals are not scaled.", "התקופות שונות באורכן ({0} לעומת {1} ימים); הסכומים אינם מותאמים."),
        ("Justice_Compare_SameGroup", "Both periods count today's eligible people.", "שתי התקופות סופרות את מי שזמין היום."),
        ("Justice_Summary_Even_Group", "Every group is close to its fair share.", "כל הקבוצות קרובות לחלק ההוגן שלהן."),
        ("Justice_Summary_NoWork", "Nothing was done or planned in this period.", "לא בוצעה ולא תוכננה עבודה בתקופה זו."),
        ("Justice_Summary_OneGroup", "Only one group here, so there is nothing to compare it with.", "יש כאן קבוצה אחת בלבד, ולכן אין למה להשוות אותה."),
        ("Justice_Summary_Over_Group", "Above their fair share: {0}.", "מעל החלק ההוגן: {0}."),
        ("Justice_Summary_Under_Group", "Below their fair share: {0}.", "מתחת לחלק ההוגן: {0}."),
        ("Justice_Short_Avg", "avg {0}", "ממוצע {0}"),
        ("Justice_Short_FairShare", "fair share {0}", "חלק הוגן {0}"),
        ("Justice_Short_Each", "{0} each", "{0} לאדם"),
        ("Justice_Short_People", "{0} people", "{0} אנשים"),
        ("Justice_Short_Days", "{0} days", "{0} ימים"),
        ("Justice_Short_Chores", "({0} chores)", "({0} תורנויות)"),
        ("Users_OnCallPool", "On-call pool", "מאגר כוננות"),
        ("Users_OnCallPool_Hint", "Who is counted for each duty type. Assigning a duty adds the person automatically.", "מי נספר בכל סוג כוננות. שיבוץ לכוננות מוסיף את האדם אוטומטית."),
        ("Users_OnCallPool_Title", "On-call pool for {0}", "מאגר כוננות עבור {0}"),
        ("Users_OnCallPool_None", "Not in any pool", "לא בשום מאגר"),
        ("Users_OnCallPool_OfficerOnly", "Officers only", "לקצינים בלבד"),
        ("Users_OnCallPool_Saved", "On-call pool updated for {0}", "מאגר הכוננות עודכן עבור {0}"),
        ("Error_OnCallPool_OfficerOnly", "{0} is for officers only.", "{0} מיועד לקצינים בלבד."),
        ("Error_OnCallPool_UnknownType", "Unknown duty type.", "סוג כוננות לא מוכר."),
        ("AuditAction_OnCallPoolChanged", "On-call pool changed", "מאגר הכוננות שונה")
    };

    /// <summary>
    /// Final fix wave (the whole-branch review): keys added after the plan table, so the plan-table count above stays what the plan says.
    /// M5: the sentences the preview shows for the codes of the helper's 200-JSON errors (never the code itself). M4: the accessible name of a row's pool Edit button.
    /// </summary>
    private static readonly (string Key, string En, string He)[] FinalFixKeys =
    {
        ("Justice_Panel_Err_NoScope", "You don't have access to this part of the data.", "אין גישה לחלק הזה של הנתונים."),
        ("Justice_Panel_Err_NoInstance", "This shift no longer exists. Refresh the calendar and try again.", "המשמרת הזו כבר לא קיימת. רעננו את לוח השנה ונסו שוב."),
        ("Justice_Panel_Err_OutOfArea", "This is outside the area you can see.", "זה מחוץ לאזור הצפייה שלכם."),
        ("Users_OnCallPool_EditFor", "Edit on-call pool for {0}", "עריכה: מאגר הכוננות של {0}")
    };

    /// <summary>Existing keys whose value changes in B1 (plan sections 4.8 and 5.6).</summary>
    private static readonly (string Key, string En, string He)[] UpdatedValues =
    {
        ("Justice_Panel_NoHolesChores", "No one below the average has a free day in this period.", "אין בתקופה זו מישהו מתחת לממוצע עם יום פנוי."),
        ("Justice_Panel_NoHolesOnDuty", "Every on-call day in this period is covered.", "כל ימי הכוננות בתקופה זו מאוישים."),
        ("Justice_Subtitle", "Who is above or below the average of the people who could do the work.", "מי מעל או מתחת לממוצע של מי שיכלו לבצע את העבודה."),
        ("Justice_LockBadge_Title", "You can't open this molecule or desk.", "אין לך גישה לפתוח מולקולה או דסק זה."),
        ("Justice_Basis_BySize", "By size", "לפי גודל")
    };

    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj")))
                dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("ShiftManager.csproj not found above " + AppContext.BaseDirectory);
        }
    }

    private static Dictionary<string, string> Load(string file)
        => XDocument.Load(Path.Combine(RepoRoot, "Resources", file)).Root!.Elements("data")
            .Where(d => d.Attribute("name") != null)
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")?.Value ?? string.Empty, StringComparer.Ordinal);

    private static readonly Lazy<Dictionary<string, string>> En = new(() => Load("SharedResources.resx"));
    private static readonly Lazy<Dictionary<string, string>> He = new(() => Load("SharedResources.he-IL.resx"));

    [Fact]
    public void EveryNewKey_IsInTheEnglishFile_NonEmpty_WithTheAgreedText()
    {
        var wrong = NewKeys
            .Where(k => !En.Value.TryGetValue(k.Key, out var v) || string.IsNullOrWhiteSpace(v) || v != k.En)
            .Select(k => k.Key).ToList();

        NewKeys.Should().HaveCount(98, "the plan table has 98 non-Help rows");
        wrong.Should().BeEmpty("these keys are missing, empty or differ from the plan text in SharedResources.resx");
    }

    [Fact]
    public void EveryNewKey_IsInTheHebrewFile_NonEmpty_WithTheAgreedText()
    {
        var wrong = NewKeys
            .Where(k => !He.Value.TryGetValue(k.Key, out var v) || string.IsNullOrWhiteSpace(v) || v != k.He)
            .Select(k => k.Key).ToList();

        wrong.Should().BeEmpty("these keys are missing, empty or differ from the plan text in SharedResources.he-IL.resx");
    }

    [Fact]
    public void TheUpdatedValues_AreTheNewText_InBothLanguages()
    {
        foreach (var (key, en, he) in UpdatedValues)
        {
            En.Value.Should().ContainKey(key);
            He.Value.Should().ContainKey(key);
            En.Value[key].Should().Be(en, $"EN {key}");
            He.Value[key].Should().Be(he, $"HE {key}");
        }
        // The one the control, Help and the release notes share: "By size" / "\u05DC\u05E4\u05D9 \u05D2\u05D5\u05D3\u05DC" (was "By team size").
        En.Value["Justice_Basis_BySize"].Should().Be("By size");
        He.Value["Justice_Basis_BySize"].Should().Be("\u05DC\u05E4\u05D9 \u05D2\u05D5\u05D3\u05DC");
        // The old Hebrew of the on-call empty text said "chores" (\u05EA\u05D5\u05E8\u05E0\u05D5\u05D9\u05D5\u05EA); it must not any more.
        He.Value["Justice_Panel_NoHolesOnDuty"].Should().NotContain("\u05EA\u05D5\u05E8\u05E0\u05D5\u05D9\u05D5\u05EA");
    }

    [Fact]
    public void TheFinalFixKeys_AreInBothFiles_WithTheAgreedText_AndTheSamePlaceholders()
    {
        foreach (var (key, en, he) in FinalFixKeys)
        {
            En.Value.Should().ContainKey(key);
            He.Value.Should().ContainKey(key);
            En.Value[key].Should().Be(en, $"EN {key}");
            He.Value[key].Should().Be(he, $"HE {key}");
            System.Text.RegularExpressions.Regex.Matches(En.Value[key], @"\{\d+\}").Count
                .Should().Be(System.Text.RegularExpressions.Regex.Matches(He.Value[key], @"\{\d+\}").Count, $"{key} has the same placeholders in both languages");
            He.Value[key].Should().NotContain("\u05D7\u05D1\u05E8\u05D4", "Hebrew 'Company' is desk, never the word for company");
        }
    }

    /// <summary>
    /// Final fix closeout (reviewer minors): the Hebrew of the new sentences talks the way the neighbouring Justice strings do (impersonal, or a plural imperative:
    /// "לא ניתן לטעון...", "נסו שוב"), never the singular "אין לך"; the shift calendar is "לוח השנה" (the panel's duty-type sentence says so), not "היומן"; and the
    /// accessible name of the pool Edit button contains its visible label (WCAG 2.5.3 Label in Name): "עריכה" / "Edit".
    /// </summary>
    [Fact]
    public void TheFinalFixKeys_AddressTheReaderLikeTheirNeighbours_AndTheEditNameContainsTheVisibleLabel()
    {
        foreach (var key in new[] { "Justice_Panel_Err_NoScope", "Justice_Panel_Err_NoInstance", "Justice_Panel_Err_OutOfArea" })
        {
            He.Value[key].Should().NotContain("\u05D0\u05D9\u05DF \u05DC\u05DA", $"{key}: no singular address");
            He.Value[key].Should().NotContain("\u05D4\u05D9\u05D5\u05DE\u05DF", $"{key}: the calendar is \u05DC\u05D5\u05D7 \u05D4\u05E9\u05E0\u05D4, not \u05D4\u05D9\u05D5\u05DE\u05DF");
        }
        He.Value["Users_OnCallPool_EditFor"].Should().Contain(He.Value["Edit"], "the accessible name contains the visible label");
        En.Value["Users_OnCallPool_EditFor"].Should().Contain(En.Value["Edit"]);
    }

    [Fact]
    public void HebrewStringsAboutDesks_UseDesk_NeverCompany()
    {
        const string desk = "\u05D3\u05E1\u05E7";            // the Hebrew word for desk
        const string company = "\u05D7\u05D1\u05E8\u05D4";     // the Hebrew word for company (not used for a Company)
        var all = NewKeys.Concat(UpdatedValues).ToList();

        var deskKeys = all.Where(k => k.En.Contains("desk", StringComparison.OrdinalIgnoreCase)).ToList();
        deskKeys.Should().NotBeEmpty();
        deskKeys.Where(k => !He.Value[k.Key].Contains(desk)).Select(k => k.Key)
            .Should().BeEmpty("a Hebrew string that is about a desk says desk");
        all.Where(k => He.Value[k.Key].Contains(company)).Select(k => k.Key)
            .Should().BeEmpty("Hebrew 'Company' is desk, never the word for company");
    }

    [Fact]
    public void NoHebrewValueOfANewKey_ContainsARightArrow_AndEveryEnglishArrowBecomesALeftArrow()
    {
        // The right arrow does not mirror in a right-to-left sentence; the left arrow is the one that points from "then" to "now".
        NewKeys.Where(k => He.Value[k.Key].Contains('\u2192')).Select(k => k.Key)
            .Should().BeEmpty("a Hebrew string must use the left arrow");
        NewKeys.Where(k => k.En.Contains('\u2192')).ToList().Should().NotBeEmpty();
        NewKeys.Where(k => k.En.Contains('\u2192') && !He.Value[k.Key].Contains('\u2190')).Select(k => k.Key)
            .Should().BeEmpty("every then-to-now arrow of an English string is a left arrow in Hebrew");
        UpdatedValues.Where(k => He.Value[k.Key].Contains('\u2192')).Should().BeEmpty();
    }
}
