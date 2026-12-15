using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-14 fix round 1 (I-1): the period preset buttons of <c>/Admin/Analytics</c> take "today" from the model's server-local clock
/// (<c>Model.LocalToday</c>, PD-7), never <c>DateTime.UtcNow</c>, and "This month" spans the WHOLE month (first to last day), so clicking
/// it opens the same view the page opens on and the planned part (R166) does not disappear. A source scan, like
/// <see cref="AnalyticsActualSplitMarkupTests"/> (the page cannot be rendered in a unit test); the clock itself is pinned on the model
/// in <see cref="AnalyticsDefaultPeriodTests"/>.
/// </summary>
public sealed class AnalyticsPeriodPresetsMarkupTests
{
    private static string PageSource() => CssTestHelpers.ReadRepoFile("Pages", "Admin", "Analytics.cshtml").Replace("\r\n", "\n");

    [Fact]
    public void Page_NeverReadsTheUtcDate()
    {
        PageSource().Should().NotContain("DateTime.UtcNow", "PD-7: the page reads the model's server-local date");
    }

    [Fact]
    public void Presets_UseTheModelsLocalDateAndMonthBounds()
    {
        var page = PageSource();

        page.Should().Contain("var today = Model.LocalToday;");
        page.Should().Contain("var thisMonthStart = Model.ThisMonthStart;");
        page.Should().Contain("var thisMonthEnd = Model.ThisMonthEnd;");
    }

    [Fact]
    public void ThisMonth_EndsOnTheLastDayOfTheMonth_AndIsActiveOnExactlyThatPeriod()
    {
        var page = PageSource();

        Regex.IsMatch(page, @"from = thisMonthStart\.ToString\(""yyyy-MM-dd""\), to = thisMonthEnd\.ToString\(""yyyy-MM-dd""\)")
            .Should().BeTrue("the 'This month' link carries the whole month, planned days included");
        Regex.IsMatch(page, @"isThisMonth\s*=\s*Model\.EffectivePeriodStart == thisMonthStart && Model\.EffectivePeriodEnd == thisMonthEnd")
            .Should().BeTrue("the button is active for the whole month the page opens on");
    }
}
