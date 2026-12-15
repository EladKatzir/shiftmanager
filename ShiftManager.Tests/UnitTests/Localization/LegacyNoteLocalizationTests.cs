using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// LEG-03: the strings the legacy person-note details popover (calendar-assignment-details.js) reads from
/// <c>window.AppLocalizer</c> exist in BOTH resx files with a real translation, and are written by
/// <c>_LocalizationScript.cshtml</c> only while the annotation switch is on (the partial is rendered by the layout on every
/// page; with the switch off it must write exactly the bytes it always wrote — pinned by
/// <see cref="LocalizationScriptSwitchTests"/>). The generic words the popover also uses (Cancel, Delete, Close, Date,
/// Person) are already in the always-on list and are not repeated.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LegacyNoteLocalizationTests
{
    private const string Partial = "~/Pages/Shared/_LocalizationScript.cshtml";

    // The popover is titled with the EXISTING Annotation_LegacyNote string (R126: AC 20 says a person note is "styled as legacy"),
    // so the earlier LegacyNote_Dialog ("Note details") is gone; LegacyNote_DeleteFailed is what the popover says when the page
    // has no deleteTextEntry to call.
    private static readonly string[] Keys =
    {
        "LegacyNote_WrittenBy", "LegacyNote_AddedOn", "LegacyNote_Delete", "LegacyNote_DeleteConfirm", "LegacyNote_LoadFailed",
        "LegacyNote_DeleteFailed"
    };

    private readonly RazorPartialRenderer _renderer;

    public LegacyNoteLocalizationTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static Dictionary<string, string> Resx(string file)
    {
        var path = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file);
        return XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "", StringComparer.Ordinal);
    }

    [Fact]
    public void EveryKey_IsInBothResxFiles_WithARealTranslation()
    {
        var en = Resx("SharedResources.resx");
        var he = Resx("SharedResources.he-IL.resx");

        foreach (var key in Keys)
        {
            en.Should().ContainKey(key);
            he.Should().ContainKey(key);
            en[key].Should().NotBeNullOrWhiteSpace();
            he[key].Should().NotBeNullOrWhiteSpace();
            he[key].Should().NotBe(en[key], $"'{key}' needs a Hebrew value of its own");
            he[key].Should().MatchRegex("[֐-׿]", $"'{key}' in he-IL must contain Hebrew");
        }
    }

    [Fact]
    public void TheKeys_AreAddedOnce_AsOneBlockInEachResx()
    {
        // Was "...AtTheEndOfEachResx": later work appends its own keys after this block (playtest fixes, R175), so the
        // pin is now "each key once, the six together and in order", wherever the block sits.
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var names = XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file)).Root!
                .Elements("data").Select(d => (string)d.Attribute("name")!).ToList();
            foreach (var key in Keys)
                names.Count(n => n == key).Should().Be(1, $"{file}: '{key}' must not be duplicated");
            var start = names.IndexOf(Keys[0]);
            names.Skip(start).Take(Keys.Length).Should().Equal(Keys, $"{file}: the keys stay one block, in order");
        }
    }

    [Fact]
    public void TheHebrewValues_NameTheDeskAsDesk_NotCompany()
    {
        // project rule: the Hebrew "Company" is "דסק" — none of these strings may say "חברה"
        var he = Resx("SharedResources.he-IL.resx");

        foreach (var key in Keys)
            he[key].Should().NotContain("חברה");
    }

    private async Task<string> RenderAsync(bool switchOn, string culture)
    {
        using (var scope = _renderer.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IFeatureFlagService>()
                .SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, switchOn);
        try
        {
            return await _renderer.RenderAsync<object?>(Partial, null, CultureInfo.GetCultureInfo(culture));
        }
        finally
        {
            if (switchOn)
            {
                using var scope = _renderer.Services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IFeatureFlagService>()
                    .SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, false);
            }
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task WithTheSwitchOff_NoKeyIsWritten(string culture)
    {
        var html = await RenderAsync(false, culture);

        html.Should().NotContain("LegacyNote_");
    }

    [Theory]
    [InlineData("en-US", "SharedResources.resx")]
    [InlineData("he-IL", "SharedResources.he-IL.resx")]
    public async Task WithTheSwitchOn_EveryKeyIsWritten_WithItsLocalizedValue(string culture, string resx)
    {
        var values = Resx(resx);

        var html = await RenderAsync(true, culture);

        foreach (var key in Keys)
            html.Should().Contain("\"" + key + "\": " + JsonSerializer.Serialize(values[key]),
                $"'{key}' must reach window.AppLocalizer in {culture}");
    }

    [Fact]
    public void TheEarlierDialogKey_IsGone_FromTheResxFilesTheScriptAndTheModule()
    {
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
            Resx(file).Should().NotContainKey("LegacyNote_Dialog");
        CssTestHelpers.ReadRepoFile("Pages", "Shared", "_LocalizationScript.cshtml").Should().NotContain("LegacyNote_Dialog");
        CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-assignment-details.js").Should().NotContain("LegacyNote_Dialog");
    }

    [Theory]
    [InlineData("en-US", "SharedResources.resx")]
    [InlineData("he-IL", "SharedResources.he-IL.resx")]
    public async Task TheDialogTitle_IsTheExistingLegacyNoteString_WrittenForTheScriptOnlyWithTheSwitchOn(string culture, string resx)
    {
        var value = Resx(resx)["Annotation_LegacyNote"];

        var on = await RenderAsync(true, culture);
        var off = await RenderAsync(false, culture);

        on.Should().Contain("\"Annotation_LegacyNote\": " + JsonSerializer.Serialize(value));
        off.Should().NotContain("Annotation_LegacyNote", "the switch-off script keeps writing exactly its old bytes");
    }

    [Fact]
    public void TheModule_TitlesAPersonNoteWithTheLegacyNoteString()
    {
        var js = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-assignment-details.js");

        js.Should().Contain("L.Annotation_LegacyNote");
    }

    [Fact]
    public void TheKeys_SitInsideTheSwitchOnBlock_BeforeTheLastEntry()
    {
        var source = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_LocalizationScript.cshtml");
        var blockStart = source.IndexOf("@if (await AnnotationFeature.IsEnabledAsync())", StringComparison.Ordinal);
        blockStart.Should().BeGreaterThan(-1);
        var blockEnd = source.IndexOf("</text>", blockStart, StringComparison.Ordinal);
        var block = source[blockStart..blockEnd];

        foreach (var key in Keys)
        {
            Regex.Matches(source, "\"" + key + "\"\\s*:").Count.Should().Be(1, $"'{key}' is listed once");
            block.Should().Contain("\"" + key + "\"");
        }
    }
}
