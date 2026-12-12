using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// UI-02: how the pieces are connected. The behaviour of each piece has its own tests; these guard the seams a render
/// test cannot see — the pages link the stylesheet from their <c>Styles</c> section (and only with the switch on), the
/// grid component is built with the loader, the new strings exist in both languages and reach <c>window.AppLocalizer</c>
/// only with the switch on, and the client script never builds annotation markup.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarAnnotationWiringTests
{
    private static readonly string[] NewKeys =
    {
        "Annotation_NotesCount", "Annotation_ShowText", "Annotation_EditText", "Annotation_Draft", "Annotation_RemovedTab",
        "Annotation_FromAll", "Annotation_FromTabs", "Annotation_ContextIndicator", "Annotation_PopoverFailed"
    };

    private readonly RazorPartialRenderer _renderer;

    public CalendarAnnotationWiringTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static string Page(string name) => CssTestHelpers.ReadRepoFile("Pages", "Calendar", name + ".cshtml");

    // ---- the pages ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Shifts")]
    [InlineData("Chores")]
    [InlineData("OnCall")]
    [InlineData("Overview")]
    [InlineData("Team")]
    public void EachCalendarPage_LinksTheStylesheetFromItsStylesSection_WithTheModeConfig(string page)
    {
        var text = Page(page);

        Regex.IsMatch(text, @"@section Styles \{.*?<partial name=""_CalendarAnnotationStyles"" model=""modeConfig"" />.*?\}",
            RegexOptions.Singleline).Should().BeTrue($"{page} must link calendar-annotations.css from the head, with the switch");
    }

    [Theory]
    [InlineData("Shifts", true)]
    [InlineData("Chores", true)]
    [InlineData("OnCall", true)]
    [InlineData("Overview", false)]
    [InlineData("Team", false)]
    public void TheGridPages_HandTheirLevelToTheGrid_OverviewAndTeamLoadTheirOwnLater(string page, bool mergesConfig)
    {
        Page(page).Contains("CalendarData.AnnotationConfig = modeConfig", StringComparison.Ordinal).Should().Be(mergesConfig);
    }

    [Fact]
    public void TheModeAssets_WriteTheTwoScripts_AndNoStylesheet()
    {
        var text = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_CalendarModeAssets.cshtml");

        text.Should().Contain("/js/calendar-modes.js").And.Contain("/js/calendar-annotation-expand.js");
        text.Should().NotContain("calendar-annotations.css", "the stylesheet moved to the page's Styles section (head)");
    }

    [Fact]
    public async Task TheStylesPartial_LinksTheStylesheetCacheBusted_OnlyForANonNullModel()
    {
        var on = await _renderer.RenderAsync("~/Pages/Shared/_CalendarAnnotationStyles.cshtml",
            new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true });
        var off = await _renderer.RenderAsync<AnnotationConfig?>("~/Pages/Shared/_CalendarAnnotationStyles.cshtml", null);

        on.Should().MatchRegex("<link rel=\"stylesheet\" href=\"/css/calendar-annotations\\.css\\?v=[^\"]+\" />");
        off.Should().BeEmpty();
    }

    // ---- the services ------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheNewServices_AreRegistered_AndTheGridComponentGetsTheLoader()
    {
        using var scope = _renderer.Services.CreateScope();
        var provider = scope.ServiceProvider;

        provider.GetRequiredService<ICalendarAnnotationGridBuilder>().Should().BeOfType<CalendarAnnotationGridBuilder>();
        provider.GetRequiredService<ICellAnnotationHtmlRenderer>().Should().BeOfType<CellAnnotationHtmlRenderer>();

        var component = ActivatorUtilities.CreateInstance<ExcelCalendarTableViewComponent>(provider);
        typeof(ExcelCalendarTableViewComponent).GetField("_annotationGrid", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(component).Should().NotBeNull("with a null loader a switched-on grid would silently draw no annotations");
    }

    // ---- the strings -------------------------------------------------------------------------------------------------------

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file)).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string)e.Element("value")!, StringComparer.Ordinal);

    [Fact]
    public void TheNewKeys_ExistInBothLanguages_WithRealTranslations()
    {
        var english = Resx("SharedResources.resx");
        var hebrew = Resx("SharedResources.he-IL.resx");

        foreach (var key in NewKeys)
        {
            english.Should().ContainKey(key);
            hebrew.Should().ContainKey(key);
            english[key].Should().NotBeNullOrWhiteSpace();
            Regex.IsMatch(hebrew[key], "[֐-׿]").Should().BeTrue($"{key} must be translated, not copied");
            Regex.IsMatch(english[key], "[֐-׿]").Should().BeFalse(key);
        }
        english["Annotation_NotesCount"].Should().Contain("{0}");
        hebrew["Annotation_NotesCount"].Should().Contain("{0}");
        english["Annotation_FromTabs"].Should().Contain("{0}");
        hebrew["Annotation_FromTabs"].Should().Contain("{0}");
    }

    private async Task<string> LocalizationScriptAsync(bool switchOn, string culture)
    {
        using (var scope = _renderer.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IFeatureFlagService>().SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, switchOn);
        try
        {
            return await _renderer.RenderAsync<object?>("~/Pages/Shared/_LocalizationScript.cshtml", null, CultureInfo.GetCultureInfo(culture));
        }
        finally
        {
            if (switchOn)
            {
                using var scope = _renderer.Services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IFeatureFlagService>().SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, false);
            }
        }
    }

    [Theory]
    [InlineData("en-US", "Show full text")]
    [InlineData("he-IL", null)]
    public async Task WithTheSwitchOn_ThePopoverKeysReachTheClient(string culture, string? english)
    {
        var html = await LocalizationScriptAsync(switchOn: true, culture);

        html.Should().MatchRegex("\"Annotation_PopoverFailed\": \"[^\"]+\"").And.MatchRegex("\"Annotation_ShowText\": \"[^\"]+\"");
        if (english is not null)
            html.Should().Contain($"\"Annotation_ShowText\": \"{english}\"");
    }

    [Fact]
    public async Task WithTheSwitchOff_NoAnnotationKeyIsWritten()
    {
        var html = await LocalizationScriptAsync(switchOn: false, "en-US");

        html.Should().NotContain("Annotation_");
    }

    // ---- the client script -------------------------------------------------------------------------------------------------

    [Fact]
    public void TheExpandScript_NeverBuildsMarkupFromText_AndNeverPutsServerTextInAnAttributeOfItsOwnMaking()
    {
        var js = Regex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-expand.js"), @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);

        foreach (var forbidden in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "createContextualFragment", "eval(", "new Function" })
            js.Should().NotContain(forbidden, "server text goes in through textContent only (05 §9: JS never builds annotation markup)");
        js.Should().Contain("textContent");
    }

    [Fact]
    public void TheExpandScript_ReadsEveryLocalizedStringFromTheAllowlist()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-expand.js");
        var script = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_LocalizationScript.cshtml");

        foreach (var key in Regex.Matches(js, @"\bL\.([A-Za-z0-9_]+)").Select(m => m.Groups[1].Value).Distinct())
            script.Should().Contain($"\"{key}\":", $"the script reads L.{key}; it must be in window.AppLocalizer");
    }
}
