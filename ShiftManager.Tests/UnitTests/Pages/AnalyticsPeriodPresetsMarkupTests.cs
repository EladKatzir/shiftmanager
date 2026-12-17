using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.JusticeRenderKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// The period controls of <c>/Admin/Analytics</c> after the redesign (plan 10, section 7.7, rewritten from the PT-14 preset tests): the page
/// takes "today" from the model's server-local clock, never <c>DateTime.UtcNow</c>; the period kinds are Week / Two weeks / Month / Custom
/// (no "Last 3 months", no "This month" button); and the compare select offers only comparisons that differ (a Month from the 1st has one
/// "previous" option, a Month from the 31st also "a month earlier"). The controls are rendered by the shared tabs partial, so the markup is
/// rendered for real; the page source is scanned for the clock only.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class AnalyticsPeriodPresetsMarkupTests
{
    private readonly RazorPartialRenderer _renderer;

    public AnalyticsPeriodPresetsMarkupTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static string PageSource() => CssTestHelpers.ReadRepoFile("Pages", "Admin", "Analytics.cshtml").Replace("\r\n", "\n");

    private async Task<Rendered> TabsAsync(FairnessPeriod period)
        => await K.RenderTabsAsync(_renderer, K.TabsModel(K.ViewOf(FairnessTab.Shifts, K.ShiftsPeople(), period: period)));

    [Fact]
    public void Page_NeverReadsTheUtcDate_AndRendersTheSharedTabsPartial()
    {
        var page = PageSource();

        page.Should().NotContain("DateTime.UtcNow", "PD-7: the page reads the model's server-local date");
        page.Should().Contain("_JusticeTabs.cshtml").And.Contain("Model.Tabs");
        page.Should().Contain("justice-tabs.css");
        // the only Justice stylesheet the page links is the shared renderer's (the pre-redesign one is deleted; JusticeRetiredCodeTests pins that too)
        System.Text.RegularExpressions.Regex.Matches(page, "href=\"~/css/(justice[^\"?]*)").Select(m => m.Groups[1].Value).Should().Equal("justice-tabs.css");
    }

    [Fact]
    public async Task PeriodKinds_AreWeekTwoWeeksMonthAndCustom_AndThereIsNoLastThreeMonths()
    {
        var period = new FairnessPeriod(FairnessPeriodKind.Month, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), false);

        var page = await TabsAsync(period);

        page.Root.Select("div.justice-period__kinds a.justice-period__kind").Select(a => a.InnerText()).Should().Equal("Week", "Two weeks", "Month", "Custom");
        page.Html.Should().NotContain("Last 3 months").And.NotContain("This month");
        PageSource().Should().NotContain("Last3").And.NotContain("Justice_Preset");
    }

    [Fact]
    public async Task TheActiveKind_IsMarked_AndACustomRangeShowsItsDateInputs()
    {
        var week = await TabsAsync(new FairnessPeriod(FairnessPeriodKind.Week, new DateOnly(2026, 12, 13), new DateOnly(2026, 12, 19), false));
        var custom = await TabsAsync(new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 9), false));

        week.Root.Select("div.justice-period__kinds a.justice-period__kind").Select(a => a.Attr("aria-current")).Should().Equal("true", null, null, null);
        week.Root.Exists("form.justice-form--period").Should().BeFalse();
        custom.Root.Select("div.justice-period__kinds a.justice-period__kind").Select(a => a.Attr("aria-current")).Should().Equal(null, null, null, "true");
        custom.Root.Single("form.justice-form--period input[name=\"from\"]").Attr("value").Should().Be("2026-12-03");
    }

    [Fact]
    public async Task AMonthFromTheFirst_OffersOnlyThePreviousComparison_BecauseAMonthEarlierIsTheSameRange()
    {
        var page = await TabsAsync(new FairnessPeriod(FairnessPeriodKind.Month, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), false));

        page.Root.Select("select[name=cmp] option").Select(o => o.Attr("value")).Should().Equal("", "prev", "custom");
    }

    [Fact]
    public async Task AMonthFromThe31st_AlsoOffersAMonthEarlier()
    {
        var page = await TabsAsync(new FairnessPeriod(FairnessPeriodKind.Month, new DateOnly(2027, 1, 31), new DateOnly(2027, 3, 2), false));

        page.Root.Select("select[name=cmp] option").Select(o => o.Attr("value")).Should().Equal("", "prev", "month", "custom");
    }
}
