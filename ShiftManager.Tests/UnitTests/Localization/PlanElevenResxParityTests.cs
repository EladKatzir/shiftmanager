using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// Plan 11 (A.5): the strings of the colour work exist in BOTH resx files with a real translation: present, not blank, Hebrew different from the
/// English and written in Hebrew letters, and never "חברה" / "חברות" (Hebrew for a company is "דסק", the rule of the app). Batch A1 owns the Blueprints
/// and Help keys below, batch A2 the colour key's group name; the keys of the later batches of the plan are added to this class by the batches that introduce them.
/// </summary>
public sealed class PlanElevenResxParityTests
{
    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> En = Resx("SharedResources.resx");
    private static readonly Dictionary<string, string> He = Resx("SharedResources.he-IL.resx");

    public static TheoryData<string> BatchA1Keys() => new()
    {
        "Blueprints_Color", "Blueprints_NoColor", "Blueprints_ColorHint", "Blueprints_EditColor", "Modal_EditShiftTypeColor",
        "Blueprints_ColorOnlyCustom", "Blueprints_InvalidColor", "Blueprints_ColorPreview", "Blueprints_ColorPreviewTextIs",
        "Blueprints_ColorPreviewContrast", "Blueprints_ColorTextBlack", "Blueprints_ColorTextWhite", "Blueprints_ColorCloseToLight",
        "Blueprints_ColorCloseToDark", "Blueprints_ColorPreviewNone", "Blueprints_ColorPreviewNamePlaceholder", "Blueprints_ColorPreviewPerson",
        "Help_FAQ_ShiftTypeColor_Q", "Help_FAQ_ShiftTypeColor_A",
    };

    /// <summary>Batch A2: the name of the colour key group on the Shifts, My Desk and Team toolbars ("Shift type colors" / "צבעי סוגי משמרת").</summary>
    public static TheoryData<string> BatchA2Keys() => new() { "Calendar_ShiftTypeLegend_Aria" };

    /// <summary>Batch B3: the words of the automatic audit rows (the Action label and its three operations, the cap row), of the before/after table of the
    /// details view, and of the audit pages' "hide automatic records" filter with its note.</summary>
    public static TheoryData<string> BatchB3Keys() => new()
    {
        "AuditAuto_Label", "AuditAuto_Added", "AuditAuto_Modified", "AuditAuto_Deleted", "AuditAuto_BulkLabel",
        "AuditDetails_Field", "AuditDetails_Before", "AuditDetails_After", "AuditDetails_Redacted", "AuditDetails_Truncated",
        "AuditLog_HideAutomatic", "AuditLog_AutoCaptureNote",
        "AuditDetails_NoChangesRecorded",
    };

    [Theory]
    [MemberData(nameof(BatchA1Keys))]
    [MemberData(nameof(BatchA2Keys))]
    [MemberData(nameof(BatchB3Keys))]
    public void TheKey_IsInBothLanguages_TranslatedAndWithoutTheWordCompany(string key)
    {
        En.Should().ContainKey(key);
        He.Should().ContainKey(key);
        En[key].Should().NotBeNullOrWhiteSpace($"{key} needs an English value");
        He[key].Should().NotBeNullOrWhiteSpace($"{key} needs a Hebrew value");
        He[key].Should().NotBe(En[key], $"{key} must be translated, not copied");
        He[key].Should().MatchRegex("[֐-׿]", $"{key} HE must contain Hebrew");
        He[key].Should().NotContain("חברה").And.NotContain("חברות", "Hebrew for a company is דסק");
    }


    // Review of A1 (round 1): the Help answer says what is true and uses the words of the app. A shift type added from the Schedule Table can be coloured
    // later in Blueprints like any custom shift type the person may edit (no "molecule mode"); the Hebrew names the table as the app does
    // (טבלת השיבוצים), and says "פס צבעוני בצד" and "באותו חלון אפשר גם להסיר את הצבע".
    [Theory]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "en", "A shift type added from the Schedule Table starts without a color; you can color it later in Shift Blueprints, like any custom shift type you may edit.")]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "he", "סוג משמרת שנוסף מטבלת השיבוצים מתחיל בלי צבע; אפשר לצבוע אותו אחר כך בתבניות משמרת, כמו כל סוג משמרת מותאם שמותר לכם לערוך.")]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "he", "פס צבעוני בצד")]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "he", "באותו חלון אפשר גם להסיר את הצבע")]
    [InlineData("AuditAction_ShiftTypeColorChanged", "he", "שינוי צבע סוג משמרת")]
    // Review of B3 (owner sign-off): the note names BOTH ideas - a bulk operation is one summary row, and a mass update or delete is not recorded change by change.
    [InlineData("AuditLog_AutoCaptureNote", "en", "Changes made by bulk operations appear as one summary row; mass updates and deletes are not recorded change by change.")]
    [InlineData("AuditLog_AutoCaptureNote", "he", "שינויים שנעשו בפעולות מרוכזות מופיעים כשורת סיכום אחת; עדכונים ומחיקות המוניים אינם נרשמים שינוי אחר שינוי.")]
    public void TheWording_SaysWhatTheReviewAsked(string key, string lang, string text)
        => (lang == "en" ? En : He)[key].Should().Contain(text);

    [Theory]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "en", "molecule")]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "he", "מולקולה")]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "he", "קצה צבעוני")]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "he", "אותו חלון מסיר")]
    [InlineData("Help_FAQ_ShiftTypeColor_A", "he", "טבלת המשמרות")]
    [InlineData("AuditAction_ShiftTypeColorChanged", "he", "צבע סוג משמרת שונה")]
    public void TheWording_DropsWhatTheReviewRejected(string key, string lang, string text)
        => (lang == "en" ? En : He)[key].Should().NotContain(text);
}
