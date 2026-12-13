using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// LEG-02: the strings the legacy overview note ("C") details popover (calendar-assignment-details.js) reads from
/// <c>window.AppLocalizer</c>. One key is new (<c>LegacyNote_EditorNotRecorded</c>: nobody records who last edited a
/// legacy overview note); three words already existed in both resx files and are only added to the switch-on part of
/// the allowlist (<c>LastUpdated</c>, <c>CreatedBy</c>, <c>EditNote</c>). With the switch off
/// <c>_LocalizationScript.cshtml</c> writes exactly the bytes it always wrote (<see cref="LocalizationScriptSwitchTests"/>
/// pins them); <see cref="JsLocalizationAllowlistTests"/> already fails a key the JS reads that is not on the allowlist.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LegacyNoteCLocalizationTests
{
    private const string Partial = "~/Pages/Shared/_LocalizationScript.cshtml";

    private static readonly string[] NewKeys = { "LegacyNote_EditorNotRecorded" };
    private static readonly string[] ReusedKeys = { "LastUpdated", "CreatedBy", "EditNote" };
    private static string[] AllKeys => NewKeys.Concat(ReusedKeys).ToArray();

    private readonly RazorPartialRenderer _renderer;

    public LegacyNoteCLocalizationTests(RazorPartialRenderer renderer) => _renderer = renderer;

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

        foreach (var key in AllKeys)
        {
            en.Should().ContainKey(key);
            he.Should().ContainKey(key);
            en[key].Should().NotBeNullOrWhiteSpace();
            he[key].Should().NotBeNullOrWhiteSpace();
            he[key].Should().NotBe(en[key], $"'{key}' needs a Hebrew value of its own");
            he[key].Should().MatchRegex("[֐-׿]", $"'{key}' in he-IL must contain Hebrew");
            he[key].Should().NotContain("חברה", "the Hebrew for Company is דסק");
        }
    }

    [Fact]
    public void TheNewKey_IsAddedOnce_JustBeforeTheLegacyNoteBlock_OfEachResx()
    {
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var names = XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file)).Root!
                .Elements("data").Select(d => (string)d.Attribute("name")!).ToList();
            foreach (var key in NewKeys)
                names.Count(n => n == key).Should().Be(1, $"{file}: '{key}' must not be duplicated");
            var at = names.IndexOf("LegacyNote_WrittenBy");
            at.Should().BeGreaterThan(0);
            names[(at - NewKeys.Length)..at].Should().Equal(NewKeys, $"{file}: the new keys sit directly before LegacyNote_WrittenBy");
        }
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
    public async Task WithTheSwitchOff_NoneOfTheKeysIsWritten(string culture)
    {
        var html = await RenderAsync(false, culture);

        foreach (var key in AllKeys)
            html.Should().NotContain("\"" + key + "\":", $"'{key}' is switch-on only: the partial is rendered on every page");
    }

    [Theory]
    [InlineData("en-US", "SharedResources.resx")]
    [InlineData("he-IL", "SharedResources.he-IL.resx")]
    public async Task WithTheSwitchOn_EveryKeyIsWritten_WithItsLocalizedValue(string culture, string resx)
    {
        var values = Resx(resx);

        var html = await RenderAsync(true, culture);

        foreach (var key in AllKeys)
            html.Should().Contain("\"" + key + "\": " + JsonSerializer.Serialize(values[key]),
                $"'{key}' must reach window.AppLocalizer in {culture}");
    }
}
