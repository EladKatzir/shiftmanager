using System.Globalization;
using System.Net;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;

namespace ShiftManager.Tests.UnitTests.Helpers;

/// <summary>
/// Proves <see cref="RazorPartialRenderer"/> on a real, DI-dependent partial: <c>_CalendarRow.cshtml</c> injects
/// <c>IStringLocalizer&lt;SharedResources&gt;</c> and uses the app's <c>&lt;icon&gt;</c> tag helper, so a passing
/// render shows the renderer really runs the app's view engine and service provider (not a stub).
///
/// Every test class that renders a partial must carry the collection attribute below, so the whole run shares
/// ONE booted app (each boot runs every startup seeder).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class RazorPartialRendererTests
{
    private const string CalendarRowPartial = "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml";
    private static readonly DateOnly Today = new(2026, 10, 14);

    private readonly RazorPartialRenderer _renderer;

    public RazorPartialRendererTests(RazorPartialRenderer renderer)
    {
        _renderer = renderer;
    }

    /// <summary>One row, one cell (today): a full 2/2 capacity badge and one removable shift chip.</summary>
    private static ExcelCalendarRowViewModel RowWithOneKnownCell(bool isReadOnly = false) => new()
    {
        Row = new ExcelCalendarRow
        {
            Id = "user-7",
            Label = "Dana Levi",
            Icon = "shield",
            Cells =
            {
                [Today] = new ExcelCalendarCell
                {
                    Capacity = 2,
                    DefaultCapacity = 2,
                    Assignments =
                    {
                        new ExcelCalendarAssignment { Id = 41, Name = "Night Watch", UserId = 7, ShiftTypeId = 3 },
                    },
                },
            },
        },
        Days = new List<DateOnly> { Today },
        Today = Today,
        IsReadOnly = isReadOnly,
    };

    [Fact]
    public async Task RenderAsync_RendersTheKnownCell_WithItsStateClassesAndChip()
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneKnownCell());

        html.Should().Contain("data-row-id=\"user-7\"");
        html.Should().Contain("data-date=\"2026-10-14\"");
        html.Should().Contain("excel-calendar__cell--today", "the cell's date equals the model's Today");
        html.Should().Contain("excel-calendar__capacity-badge excel-calendar__capacity-badge--full",
            "capacity 2 of 2 is full");
        html.Should().Contain("<span class=\"excel-calendar__assignment-name\">Night Watch</span>");
        html.Should().Contain("excel-calendar__remove-btn", "an editable grid offers the × on a saved chip");
        html.Should().Contain("excel-calendar__row-icon");
        html.Should().NotContain("<icon", "the app's <icon> tag helper must have run, not been echoed as markup");
        html.Should().Contain("<svg");
    }

    [Fact]
    public async Task RenderAsync_ReadOnlyModel_DropsTheEditAffordances()
    {
        var html = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneKnownCell(isReadOnly: true));

        html.Should().Contain("excel-calendar__cell--readonly");
        html.Should().NotContain("excel-calendar__remove-btn");
        html.Should().NotContain("excel-calendar__add-btn");
        html.Should().Contain("Night Watch", "read-only still shows the assignment");
    }

    [Fact]
    public async Task RenderAsync_ResolvesTheInjectedLocalizer_InTheRequestedCulture()
    {
        var english = await _renderer.RenderAsync(CalendarRowPartial, RowWithOneKnownCell());
        var hebrew = await _renderer.RenderAsync(
            CalendarRowPartial, RowWithOneKnownCell(), CultureInfo.GetCultureInfo("he-IL"));

        // The default HtmlEncoder escapes non-ASCII, so decode before comparing Hebrew text.
        WebUtility.HtmlDecode(english).Should().Contain("aria-label=\"Add Assignment\"");
        WebUtility.HtmlDecode(hebrew).Should().Contain("aria-label=\"הוספת הקצאה\"");
    }

    [Fact]
    public async Task RenderAsync_UnknownView_ThrowsAndNamesTheMissingPath()
    {
        var act = () => _renderer.RenderAsync("~/Pages/Shared/DoesNotExist.cshtml", new object());

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*DoesNotExist.cshtml*");
    }
}
