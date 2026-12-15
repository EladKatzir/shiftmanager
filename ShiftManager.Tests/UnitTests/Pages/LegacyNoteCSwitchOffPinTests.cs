using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.ViewComponents;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// LEG-02: with the annotation switch OFF the legacy Overview note ("C") renders the BYTES it rendered at BASE
/// (<c>91bb63d</c>). <see cref="LegacyNoteSwitchOffPinTests"/> already pins the Overview note span and the By Shift
/// 📋 badge; these pins add what it does not draw: the By Person <c>overview-note</c> chip (Shifts and Chores) and the
/// On-Call 📋 badge (which carries several people's notes joined by a line break). The hashes were captured from the base
/// tree BEFORE any LEG-02 production change, over fixed models; the same helper (<see cref="LegacyNoteSwitchOffPinTests.Sha"/>)
/// normalises the output. A failing pin is a bug of the change, not a pin to refresh.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LegacyNoteCSwitchOffPinTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);
    private static readonly DateOnly Day2 = Start.AddDays(1);

    private readonly RazorPartialRenderer _host;

    public LegacyNoteCSwitchOffPinTests(RazorPartialRenderer host) => _host = host;

    // ---- the pins (captured at BASE 91bb63d) -----------------------------------------------------------------------------

    // the row partial draws a By Person row the same way for the Shifts and the Chores calendar type
    internal const string PinRowByPersonOverviewChips = "DB5A0B121DF5D237872C600A32298C0FA58095E564B2BB6CE1AF0A557F277114";
    internal const string PinRowOnCallOverviewBadge = "FC7FC50629A8E984611003756B7A86655BA945C80EE9FD2F77CC2CC360F850F2";
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinGridShiftsByPersonOverviewChips = "DDC2BDF0C506C71DC9B5BC5311A8B9CC8E6E45A6B416613A2707E759DFA26FFB";
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinGridChoresOverviewChips = "DCEA57326A4D92B6CA72BC5DC0C057D3CB52A2B3EB0B54210602B324ADF93BF7";

    // ---- the fixed models ------------------------------------------------------------------------------------------------

    /// <summary>A By Person row: an overview-note chip (Id 0, never removable) beside a shift chip and a person note.</summary>
    internal static ExcelCalendarRow ByPersonRowWithOverviewChips() => new()
    {
        Id = "user-21", Label = "Bob", ShiftCount = 1,
        Cells =
        {
            [Start] = new ExcelCalendarCell
            {
                Assignments =
                {
                    new ExcelCalendarAssignment { Id = 11, Name = "Morning", UserId = 21, ShiftTypeId = 100, ShiftStart = "07:00", ShiftEnd = "15:00" },
                    new ExcelCalendarAssignment { Id = 5, Name = "Left early", UserId = 21, Role = "text-entry" },
                    new ExcelCalendarAssignment { Id = 0, Name = "Desk <b>note</b> & more", UserId = 21, Role = "overview-note" },
                },
            },
            [Day2] = new ExcelCalendarCell
            {
                Assignments = { new ExcelCalendarAssignment { Id = 0, Name = "Only the desk note", UserId = 21, Role = "overview-note" } },
            },
        },
    };

    /// <summary>A duty row: the aggregated 📋 badge (two people's notes joined by a line break) beside a person note.</summary>
    internal static ExcelCalendarRow OnCallRowWithOverviewBadge() => new()
    {
        Id = "dutytype-0", Label = "Hakam", Icon = "shield",
        Cells =
        {
            [Start] = new ExcelCalendarCell
            {
                Assignments = { new ExcelCalendarAssignment { Id = 9, Name = "Bob", UserId = 21, IsRemovableByViewer = true } },
                Overlay = new ExcelCalendarOverlay
                {
                    HasTextEntry = true, TextEntryTexts = { "On the phone" },
                    HasOverviewNote = true, OverviewNoteText = "First <i>note</i>\nSecond & last",
                },
            },
            [Day2] = new ExcelCalendarCell
            {
                Overlay = new ExcelCalendarOverlay { HasOverviewNote = true, OverviewNoteText = "Single desk note" },
            },
        },
    };

    // ---- the row partial and the grids ---------------------------------------------------------------------------------------

    internal static ExcelCalendarRowViewModel RowOf(ExcelCalendarRow row, string calendarType, bool readOnly = false) => new()
    {
        Row = row,
        Days = Enumerable.Range(0, 7).Select(i => Start.AddDays(i)).ToList(),
        Today = new DateOnly(2098, 1, 1),
        IsReadOnly = readOnly,
        HasShiftCount = row.ShiftCount.HasValue,
        RowIndex = 2,
        CalendarType = calendarType,
    };

    private static void AssertPin(string html, string pin, string what)
    {
        var actual = LegacyNoteSwitchOffPinTests.Sha(html);
        (actual == pin).Should().BeTrue("the switch-off {0} must stay byte-identical to BASE; actual SHA-256 = {1}", what, actual);
    }

    [Theory]
    [InlineData("shifts")]
    [InlineData("chores")]
    public async Task TheByPersonRow_WithOverviewNoteChips_RendersTheBaseBytes(string calendarType)
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.RowView, RowOf(ByPersonRowWithOverviewChips(), calendarType));

        html.Should().Contain("data-role-color=\"overview-note\"", "the model draws an overview-note chip");
        AssertPin(html, PinRowByPersonOverviewChips, "By Person row (" + calendarType + ")");
    }

    [Fact]
    public async Task TheOnCallRow_WithTheOverviewNoteBadge_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.RowView, RowOf(OnCallRowWithOverviewBadge(), "oncall"));

        html.Should().Contain("excel-calendar__badge--note");
        AssertPin(html, PinRowOnCallOverviewBadge, "On-Call row");
    }

    [Fact]
    public async Task TheShiftsGrid_WithOverviewNoteChips_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.GridView,
            LegacyNoteSwitchOffPinTests.Grid("shifts", ByPersonRowWithOverviewChips()));

        AssertPin(html, PinGridShiftsByPersonOverviewChips, "Shifts grid");
    }

    [Fact]
    public async Task TheChoresGrid_WithOverviewNoteChips_RendersTheBaseBytes()
    {
        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.GridView,
            LegacyNoteSwitchOffPinTests.Grid("chores", ByPersonRowWithOverviewChips()));

        AssertPin(html, PinGridChoresOverviewChips, "Chores grid");
    }
}
