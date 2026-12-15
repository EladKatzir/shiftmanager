using FluentAssertions;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// LEG-01: with the annotation switch OFF the date headers' day-note chips, the "+N" trigger and the day-notes panel are
/// BYTE-identical to what they were before the legacy labelling existed. The pins were captured by rendering the real
/// <c>Default.cshtml</c> at the BASE commit (<c>34c7ca4</c>, before any LEG-01 change) over the fixed notes of
/// <see cref="LegacyDayNoteGridKit"/> — three notes on one day (plain / tabbed with a colour / deactivated tab and a
/// deleted author) and one on the next, in three shapes of viewer and column width — and they still pass after the change.
/// A pin that fails means the switch-off markup changed: that is a bug of the change, not a pin to refresh.
///
/// <para>The pinned value is the SHA-256 of the markup with CRLF folded to LF (the same helper as
/// <see cref="CalendarGridSwitchOffPinTests"/>). Switch off means: no config, a disabled config, or a config without a
/// named scope — every way the grid component leaves the grid when annotations are not drawn.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LegacyDayNoteSwitchOffPinTests
{
    private readonly RazorPartialRenderer _renderer;

    public LegacyDayNoteSwitchOffPinTests(RazorPartialRenderer renderer) => _renderer = renderer;

    // ---- the pins (captured at BASE 34c7ca4) -------------------------------------------------------------------------

    /// <summary>An assigner on the All view, the week default column (one inline chip), tab dots and tab badges.</summary>
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinAssignerAllTab = "697B89A62ABE791162CF79B1B290065BFA881DD7AE6A7BBBD1904B8E3CEB3820";

    /// <summary>A notes-only writer on a real tab, a wide column (two inline chips).</summary>
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinWriterOnTab = "4BBDCC2731416D27688F700AE4B123963DE7BCCFE4A067DF70977C2EBC981CF6";

    /// <summary>A reader on the All view, a narrow column (no inline chip: the trigger alone carries the count).</summary>
    // PT-03 / D13: re-captured at the total-column default width 116 (Q13 = A, then D13: 112 did not hold the Hebrew header at its real size); the only byte difference to the pin before is the total <col>: data-default-width and style width 112 -> 116.
    internal const string PinReaderNarrow = "9E142A00761089B9D4D61A5D35B39485E5EE94417D3C7623DD044273B51E89EF";

    private static ExcelCalendarTableViewModel Assigner(AnnotationConfig? config = null) =>
        LegacyDayNoteGridKit.Grid(canWriteNote: true, isReadOnly: false, allTab: true, dayWidth: null, annotationConfig: config);

    private static ExcelCalendarTableViewModel Writer(AnnotationConfig? config = null) =>
        LegacyDayNoteGridKit.Grid(canWriteNote: true, isReadOnly: true, allTab: false, dayWidth: 150, annotationConfig: config);

    private static ExcelCalendarTableViewModel Reader(AnnotationConfig? config = null) =>
        LegacyDayNoteGridKit.Grid(canWriteNote: false, isReadOnly: true, allTab: true, dayWidth: 60, annotationConfig: config);

    [Fact]
    public async Task AnAssignerOnAll_RendersTheSameBytesAsBefore()
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Assigner());

        CalendarGridSwitchOffPinTests.AssertPinned(html, PinAssignerAllTab);
    }

    [Fact]
    public async Task ANotesOnlyWriterOnATab_RendersTheSameBytesAsBefore()
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Writer());

        CalendarGridSwitchOffPinTests.AssertPinned(html, PinWriterOnTab);
    }

    [Fact]
    public async Task AReaderInANarrowColumn_RendersTheSameBytesAsBefore()
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Reader());

        CalendarGridSwitchOffPinTests.AssertPinned(html, PinReaderNarrow);
    }

    // ---- every way of "off" is the same bytes ------------------------------------------------------------------------

    public static TheoryData<string> OffConfigs => new() { "disabled", "no scope", "no calendar" };

    private static AnnotationConfig? OffConfig(string kind) => kind switch
    {
        "disabled" => new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = false },
        "no scope" => new AnnotationConfig { ScopeKey = "", CalendarKey = "shifts:1:1", Enabled = true },
        _ => new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "", Enabled = true }
    };

    [Theory]
    [MemberData(nameof(OffConfigs))]
    public async Task ADisabledOrUnnamedConfig_RendersTheSameBytesAsNoConfig(string kind)
    {
        var plain = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Assigner());
        var off = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, Assigner(OffConfig(kind)));

        off.Should().Be(plain, "a grid whose annotation config is not enabled with a named scope is the legacy grid");
        CalendarGridSwitchOffPinTests.AssertPinned(off, PinAssignerAllTab);
    }
}
