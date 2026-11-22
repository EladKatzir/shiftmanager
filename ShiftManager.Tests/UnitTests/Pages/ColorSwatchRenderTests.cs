using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-01b phase A review (I2): the color swatch of <c>Admin/Organization/DutyTypes</c> and <c>/JobTypes</c> (a
/// <c>.color-swatch</c> span plus the stored hex in a <c>&lt;code&gt;</c>) was the same markup pasted into two pages, and
/// both call sites of <c>StoredColorStyle.Declaration</c> there had no behavior test. It is now one page-local partial,
/// <c>Pages/Admin/Organization/_ColorSwatch.cshtml</c> (model: the stored color string), rendered here through the
/// P0-10 <see cref="RazorPartialRenderer"/>. A strict <c>#RRGGBB</c> keeps the exact pre-change markup (pinned from
/// <c>4325cff</c>, including the trailing <c>;</c>); anything else renders the swatch with no inline style, and the
/// stored text stays visible in <c>&lt;code&gt;</c> (HTML-encoded) so an admin can see what is wrong.
///
/// ChoreTypes' dot (<c>.color-dot</c>, no code element) is different markup and is not part of this partial.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ColorSwatchRenderTests
{
    private const string ColorSwatch = "~/Pages/Admin/Organization/_ColorSwatch.cshtml";

    private readonly RazorPartialRenderer _renderer;

    public ColorSwatchRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public static TheoryData<string> InvalidColors() => StoredColorPayloads.InvalidData();

    private static string SwatchTag(string html)
    {
        var m = Regex.Match(html, "<span class=\"color-swatch\"[^>]*></span>");
        m.Success.Should().BeTrue("the partial renders one swatch span");
        return m.Value;
    }

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task ValidHex_KeepsTheExactPreChangeMarkup(string hex)
    {
        var html = await _renderer.RenderAsync(ColorSwatch, hex);

        // 4325cff: <span class="color-swatch" style="background-color: @dt.Color;"></span> then <code>@dt.Color</code>.
        SwatchTag(html).Should().Be($"<span class=\"color-swatch\" style=\"background-color: {hex};\"></span>");
        html.Should().Contain($"<code>{hex}</code>");
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task InvalidColor_RendersTheSwatchWithNoInlineStyle(string payload)
    {
        var html = await _renderer.RenderAsync(ColorSwatch, payload);

        SwatchTag(html).Should().Be("<span class=\"color-swatch\"></span>", "an invalid color produces no inline declaration at all");
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task InvalidColor_StaysVisibleAsEncodedText_InTheCodeElement(string payload)
    {
        var html = await _renderer.RenderAsync(ColorSwatch, payload);

        var code = Regex.Match(html, "<code>(.*?)</code>", RegexOptions.Singleline);
        code.Success.Should().BeTrue();
        WebUtility.HtmlDecode(code.Groups[1].Value).Should().Be(payload, "the admin still sees the stored value, as text");
        code.Groups[1].Value.Should().NotContain("<", "the value is HTML-encoded");
    }

    [Fact]
    public async Task NullColor_RendersTheSwatchWithNoInlineStyle()
    {
        var html = await _renderer.RenderAsync<string?>(ColorSwatch, null);

        SwatchTag(html).Should().Be("<span class=\"color-swatch\"></span>");
    }
}
