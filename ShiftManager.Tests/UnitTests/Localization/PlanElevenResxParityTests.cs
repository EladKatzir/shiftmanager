using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// Plan 11 (A.5): the strings of the colour work exist in BOTH resx files with a real translation: present, not blank, Hebrew different from the
/// English and written in Hebrew letters, and never "חברה" / "חברות" (Hebrew for a company is "דסק", the rule of the app). Batch A1 owns the Blueprints
/// and Help keys below; the keys of the later batches of the plan are added to this class by the batches that introduce them.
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

    [Theory]
    [MemberData(nameof(BatchA1Keys))]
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
}
