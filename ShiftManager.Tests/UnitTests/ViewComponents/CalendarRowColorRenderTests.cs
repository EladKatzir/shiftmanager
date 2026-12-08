using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// P0-01b, render level: a row color and a group color are stored values (a duty type's color, a shift type's row
/// color, a category's color) that the calendar pastes into an inline <c>style</c>. They must reach it only as a strict
/// <c>#RRGGBB</c>: <c>_CalendarRow.cshtml</c> for <c>--row-color</c> and <c>Default.cshtml</c> (the table) for
/// <c>--group-color</c>. Anything else (a smuggled declaration, a brace, <c>url(</c>, quotes, Hebrew, 3-digit hex)
/// renders no declaration at all, the same as a row/group that has no color. Renders the real partial and the real
/// table view through the P0-10 <see cref="RazorPartialRenderer"/>.
///
/// Legitimate values keep the exact pre-change markup (the expectations were written from the pre-change templates
/// and are asserted before and after the fix).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarRowColorRenderTests
{
    private const string CalendarRowPartial = "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml";
    private const string CalendarTableView = "~/Pages/Shared/Components/ExcelCalendarTable/Default.cshtml";
    private static readonly DateOnly Today = new(2026, 10, 14);

    private readonly RazorPartialRenderer _renderer;

    public CalendarRowColorRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    // ---- readers ----------------------------------------------------------------------------------------------

    /// <summary>The row's <c>&lt;tr data-row-id="..."&gt;</c> opening tag, whitespace collapsed to single spaces.</summary>
    private static string RowOpeningTag(string html)
    {
        var m = Regex.Match(html, "<tr data-row-id=\"[^\"]*\"[^>]*>");
        m.Success.Should().BeTrue("the partial renders one row");
        return Regex.Replace(m.Value, "\\s+", " ");
    }

    /// <summary>The group header's first cell, <c>&lt;td colspan="N" style="..."&gt;</c>.</summary>
    private static string GroupHeaderCell(string html)
    {
        var m = Regex.Match(html, "<tr class=\"excel-calendar__group-header[^>]*>\\s*<td[^>]*>", RegexOptions.Singleline);
        m.Success.Should().BeTrue("the table renders one group header");
        return Regex.Match(m.Value, "<td[^>]*>").Value;
    }

    /// <summary>The group header's opening tag, <c>&lt;tr class="excel-calendar__group-header ..."&gt;</c>.</summary>
    private static string GroupHeaderTag(string html)
    {
        var m = Regex.Match(html, "<tr class=\"excel-calendar__group-header[^>]*>");
        m.Success.Should().BeTrue("the table renders one group header");
        return m.Value;
    }

    /// <summary>The decoded value of the tag's <c>style</c> attribute, or null when the attribute is absent.</summary>
    private static string? StyleValue(string tag)
    {
        var m = Regex.Match(tag, "\\sstyle=\"([^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    // ---- builders ---------------------------------------------------------------------------------------------

    private static ExcelCalendarRowViewModel RowWithColor(string? color, bool isCollapsed = false) => new()
    {
        Row = new ExcelCalendarRow { Id = "dutytype-3", Label = "Hakam", Color = color },
        Days = new List<DateOnly> { Today },
        Today = Today,
        IsCollapsed = isCollapsed,
    };

    private static ExcelCalendarTableViewModel TableWithGroupColor(string? color) => new()
    {
        StartDate = Today,
        EndDate = Today,
        CalendarType = "shifts",
        TotalRows = 1,
        Rows = { new ExcelCalendarRow { Id = "user-7", Label = "Dana Levi", GroupId = "g1" } },
        Groups = new List<ExcelCalendarGroup> { new() { Id = "g1", Name = "Group one", SortOrder = 1, Color = color } },
    };

    public static TheoryData<string> InvalidColors() => StoredColorPayloads.InvalidData();

    // ---- _CalendarRow: --row-color ----------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Row_WithInvalidColor_RendersNoRowColorDeclaration(string payload)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(payload));

        var tag = RowOpeningTag(html);
        tag.Should().NotContain("--row-color");
        (StyleValue(tag) ?? string.Empty).Trim().Should().BeEmpty("an invalid color must produce no inline declaration at all");
        html.Should().NotContain(StoredColorPayloads.Marker, "no part of the stored value may reach the markup");
        html.Should().Contain("Hakam", "the row itself still renders");
    }

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task Row_WithValidHex_KeepsItsPreChangeOpeningTag(string hex)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(hex));

        // Pre-change template: `style="@style @hiddenStyle"` with `style = "--row-color: {Color}"` and an empty hiddenStyle.
        RowOpeningTag(html).Should().Be($"<tr data-row-id=\"dutytype-3\" data-group-id=\"\" style=\"--row-color: {hex} \">",
            "a valid color is emitted exactly as before");
    }

    [Fact]
    public async Task Row_WithNullColor_KeepsItsPreChangeOpeningTag()
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(null));

        var tag = RowOpeningTag(html);
        tag.Should().NotContain("--row-color");
        tag.Should().Be("<tr data-row-id=\"dutytype-3\" data-group-id=\"\" style=\" \">",
            "a colorless row renders an empty color, a space, then the empty hidden style, as before");
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Row_WithInvalidColor_RendersTheSameMarkupAsNullColor(string payload)
    {
        var withNull = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(null));
        var withBad = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(payload));

        withBad.Should().Be(withNull, "an invalid stored color falls back to exactly what a row without a color renders");
    }

    // ---- _CalendarRow: collapsed rows (R56) -------------------------------------------------------------------
    //
    // At 50b849b the template wrote `style="@style @hiddenStyle"`, so a colored COLLAPSED row rendered
    // `--row-color: #hex display: none;`: no `;` after the color, the whole text is one custom-property value, and the row
    // was never hidden. R56/R57: that one combination now renders `--row-color: #hex; display: none;`; every other
    // combination keeps its 50b849b markup byte for byte (pinned below with exact strings, not "contains").

    /// <summary>The value of the row's own <c>style</c> attribute exactly as rendered (HTML-decoded, whitespace NOT collapsed).</summary>
    private static string RawRowStyle(string html, string rowId = "dutytype-3")
    {
        var m = Regex.Match(html, $"<tr data-row-id=\"{rowId}\"[^>]*>");
        m.Success.Should().BeTrue("the view renders the row {0}", rowId);
        var style = StyleValue(m.Value);
        style.Should().NotBeNull("a row always carries a style attribute");
        return style!;
    }

    /// <summary>The declarations of a style value the way a CSS parser separates them: split at ';', trimmed, empties dropped.</summary>
    private static List<string> Declarations(string style) =>
        style.Split(';').Select(d => d.Trim()).Where(d => d.Length > 0).ToList();

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task Row_WithValidHex_WhenCollapsed_KeepsDisplayNoneAsItsOwnDeclaration(string hex)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(hex, isCollapsed: true));

        var style = RawRowStyle(html);
        Declarations(style).Should().Equal(new[] { $"--row-color: {hex}", "display: none" },
            "the color and display:none are two separate declarations, so the browser hides the row");
        style.Should().Be($"--row-color: {hex}; display: none;", "R57: the exact markup of a colored collapsed row");
    }

    [Fact]
    public async Task Row_WithNullColor_WhenCollapsed_KeepsItsPreChangeOpeningTag()
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(null, isCollapsed: true));

        RowOpeningTag(html).Should().Be("<tr data-row-id=\"dutytype-3\" data-group-id=\"\" style=\" display: none;\">",
            "an uncolored collapsed row renders an empty color, a space, then the hidden style, as before");
        Declarations(RawRowStyle(html)).Should().Equal(new[] { "display: none" });
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Row_WithInvalidColor_WhenCollapsed_RendersTheSameMarkupAsNullColor(string payload)
    {
        var withNull = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(null, isCollapsed: true));
        var withBad = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(payload, isCollapsed: true));

        withBad.Should().Be(withNull, "an invalid color on a collapsed row falls back to exactly what an uncolored collapsed row renders");
        RawRowStyle(withBad).Should().Be(" display: none;");
        withBad.Should().NotContain(StoredColorPayloads.Marker, "no part of the stored value may reach the markup");
    }

    [Theory]
    [InlineData("#3b82f6", false, "--row-color: #3b82f6 ")]
    [InlineData("#3b82f6", true, "--row-color: #3b82f6; display: none;")]
    [InlineData(null, false, " ")]
    [InlineData(null, true, " display: none;")]
    [InlineData("not-a-color", false, " ")]
    [InlineData("not-a-color", true, " display: none;")]
    public async Task Row_StyleAttribute_IsExactlyThePinnedStringForEveryColorAndCollapseCombination(string? color, bool isCollapsed, string expected)
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithColor(color, isCollapsed));

        RawRowStyle(html).Should().Be(expected);
    }

    [Theory]
    [InlineData("#3b82f6", true, "--row-color: #3b82f6; display: none;")]
    [InlineData("#3b82f6", false, "--row-color: #3b82f6 ")]
    [InlineData(null, true, " display: none;")]
    public async Task Table_RowOfAGroup_FollowsTheGroupsCollapsedState_ThroughTheRealView(string? rowColor, bool groupCollapsed, string expectedRowStyle)
    {
        // Default.cshtml:310 copies group.IsCollapsed into the row view model; the group header gets .is-collapsed.
        var model = TableWithGroupColor(null);
        model.Rows[0].Color = rowColor;
        model.Groups![0].IsCollapsed = groupCollapsed;

        var html = await _renderer.RenderAsync(CalendarTableView, model);

        RawRowStyle(html, "user-7").Should().Be(expectedRowStyle);
        GroupHeaderTag(html).Contains("is-collapsed").Should().Be(groupCollapsed, "the header band follows the same flag");
    }

    // ---- Default.cshtml: --group-color ------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Group_WithInvalidColor_RendersNoGroupColorDeclaration(string payload)
    {
        var html = await _renderer.RenderAsync(CalendarTableView, TableWithGroupColor(payload));

        var cell = GroupHeaderCell(html);
        cell.Should().NotContain("--group-color");
        (StyleValue(cell) ?? string.Empty).Should().BeEmpty("an invalid color must produce no inline declaration at all");
        html.Should().NotContain(StoredColorPayloads.Marker, "no part of the stored value may reach the markup");
        html.Should().Contain("Group one", "the group header itself still renders");
    }

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#A1B2C3")]
    public async Task Group_WithValidHex_KeepsItsPreChangeStyle(string hex)
    {
        var html = await _renderer.RenderAsync(CalendarTableView, TableWithGroupColor(hex));

        StyleValue(GroupHeaderCell(html)).Should().Be($"--group-color: {hex}");
    }

    [Fact]
    public async Task Group_WithNullColor_RendersAnEmptyStyle_AsBefore()
    {
        var html = await _renderer.RenderAsync(CalendarTableView, TableWithGroupColor(null));

        StyleValue(GroupHeaderCell(html)).Should().Be(string.Empty, "a colorless group header renders style=\"\", as before");
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Group_WithInvalidColor_RendersTheSameTableAsNullColor(string payload)
    {
        var withNull = await _renderer.RenderAsync(CalendarTableView, TableWithGroupColor(null));
        var withBad = await _renderer.RenderAsync(CalendarTableView, TableWithGroupColor(payload));

        withBad.Should().Be(withNull, "an invalid stored color falls back to exactly what a group without a color renders");
    }
}
