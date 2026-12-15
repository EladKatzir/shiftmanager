using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-07 (review M-1): with FF_CALENDAR_ANNOTATIONS off the Blueprints page must be today's bytes. The per-row toggle and badge are
/// already pinned by <c>BlueprintsDeskHideRowMarkupTests</c>; this pins the page-level script that wires the toggle (the <c>Pages/Owner/Blueprints.cshtml</c>
/// page itself cannot be rendered without its layout, see <see cref="RazorPartialRenderer"/>, so the page source is checked, the way
/// <c>ChoresRowlessHeaderTests</c> checks Chores.cshtml): every mention of the hide toggle's class and of the handler lives inside an
/// <c>@if (Model.DeskHideEnabled) { ... }</c> block, so with the switch off none of it is emitted.
/// </summary>
public sealed class BlueprintsDeskHideScriptSwitchTests
{
    private static string PageSource()
        => File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Owner", "Blueprints.cshtml")).Replace("\r\n", "\n");

    /// <summary>The [start, end) spans of every <c>@if (Model.DeskHideEnabled) { ... }</c> block (braces counted; the guarded script is balanced).</summary>
    private static List<(int Start, int End)> GuardedBlocks(string source)
    {
        var spans = new List<(int, int)>();
        foreach (Match opener in Regex.Matches(source, @"@if\s*\(\s*Model\.DeskHideEnabled\s*\)\s*\{"))
        {
            var depth = 1;
            var i = opener.Index + opener.Length;
            for (; i < source.Length && depth > 0; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}') depth--;
            }
            depth.Should().Be(0, "the guarded block must be closed");
            spans.Add((opener.Index, i));
        }
        return spans;
    }

    [Theory]
    [InlineData("hide-for-desk-btn")]
    [InlineData("SetDeskHidden")]
    public void EveryMentionOfTheHideToggleWiring_SitsInsideTheDeskHideEnabledGuard(string token)
    {
        var source = PageSource();
        var mentions = Regex.Matches(source, Regex.Escape(token)).Select(m => m.Index).ToList();
        mentions.Should().NotBeEmpty("the page wires the toggle (a renamed token would make this pin vacuous)");

        var guarded = GuardedBlocks(source);
        foreach (var at in mentions)
        {
            guarded.Should().Contain(s => at >= s.Start && at < s.End,
                "with the switch off the page must not carry '{0}' (today's bytes); mention at offset {1}", token, at);
        }
    }
}
