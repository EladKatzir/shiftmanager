using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Batch B2, plan 10 sections 5.3 / 5.4 (and F4): source guards over the shared Justice renderer's stylesheet and scripts.
///
/// <list type="bullet">
/// <item>No <c>opacity</c> in <c>justice-tabs.css</c>: a row-level opacity multiplies into every text carrier (the lock badge, chips and
/// tags fall under 3:1) and is cancelled by an entry animation's fill; grey and locked rows are dimmed by COLOUR (the F-4 decision of
/// <c>JusticeLockedRowDimTests</c>). The scripts never set <c>style.opacity</c> either.</item>
/// <item>Only logical properties in <c>justice-tabs.css</c> (RTL): <c>inset-inline-start</c>, <c>margin-inline-*</c>, <c>padding-inline-*</c>,
/// <c>border-inline-*</c>, <c>text-align: start</c>; no <c>left</c> / <c>right</c> / <c>float</c>.</item>
/// <item><c>[hidden]</c> must win: a detail row and a collapsed grey row are hidden by the attribute, and a rule such as
/// <c>table tr { display: table-row }</c> would show them again. <c>.justice-tabs [hidden]</c> covers the full page and
/// <c>.justice-drawer [hidden]</c> (finding F4, added to <c>justice-panel.css</c> by B2 ahead of B5) covers the drawer.</item>
/// </list>
/// </summary>
public class JusticeTabsCssSourceTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Css(string file) => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", file), "");

    private static Dictionary<string, string> Decls(string css, string selector)
    {
        var merged = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = m.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " "));
            if (!selectors.Contains(selector))
                continue;
            foreach (var part in m.Groups["body"].Value.Split(';'))
            {
                var colon = part.IndexOf(':');
                if (colon > 0)
                    merged[part[..colon].Trim()] = part[(colon + 1)..].Trim();
            }
        }
        return merged;
    }

    [Fact]
    public void JusticeTabsCss_DeclaresNoOpacity()
    {
        var css = Css("justice-tabs.css");

        css.Should().NotBeNullOrWhiteSpace();
        Regex.Matches(css, @"(?<![\w-])opacity\s*:").Should().BeEmpty(
            "grey, locked and muted rows are dimmed by colour: an opacity multiplies into the lock badge, the chips and the tags");
    }

    [Fact]
    public void TheJusticeScripts_NeverSetStyleOpacity()
    {
        foreach (var file in new[] { "justice.js", "justice-panel.js" })
        {
            var script = CssTestHelpers.ReadRepoFile("wwwroot", "js", file);
            Regex.Matches(script, @"\.style\.opacity|style\[['""]opacity['""]\]|setProperty\(\s*['""]opacity['""]").Should().BeEmpty(file + " must not dim anything by opacity");
        }
    }

    [Fact]
    public void JusticeTabsCss_UsesLogicalPropertiesOnly()
    {
        var css = Css("justice-tabs.css");
        var physical = new[]
        {
            @"(?<![\w-])(left|right)\s*:",
            @"(?<![\w-])margin-(left|right)\s*:",
            @"(?<![\w-])padding-(left|right)\s*:",
            @"(?<![\w-])border-(left|right)(-[a-z]+)?\s*:",
            @"(?<![\w-])border-(top|bottom)-(left|right)-radius\s*:",
            @"(?<![\w-])text-align\s*:\s*(left|right)\b",
            @"(?<![\w-])float\s*:",
            @"(?<![\w-])clear\s*:\s*(left|right)\b",
            @"(?<![\w-])(width|height)\s*:\s*100vw",
        };

        var offenders = physical.SelectMany(p => Regex.Matches(css, p).Select(m => m.Value.Trim())).ToList();

        offenders.Should().BeEmpty("the renderer runs in RTL: only inset-inline-*, margin-inline-*, padding-inline-*, border-inline-* and text-align: start");
    }

    [Fact]
    public void JusticePanelCss_HasTheDrawerHiddenRule()
    {
        var rule = Decls(Css("justice-panel.css"), ".justice-drawer [hidden]");

        rule.Should().ContainKey("display");
        rule["display"].Should().Be("none !important", "finding F4: an author rule such as display: flex must not show a [hidden] element in the drawer");
    }

    [Fact]
    public void JusticeTabsCss_HasTheTabsHiddenRule()
    {
        var rule = Decls(Css("justice-tabs.css"), ".justice-tabs [hidden]");

        rule.Should().ContainKey("display");
        rule["display"].Should().Be("none !important", "a detail row and a collapsed grey row live outside .justice-drawer on the full page");
    }
}
