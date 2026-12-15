using FluentAssertions;
using ShiftManager.Services.Navigation;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-19: which navigation consumers apply the sidebar rules. The sidebar does (the default of
/// <see cref="INavigationService.GetVisibleNavAsync"/>), Help -> Navigation does NOT (Q3 = A: it is a help map of the app, so it
/// lists every page the user may reach). The service half of that contract is
/// <c>NavigationServiceHideRulesTests</c>; these two tests pin that the pages call it the right way, and that the rules
/// service is registered (a missing registration would fail every page that renders the sidebar).
/// </summary>
public class SidebarRulesWiringTests
{
    [Fact]
    public void TheSidebarPartial_AsksForTheRulesAppliedNavigation()
    {
        var cshtml = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_NavSidebar.cshtml");

        cshtml.Should().Contain("Nav.GetVisibleNavAsync(User)", "the default applies the rules");
        cshtml.Should().NotContain("applyHideRules: false");
    }

    [Fact]
    public void HelpNavigation_ListsEverythingTheUserMayReach_NoRulesApplied()
    {
        var cshtml = CssTestHelpers.ReadRepoFile("Pages", "My", "HelpNavigation.cshtml");

        cshtml.Should().Contain("Nav.GetVisibleNavAsync(User, applyHideRules: false)");
    }

    [Fact]
    public void TheRulesService_IsRegisteredScoped_NextToTheNavigationService()
    {
        var program = CssTestHelpers.ReadRepoFile("Program.cs");

        program.Should().Contain("AddScoped<ShiftManager.Services.Navigation.ISidebarRuleService, ShiftManager.Services.Navigation.SidebarRuleService>");
        typeof(ISidebarRuleService).IsInterface.Should().BeTrue();
    }
}
