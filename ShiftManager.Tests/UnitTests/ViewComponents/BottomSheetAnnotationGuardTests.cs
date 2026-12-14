using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// UI-02-FX2 AF-3: on a phone a tap on the notes marker, the expand control, the cell pencil or the context indicator ALSO opened the
/// cell's bottom sheet, because <c>calendar-bottom-sheet.js</c> opens the sheet for any click inside a cell and had no exclusion for the
/// annotation layer (the expand script's <c>stopPropagation()</c> cannot stop a listener on the same node and phase). The behaviour is
/// covered by the Node test <c>tests/js/annotation-bottom-sheet-guard.test.js</c> (the real scripts in a fake page that dispatches like a
/// browser); these guards keep the fix and its switch-off safety in the C# suite:
/// <list type="bullet">
/// <item>the guard names exactly the annotation layer's controls and sits in the cell handler before the sheet is prepared;</item>
/// <item>with the switch OFF none of those classes is ever rendered (so the guard's selector can never match there), and the classes the
/// guard names are the ones the switch-on markup really emits.</item>
/// </list>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class BottomSheetAnnotationGuardTests
{
    private const string Partial = "~/Pages/Shared/Components/ExcelCalendarTable/_CellAnnotation.cshtml";

    private static readonly DateOnly Day = new(2026, 12, 13);

    // The four controls the guard names. The open text popover (cal-annot-popover) is NOT one of them any more (FX-FINAL review minor 10): the
    // expand script appends it to document.body, never inside a cell, so a click in it never reaches the guard (the handler returns at
    // closest('.excel-calendar__cell') first). ThePopover_LivesOnTheBody_SoTheGuardNeedsNoEntryForIt keeps that premise pinned.
    private static readonly string[] GuardClasses =
    {
        "cal-notes-marker", "cal-annot__expand", "cal-annot__edit", "cal-ctx-ind"
    };

    private const string PopoverClass = "cal-annot-popover";

    // Every class of the annotation layer that the switch-off markup must never carry and that no other page may write.
    private static readonly string[] LayerClasses = GuardClasses.Append(PopoverClass).ToArray();

    private readonly RazorPartialRenderer _renderer;

    public BottomSheetAnnotationGuardTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static string Sheet => CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-bottom-sheet.js");

    // ---- the guard in the sheet script ---------------------------------------------------------------------------------------

    [Fact]
    public void TheCellClickHandler_IgnoresTheControlsOfTheAnnotationLayer_BeforeItPreparesTheSheet()
    {
        var js = Sheet;

        var declaration = Regex.Match(js, @"var ANNOTATION_CONTROLS = '(?<list>[^']+)';");
        declaration.Success.Should().BeTrue("one named selector list");
        declaration.Groups["list"].Value.Split(',').Select(s => s.Trim())
            .Should().BeEquivalentTo(GuardClasses.Select(c => "." + c), "the marker, the expand control, the pencil and the context indicator (the open popover lives on the body, outside every cell)");

        var handlerStart = js.IndexOf("var cell = e.target.closest('.excel-calendar__cell');", StringComparison.Ordinal);
        handlerStart.Should().BeGreaterThan(-1, "the capture click handler of the cells");
        var handler = js[handlerStart..];
        var guard = handler.IndexOf("if (e.target.closest(ANNOTATION_CONTROLS)) return;", StringComparison.Ordinal);
        guard.Should().BeGreaterThan(-1);
        guard.Should().BeLessThan(handler.IndexOf("extractCellData(cell)", StringComparison.Ordinal), "nothing is read from the cell for a control's tap");
        guard.Should().BeLessThan(handler.IndexOf("e.preventDefault()", StringComparison.Ordinal), "the guard swallows nothing: it only returns");
        js.Split("ANNOTATION_CONTROLS").Length.Should().Be(3, "declared once, used once");
    }

    [Fact]
    public void ThePopover_LivesOnTheBody_SoTheGuardNeedsNoEntryForIt()
    {
        // FX-FINAL review minor 10 removed '.cal-annot-popover' from the guard list as dead. It is dead only while the popover is never inside a
        // cell: the sheet handler returns at closest('.excel-calendar__cell') before the guard, so a click in a popover on the body cannot
        // reach it. If the popover were ever appended into a cell, this fails and the entry has to come back.
        var expand = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-expand.js");
        Regex.Matches(expand, @"popover = el\('div', 'cal-annot-popover'\);").Count.Should().Be(1, "the one place the popover is built");
        Regex.Matches(expand, @"\.appendChild\(popover\)").Count.Should().Be(1, "and the one place it is attached");
        expand.Should().Contain("document.body.appendChild(popover);", "attached to the body, outside every cell");

        var js = Sheet;
        js.Should().NotContain("." + PopoverClass, "the guard no longer names the popover");
        var handler = js[js.IndexOf("var cell = e.target.closest('.excel-calendar__cell');", StringComparison.Ordinal)..];
        handler.IndexOf("if (!cell) return;", StringComparison.Ordinal).Should().BeInRange(0, 120, "the handler leaves at once for a click outside every cell");
    }

    [Fact]
    public void TheGuard_DoesNotChangeTheExclusionsOfToday_OrAddAnyEventStopping()
    {
        var js = Sheet;
        var handler = js[js.IndexOf("var cell = e.target.closest('.excel-calendar__cell');", StringComparison.Ordinal)..];

        handler.Should().Contain("e.target.closest('.excel-calendar__add-btn')").And.Contain("closest('.excel-calendar__assignment[onclick]')");
        Regex.Matches(js, @"stopImmediatePropagation").Should().BeEmpty("the fix keeps the event for every other handler (UI-03b, UI-04)");
        Regex.Matches(js, @"e\.stopPropagation\(\)").Count.Should().Be(2, "the two that were there: the cell tap and the + button");
    }

    // ---- the switch off -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts")]
    [InlineData("chores")]
    [InlineData("oncall")]
    public async Task WithTheSwitchOff_TheGridRendersNoClassTheGuardNames_SoTheGuardCannotMatchThere(string calendarType)
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, CalendarGridSwitchOffPinTests.Grid(calendarType));

        foreach (var cssClass in LayerClasses.Concat(new[] { "cal-annot" }))
            html.Should().NotContain(cssClass, $"the switch-off markup is byte-identical to before: no '{cssClass}'");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task WithTheSwitchOff_TheRowRendersNoClassTheGuardNames(int index)
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.RowView, CalendarGridSwitchOffPinTests.RowOf(index));

        foreach (var cssClass in LayerClasses.Concat(new[] { "cal-annot" }))
            html.Should().NotContain(cssClass);
    }

    [Fact]
    public void EveryServerSideWriterOfAGuardedClass_IsInsideTheSwitchOnBranch()
    {
        // the three places the server writes these classes: the annotation partial (only rendered by the switch-on grid), the shared header
        // pencil of Default.cshtml and the context indicator of _CalendarRow.cshtml. The last two are built inside an `if` on the switch.
        var root = CssTestHelpers.LocateRepoRoot();
        var files = new[] { "Default.cshtml", "_CalendarRow.cshtml", "_CellAnnotation.cshtml" }
            .Select(f => Path.Combine(root, "Pages", "Shared", "Components", "ExcelCalendarTable", f)).ToList();

        var writers = Directory.EnumerateFiles(root, "*.cshtml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains("FinalProductPublish", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}ShiftManager.Tests{Path.DirectorySeparatorChar}"))
            .Where(f => LayerClasses.Any(c => File.ReadAllText(f).Contains(c, StringComparison.Ordinal)))
            .ToList();
        writers.Should().BeEquivalentTo(files, "no other page writes a guarded class");

        var defaults = File.ReadAllText(files[0]);
        defaults.IndexOf("if (annotationsEnabled && Model.Annotations is { HasWritableRow: true })", StringComparison.Ordinal)
            .Should().BeLessThan(defaults.IndexOf("cal-annot__edit cal-annot__edit--floating", StringComparison.Ordinal)).And.BeGreaterThan(-1);

        var row = File.ReadAllText(files[1]);
        var branch = row.IndexOf("if (Model.AnnotationsEnabled && Model.Annotations is { } rowGrid)", StringComparison.Ordinal);
        branch.Should().BeGreaterThan(-1);
        var rowMarkup = row.IndexOf("<tr data-row-id=", StringComparison.Ordinal);
        var firstGuarded = row.IndexOf("class=\\\"cal-ctx-ind\\\"", StringComparison.Ordinal);
        firstGuarded.Should().BeGreaterThan(branch).And.BeLessThan(rowMarkup, "the indicator is built in the switch-on branch of the preamble, before any markup");
    }

    // ---- the guard names the real markup ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheClassesTheGuardNames_AreTheOnesTheSwitchOnMarkupEmits()
    {
        var view = new CellAnnotationView
        {
            Preview = "text", HasMore = true, Version = 3, NoteCount = 2, CanWrite = true,
            Inherited = Array.Empty<InheritedAnnotationView>(), Staged = null
        };

        var html = await _renderer.RenderAsync(Partial, new CellAnnotationPartialModel(
            AnnotationAnchorKind.ShiftSlot, Day, 100, CellAnnotationVariant.Cell, view, true));

        Regex.IsMatch(html, "<button[^>]*class=\"cal-notes-marker\"").Should().BeTrue();
        Regex.IsMatch(html, "<button[^>]*class=\"cal-annot__expand\"").Should().BeTrue();
        Regex.IsMatch(html, "<button[^>]*class=\"cal-annot__edit\"").Should().BeTrue();
        // the indicator is a button too (_CalendarRow.cshtml, the switch-on preamble) and the popover is built by the expand script
        CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-expand.js").Should().Contain("cal-annot-popover");
    }
}
