using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 sections 5.1 / 5.2 / 7.7 (markup scans): the three calendar hosts hand the drawer partial its two addresses (the
/// fragment and the candidate helper), the Chores page keeps the molecule id the e2e kit reads and loses its category selector, the
/// drawer partial keeps every hook the e2e tests and <c>justice-panel.js</c> bind to, and the script still emits the candidate-row hooks
/// the e2e tests click. Source scans, because the hosts are whole calendar pages that cannot be rendered as a partial.
/// </summary>
public sealed class JusticeHostMarkupTests
{
    private static readonly string[] Hosts =
    {
        "Pages/Calendar/Shifts.cshtml",
        "Pages/Calendar/Chores.cshtml",
        "Pages/Calendar/OnCall.cshtml",
    };

    private static string Source(string relative)
        => File.ReadAllText(Path.Combine(CssTestHelpers.LocateRepoRoot(), relative.Replace('/', Path.DirectorySeparatorChar))).Replace("\r\n", "\n");

    [Fact]
    public void TheThreeHosts_BuildTheDrawerModelWithTheFragmentUrlAndTheHelperUrl_ThroughUrlPage()
    {
        foreach (var host in Hosts)
        {
            var source = Source(host);

            source.Should().Contain("FragmentUrl =", $"{host} gives the drawer its fragment address");
            source.Should().Contain("HelperUrl =", $"{host} gives the drawer its candidate-helper address");
            source.Should().Contain("Url.Page(\"/Admin/Analytics\", \"Fragment\"", $"{host} builds the fragment address with Url.Page so encoding is right");
            source.Should().NotContain("DataEndpoint", $"{host}: the old single endpoint is gone");
            source.Should().NotContain("handler=Justice&", $"{host}: the old Justice JSON handler is gone");
            source.Should().NotContain("RibbonAria", $"{host}: the ribbon is gone");
        }

        Source("Pages/Calendar/Shifts.cshtml").Should().Contain("host = \"shifts\"").And.Contain("tab = \"shifts\"");
        Source("Pages/Calendar/Chores.cshtml").Should().Contain("host = \"chores\"").And.Contain("tab = \"chores\"");
        Source("Pages/Calendar/OnCall.cshtml").Should().Contain("host = \"onduty\"").And.Contain("tab = \"oncall\"");
    }

    [Fact]
    public void TheThreeHosts_PassTheCalendarsOwnDays_AsThePeriodOfTheDrawer()
    {
        // plan 4.5 "Calendar view -> drawer period": week / 2weeks / month, and next7 shown as a week from the calendar's StartDate
        foreach (var host in Hosts)
        {
            var source = Source(host);

            source.Should().Contain("JusticePanelPeriod.Token(Model.ViewMode)", $"{host} maps its ViewMode to the drawer's period kind");
            source.Should().Contain("from = Model.StartDate.ToString(\"yyyy-MM-dd\"", $"{host} sends its first day so the drawer shows the calendar's days");
        }

        var model = Source("Pages/Shared/JusticePanelModel.cs");
        model.Should().Contain("\"2weeks\"").And.Contain("\"month\"").And.Contain("\"week\"");
    }

    [Fact]
    public void Chores_KeepsTheMoleculeIdAttributeTheE2eKitReads()
    {
        Source("Pages/Calendar/Chores.cshtml").Should().Contain("data-justice-molecule-id=\"@Model.MoleculeId\"");
    }

    [Fact]
    public void Chores_TheCategorySelectorAndItsEndpointSuffixAreGone()
    {
        var source = Source("Pages/Calendar/Chores.cshtml");

        source.Should().NotContain("chore-cat-select");
        source.Should().NotContain("Justice_Filter_ChoreCategory");
        source.Should().NotContain("Justice_Filter_AllChoreCategories");
        source.Should().NotContain("justiceEndpoint", "the drawer no longer takes a category narrowing");
    }

    [Fact]
    public void ThePanelPartial_KeepsEveryHookOfTheDrawerAndTakesTheTwoUrlsOnTheTrigger()
    {
        var source = Source("Pages/Shared/_JusticePanel.cshtml");

        foreach (var hook in new[]
        {
            "id=\"justice-panel-drawer\"", "data-justice-drawer", "data-justice-trigger", "data-justice-close", "data-justice-body",
            "data-justice-loading", "data-justice-error", "data-justice-error-msg", "data-justice-retry", "data-justice-content",
            "data-justice-candidates-view", "data-justice-candidates-back", "data-justice-candidates-header-label",
            "data-justice-candidates-list", "data-justice-chore-form", "data-justice-chore-type-select",
            "data-justice-chore-title-input", "data-justice-kind",
        })
            source.Should().Contain(hook, $"the drawer shell keeps {hook} (e2e and justice-panel.js bind to it)");

        source.Should().Contain("data-justice-fragment-url=\"@fragmentUrl\"").And.Contain("data-justice-helper-url=\"@helperUrl\"");
        foreach (var gone in new[] { "data-justice-endpoint", "data-justice-spread-num", "data-justice-most-over", "data-justice-most-under",
                     "data-justice-equity-ribbon", "data-justice-scope-chip", "data-justice-focus-count", "data-justice-full-view" })
            source.Should().NotContain(gone, $"{gone} belonged to the old client-rendered verdict; the fragment is rendered by the server");

        var model = Source("Pages/Shared/JusticePanelModel.cs");
        model.Should().Contain("FragmentUrl").And.Contain("HelperUrl").And.Contain("CalendarKind").And.Contain("ButtonTitle").And.Contain("CloseLabel");
        model.Should().NotContain("DataEndpoint").And.NotContain("RibbonAria");
    }

    /// <summary>
    /// Review round 1 (M10): the candidate view's Back button used the drawer's CLOSE label as its aria-label (a screen reader announced "Close" for
    /// "Back"). The existing resx key <c>Justice_Panel_BackToOverview</c> ("Back" / the Hebrew one) is the button's visible text and now its accessible name too.
    /// </summary>
    [Fact]
    public void ThePanelPartial_TheCandidatesBackButton_IsNamedBack_NotClose()
    {
        var source = Source("Pages/Shared/_JusticePanel.cshtml");
        var tag = System.Text.RegularExpressions.Regex.Match(source, @"<button[^>]*data-justice-candidates-back[^>]*>", System.Text.RegularExpressions.RegexOptions.Singleline);

        tag.Success.Should().BeTrue("the candidate view has a Back button");
        tag.Value.Should().Contain("Justice_Panel_BackToOverview").And.NotContain("CloseLabel");
    }

    /// <summary>
    /// Final fix wave (M2): the drawer's loading skeleton announces itself as busy and the error block is an alert, so a screen reader hears a
    /// failure without the person hunting for it. No new visible text.
    /// </summary>
    [Fact]
    public void ThePanelPartial_TheSkeletonIsBusy_AndTheErrorBlockIsAnAlert()
    {
        var source = Source("Pages/Shared/_JusticePanel.cshtml");
        var skeleton = System.Text.RegularExpressions.Regex.Match(source, @"<div[^>]*data-justice-loading[^>]*>", System.Text.RegularExpressions.RegexOptions.Singleline);
        var error = System.Text.RegularExpressions.Regex.Match(source, @"<div[^>]*data-justice-error(?!-)[^>]*>", System.Text.RegularExpressions.RegexOptions.Singleline);

        skeleton.Success.Should().BeTrue();
        skeleton.Value.Should().Contain("aria-busy=\"true\"");
        error.Success.Should().BeTrue();
        error.Value.Should().Contain("role=\"alert\"");
    }

    [Fact]
    public void JusticePanelJs_StillEmitsTheCandidateHooksTheE2eTestsClick()
    {
        var source = Source("wwwroot/js/justice-panel.js");

        source.Should().Contain("data-justice-candidate-user", "li.justice-candidate[data-justice-candidate-user]");
        source.Should().Contain("justice-candidate__row", "button.justice-candidate__row");
        source.Should().Contain("data-justice-make-real", "[data-justice-make-real][data-justice-user]");
        source.Should().Contain("data-justice-user");
        source.Should().Contain("data-justice-fragment-url").And.Contain("data-justice-helper-url");
        source.Should().NotContain("data-justice-endpoint").And.NotContain("renderEquityRibbon").And.NotContain("renderVerdict");
        source.Should().NotContain("=>", "ES5 only: the minifier chokes on arrow functions (plan section 0)");
    }
}
