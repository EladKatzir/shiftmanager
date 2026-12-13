using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// LEG-04: the strings of "Notify relevant people". The ones the browser reads (calendar-annotation-notify.js and the
/// button of the Cell Notes panel) are written by <c>_LocalizationScript.cshtml</c> only while the annotation switch is on;
/// the ones only the server uses (the notification, the mail, the error messages of the two endpoints) are not sent to
/// the page. All of them exist in BOTH resx files with a real translation.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class AnnotationNotifyLocalizationTests
{
    private const string Partial = "~/Pages/Shared/_LocalizationScript.cshtml";

    private static readonly string[] Keys =
    {
        "CalendarNotify_Action", "CalendarNotify_WillNotify", "CalendarNotify_CannotSee", "CalendarNotify_Nobody",
        "CalendarNotify_Channels", "CalendarNotify_Send", "CalendarNotify_Sent", "CalendarNotify_AlreadySent",
        "CalendarNotify_Failed", "CalendarNotify_Partial"
    };

    private static readonly string[] ServerKeys =
    {
        "CalendarNotify_Title", "CalendarNotify_Message", "CalendarNotify_EmailOpen", "CalendarNotify_NoText",
        AnnotationNotifyErrorKeys.NotOffered, AnnotationNotifyErrorKeys.Nothing, AnnotationNotifyErrorKeys.InvalidToken,
        AnnotationNotifyErrorKeys.Stale, AnnotationNotifyErrorKeys.RateLimited
    };

    private readonly RazorPartialRenderer _renderer;

    public AnnotationNotifyLocalizationTests(RazorPartialRenderer renderer) => _renderer = renderer;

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

        foreach (var key in Keys.Concat(ServerKeys))
        {
            en.Should().ContainKey(key);
            he.Should().ContainKey(key);
            en[key].Should().NotBeNullOrWhiteSpace();
            he[key].Should().NotBe(en[key], $"'{key}' needs a Hebrew value of its own");
            he[key].Should().MatchRegex("[\u0590-\u05FF]", $"'{key}' in he-IL must contain Hebrew");
            he[key].Should().NotContain("\u05D7\u05D1\u05E8\u05D4", "the Hebrew 'Company' is the desk word");
        }
    }

    [Fact]
    public void TheKeys_AreOneAppendedBlock_AddedOnce_WithTheSamePlaceholders()
    {
        var all = ServerKeys.Take(4).Concat(ServerKeys.Skip(4)).Concat(Keys).ToArray();
        foreach (var file in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var names = XDocument.Load(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Resources", file)).Root!
                .Elements("data").Select(d => (string)d.Attribute("name")!).ToList();
            foreach (var key in all)
                names.Count(n => n == key).Should().Be(1, $"{file}: '{key}' must not be duplicated");
            names.Skip(names.IndexOf(all[0])).Take(all.Length).Should().Equal(all, $"{file}: one appended block, in order");
        }

        var en = Resx("SharedResources.resx");
        var he = Resx("SharedResources.he-IL.resx");
        foreach (var key in all)
        {
            static string[] Holes(string value) => Regex.Matches(value, @"\{\d+\}").Select(m => m.Value).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToArray();
            Holes(he[key]).Should().Equal(Holes(en[key]), $"'{key}': the same placeholders in both languages");
        }
        Regex.Matches(en["CalendarNotify_Message"], @"\{\d+\}").Should().HaveCount(4, "sender, calendar, date, row");
    }

    [Fact]
    public void TheServerOnlyKeys_AreNotInTheBrowserAllowlist()
    {
        var partial = File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Shared", "_LocalizationScript.cshtml"));
        foreach (var key in ServerKeys)
            partial.Should().NotContain("\"" + key + "\"");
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

        html.Should().NotContain("CalendarNotify_");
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
}
