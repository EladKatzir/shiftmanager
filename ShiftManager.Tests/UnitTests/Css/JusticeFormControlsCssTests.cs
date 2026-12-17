using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Batch B5 (found by the dark-theme screenshots of the real-browser check): the Apply buttons of the Justice period, custom-range, compare and
/// scope forms are <c>&lt;button class="btn btn-ghost btn-sm justice-form__apply"&gt;</c>. The global <c>.btn</c> / <c>.btn-ghost</c> rules set no
/// text colour, so a <c>&lt;button&gt;</c> takes the browser's black <c>ButtonText</c>: black on the dark surface. <c>justice-tabs.css</c> has to give the
/// button its own theme-token text colour (the css text-contrast rule: every coloured control states its text colour).
/// </summary>
public class JusticeFormControlsCssTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    [Fact]
    public void TheApplyButtons_StateTheirOwnTextColour_FromAThemeToken()
    {
        var css = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "justice-tabs.css"), "");

        var colours = new List<string>();
        foreach (Match rule in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = rule.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " "));
            if (!selectors.Any(s => s.EndsWith(".justice-form__apply", StringComparison.Ordinal)))
                continue;
            var colour = Regex.Match(rule.Groups["body"].Value, @"(?<![\w-])color\s*:\s*(?<v>[^;]+)");
            if (colour.Success)
                colours.Add(colour.Groups["v"].Value.Trim());
        }

        colours.Should().NotBeEmpty("a <button> with no colour rule is black on the dark theme's surface");
        colours.Should().OnlyContain(c => c.StartsWith("var(--", StringComparison.Ordinal), "the colour comes from the theme, not from a literal");
    }
}
