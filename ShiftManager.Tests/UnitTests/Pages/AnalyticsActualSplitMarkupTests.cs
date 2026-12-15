using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-14 (R166): the Actual cell of <c>/Admin/Analytics</c> shows the whole-period number first and, after it, the small
/// <c>(done / planned)</c> figure. The number must come first: <c>justice.js</c> re-bands the rows when the fairness basis is toggled
/// by <c>parseFloat</c> of the second cell's text, and a leading "(" would read as NaN. A source scan, like
/// <see cref="AnalyticsDrillRowMarkupTests"/> (the page cannot be rendered in a unit test); the served page is Phase B.
/// </summary>
public sealed class AnalyticsActualSplitMarkupTests
{
    private static string PageSource() => CssTestHelpers.ReadRepoFile("Pages", "Admin", "Analytics.cshtml").Replace("\r\n", "\n");

    [Fact]
    public void ActualCell_ShowsTheNumberFirst_ThenDoneAndPlanned()
    {
        var page = PageSource();

        var cell = Regex.Match(page, @"<td class=""num"" dir=""ltr"">@FormatChoreOrRaw\(row\.Actual, Model\.WorkType\)(?<rest>.*?)</td>", RegexOptions.Singleline);
        cell.Success.Should().BeTrue("the Actual cell starts with the Actual number, nothing before it");
        var rest = cell.Groups["rest"].Value;
        rest.Should().Contain("row.ActualDone", "the done part follows the number");
        rest.Should().Contain("row.ActualPlanned", "the planned part follows the number");
        rest.IndexOf("row.ActualDone", StringComparison.Ordinal).Should().BeLessThan(rest.IndexOf("row.ActualPlanned", StringComparison.Ordinal), "the order is (done / planned)");
        rest.Should().Contain("Justice_Done").And.Contain("Justice_Planned", "the title names both parts in the viewer's language");
    }

    [Theory]
    [InlineData("SharedResources.resx")]
    [InlineData("SharedResources.he-IL.resx")]
    public void TheTwoLabelKeys_ExistInBothLanguages_WithAValue(string resx)
    {
        var xml = CssTestHelpers.ReadRepoFile("Resources", resx);

        foreach (var key in new[] { "Justice_Done", "Justice_Planned" })
        {
            Regex.Matches(xml, $@"<data name=""{key}""[^>]*>\s*<value>[^<]+</value>").Count.Should().Be(1, $"{key} exists once in {resx} with a value");
        }
    }
}
