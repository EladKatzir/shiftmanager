using System.Globalization;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// UI-02: the pure pieces between the annotation read and the partial — the view of one cell
/// (<see cref="CalendarAnnotationGridBuilder.From"/>, shared by the grid and <c>GET CellFragment</c> so the two cannot
/// drift) and the grid's lookups. What counts as "annotated" decides a chip indicator, so it is pinned here: the viewed
/// level's Free Text or a live note — never inherited text, never a staged value.
/// </summary>
public sealed class CalendarAnnotationViewModelTests
{
    private static readonly DateOnly Day = new(2026, 12, 13);

    private static CellAnnotationSummary Summary(string? preview = "text", int notes = 0, params InheritedLevelSummary[] inherited) =>
        new(preview, false, string.IsNullOrEmpty(preview) ? 0 : 4, notes, inherited);

    [Theory]
    [InlineData("he-IL", "גיאו", "Geo")]
    [InlineData("en-US", "Geo", "גיאו")]
    public void TheTabNameFollowsTheRequestCulture(string culture, string expected, string other)
    {
        var inherited = new InheritedLevelSummary("tab", 1, "Geo", "גיאו", false, "t", false, 0, "#112233");

        var view = CalendarAnnotationGridBuilder.From(Summary(null, 0, inherited), false, false, CultureInfo.GetCultureInfo(culture));

        view.Inherited.Should().ContainSingle().Which.Name.Should().Be(expected).And.NotBe(other);
        view.Inherited[0].TabColor.Should().Be("#112233");
    }

    [Theory]
    [InlineData("he-IL", null, "Geo", "Geo")]
    [InlineData("en-US", null, "גיאו", "גיאו")]
    public void AnEmptyNameFallsBackToTheOtherLanguage(string culture, string? en, string? fallback, string expected)
    {
        var inherited = culture == "he-IL"
            ? new InheritedLevelSummary("tab", 1, fallback, en, false, "t", false, 0)
            : new InheritedLevelSummary("tab", 1, en, fallback, false, "t", false, 0);

        var view = CalendarAnnotationGridBuilder.From(Summary(null, 0, inherited), false, false, CultureInfo.GetCultureInfo(culture));

        view.Inherited[0].Name.Should().Be(expected);
    }

    [Fact]
    public void TheCalendarLevel_CarriesNoName_AndIsRecognised()
    {
        var view = CalendarAnnotationGridBuilder.From(
            Summary(null, 0, new InheritedLevelSummary("calendar", null, null, null, false, "all", false, 2)), false, false, CultureInfo.InvariantCulture);

        view.Inherited[0].IsCalendarLevel.Should().BeTrue();
        view.Inherited[0].Name.Should().BeNull();
    }

    [Fact]
    public void TheSummaryAndTheWritersFlags_AreCarriedOver()
    {
        var view = CalendarAnnotationGridBuilder.From(
            new CellAnnotationSummary("preview", true, 7, 3, Array.Empty<InheritedLevelSummary>()), true, true, CultureInfo.InvariantCulture);

        view.Preview.Should().Be("preview");
        view.HasMore.Should().BeTrue();
        view.Version.Should().Be(7);
        view.NoteCount.Should().Be(3);
        view.CanWrite.Should().BeTrue();
        view.CanAddNote.Should().BeTrue();
    }

    [Fact]
    public void ABlankView_IsNotAnnotated_ButAStagedValueIsSomethingToDraw()
    {
        CalendarAnnotationGridBuilder.Blank(true, true).HasOwnContent.Should().BeFalse();
        CalendarAnnotationGridBuilder.Blank(true, true).HasAnything.Should().BeFalse();
        var staged = CalendarAnnotationGridBuilder.Blank(true, true, new StagedFreeTextView("x", 3));
        staged.HasAnything.Should().BeTrue();
        staged.HasOwnContent.Should().BeFalse("a staged value is not stored text: it must not light a chip's indicator");
    }

    [Fact]
    public void InheritedTextAlone_IsSomethingToDraw_ButNeverAnAnnotatedAnchor()
    {
        var view = CalendarAnnotationGridBuilder.From(
            Summary(null, 0, new InheritedLevelSummary("calendar", null, null, null, false, "all", false, 0)), false, false, CultureInfo.InvariantCulture);

        view.HasAnything.Should().BeTrue();
        view.HasOwnContent.Should().BeFalse();
    }

    [Fact]
    public void TheGridsLookups_AreByKindDateAndTarget_AndAnUnknownRowIsNoAnchor()
    {
        var cells = new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>
        {
            [(AnnotationAnchorKind.ShiftSlot, Day, 100)] = new() { Preview = "x" },
            [(AnnotationAnchorKind.PersonDay, Day, 100)] = new() { NoteCount = 1 },
            [(AnnotationAnchorKind.DutySlot, Day, 1)] = new() { Staged = new StagedFreeTextView("s") }
        };
        var grid = new CalendarAnnotationGrid(cells, new Dictionary<string, AnnotationRowAnchor> { ["shift-100"] = new(AnnotationAnchorKind.ShiftSlot, 100, true) }, false);

        grid.HasAnnotations(AnnotationAnchorKind.ShiftSlot, Day, 100).Should().BeTrue();
        grid.HasAnnotations(AnnotationAnchorKind.PersonDay, Day, 100).Should().BeTrue("a live note counts");
        grid.HasAnnotations(AnnotationAnchorKind.ShiftSlot, Day.AddDays(1), 100).Should().BeFalse();
        grid.HasAnnotations(AnnotationAnchorKind.DutySlot, Day, 1).Should().BeFalse("a staged value is not an annotation");
        grid.Row("shift-100")!.Value.Writable.Should().BeTrue();
        grid.Row("shift-101").Should().BeNull();
        grid.Row(null!).Should().BeNull();
        CalendarAnnotationGrid.Empty.Cells.Should().BeEmpty();
    }
}
