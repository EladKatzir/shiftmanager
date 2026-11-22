using FluentAssertions;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// P0-01b: <see cref="StoredColorStyle.Declaration"/> is the one sanitize-then-format step behind the row-color,
/// group-color, On-Call legend and Config/admin swatch sinks. It reuses <see cref="ColorUtilities.SanitizeHexColor"/>
/// (no new regex): the only thing it can emit is <c>"{property}: #RRGGBB"</c>; every other input, whatever it contains,
/// is null. The render tests (<c>CalendarRowColorRenderTests</c>, <c>StoredColorSinkRenderTests</c>) prove each call
/// site uses it.
/// </summary>
public sealed class StoredColorStyleTests
{
    public static TheoryData<string> InvalidColors() => StoredColorPayloads.InvalidData();

    [Theory]
    [InlineData("--row-color", "#3b82f6", "--row-color: #3b82f6")]
    [InlineData("--group-color", "#A1B2C3", "--group-color: #A1B2C3")]
    [InlineData("background-color", "#000000", "background-color: #000000")]
    [InlineData("background", "#FFFFFF", "background: #FFFFFF")]
    public void Declaration_StrictHex_IsFormattedAsPropertyColonHex(string property, string color, string expected)
        => StoredColorStyle.Declaration(property, color).Should().Be(expected);

    [Theory]
    [InlineData("  #A1B2C3  ", "--row-color: #A1B2C3")]
    [InlineData("#A1B2C3\n", "--row-color: #A1B2C3")]
    [InlineData("\t#a1b2c3", "--row-color: #a1b2c3")]
    public void Declaration_SurroundingWhitespace_IsIgnored(string color, string expected)
        => StoredColorStyle.Declaration("--row-color", color).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n")]
    public void Declaration_BlankOrNull_IsNull(string? color)
        => StoredColorStyle.Declaration("--row-color", color).Should().BeNull();

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public void Declaration_AnythingElse_IsNull(string payload)
        => StoredColorStyle.Declaration("--row-color", payload).Should().BeNull();

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public void Declaration_AgreesWithTheSanitizer_ForEveryInput(string payload)
        => (StoredColorStyle.Declaration("p", payload) is null).Should().Be(ColorUtilities.SanitizeHexColor(payload) is null,
            "the helper accepts exactly what ColorUtilities.SanitizeHexColor accepts");

    [Fact]
    public void Declaration_ThreeDigitHex_IsRejected_AsColorUtilitiesDoes()
    {
        ColorUtilities.SanitizeHexColor("#fff").Should().BeNull("the shared sanitizer is strict #RRGGBB");
        StoredColorStyle.Declaration("--row-color", "#fff").Should().BeNull();
    }
}
