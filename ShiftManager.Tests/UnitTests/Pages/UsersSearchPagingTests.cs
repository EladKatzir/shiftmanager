using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Pages.Admin;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// /Admin/Users renders one page (PageSize = 50) of the roster. The search box used to be a client-side filter over the rows of THAT page, so a person on
/// another page was "not found" until the admin paged to them. The search is now sent to the server (<c>UserSearch</c>) and applied to the list the page
/// already built for the admin - after the authorised, filtered list, before the count and the paging - and the pager links carry it.
/// </summary>
public sealed class UsersSearchPagingTests
{
    private static readonly string Page = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Users.cshtml");
    private static readonly string Source = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Users.cshtml.cs");

    [Fact]
    public void TheSearchBox_IsAGetFormFieldThatKeepsTheActiveFilters_AndEveryFilterChangeKeepsTheSearch()
    {
        var form = Regex.Match(Page, "<form method=\"get\" id=\"userSearchForm\".*?</form>", RegexOptions.Singleline);
        form.Success.Should().BeTrue("the search is a GET to the server");
        form.Value.Should().Contain("id=\"userSearch\"").And.Contain("name=\"UserSearch\"").And.Contain("value=\"@Model.UserSearch\"");
        foreach (var filter in new[] { "UserFilterCompanyId", "UserFilterRole", "UserFilterMoleculeId", "UserFilterJobTypeId" })
            form.Value.Should().Contain($"name=\"{filter}\"", $"a search keeps the {filter} filter");
        form.Value.Should().NotContain("name=\"CurrentPage\"", "a new search starts on page 1");

        // The filter form (company / role / molecule / job type selects) carries the search and, like before, never CurrentPage.
        var selectAt = Page.IndexOf("<select class=\"filter-select\" name=\"UserFilterCompanyId\"", StringComparison.Ordinal);
        selectAt.Should().BeGreaterThan(0);
        var formAt = Page.LastIndexOf("<form method=\"get\">", selectAt, StringComparison.Ordinal);
        var filters = (Success: formAt >= 0, Value: Page[formAt..(Page.IndexOf("</form>", selectAt, StringComparison.Ordinal) + "</form>".Length)]);
        filters.Success.Should().BeTrue();
        filters.Value.Should().Contain("name=\"UserSearch\"").And.NotContain("name=\"CurrentPage\"");
    }

    [Fact]
    public void BothPagerLinks_CarryTheSearchTerm_Encoded()
    {
        Page.Should().Contain("var userSearchQuery = string.IsNullOrWhiteSpace(Model.UserSearch) ? \"\" : \"&UserSearch=\" + Uri.EscapeDataString(Model.UserSearch);");
        var links = Page.Split('\n').Where(l => l.Contains("<a href=\"?CurrentPage=@(Model.CurrentPage ", StringComparison.Ordinal)).ToList();
        links.Count.Should().Be(2, "previous and next");
        foreach (var link in links)
            link.TrimEnd().Should().EndWith("@userSearchQuery\"").And.Contain("UserFilterJobTypeId", "the filters are still in the link");
    }

    [Fact]
    public void TheScript_AsksTheServer_WhenTheBoxChanges_AndPutsTheCaretBackAfterTheReload()
    {
        var script = Page[Page.IndexOf("var userSearchTimer", StringComparison.Ordinal)..];
        script.Should().Contain("form.submit()").And.Contain("setTimeout").And.Contain("input.defaultValue")
            .And.Contain("new URLSearchParams(window.location.search).has('UserSearch')").And.Contain("setSelectionRange");
        script[..script.IndexOf("function toggleAllRequests", StringComparison.Ordinal)].Should().NotContain("alert(");
    }

    [Fact]
    public void TheSearch_RunsOnTheAuthorisedList_BeforeTheCountAndThePaging_AndNeverTouchesTheAuthorisedQuery()
    {
        Regex.IsMatch(Source, @"\[BindProperty\(SupportsGet = true\)\]\s*public string\? UserSearch \{ get; set; \}").Should().BeTrue("a GET carries the term");

        // The query that decides WHO may be listed (owner: everyone; others: accessibleCompanyIds) and its role / molecule / job-type filters do not mention the search.
        var queryStart = Source.IndexOf("// Load existing users with filters", StringComparison.Ordinal);
        var queryEnd = Source.IndexOf("var userData = await usersQuery.ToListAsync();", StringComparison.Ordinal);
        queryStart.Should().BeGreaterThan(0);
        queryEnd.Should().BeGreaterThan(queryStart);
        Source[queryStart..queryEnd].Should().NotContain("UserSearch", "the search must not change which users the caller may see");

        var built = Source.IndexOf("var userList = new List<UserVM>();", StringComparison.Ordinal);
        var search = Source.IndexOf("userList = userList.Where(u => MatchesUserSearch(u, searchTerm)).ToList();", StringComparison.Ordinal);
        var total = Source.IndexOf("TotalUsers = userList.Count;", StringComparison.Ordinal);
        var clamp = Source.IndexOf("CurrentPage = Math.Clamp(CurrentPage, 1, Math.Max(1, TotalPages));", StringComparison.Ordinal);
        var page = Source.IndexOf(".Skip((CurrentPage - 1) * PageSize)", StringComparison.Ordinal);
        built.Should().BeGreaterThan(0);
        search.Should().BeGreaterThan(built, "the search narrows the list built for this admin");
        total.Should().BeGreaterThan(search, "the total and the page count describe the matches");
        clamp.Should().BeGreaterThan(total, "a page number past the last page of the matches falls back to the last page");
        page.Should().BeGreaterThan(clamp);
    }

    private static bool Matches(UsersModel.UserVM user, string term)
    {
        var method = typeof(UsersModel).GetMethod("MatchesUserSearch", BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull();
        return (bool)method!.Invoke(null, new object[] { user, term })!;
    }

    private static UsersModel.UserVM User(string name, string email, string company, string? jobType = null, string? department = null,
        IReadOnlyList<UsersModel.UserMembershipVM>? memberships = null) =>
        new(1, name, email, company, "Employee", true, false, null, null, jobType, null, department, 0, null, true, null, new List<int>(), null, 0, memberships);

    [Fact]
    public void TheMatch_IsCaseInsensitive_OverNameEmailCompanyJobTypeDepartmentAndOtherCompanies()
    {
        var user = User("Dana Levi", "dana.levi@test", "Alpha", "Technician", "Operations",
            new[] { new UsersModel.UserMembershipVM(1, 2, "Beta", false, null, "Planner", true) });

        Matches(user, "dana").Should().BeTrue("name, any case");
        Matches(user, "LEVI@TEST").Should().BeTrue("e-mail, any case");
        Matches(user, "alp").Should().BeTrue("company");
        Matches(user, "technic").Should().BeTrue("job type");
        Matches(user, "operat").Should().BeTrue("department");
        Matches(user, "beta").Should().BeTrue("another company of a multi-company user");
        Matches(user, "planner").Should().BeTrue("the job type there");
        Matches(user, "gamma").Should().BeFalse();
        Matches(User("דניאל אשכנזי", "daniel@test", "אורן"), "אשכנ").Should().BeTrue("Hebrew names match like Latin ones");
    }
}
