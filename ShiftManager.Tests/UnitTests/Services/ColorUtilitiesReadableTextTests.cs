using System.Text.Json;
using FluentAssertions;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Plan 11, batch A1 (A.3.1): the readable-text rule of a coloured shift type. <see cref="ColorUtilities.ReadableTextOn"/> answers
/// black or white for any fill, so the text on it reaches at least sqrt(21) = 4.5826 : 1 against it, for every one of the 16,777,216
/// colours. The rule is mirrored in <c>wwwroot/js/shift-type-colors.js</c>; the two implementations are held to the SAME fixture
/// (<c>tests/js/fixtures/shift-type-readable-text.json</c>), which the Node test asserts as well.
/// The golden rows are the hand-computed table of plan section 5.5.1 (text colour and solid contrast).
/// </summary>
public sealed class ColorUtilitiesReadableTextTests
{
    private const string Black = "#000000";
    private const string White = "#FFFFFF";

    private static readonly JsonDocument Fixture = JsonDocument.Parse(CssTestHelpers.ReadRepoFile("tests", "js", "fixtures", "shift-type-readable-text.json"));

    /// <summary>The 26 rows of plan 5.5.1: colour, luminance (4 decimals), text colour, contrast of that text on the colour (2 decimals).</summary>
    public static TheoryData<string, double, string, double> GoldenRows()
    {
        var data = new TheoryData<string, double, string, double>();
        var rows = Fixture.RootElement.GetProperty("golden").EnumerateArray().ToList();
        // the table has exactly 26 rows; the last one is lowercase (#ffff00) to prove a lowercase colour answers like #FFFF00
        if (rows.Count != 26 || rows[^1].GetProperty("hex").GetString() != "#ffff00")
            throw new InvalidOperationException("tests/js/fixtures/shift-type-readable-text.json must hold the 26 golden rows of plan 5.5.1, the last one #ffff00");
        foreach (var row in rows)
            data.Add(row.GetProperty("hex").GetString()!, row.GetProperty("luminance").GetDouble(),
                row.GetProperty("text").GetString()!, row.GetProperty("solid").GetDouble());
        return data;
    }

    [Theory]
    [MemberData(nameof(GoldenRows))]
    public void TheGoldenRow_GivesTheTextColourAndContrastOfThePlanTable(string hex, double luminance, string text, double solid)
    {
        ColorUtilities.ReadableTextOn(hex).Should().Be(text, $"plan 5.5.1 gives {text} for {hex}");
        ColorUtilities.RelativeLuminance(hex).Should().BeApproximately(luminance, 0.00005, $"the WCAG luminance of {hex}");
        ColorUtilities.ContrastRatio(hex, text).Should().BeApproximately(solid, 0.005, $"the contrast of {text} on {hex}");
        ColorUtilities.ContrastRatio(hex, text).Should().BeGreaterThanOrEqualTo(4.5825, "the guarantee of the rule");
    }

    [Fact]
    public void TheChannelGrid_OfFourThousandAndNinetySixColours_MatchesTheSharedFixture()
    {
        var expected = Fixture.RootElement.GetProperty("grid").GetString()!;
        Fixture.RootElement.GetProperty("gridStep").GetInt32().Should().Be(17);
        expected.Should().HaveLength(4096);

        var actual = new System.Text.StringBuilder(4096);
        for (var r = 0; r <= 255; r += 17)
            for (var g = 0; g <= 255; g += 17)
                for (var b = 0; b <= 255; b += 17)
                    actual.Append(ColorUtilities.ReadableTextOn($"#{r:X2}{g:X2}{b:X2}") == Black ? 'b' : 'w');

        actual.ToString().Should().Be(expected, "the server rule and the shared fixture (R-major, then G, then B) agree on every grid colour");
    }

    [Fact]
    public void TheColoursNearTheSwitchPoint_MatchTheSharedFixture()
    {
        var near = Fixture.RootElement.GetProperty("nearThreshold").EnumerateArray().ToList();
        near.Should().HaveCount(127, "127 colours lie within 2e-6 of the luminance where black and white are equally readable");

        var wrong = near
            .Select(row => (Hex: row.GetProperty("hex").GetString()!, Expected: row.GetProperty("text").GetString()!))
            .Where(row => ColorUtilities.ReadableTextOn(row.Hex) != row.Expected)
            .Select(row => row.Hex)
            .ToList();

        wrong.Should().BeEmpty("no colour next to the switch point may flip between the two implementations");
        near.Count(row => row.GetProperty("text").GetString() == Black).Should().Be(66, "66 of them sit at or above the switch point (black)");
        near.Count(row => row.GetProperty("text").GetString() == White).Should().Be(61, "61 of them sit below it (white)");
    }

    [Fact]
    public void EveryOneOfTheSixteenMillionColours_ReachesAtLeastFourPointFiveEightTwoFive()
    {
        // one linearised value per channel level (the 256-entry table), then the rule exactly as written in the plan
        var linear = new double[256];
        for (var v = 0; v < 256; v++)
        {
            var c = v / 255.0;
            linear[v] = c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        var minimum = double.MaxValue;
        var worstR = 0; var worstG = 0; var worstB = 0;
        var sampled = 0;
        var disagreements = new List<string>();
        for (var r = 0; r < 256; r++)
            for (var g = 0; g < 256; g++)
                for (var b = 0; b < 256; b++)
                {
                    var l = 0.2126 * linear[r] + 0.7152 * linear[g] + 0.0722 * linear[b];
                    var blackRatio = (l + 0.05) / 0.05;
                    var whiteRatio = 1.05 / (l + 0.05);
                    var chosen = Math.Max(blackRatio, whiteRatio);
                    if (chosen < minimum) { minimum = chosen; worstR = r; worstG = g; worstB = b; }

                    // the helper itself, on every 4,099th colour (4,093 colours spread over the whole cube)
                    if (((r << 16) | (g << 8) | b) % 4099 == 0)
                    {
                        sampled++;
                        var hex = $"#{r:X2}{g:X2}{b:X2}";
                        if (ColorUtilities.ReadableTextOn(hex) != (blackRatio >= whiteRatio ? Black : White)) disagreements.Add(hex);
                    }
                }

        minimum.Should().BeGreaterThanOrEqualTo(4.5825, $"the worst colour is #{worstR:X2}{worstG:X2}{worstB:X2}");
        sampled.Should().BeGreaterThan(4000);
        disagreements.Should().BeEmpty("the helper must answer exactly as the rule does");
    }

    public static TheoryData<string> InvalidPayloads() => StoredColorPayloads.InvalidData();

    [Theory]
    [MemberData(nameof(InvalidPayloads))]
    public void AnInvalidPayload_HasNoReadableText(string payload)
        => ColorUtilities.ReadableTextOn(payload).Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankColour_HasNoReadableText(string? blank)
        => ColorUtilities.ReadableTextOn(blank).Should().BeNull();

    [Fact]
    public void TheContrastRatio_IsSymmetric_AndOneForEqualColours()
    {
        foreach (var (a, b) in new[] { ("#FFFF00", "#0000FF"), ("#000000", "#FFFFFF"), ("#3B82F6", "#1A2332") })
            ColorUtilities.ContrastRatio(a, b).Should().Be(ColorUtilities.ContrastRatio(b, a), $"{a} / {b} is the same both ways");
        foreach (var colour in new[] { "#000000", "#FFFFFF", "#CF0DCC", "#3B82F6" })
            ColorUtilities.ContrastRatio(colour, colour).Should().Be(1.0, $"{colour} on itself");
        ColorUtilities.ContrastRatio("#000000", "#FFFFFF").Should().BeApproximately(21.0, 1e-9);
    }
}
