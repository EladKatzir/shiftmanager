using System.Net;
using System.Text.Json;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// PT-04 fix round 2, F-A (D23): the grid publishes the DEFAULT order of every namespace the user can reorder - all rows, the ones the
/// view hides included - so the first save from a partial view can seed the stored order from it (see CalendarRowOrderFirstSaveTests).
///
/// <see cref="CalendarRowOrderDefaults"/> computes it from the rows and groups of the FULL view, in the order the grid draws them with
/// no saved order (groups by SortOrder, rows in the list's order inside their group), and returns it only when the view that is shown
/// is narrower than that (otherwise the grid has nothing to add and its markup does not change at all).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarRowOrderDefaultsTests
{
    private readonly RazorPartialRenderer _renderer;

    public CalendarRowOrderDefaultsTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static ExcelCalendarRow Row(string id, string? group = null) => new() { Id = id, Label = id, GroupId = group };

    private static ExcelCalendarGroup Group(string id, int sortOrder) => new() { Id = id, Name = id, SortOrder = sortOrder, MemberCount = 1 };

    // ---- From -------------------------------------------------------------------------------------------------------

    [Fact]
    public void From_Groups_AreOrderedBySortOrder_AndRowsKeepTheirListOrderInsideTheirGroup()
    {
        var rows = new List<ExcelCalendarRow>
        {
            Row("a2", "g2"), Row("a1", "g1"), Row("b2", "g2"), Row("b1", "g1"), Row("c1", "g1")
        };
        var groups = new List<ExcelCalendarGroup> { Group("g2", 1), Group("g1", 0) };

        var defaults = CalendarRowOrderDefaults.From(rows, groups);

        defaults.Keys.Should().BeEquivalentTo(new[] { "", "g1", "g2" });
        defaults[""].Should().Equal(new[] { "g1", "g2" }, "the category namespace is the groups, the way the grid draws them (SortOrder)");
        defaults["g1"].Should().Equal("a1", "b1", "c1");
        defaults["g2"].Should().Equal("a2", "b2");
    }

    [Fact]
    public void From_ARowOfTwoGroups_IsListedInBoth()
    {
        // a person who belongs to two categories is a mirrored row: the same row id under two groups
        var rows = new List<ExcelCalendarRow> { Row("user-1", "g1"), Row("user-2", "g1"), Row("user-1", "g2") };
        var groups = new List<ExcelCalendarGroup> { Group("g1", 0), Group("g2", 1) };

        var defaults = CalendarRowOrderDefaults.From(rows, groups);

        defaults["g1"].Should().Equal("user-1", "user-2");
        defaults["g2"].Should().Equal("user-1");
    }

    [Fact]
    public void From_AFlatGrid_HasTheRowsInTheCategoryNamespace()
    {
        // no groups: the grid saves its rows under the empty group id
        var rows = new List<ExcelCalendarRow> { Row("shift-2"), Row("shift-1"), Row("shift-3") };

        var defaults = CalendarRowOrderDefaults.From(rows, null);

        defaults.Keys.Should().BeEquivalentTo(new[] { "" });
        defaults[""].Should().Equal("shift-2", "shift-1", "shift-3");
    }

    // ---- WhenPartial -------------------------------------------------------------------------------------------------

    [Fact]
    public void WhenPartial_TheShownViewHoldsEveryRow_IsNull()
    {
        var all = new List<ExcelCalendarRow> { Row("a", "g1"), Row("b", "g1"), Row("c", "g2") };
        var groups = new List<ExcelCalendarGroup> { Group("g1", 0), Group("g2", 1) };
        var shown = new List<ExcelCalendarRow> { Row("a", "g1"), Row("b", "g1"), Row("c", "g2") };
        var shownGroups = new List<ExcelCalendarGroup> { Group("g1", 0), Group("g2", 1) };

        CalendarRowOrderDefaults.WhenPartial(all, groups, shown, shownGroups).Should().BeNull(
            "nothing is hidden: the grid publishes nothing and its markup is what it was");
    }

    [Fact]
    public void WhenPartial_ARowIsHidden_IsTheFullDefaultOrder()
    {
        var all = new List<ExcelCalendarRow> { Row("a", "g1"), Row("b", "g1"), Row("c", "g1") };
        var groups = new List<ExcelCalendarGroup> { Group("g1", 0) };
        var shown = new List<ExcelCalendarRow> { Row("a", "g1"), Row("c", "g1") };
        var shownGroups = new List<ExcelCalendarGroup> { Group("g1", 0) };

        var defaults = CalendarRowOrderDefaults.WhenPartial(all, groups, shown, shownGroups);

        defaults.Should().NotBeNull();
        defaults!["g1"].Should().Equal(new[] { "a", "b", "c" }, "the hidden b is in the list, between the two shown rows");
        defaults[""].Should().Equal("g1");
    }

    [Fact]
    public void WhenPartial_AGroupIsHidden_IsTheFullDefaultOrder()
    {
        var all = new List<ExcelCalendarRow> { Row("a", "g1"), Row("b", "g2"), Row("c", "g3") };
        var groups = new List<ExcelCalendarGroup> { Group("g1", 0), Group("g2", 1), Group("g3", 2) };
        var shown = new List<ExcelCalendarRow> { Row("a", "g1"), Row("c", "g3") };
        var shownGroups = new List<ExcelCalendarGroup> { Group("g1", 0), Group("g3", 1) };

        var defaults = CalendarRowOrderDefaults.WhenPartial(all, groups, shown, shownGroups);

        defaults.Should().NotBeNull();
        defaults![""].Should().Equal(new[] { "g1", "g2", "g3" }, "the hidden category keeps its place between the two shown");
    }

    [Fact]
    public void WhenPartial_AFlatGridWithAHiddenRow_IsTheFullRowOrder()
    {
        var all = new List<ExcelCalendarRow> { Row("shift-1"), Row("shift-2"), Row("shift-3") };
        var shown = new List<ExcelCalendarRow> { Row("shift-1"), Row("shift-3") };

        var defaults = CalendarRowOrderDefaults.WhenPartial(all, null, shown, null);

        defaults.Should().NotBeNull();
        defaults![""].Should().Equal("shift-1", "shift-2", "shift-3");
    }

    // ---- the grid markup ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheGrid_PublishesTheDefaultOrderOnItsRoot_OnlyWhenThePageSetsIt()
    {
        var plain = CalendarGridSwitchOffPinTests.Grid("shifts", withGroups: true);
        var withDefaults = CalendarGridSwitchOffPinTests.Grid("shifts", withGroups: true);
        withDefaults.RowOrderDefaults = new Dictionary<string, List<string>>
        {
            [""] = new() { "g1", "g2" },
            ["g1"] = new() { "user-21", "user-22", "user-23" }
        };

        var without = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, plain);
        var with = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, withDefaults);

        without.Should().NotContain("data-reorder-defaults", "a grid whose page names no default order is drawn as before");

        var marker = "data-reorder-defaults=\"";
        var at = with.IndexOf(marker, StringComparison.Ordinal);
        at.Should().BeGreaterThan(0, "the root carries the default order");
        var raw = with.Substring(at + marker.Length, with.IndexOf('"', at + marker.Length) - (at + marker.Length));
        var parsed = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(WebUtility.HtmlDecode(raw));
        parsed.Should().NotBeNull();
        parsed![""].Should().Equal("g1", "g2");
        parsed["g1"].Should().Equal("user-21", "user-22", "user-23");
        at.Should().BeLessThan(with.IndexOf("<table", StringComparison.Ordinal), "it is an attribute of the grid root, before the table");
    }

    [Fact]
    public async Task TheGrid_AnEmptyDefaultOrder_PublishesNothing()
    {
        var grid = CalendarGridSwitchOffPinTests.Grid("shifts");
        grid.RowOrderDefaults = new Dictionary<string, List<string>>();

        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, grid);

        html.Should().NotContain("data-reorder-defaults");
    }
}
