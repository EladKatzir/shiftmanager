using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// EVT-04 fix round 1 (review I-1): <c>_LocalizationScript.cshtml</c> is rendered by the layout on EVERY page, so the
/// ten keys the assignment-details popover reads (<c>window.AppLocalizer</c>) must exist only while the annotation
/// switch (<c>FF_CALENDAR_ANNOTATIONS</c>) is on; with it off the partial must write exactly the bytes it wrote
/// before EVT-04 (BASE 5816d0f). The switch-off bytes are pinned as SHA-256 hashes captured from the BASE partial,
/// in both UI languages (the values are localized, so each language is its own byte string).
///
/// The switch is the real one: the shared app host's global flag row, set through <see cref="IFeatureFlagService"/>
/// and put back to off afterwards (the flag is seeded disabled; the collection runs one test at a time).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LocalizationScriptSwitchTests
{
    private const string Partial = "~/Pages/Shared/_LocalizationScript.cshtml";

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    /// <summary>SHA-256 of the BASE partial's output (CRLF folded to LF), en-US.</summary>
    internal const string PinEnglish = "0447090539AEC5B6EB2D57ADBF986EA0B5F4EA5CC682D28347D09C69A7588EE1";

    /// <summary>SHA-256 of the BASE partial's output (CRLF folded to LF), he-IL.</summary>
    internal const string PinHebrew = "07E884D87DC29C7C30443650866188B50FFD99969298FEF70C70A9A0AA62A468";

    // The keys EVT-04 adds, with the resx key whose value each one carries (the JS property name equals the key).
    private static readonly string[] DetailsKeys =
    {
        "Assignee", "Trainee", "Note", "Shift", "Chore", "OnDuty", "Loading",
        "AssignmentDetails_Dialog", "AssignmentDetails_NoNote", "AssignmentDetails_LoadFailed"
    };

    private readonly RazorPartialRenderer _renderer;

    public LocalizationScriptSwitchTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static string Sha(string html) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html.Replace("\r\n", "\n", StringComparison.Ordinal))));

    private async Task SetSwitchAsync(bool on)
    {
        using var scope = _renderer.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IFeatureFlagService>()
            .SetFlagAsync(FeatureFlagSeed.Flags.CalendarAnnotations, on);
    }

    private async Task<string> RenderAsync(bool switchOn, CultureInfo culture)
    {
        await SetSwitchAsync(switchOn);
        try
        {
            return await _renderer.RenderAsync<object?>(Partial, null, culture);
        }
        finally
        {
            if (switchOn)
                await SetSwitchAsync(false);
        }
    }

    [Theory]
    [InlineData("en-US", PinEnglish)]
    [InlineData("he-IL", PinHebrew)]
    public async Task WithTheSwitchOff_ThePartialWritesExactlyTheBytesItWroteAtBase(string culture, string pin)
    {
        var html = await RenderAsync(switchOn: false, CultureInfo.GetCultureInfo(culture));

        var actual = Sha(html);
        (actual == pin).Should().BeTrue("the switch-off localization script must stay byte-identical to BASE; actual SHA-256 = {0}", actual);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task WithTheSwitchOff_NoKeyOfTheDetailsPopoverIsPresent(string culture)
    {
        var html = await RenderAsync(switchOn: false, CultureInfo.GetCultureInfo(culture));

        html.Should().NotContain("AssignmentDetails_")
            .And.NotContain("\"Assignee\"").And.NotContain("\"OnDuty\"").And.NotContain("\"Loading\"");
    }

    [Theory]
    [InlineData("en-US", "Assignment details", "No note", "The details could not be loaded.")]
    [InlineData("he-IL", "פרטי שיבוץ", "אין הערה", "לא ניתן לטעון את הפרטים.")]
    public async Task WithTheSwitchOn_TheDetailsKeysAreThere_WithTheirLocalizedValues(string culture, string dialog, string noNote,
        string loadFailed)
    {
        var html = await RenderAsync(switchOn: true, CultureInfo.GetCultureInfo(culture));

        foreach (var key in DetailsKeys)
            html.Should().MatchRegex("\"" + key + "\": \"[^\"]+\"", "key '{0}' must be in window.AppLocalizer", key);
        html.Should().Contain("\"AssignmentDetails_Dialog\": " + JsonSerializer.Serialize(dialog))
            .And.Contain("\"AssignmentDetails_NoNote\": " + JsonSerializer.Serialize(noNote))
            .And.Contain("\"AssignmentDetails_LoadFailed\": " + JsonSerializer.Serialize(loadFailed));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task WithTheSwitchOn_TheObjectLiteralStaysWellFormed_EveryEntryButTheLastEndsWithAComma(string culture)
    {
        var html = await RenderAsync(switchOn: true, CultureInfo.GetCultureInfo(culture));

        var body = Regex.Match(html, @"window\.AppLocalizer = \{(?<body>.*?)\r?\n\s*\};", RegexOptions.Singleline);
        body.Success.Should().BeTrue();
        var entries = body.Groups["body"].Value
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('"'))
            .ToList();

        entries.Should().NotBeEmpty();
        entries.Take(entries.Count - 1).Should().OnlyContain(line => line.EndsWith(','), "a comma separates every entry from the next");
        entries[^1].Should().NotEndWith(",", "a trailing comma is not valid before the closing brace in older engines");
        entries.Select(line => Regex.Match(line, "^\"([A-Za-z0-9_]+)\"").Groups[1].Value)
            .GroupBy(name => name).Where(g => g.Count() > 1).Select(g => g.Key)
            .Should().BeEmpty("a duplicated name silently overwrites itself");
    }

    [Fact]
    public async Task TheSwitchIsLeftOffAfterTheTests()
    {
        await RenderAsync(switchOn: true, English);

        using var scope = _renderer.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<ShiftManager.Services.Annotations.IAnnotationFeature>().IsEnabledAsync())
            .Should().BeFalse("the shared host's flag must be restored for the other tests of the collection");
    }
}
