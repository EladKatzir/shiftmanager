using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Moq;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using Pins = ShiftManager.Tests.UnitTests.ViewComponents.CalendarGridSwitchOffPinTests;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// EVT-04 (R109), render level: the one attribute pair a chip body needs to open its details —
/// <c>data-details-type="shift|chore|duty"</c> and, for a chip with an id of its own, <c>data-details-id</c> — and the
/// grid-root contract of 05 §9 (<c>data-annotation-scope</c>, <c>data-annotation-calendar</c>,
/// <c>data-annotation-tab</c>, <c>data-annotations-enabled</c>).
///
/// <para>Everything is rendered ONLY with the switch on. With it off the markup is byte-identical to BASE: the
/// <see cref="CalendarGridSwitchOffPinTests"/> pins (captured at <c>5816d0f</c>) hold with the builders' details types
/// set, and with an <see cref="AnnotationConfig"/> that is present but not enabled. Renders the real
/// <c>Default.cshtml</c> and <c>_CalendarRow.cshtml</c> through the <see cref="RazorPartialRenderer"/>.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarDetailsEmitterRenderTests
{
    private readonly RazorPartialRenderer _renderer;

    public CalendarDetailsEmitterRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    // ---- fixtures --------------------------------------------------------------------------------------------------

    /// <summary>The pin fixture's chips with the details types its builders would set: real shifts, a real chore and
    /// a real duty carry one; the overlay chip (Id 0) carries a type but no id; everything else stays untagged.</summary>
    private static void Tag(ExcelCalendarTableViewModel grid)
    {
        foreach (var row in grid.Rows)
            Tag(row);
    }

    private static void Tag(ExcelCalendarRow row)
    {
        foreach (var chip in row.Cells.Values.SelectMany(c => c.Assignments))
        {
            if (chip.Id > 0 && chip.ShiftTypeId.HasValue && !chip.IsBusyElsewhere)
                chip.DetailsType = "shift";
            else if (chip.Id > 0 && chip.Role == "chore")
                chip.DetailsType = "chore";
            else if (chip.Id > 0 && row.Id.StartsWith("dutytype-", StringComparison.Ordinal))
                chip.DetailsType = "duty";
            else if (chip.Id == 0 && chip.Role == "duty")
                chip.DetailsType = "duty"; // an overlay: a type, no id of its own
        }
    }

    private static ExcelCalendarRowViewModel Row(int index, bool enabled, bool tag)
    {
        var row = Pins.RowOf(index);
        if (tag)
            Tag(row.Row);
        row.AnnotationsEnabled = enabled;
        return row;
    }

    private static string Flat(string html) => Regex.Replace(html, "\\s+", " ");

    private static List<string> ChipTags(string html) =>
        Regex.Matches(html, "<div class=\"excel-calendar__assignment[ \"][^>]*>").Select(m => Flat(m.Value)).ToList();

    private static string RootTag(string html)
    {
        var m = Regex.Match(html, "<div class=\"excel-calendar[ \"][^>]*>");
        m.Success.Should().BeTrue();
        return Flat(m.Value);
    }

    private static readonly Regex DetailsAttributes =
        new(" data-details-type=\"[a-z]+\"( data-details-id=\"[0-9]+\")?", RegexOptions.CultureInvariant);

    private static readonly Regex RootAttributes =
        new(" data-annotation-scope=\"[^\"]*\" data-annotation-calendar=\"[^\"]*\" data-annotation-tab=\"[0-9]*\" data-annotations-enabled",
            RegexOptions.CultureInvariant);

    // ---- _CalendarRow: switch off ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, Pins.PinRowShift)]
    [InlineData(1, Pins.PinRowUser)]
    [InlineData(2, Pins.PinRowDuty)]
    public async Task SwitchOff_TheDetailsTypesTheBuildersSet_ChangeNoByteOfARow(int index, string pin)
    {
        var tagged = await _renderer.RenderAsync(Pins.RowView, Row(index, enabled: false, tag: true));
        var untagged = await _renderer.RenderAsync(Pins.RowView, Row(index, enabled: false, tag: false));

        tagged.Should().Be(untagged);
        tagged.Should().NotContain("data-details");
        Pins.AssertPinned(tagged, pin);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SwitchOn_WithoutAnyDetailsType_RendersTheSwitchOffBytes(int index)
    {
        var enabled = await _renderer.RenderAsync(Pins.RowView, Row(index, enabled: true, tag: false));
        var off = await _renderer.RenderAsync(Pins.RowView, Row(index, enabled: false, tag: false));

        enabled.Should().Be(off, "a chip the builder gave no details type gets no attribute at all");
    }

    // ---- _CalendarRow: switch on -------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_ARealChip_CarriesItsTypeAndId_AsTheLastAttributesOfItsTag()
    {
        var html = await _renderer.RenderAsync(Pins.RowView, Row(1, enabled: true, tag: true));

        var tags = ChipTags(html);
        // Last in the tag: Razor stops treating the attributes AFTER a dynamic piece as omitted-when-null, so anything
        // before title="@AssignmentTooltip" would turn that omitted title into title="" and change the switch-off bytes.
        tags.Should().Contain(t => t.EndsWith(" data-details-type=\"shift\" data-details-id=\"11\">", StringComparison.Ordinal));
        tags.Single(t => t.Contains("data-assignment-id=\"7\"", StringComparison.Ordinal))
            .Should().Contain(" data-details-type=\"chore\" data-details-id=\"7\"");
    }

    [Fact]
    public async Task SwitchOn_AnOverlayChipWithoutAnId_CarriesTheTypeOnly()
    {
        var html = await _renderer.RenderAsync(Pins.RowView, Row(1, enabled: true, tag: true));

        var overlay = ChipTags(html).Single(t => t.Contains("data-assignment-id=\"0\"", StringComparison.Ordinal)
            && t.Contains("data-details-type=\"duty\"", StringComparison.Ordinal));
        overlay.Should().NotContain("data-details-id");
    }

    [Fact]
    public async Task SwitchOn_OnlyTheTaggedChipsCarryDetails_NotNotesGhostsOrStagedChips()
    {
        var html = await _renderer.RenderAsync(Pins.RowView, Row(1, enabled: true, tag: true));

        var tagged = ChipTags(html).Where(t => t.Contains("data-details-type", StringComparison.Ordinal)).ToList();
        tagged.Should().HaveCount(4, "the real shift, the real chore, the duty overlay and the HOME row of the fixture's By Person row");
        // The text entry, overview note, "busy elsewhere" ghost, commitment and staged chips carry none.
        ChipTags(html).Where(t => t.Contains("data-entry-type=\"text\"", StringComparison.Ordinal)
                || t.Contains("is-busy-elsewhere", StringComparison.Ordinal)
                || t.Contains("chip-commitment", StringComparison.Ordinal)
                || t.Contains("data-draft-chore-key=\"k1\"", StringComparison.Ordinal))
            .Should().OnlyContain(t => !t.Contains("data-details", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("note")]
    [InlineData("SHIFT")]
    [InlineData("shift ")]
    [InlineData("\" onmouseover=\"alert(1)")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("")]
    public async Task SwitchOn_AnUnknownDetailsType_IsNeverEmitted(string type)
    {
        var model = Row(0, enabled: true, tag: false);
        model.Row.Cells.Values.SelectMany(c => c.Assignments).First().DetailsType = type;

        var html = await _renderer.RenderAsync(Pins.RowView, model);

        html.Should().NotContain("data-details");
        html.Should().NotContain("alert(1)");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SwitchOn_TakingTheDetailsAttributesOut_LeavesTheSwitchOffBytes(int index)
    {
        var enabled = await _renderer.RenderAsync(Pins.RowView, Row(index, enabled: true, tag: true));
        var off = await _renderer.RenderAsync(Pins.RowView, Row(index, enabled: false, tag: true));

        enabled.Should().Contain("data-details-type");
        DetailsAttributes.Replace(enabled, string.Empty).Should().Be(off,
            "the details attributes are the ONLY difference the switch makes to a row");
    }

    // ---- Default.cshtml: the grid root ---------------------------------------------------------------------------------

    public static TheoryData<string, bool, string> Grids => new()
    {
        { "shifts", false, Pins.PinGridShifts },
        { "chores", true, Pins.PinGridChoresGrouped },
        { "oncall", false, Pins.PinGridOnCall },
    };

    [Theory]
    [MemberData(nameof(Grids))]
    public async Task SwitchOff_AGridWithNoConfig_OrADisabledOne_RendersTheSwitchOffBytes(string calendarType, bool groups,
        string pin)
    {
        var none = Pins.Grid(calendarType, groups);
        var disabled = Pins.Grid(calendarType, groups);
        Tag(disabled);
        disabled.AnnotationConfig = new AnnotationConfig
        {
            ScopeKey = "shifts:1:1:tab2", CalendarKey = "shifts:1:1", TabId = 2, Enabled = false
        };

        var noneHtml = await _renderer.RenderAsync(Pins.GridView, none);
        var disabledHtml = await _renderer.RenderAsync(Pins.GridView, disabled);

        Pins.AssertPinned(noneHtml, pin);
        disabledHtml.Should().Be(noneHtml, "a config that is not enabled changes nothing — tagged chips included");
    }

    [Fact]
    public async Task SwitchOn_TheGridRootCarriesTheScopeContract_AndNothingElseChanges_ExceptTheChipsDetails()
    {
        var on = Pins.Grid("shifts");
        Tag(on);
        on.AnnotationConfig = new AnnotationConfig
        {
            ScopeKey = "shifts:1:1:tab2", CalendarKey = "shifts:1:1", TabId = 2, Enabled = true
        };
        var off = Pins.Grid("shifts");
        Tag(off);

        var onHtml = await _renderer.RenderAsync(Pins.GridView, on);
        var offHtml = await _renderer.RenderAsync(Pins.GridView, off);

        var root = RootTag(onHtml);
        root.Should().Contain(" data-max-col-width=\"")
            .And.Contain(" data-annotation-scope=\"shifts:1:1:tab2\" data-annotation-calendar=\"shifts:1:1\" data-annotation-tab=\"2\" data-annotations-enabled>");
        RootTag(offHtml).Should().NotContain("data-annotation");
        // Every difference is a root attribute or a chip's details attribute.
        DetailsAttributes.Replace(RootAttributes.Replace(onHtml, string.Empty), string.Empty).Should().Be(offHtml);
        ChipTags(onHtml).Should().Contain(t => t.Contains("data-details-type=\"shift\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SwitchOn_ACalendarLevelHasAnEmptyTab()
    {
        var grid = Pins.Grid("shifts");
        grid.AnnotationConfig = new AnnotationConfig
        {
            ScopeKey = "shifts:6:tech", CalendarKey = "shifts:6:tech", TabId = null, Enabled = true
        };

        var root = RootTag(await _renderer.RenderAsync(Pins.GridView, grid));

        root.Should().Contain(" data-annotation-scope=\"shifts:6:tech\" data-annotation-calendar=\"shifts:6:tech\" data-annotation-tab=\"\" data-annotations-enabled>");
    }

    [Theory]
    [InlineData("shifts", false)] // flat rows
    [InlineData("chores", true)]  // grouped rows AND ungrouped rows of a grid that has groups
    public async Task SwitchOn_TheRowsOfEveryRenderPath_CarryTheirChipsDetails(string calendarType, bool groups)
    {
        var grid = Pins.Grid(calendarType, groups);
        Tag(grid);
        grid.AnnotationConfig = new AnnotationConfig
        {
            ScopeKey = "chores:1", CalendarKey = "chores:1", Enabled = true
        };

        var html = await _renderer.RenderAsync(Pins.GridView, grid);

        // The fixture tags 2 shifts (By Shift row) + 2 shifts, 1 chore and 1 duty overlay (By Person row) + 1 real duty
        // = 7 chips with a type, 6 of them with an id (the overlay has none), whichever way the rows are laid out.
        ChipTags(html).Count(t => t.Contains("data-details-type", StringComparison.Ordinal)).Should().Be(7);
        ChipTags(html).Count(t => t.Contains("data-details-id", StringComparison.Ordinal)).Should().Be(6);
    }

    [Theory]
    [InlineData("", "shifts:1:1")]
    [InlineData("shifts:1:1", "")]
    public async Task SwitchOn_AConfigWithoutAScopeOrCalendar_EmitsNothing(string scope, string calendar)
    {
        var grid = Pins.Grid("shifts");
        Tag(grid);
        grid.AnnotationConfig = new AnnotationConfig { ScopeKey = scope, CalendarKey = calendar, Enabled = true };
        var plain = Pins.Grid("shifts");
        Tag(plain);

        var html = await _renderer.RenderAsync(Pins.GridView, grid);

        html.Should().Be(await _renderer.RenderAsync(Pins.GridView, plain), "no scope, no annotation surface");
    }

    // ---- the view component decides "enabled" once per render -----------------------------------------------------------

    private static async Task<ExcelCalendarTableViewModel> InvokeAsync(ExcelCalendarTableViewModel model, bool switchOn)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        var component = new ExcelCalendarTableViewComponent(
            Mock.Of<ICalendarRowOrderService>(), Mock.Of<ICalendarColumnWidthService>(), feature.Object)
        {
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = new DefaultHttpContext(),
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                }
            }
        };

        await component.InvokeAsync(model);
        return model;
    }

    [Theory]
    [InlineData(true, "shifts:1:1", true)]
    [InlineData(false, "shifts:1:1", false)]
    [InlineData(true, "", false)]
    public async Task TheViewComponent_EnablesTheConfig_OnlyWithTheSwitchOnAndAScope(bool switchOn, string scope,
        bool expected)
    {
        var model = Pins.Grid("shifts");
        model.AnnotationConfig = new AnnotationConfig { ScopeKey = scope, CalendarKey = scope, Enabled = false };

        (await InvokeAsync(model, switchOn)).AnnotationConfig!.Enabled.Should().Be(expected);
    }

    [Fact]
    public async Task TheViewComponent_NeverTurnsAConfigOnThatTheSwitchTurnedOff_EvenIfThePageSetItEnabled()
    {
        var model = Pins.Grid("shifts");
        model.AnnotationConfig = new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true };

        (await InvokeAsync(model, switchOn: false)).AnnotationConfig!.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task TheViewComponent_LeavesAPageWithoutAConfigAlone()
    {
        var model = Pins.Grid("shifts");

        (await InvokeAsync(model, switchOn: true)).AnnotationConfig.Should().BeNull();
    }

    // ---- the page includes: the popover's stylesheet and script, only with the switch on ------------------------------

    private const string AssetsPartial = "~/Pages/Shared/_CalendarAssignmentDetailsAssets.cshtml";

    [Fact]
    public async Task TheAssetsPartial_WritesNothingAtAll_WithTheSwitchOff()
    {
        // The three calendar pages call it inline, with no whitespace of their own: off must be exactly empty.
        (await _renderer.RenderAsync(AssetsPartial, false)).Should().BeEmpty();
    }

    [Fact]
    public async Task TheAssetsPartial_IncludesTheStylesheetAndTheScript_WithTheSwitchOn()
    {
        var html = await _renderer.RenderAsync(AssetsPartial, true);

        html.Should().Contain("<link rel=\"stylesheet\" href=\"/css/calendar-assignment-details.css")
            .And.Contain("<script src=\"/js/calendar-assignment-details.js");
    }
}
