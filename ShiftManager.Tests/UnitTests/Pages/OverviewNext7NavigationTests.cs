using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-UI item 2 (browser finding OV02f, review OV-02 M1): on the Overview page with <c>ViewMode=next7</c> ("the next 7 days", anchored
/// to today) the server makes the period navigation inert (<c>PreviousStart = NextStart = today</c>), but the template still emitted
/// <c>data-cal-nav="prev|next"</c> on the two period links whenever the annotation switch was on. <c>calendar-keyboard-nav.js</c>
/// (<c>crossPeriod</c>) follows that anchor, so ArrowRight on the last day reloaded the same page and the focus jumped to the first day.
/// <para>The fix: the page model says when the navigation is inert (<see cref="OverviewModel"/>.<c>PeriodNavigationInert</c>, the same
/// fact <c>CalculateDateRange</c> acts on) and the template writes the attribute only for a live navigation. Without the attribute
/// <c>crossPeriod</c> finds no anchor and stays put (the Node test <c>tests/js/fx-ui-overview-next7.test.js</c>). With the switch off
/// the attribute is never written, as before.</para>
/// </summary>
public sealed class OverviewNext7NavigationTests : IDisposable
{
    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    private static string Page() => CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Overview.cshtml").Replace("\r\n", "\n");

    /// <summary>Read by name, so a missing member is a failed assertion of this test and not a build error of the whole suite.</summary>
    private static bool? Inert(OverviewModel model) =>
        (bool?)typeof(OverviewModel).GetProperty("PeriodNavigationInert")?.GetValue(model);

    [Theory]
    [InlineData("next7", true)]
    [InlineData("week", false)]
    [InlineData("2weeks", false)]
    [InlineData("month", false)]
    public async Task ThePeriodNavigation_IsInert_OnlyInTheNextSevenDaysView(string viewMode, bool inert)
    {
        await _world.SeedPersonasAsync();
        using var page = new OverviewPageKit(_world, W.PEmployee);
        var model = page.Model();
        model.ViewMode = viewMode;

        (await model.OnGetAsync()).Should().BeOfType<Microsoft.AspNetCore.Mvc.RazorPages.PageResult>();

        Inert(model).Should().NotBeNull("OverviewModel tells the template when the period navigation does nothing");
        Inert(model).Should().Be(inert, viewMode);
        if (inert)
        {
            model.PreviousStart.Should().Be(model.NextStart, "the premise of 'inert': both links lead to the page that is already shown");
            model.StartDate.Should().Be(DateOnly.FromDateTime(DateTime.Today), "next7 is anchored to today");
        }
        else
        {
            model.PreviousStart.Should().NotBe(model.NextStart, "a live navigation leads to two different periods");
        }
    }

    [Fact]
    public void TheTemplate_WritesDataCalNav_OnlyForALiveNavigationWithTheSwitchOn()
    {
        var page = Page();

        // One condition gates both constants: the switch on AND a navigation that goes somewhere.
        page.Should().MatchRegex(@"var navLinksLive = modeConfig is not null\s*&&\s*!Model\.PeriodNavigationInert;");
        var prev = Regex.Match(page, @"var prevNavAttr = (?<cond>[^\n]+)\n\s*\? new Microsoft\.AspNetCore\.Html\.HtmlString\("" data-cal-nav=\\""prev\\""""\)");
        var next = Regex.Match(page, @"var nextNavAttr = (?<cond>[^\n]+)\n\s*\? new Microsoft\.AspNetCore\.Html\.HtmlString\("" data-cal-nav=\\""next\\""""\)");
        prev.Success.Should().BeTrue("the previous link's attribute is the constant of the switched attribute");
        next.Success.Should().BeTrue("the next link's attribute is the constant of the switched attribute");
        prev.Groups["cond"].Value.Trim().Should().Be("navLinksLive");
        next.Groups["cond"].Value.Trim().Should().Be("navLinksLive");
    }

    [Fact]
    public void TheNextSevenDaysRange_UsesTheSameFactAsTheTemplate()
    {
        var source = CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Overview.cshtml.cs").Replace("\r\n", "\n");

        source.Should().MatchRegex(@"public bool PeriodNavigationInert\s*=>\s*ViewMode == ""next7"";");
        Regex.Matches(source, @"""next7""").Count.Should().Be(1, "the view mode's name is written once: the range and the template cannot drift apart");
        source.Should().Contain("if (PeriodNavigationInert)");
    }
}
