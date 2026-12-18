using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// Plan 11 (A2, A.3.4), render level: the markers and values the calendar grid writes for a shift of a CUSTOM type that carries a colour.
/// <c>_CalendarRow.cshtml</c> marks the By Shift row (<c>data-type-colored</c>, <c>--row-color</c> / <c>--row-text</c>) and the chip
/// (<c>chip-type-colored</c>, <c>--type-fill</c> / <c>--type-text</c>) ONLY when the page builder set a strict <c>#RRGGBB</c> pair; any other value
/// (the 20 <see cref="StoredColorPayloads.Invalid"/> strings, a half pair) renders exactly what an uncoloured row or chip renders, byte for byte,
/// and a HOME or commitment chip is never marked. The colour key partials (<c>_ShiftTypeLegendItem</c>, <c>_ShiftTypeLegend</c>) render nothing for
/// an invalid colour. Renders the real partials through the <see cref="RazorPartialRenderer"/>.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ShiftTypeColorRenderTests
{
    private const string RowView = CalendarGridSwitchOffPinTests.RowView;
    private const string GridView = CalendarGridSwitchOffPinTests.GridView;
    private const string LegendItemView = "~/Pages/Calendar/_ShiftTypeLegendItem.cshtml";
    private const string LegendView = "~/Pages/Calendar/_ShiftTypeLegend.cshtml";
    private static readonly DateOnly Today = new(2026, 10, 14);

    private readonly RazorPartialRenderer _renderer;

    public ShiftTypeColorRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public static TheoryData<string> InvalidColors() => StoredColorPayloads.InvalidData();

    // ---- builders and readers ---------------------------------------------------------------------------------------

    private static ExcelCalendarRowViewModel RowWith(string? typeColor, string? typeText, bool isCollapsed = false, string? color = null,
        params ExcelCalendarAssignment[] chips) => new()
    {
        Row = new ExcelCalendarRow
        {
            Id = "shift-100",
            Label = "Night watch (22:00-06:00)",
            Color = color,
            TypeColor = typeColor,
            TypeText = typeText,
            Cells = { [Today] = new ExcelCalendarCell { Assignments = chips.ToList() } },
        },
        Days = new List<DateOnly> { Today },
        Today = Today,
        IsCollapsed = isCollapsed,
    };

    private static ExcelCalendarAssignment Chip(string? fill, string? text, Action<ExcelCalendarAssignment>? tweak = null)
    {
        var chip = new ExcelCalendarAssignment { Id = 41, Name = "Dana Levi", UserId = 7, ShiftTypeId = 100, TypeFill = fill, TypeText = text };
        tweak?.Invoke(chip);
        return chip;
    }

    private static string RowTag(string html, string rowId = "shift-100")
    {
        var m = Regex.Match(html, "<tr data-row-id=\"" + Regex.Escape(rowId) + "\"[^>]*>");
        m.Success.Should().BeTrue("the view renders the row {0}", rowId);
        return m.Value;
    }

    private static string ChipTag(string html)
    {
        var m = Regex.Match(html, "<div class=\"excel-calendar__assignment[ \"][^>]*>");
        m.Success.Should().BeTrue("the row has one chip");
        return m.Value;
    }

    private static string? Style(string tag)
    {
        var m = Regex.Match(tag, "\\sstyle=\"([^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    private static string ClassOf(string tag) => Regex.Match(tag, "class=\"([^\"]*)\"").Groups[1].Value;

    private static AnnotationConfig Enabled() => new() { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true };

    private static CalendarAnnotationGrid Annotations() => new(
        new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>(),
        new Dictionary<string, AnnotationRowAnchor>
        {
            ["shift-100"] = new(AnnotationAnchorKind.ShiftSlot, 100, true),
            ["user-21"] = new(AnnotationAnchorKind.PersonDay, 21, false)
        },
        headerWritable: true);

    // ---- the row ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ARowWithAColouredCustomType_CarriesTheMarker_AndTheFillAndTextVariables()
    {
        var html = await _renderer.RenderAsync(RowView, RowWith("#777777", "#000000"));

        var tag = RowTag(html);
        tag.Should().EndWith(" data-type-colored>", "the marker is the last thing in the tag");
        Style(tag).Should().Be("--row-color: #777777; --row-text: #000000 ", "the fill and its text colour, then the (empty) hidden style");
    }

    [Fact]
    public async Task ARowWithAColouredCustomType_AndAnnotationAnchors_HasOneTail_MarkerFirst()
    {
        var model = CalendarGridSwitchOffPinTests.Grid("shifts");
        model.AnnotationConfig = Enabled();
        model.Annotations = Annotations();
        var row = model.Rows.Single(r => r.Id == "shift-100");
        row.TypeColor = "#3D5A80";
        row.TypeText = "#FFFFFF";

        var html = await _renderer.RenderAsync(GridView, model);

        RowTag(html).Should().EndWith(" data-type-colored data-anchor-kind=\"slot\" data-anchor-target=\"100\" data-anchor-writable=\"true\">",
            "the marker and the annotation anchors are one tail, the marker first");
        Regex.Matches(html, "data-type-colored").Count.Should().Be(1, "only the coloured row is marked");
    }

    [Fact]
    public async Task AColouredCollapsedRow_KeepsTheDisplayNoneForm()
    {
        var html = await _renderer.RenderAsync(RowView, RowWith("#777777", "#000000", isCollapsed: true));

        var style = Style(RowTag(html))!;
        style.Should().Be("--row-color: #777777; --row-text: #000000; display: none;");
        style.Split(';').Select(d => d.Trim()).Where(d => d.Length > 0).Should().Equal("--row-color: #777777", "--row-text: #000000", "display: none");
    }

    // ---- the chip -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AChipOfAColouredCustomType_GetsTheClass_AndTheFillAndTextVariables()
    {
        var html = await _renderer.RenderAsync(RowView, RowWith(null, null, chips: Chip("#777777", "#000000")));

        var tag = ChipTag(html);
        ClassOf(tag).Should().Be("excel-calendar__assignment chip-type-colored");
        Style(tag).Should().Be("--type-fill: #777777; --type-text: #000000");
    }

    [Fact]
    public async Task AChipWithARoleEdge_KeepsItsRoleVariable_NextToTheTypeVariables()
    {
        var html = await _renderer.RenderAsync(RowView, RowWith(null, null, chips: Chip("#777777", "#000000", c => c.Role = "#777777")));

        var tag = ChipTag(html);
        Style(tag).Should().Be("--_role-color: #777777; --type-fill: #777777; --type-text: #000000", "the By Person edge variable stays, the pair follows");
        tag.Should().Contain("data-role-color=\"#777777\"");
    }

    [Fact]
    public async Task ATraineePairChip_GetsTheClassOnItsOuterChip()
    {
        var html = await _renderer.RenderAsync(RowView, RowWith(null, null, chips: Chip("#3D5A80", "#FFFFFF", c => c.TraineeName = "Alice")));

        ClassOf(ChipTag(html)).Should().Be("excel-calendar__assignment has-trainee chip-type-colored");
        html.Should().Contain("excel-calendar__worker-cube").And.Contain("excel-calendar__trainee-cube");
    }

    [Fact]
    public async Task AHomeChip_IsNeverMarked_EvenWithAFill()
    {
        var html = await _renderer.RenderAsync(RowView, RowWith(null, null,
            chips: Chip("#777777", "#000000", c => { c.IsHome = true; c.ShiftStart = "00:00"; c.ShiftEnd = "23:59"; })));

        var tag = ChipTag(html);
        tag.Should().NotContain("chip-type-colored");
        (Style(tag) ?? string.Empty).Should().NotContain("--type-");
    }

    [Fact]
    public async Task ACommitmentChip_IsNeverMarked_EvenWithAFill()
    {
        var html = await _renderer.RenderAsync(RowView, RowWith(null, null, chips: Chip("#777777", "#000000", c => c.IsCommitment = true)));

        var tag = ChipTag(html);
        tag.Should().NotContain("chip-type-colored");
        (Style(tag) ?? string.Empty).Should().NotContain("--type-");
    }

    // ---- injected values ----------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task AnInvalidStoredValue_InAnyOfTheMembers_RendersExactlyWhatAnUncolouredRowAndChipRender(string payload)
    {
        var plainRow = await _renderer.RenderAsync(RowView, RowWith(null, null));
        var plainChip = await _renderer.RenderAsync(RowView, RowWith(null, null, chips: Chip(null, null)));

        // a half pair is no pair: whichever member is bad, the surface is the uncoloured one
        foreach (var (first, second) in new[] { (payload, "#000000"), ("#777777", payload), (payload, payload) })
        {
            var row = await _renderer.RenderAsync(RowView, RowWith(first, second));
            row.Should().Be(plainRow, "an invalid row colour or text colour renders the uncoloured row (pair {0}, {1})", first, second);
            row.Should().NotContain(StoredColorPayloads.Marker, "no part of the stored value may reach the markup");

            var chip = await _renderer.RenderAsync(RowView, RowWith(null, null, chips: Chip(first, second)));
            chip.Should().Be(plainChip, "an invalid chip fill or text colour renders the uncoloured chip (pair {0}, {1})", first, second);
            chip.Should().NotContain(StoredColorPayloads.Marker, "no part of the stored value may reach the markup");
        }
    }

    // ---- the switch-off pin -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheFixtureRows_WithoutAnyTypeColour_RenderTheSameBytesAsBefore()
    {
        foreach (var (index, pin) in new[] { (0, CalendarGridSwitchOffPinTests.PinRowShift), (1, CalendarGridSwitchOffPinTests.PinRowUser), (2, CalendarGridSwitchOffPinTests.PinRowDuty) })
        {
            var html = await _renderer.RenderAsync(RowView, CalendarGridSwitchOffPinTests.RowOf(index));

            CalendarGridSwitchOffPinTests.AssertPinned(html, pin);
        }
    }

    // ---- the colour key -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ALegendItem_WithAValidColour_DrawsASwatchAndTheName()
    {
        var html = await _renderer.RenderAsync(LegendItemView, new ShiftTypeLegendEntry("Night watch", "#3D5A80"));

        html.Should().Contain("shift-type-legend__item").And.Contain("shift-type-legend__swatch");
        html.Should().Contain("style=\"--type-fill: #3D5A80\"");
        html.Should().Contain("aria-hidden=\"true\"", "the swatch is decoration: the name carries the meaning");
        html.Should().Contain("Night watch");
    }

    [Fact]
    public async Task ALegendItem_WithAnInvalidColour_RendersNothing()
    {
        foreach (var payload in StoredColorPayloads.Invalid.Append(null!))
        {
            var html = await _renderer.RenderAsync(LegendItemView, new ShiftTypeLegendEntry("Night watch", payload));

            html.Trim().Should().BeEmpty("an entry whose colour is not a strict #RRGGBB is not drawn (payload {0})", payload);
        }
    }

    [Fact]
    public async Task TheLegendContainer_IsANamedGroup_AndRendersNothingWhenThereIsNoEntry()
    {
        var entries = new List<ShiftTypeLegendEntry> { new("Night watch", "#3D5A80"), new("Gate", "#F8E7B1") };

        var html = await _renderer.RenderAsync(LegendView, entries);
        var empty = await _renderer.RenderAsync(LegendView, new List<ShiftTypeLegendEntry>());

        html.Should().Contain("role=\"group\"").And.Contain("aria-label=\"Shift type colors\"");
        Regex.Matches(html, "shift-type-legend__item").Count.Should().Be(2);
        empty.Trim().Should().BeEmpty("no coloured shift type: no key, the toolbar is unchanged");
    }
}
