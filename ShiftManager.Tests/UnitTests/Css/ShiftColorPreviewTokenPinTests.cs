using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11, batch A1 (A.3.3): the live preview in Blueprints shows a coloured shift on BOTH page surfaces side by side. The theme tokens
/// are scoped to <c>:root</c> (a nested <c>data-theme</c> would not work), so each preview pane carries its own literal
/// <c>--pv-*</c> custom properties in <c>wwwroot/css/shift-type-colors.css</c>. This pins every one of the eight literals (four per
/// theme) to the value of the token it stands for in <c>tokens.css</c>, so a token change cannot leave the preview showing a surface
/// the app no longer has.
/// </summary>
public sealed class ShiftColorPreviewTokenPinTests
{
    private static readonly Regex Comment = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string css) => Comment.Replace(css, string.Empty);

    /// <summary>The body of the first rule whose selector is exactly <paramref name="selector"/> (balanced braces, no nesting expected).</summary>
    private static string BlockOf(string css, string selector)
    {
        var m = Regex.Match(css, @"(?<![\w-])" + Regex.Escape(selector) + @"\s*\{(?<body>[^{}]*)\}");
        m.Success.Should().BeTrue("a rule for '{0}' must exist", selector);
        return m.Groups["body"].Value;
    }

    private static string Property(string body, string name)
    {
        var m = Regex.Match(body, @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(?<v>#[0-9A-Fa-f]{6})\s*;");
        m.Success.Should().BeTrue("{0} must be a literal #RRGGBB", name);
        return m.Groups["v"].Value.ToUpperInvariant();
    }

    // pane literal -> the tokens.css custom property it stands for
    [Theory]
    [InlineData(".shift-color-preview__pane--light", ":root", "--pv-surface", "--surface")]
    [InlineData(".shift-color-preview__pane--light", ":root", "--pv-text", "--text")]
    [InlineData(".shift-color-preview__pane--light", ":root", "--pv-chip", "--accent-soft")]
    [InlineData(".shift-color-preview__pane--light", ":root", "--pv-border", "--border-strong")]
    [InlineData(".shift-color-preview__pane--dark", ":root[data-theme=\"dark\"]", "--pv-surface", "--surface")]
    [InlineData(".shift-color-preview__pane--dark", ":root[data-theme=\"dark\"]", "--pv-text", "--text")]
    [InlineData(".shift-color-preview__pane--dark", ":root[data-theme=\"dark\"]", "--pv-chip", "--accent-soft")]
    [InlineData(".shift-color-preview__pane--dark", ":root[data-theme=\"dark\"]", "--pv-border", "--border-strong")]
    public void EachPreviewLiteral_EqualsItsTokenInTokensCss(string paneSelector, string tokenScope, string literal, string token)
    {
        var pane = Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "shift-type-colors.css"));
        var tokens = Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css"));

        var pinned = Property(BlockOf(pane, paneSelector), literal);
        var actual = Property(BlockOf(tokens, tokenScope), token);

        pinned.Should().Be(actual, "{0} of {1} stands for {2} of {3} in tokens.css", literal, paneSelector, token, tokenScope);
    }
}
