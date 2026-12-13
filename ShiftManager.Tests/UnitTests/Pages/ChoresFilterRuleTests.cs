using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// CH-01 / C17 (always on, no feature switch): the Chores search filter decides a row's display through the one
/// row-visibility rule of UD-05 (<c>window.CalendarRowVisibility</c>, <c>calendar-lazy-rows.js</c>) instead of its own
/// inline copy. The behaviour is proven by <c>tests/js/chores-filter.test.js</c> (the real script and the page's real
/// filter block in a fake page); these guards keep the wiring the Node test relies on: the rule's script is loaded
/// before the page's inline script, the inline block holds no second copy, and the group-count rule (R96) has one home.
/// </summary>
public sealed class ChoresFilterRuleTests
{
    private static string Page => CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Chores.cshtml");

    private static string FilterBlock
    {
        get
        {
            var text = Page;
            var start = text.IndexOf("// Filter modal", StringComparison.Ordinal);
            var end = text.IndexOf("// --- Draft Mode (Spec C)", StringComparison.Ordinal);
            start.Should().BeGreaterThan(0);
            end.Should().BeGreaterThan(start);
            return text[start..end];
        }
    }

    [Fact]
    public void TheFilter_HandsTheSearchTextToTheSharedRule_AndUpdatesTheGroupCounts()
    {
        var block = FilterBlock;

        block.Should().Contain("window.CalendarRowVisibility.setFilter(");
        block.Should().Contain("window.CalendarRowVisibility.applyAll()");
        block.Should().Contain("window.CalendarRowVisibility.updateCounts()");
    }

    [Fact]
    public void TheFilter_KeepsNoCopyOfTheRule()
    {
        var block = FilterBlock;

        block.Should().NotContain("row.style.display", "a row's display is the shared rule's decision");
        block.Should().NotContain("querySelectorAll('[data-row-id]')",
            "that selector also matched every day cell (cells carry data-row-id) and hid the cells of the rows it found");
    }

    [Fact]
    public void TheFilterBlock_HoldsNoRazor_SoTheNodeTestRunsThePagesRealCode()
    {
        Regex.IsMatch(FilterBlock, @"@[A-Za-z(]").Should().BeFalse();
    }

    [Fact]
    public void TheRulesScript_IsLoadedBeforeThePagesInlineScript()
    {
        var text = Page;
        var script = text.IndexOf("~/js/calendar-lazy-rows.js", StringComparison.Ordinal);
        var filter = text.IndexOf("function applyFilter()", StringComparison.Ordinal);

        script.Should().BeGreaterThan(0);
        filter.Should().BeGreaterThan(script);
    }

    [Fact]
    public void TheGroupCountRule_HasOneHome_SharedWithShifts()
    {
        var rule = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-lazy-rows.js");
        var groups = CssTestHelpers.ReadRepoFile("wwwroot", "js", "excel-calendar-groups.js");

        rule.Should().Contain("updateCounts: updateCounts");
        groups.Should().Contain("window.CalendarRowVisibility.updateCounts()");
        groups.Should().NotContain("matchesFilter(", "the count rule moved to the shared script; this file only calls it");
    }
}
