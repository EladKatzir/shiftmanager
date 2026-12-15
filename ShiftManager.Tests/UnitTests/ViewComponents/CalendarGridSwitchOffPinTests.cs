using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// EVT-04 (R109): with the annotation switch off the calendar grid's HTML must be BYTE-identical to what it was before
/// the assignment-details emitter existed. These pins were captured by rendering the real <c>Default.cshtml</c> and
/// <c>_CalendarRow.cshtml</c> at the BASE commit (<c>5816d0f</c>, before any EVT-04 change) over a fixed, rich model —
/// every chip kind the three calendars draw: a By Shift chip with a trainee, a real shift, a real chore, an on-call
/// duty, overlay chips (Id 0), note chips, a HOME chip, a "busy elsewhere" ghost, a commitment, staged draft chips —
/// and they still pass after it. A pin that fails here means the switch-off markup changed: that is a bug of the
/// change, not a pin to refresh.
///
/// <para>The pinned value is the SHA-256 of the markup with CRLF folded to LF (the checkout's line-ending setting must
/// not matter); nothing else is normalised, so a stray space or newline fails the pin.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarGridSwitchOffPinTests
{
    internal const string GridView = "~/Pages/Shared/Components/ExcelCalendarTable/Default.cshtml";
    internal const string RowView = "~/Pages/Shared/Components/ExcelCalendarTable/_CalendarRow.cshtml";

    private static readonly DateOnly Start = new(2099, 1, 3);
    private static readonly DateOnly Day2 = Start.AddDays(1);
    private static readonly DateOnly Day3 = Start.AddDays(2);

    private readonly RazorPartialRenderer _renderer;

    public CalendarGridSwitchOffPinTests(RazorPartialRenderer renderer) => _renderer = renderer;

    // ---- the fixed model -------------------------------------------------------------------------------------------

    /// <summary>One By Shift row, one By Person row and one duty row, each with every chip kind its calendar draws.</summary>
    internal static List<ExcelCalendarRow> Rows() => new()
    {
        new ExcelCalendarRow
        {
            Id = "shift-100", Label = "Morning", SubLabel = "07:00-15:00", Color = "#3b82f6",
            Cells =
            {
                [Start] = new ExcelCalendarCell
                {
                    Capacity = 1, DefaultCapacity = 2,
                    Assignments =
                    {
                        new ExcelCalendarAssignment { Id = 11, Name = "Bob", UserId = 21, ShiftTypeId = 100, TraineeUserId = 20, TraineeName = "Alice" },
                        new ExcelCalendarAssignment { Id = 12, Name = "Eve", UserId = 29, ShiftTypeId = 100, SubLabel = "note <b>x</b>" },
                    },
                },
            },
        },
        new ExcelCalendarRow
        {
            Id = "user-21", Label = "Bob", ShiftCount = 3, GroupId = null,
            Cells =
            {
                [Start] = new ExcelCalendarCell
                {
                    Assignments =
                    {
                        new ExcelCalendarAssignment { Id = 11, Name = "Morning", UserId = 21, ShiftTypeId = 100, ShiftStart = "07:00", ShiftEnd = "15:00" },
                        new ExcelCalendarAssignment { Id = 7, Name = "Mop", UserId = 21, Role = "chore", AssignmentTooltip = "Mop 09:00" },
                        new ExcelCalendarAssignment { Id = 0, Name = "Hakam", Role = "duty" },
                        new ExcelCalendarAssignment { Id = 0, Name = "Evening", SubLabel = "15:00–23:00", UserId = 21, IsCommitment = true },
                    },
                    Overlay = new ExcelCalendarOverlay { HasVacation = false, HasOnDuty = true, OtherItems = { "Evening" } },
                },
                [Day2] = new ExcelCalendarCell
                {
                    Assignments =
                    {
                        new ExcelCalendarAssignment { Id = 5, Name = "Left early", UserId = 21, Role = "text-entry", IsRemovableByViewer = true },
                        new ExcelCalendarAssignment { Id = 0, Name = "Note", Role = "overview-note" },
                        new ExcelCalendarAssignment { Id = 13, Name = "Elsewhere", UserId = 21, ShiftTypeId = 101, IsBusyElsewhere = true },
                        new ExcelCalendarAssignment { Id = 14, Name = "Home", UserId = 21, ShiftTypeId = 104, IsHome = true, ShiftStart = "00:00", ShiftEnd = "23:59", SourceTimeOffRequestId = 3, SourceTimeOffRequestType = 0 },
                    },
                },
                [Day3] = new ExcelCalendarCell
                {
                    Note = "legacy <note> & more",
                    Assignments =
                    {
                        new ExcelCalendarAssignment { Id = 0, Name = "Staged", UserId = 21, ShiftTypeId = 100 },
                        new ExcelCalendarAssignment { Id = 0, Name = "Staged chore", UserId = 21, DraftChoreKey = "k1", Role = "chore" },
                    },
                },
            },
        },
        new ExcelCalendarRow
        {
            Id = "dutytype-0", Label = "Hakam", Icon = "shield",
            Cells =
            {
                [Start] = new ExcelCalendarCell
                {
                    Assignments =
                    {
                        new ExcelCalendarAssignment { Id = 9, Name = "Bob", UserId = 21, IsRemovableByViewer = true },
                        new ExcelCalendarAssignment { Id = 0, Name = "Staged duty", UserId = 29 },
                    },
                },
            },
        },
    };

    internal static ExcelCalendarTableViewModel Grid(string calendarType, bool withGroups = false)
    {
        var rows = Rows();
        List<ExcelCalendarGroup>? groups = null;
        if (withGroups)
        {
            groups = new List<ExcelCalendarGroup>
            {
                new() { Id = "g1", Name = "Group 1", SortOrder = 0, MemberCount = 1 },
            };
            rows[1].GroupId = "g1"; // the By Person row sits in a group; the others stay ungrouped
        }
        return new ExcelCalendarTableViewModel
        {
            StartDate = Start,
            EndDate = Start.AddDays(6),
            ViewMode = "week",
            CalendarType = calendarType,
            Rows = rows,
            Groups = groups,
            TotalRows = rows.Count + (groups?.Count ?? 0) + 1,
            RowOrderContextKey = "shifts:1:1:user",
            ColumnWidthContextKey = "shifts:1:1",
        };
    }

    internal static ExcelCalendarRowViewModel RowOf(int index, bool readOnly = false) => new()
    {
        Row = Rows()[index],
        Days = Enumerable.Range(0, 7).Select(i => Start.AddDays(i)).ToList(),
        Today = new DateOnly(2098, 1, 1),
        IsReadOnly = readOnly,
        HasShiftCount = index == 1,
        RowIndex = index + 2,
    };

    internal static string Sha(string html) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html.Replace("\r\n", "\n", StringComparison.Ordinal))));

    internal static void AssertPinned(string html, string pin)
    {
        var actual = Sha(html);
        (actual == pin).Should().BeTrue("the switch-off markup must stay byte-identical to BASE; actual SHA-256 = {0}", actual);
    }

    // ---- the pins (captured at BASE 5816d0f) -------------------------------------------------------------------------

    internal const string PinRowShift = "B546E227CE0FC414E7FF149603A0F04DBF8F7DC79CE434EF2953E275A2A4A4C0";
    internal const string PinRowUser = "69A237ECC7D091E6F45D9557BD848A421B95A187C5249D3E65837AB1F349E396";
    internal const string PinRowDuty = "0B0336FE18C7FBB590386B38547B5C0E6C34E4347886CBB6E9AAC2C9B2068A75";
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinGridShifts = "ADA00B2E0721A5885706D476E215216D890468B51D16338CC9FA7085A719475A";
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinGridChoresGrouped = "BAE2BFC76EED4E96A7ABF0DFC831495EDD2BB1DDA67CCFF24BE1D6EF4F4B75F5";
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinGridOnCall = "ED7BD72E57C9961E8047FFF82FB097988BEB59D7D34F68C4E305E4AE35F1A6E6";

    [Theory]
    [InlineData(0, PinRowShift)]
    [InlineData(1, PinRowUser)]
    [InlineData(2, PinRowDuty)]
    public async Task TheRowPartial_RendersTheSameBytesAsBefore(int index, string pin)
    {
        var html = await _renderer.RenderAsync(RowView, RowOf(index));

        AssertPinned(html, pin);
    }

    [Fact]
    public async Task TheShiftsGrid_RendersTheSameBytesAsBefore()
    {
        var html = await _renderer.RenderAsync(GridView, Grid("shifts"));

        AssertPinned(html, PinGridShifts);
    }

    [Fact]
    public async Task TheChoresGrid_WithGroups_RendersTheSameBytesAsBefore()
    {
        var html = await _renderer.RenderAsync(GridView, Grid("chores", withGroups: true));

        AssertPinned(html, PinGridChoresGrouped);
    }

    [Fact]
    public async Task TheOnCallGrid_RendersTheSameBytesAsBefore()
    {
        var html = await _renderer.RenderAsync(GridView, Grid("oncall"));

        AssertPinned(html, PinGridOnCall);
    }
}
