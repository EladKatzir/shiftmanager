using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-04: how the Cell Notes panel is wired into the app — the script is linked ONLY through the switch-guarded assets
/// partial (so with the switch off no page changes by a byte), the services and the two new pages are resolvable from the real
/// container, and every string the script and the Notes page read exists in BOTH languages and in the switch-guarded block of
/// <c>window.AppLocalizer</c> (and nowhere in it with the switch off).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CellNotesWiringTests
{
    private const string Assets = "~/Pages/Shared/_CalendarModeAssets.cshtml";
    private const string Localization = "~/Pages/Shared/_LocalizationScript.cshtml";

    private readonly RazorPartialRenderer _renderer;

    public CellNotesWiringTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static AnnotationConfig Config() => new()
    {
        ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true, UserId = 7
    };

    // ---- the script ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_TheScriptIsLinkedOnce_CacheBusted_AfterTheExpandScript()
    {
        var html = await _renderer.RenderAsync(Assets, Config());

        Regex.Matches(html, "<script src=\"/js/calendar-cell-notes\\.js\\?v=[^\"]+\"></script>").Should().HaveCount(1);
        html.IndexOf("calendar-cell-notes.js", StringComparison.Ordinal)
            .Should().BeGreaterThan(html.IndexOf("calendar-annotation-expand.js", StringComparison.Ordinal),
                "the panel takes marker clicks from the expand script with a window-level capture listener, and looks the other modules up at call time");
    }

    [Fact]
    public async Task SwitchOff_TheAssetsPartialWritesNothing_SoNoPageGainsTheScript()
    {
        var html = await _renderer.RenderAsync<AnnotationConfig?>(Assets, null);

        html.Should().BeEmpty();
    }

    [Fact]
    public void OnlyTheAssetsPartial_LinksTheScript()
    {
        var root = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages");
        var linking = Directory.EnumerateFiles(root, "*.cshtml", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("src=\"~/js/calendar-cell-notes.js\"", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        linking.Should().Equal("_CalendarModeAssets.cshtml");
    }

    // ---- the container ------------------------------------------------------------------------------------------------

    [Fact]
    public void TheLabelService_AndTheTwoNewPages_AreResolvableFromTheRealContainer()
    {
        using var scope = _renderer.Services.CreateScope();
        var services = scope.ServiceProvider;

        services.GetRequiredService<ICellLabelService>().Should().BeOfType<CellLabelService>();
        ActivatorUtilities.CreateInstance<NotesModel>(services).Should().BeAssignableTo<PageModel>();
        ActivatorUtilities.CreateInstance<CellLabelsModel>(services).Should().BeAssignableTo<PageModel>();
    }

    // ---- strings -----------------------------------------------------------------------------------------------------

    private static readonly Regex KeyRead = new(@"L\.(?<key>CellNotes_[A-Za-z0-9]+)\b", RegexOptions.Compiled);

    private static string[] ScriptKeys() =>
        KeyRead.Matches(CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-cell-notes.js"))
            .Select(m => m.Groups["key"].Value).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToArray();

    /// <summary>Keys the Notes page (server side) reads through the localizer.</summary>
    private static readonly string[] PageKeys = { "CellNotes_Title", "CellNotes_BackToCalendar", "CellNotes_ReadOnly" };

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file))
            .Root!.Elements("data")
            .GroupBy(d => (string)d.Attribute("name")!)
            .ToDictionary(g => g.Key, g => (string)g.Last().Element("value")!);

    [Fact]
    public void TheScript_ReadsTheKeysItIsKnownToNeed()
    {
        var keys = ScriptKeys();

        keys.Length.Should().BeGreaterThan(60);
        keys.Should().Contain(new[] { "CellNotes_Title", "CellNotes_AddNote", "CellNotes_ConfirmDeleteTitle", "CellNotes_FromTab", "CellNotes_ToastAlreadyGone" });
    }

    [Fact]
    public void EveryKey_ExistsOnceInBothResxFiles_WithAHebrewTextThatIsNotTheEnglishOne()
    {
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var names = XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file)).Root!.Elements("data")
                .Select(d => (string)d.Attribute("name")!).ToList();
            names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).Should().BeEmpty($"{file} has no duplicate key");
        }

        var en = Resx("SharedResources.resx");
        var he = Resx("SharedResources.he-IL.resx");
        foreach (var key in ScriptKeys().Concat(PageKeys).Distinct())
        {
            en.Should().ContainKey(key);
            he.Should().ContainKey(key);
            en[key].Should().NotBeNullOrWhiteSpace(key);
            he[key].Should().NotBeNullOrWhiteSpace(key);
            Regex.IsMatch(he[key], "[֐-׿]").Should().BeTrue($"{key}: the Hebrew text is Hebrew");
            he[key].Should().NotBe(en[key], key);
            Regex.Matches(he[key], @"\{\d\}").Select(m => m.Value).Should().Equal(Regex.Matches(en[key], @"\{\d\}").Select(m => m.Value),
                $"{key}: the same placeholders in both languages");
        }
    }

    [Fact]
    public void TheEnglishFallbacksInTheScript_AreTheResxEnglishTexts()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-cell-notes.js");
        var en = Resx("SharedResources.resx");

        foreach (Match m in Regex.Matches(js, @"L\.(?<key>CellNotes_[A-Za-z0-9]+) \|\| '(?<text>(?:[^'\\]|\\.)*)'"))
            en[m.Groups["key"].Value].Should().Be(m.Groups["text"].Value.Replace("\\'", "'", StringComparison.Ordinal),
                $"{m.Groups["key"].Value}: the in-script fallback and the resx say the same thing");
    }

    [Fact]
    public void TheAllowlist_HasEveryScriptKey_InsideTheSwitchGuardedBlock_AndNowhereElse()
    {
        var text = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_LocalizationScript.cshtml");
        var guardAt = text.IndexOf("@if (await AnnotationFeature.IsEnabledAsync())", StringComparison.Ordinal);
        guardAt.Should().BeGreaterThan(0);
        var blockEnd = text.IndexOf("</text>", guardAt, StringComparison.Ordinal);
        var inside = text[guardAt..blockEnd];
        var outside = text[..guardAt] + text[blockEnd..];

        foreach (var key in ScriptKeys())
        {
            Regex.IsMatch(inside, "\"" + key + "\": @Html\\.Raw\\(System\\.Text\\.Json\\.JsonSerializer\\.Serialize\\(Localizer\\[\"" + key + "\"\\]\\.Value\\)\\),")
                .Should().BeTrue($"{key} is in the guarded block, shaped like every entry");
            outside.Should().NotContain("\"" + key + "\"", "the keys exist only while the switch is on");
        }
    }

    [Theory]
    [InlineData("en-US", "Notes", "Add note")]
    [InlineData("he-IL", "הערות", "הוספת הערה")]
    public async Task SwitchOn_TheKeysAreThere_LocalizedForTheViewer(string culture, string title, string addNote)
    {
        var html = await RenderLocalizationAsync(switchOn: true, CultureInfo.GetCultureInfo(culture));

        foreach (var key in ScriptKeys())
            html.Should().MatchRegex("\"" + key + "\": \"[^\"]+\"", "key '{0}' must be in window.AppLocalizer", key);
        html.Should().Contain("\"CellNotes_Title\": " + JsonSerializer.Serialize(title))
            .And.Contain("\"CellNotes_AddNote\": " + JsonSerializer.Serialize(addNote));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task SwitchOff_NoCellNotesKeyIsPresent(string culture)
    {
        var html = await RenderLocalizationAsync(switchOn: false, CultureInfo.GetCultureInfo(culture));

        html.Should().NotContain("CellNotes_");
    }

    private async Task<string> RenderLocalizationAsync(bool switchOn, CultureInfo culture)
    {
        await SetSwitchAsync(switchOn);
        try
        {
            return await _renderer.RenderAsync<object?>(Localization, null, culture);
        }
        finally
        {
            if (switchOn)
                await SetSwitchAsync(false);
        }
    }

    private async Task SetSwitchAsync(bool on)
    {
        using var scope = _renderer.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IFeatureFlagService>()
            .SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, on);
    }
}
