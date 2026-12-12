using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// UI-02-FX F9 (ruling R127). The full accessible name of an annotation control (type + row + date, NT-38) is composed on the
/// CLIENT by <c>calendar-annotation-expand.js</c> from the grid's own header cells (<c>tests/js/annotation_names_test.js</c>), so the
/// SERVER keeps writing only the short label: no row text and no date in any <c>aria-label</c> of the partial (every byte repeats
/// once per annotated anchor, and the markup budget, 05 section 14, is not raised). This pins the server side of that split: the
/// labels are exactly the existing short ones, in English and Hebrew, in the three variants; the byte budgets themselves are
/// <c>CalendarAnnotationGridRenderTests</c> (unchanged: 153 / 234 / 238 / 319 B per anchor).
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CellAnnotationShortLabelPinTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 13);
    private readonly IServiceScope _scope;
    private readonly ICellAnnotationHtmlRenderer _renderer;

    public CellAnnotationShortLabelPinTests(RazorPartialRenderer host)
    {
        _scope = host.Services.CreateScope();
        _renderer = _scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
    }

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        _scope.Dispose();
    }

    private static CellAnnotationView View(bool canWrite) => new()
    {
        Preview = "Gate closed until 09:00",
        HasMore = true,
        NoteCount = 2,
        CanWrite = canWrite,
        CanAddNote = canWrite,
        Version = 3
    };

    private async Task<List<string>> LabelsAsync(string culture, CellAnnotationVariant variant, AnnotationAnchorKind kind, int target, bool includeAnchor)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        var html = await _renderer.RenderAsync(new CellAnnotationPartialModel(kind, Day, target, variant, View(canWrite: true), includeAnchor));
        return Regex.Matches(html, "aria-label=\"([^\"]*)\"").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
    }

    public static IEnumerable<object[]> Cases()
    {
        foreach (var variant in new[] { CellAnnotationVariant.Cell, CellAnnotationVariant.Compact, CellAnnotationVariant.Header })
        {
            yield return new object[] { "en-US", variant, "Notes: 2", "Show full text", "Edit free text" };
            yield return new object[] { "he-IL", variant, "הערות: 2", "הצגת הטקסט המלא", "עריכת טקסט חופשי" };
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task TheServer_StillWritesOnlyTheShortLabels(string culture, CellAnnotationVariant variant, string notes, string show, string edit)
    {
        var kind = variant == CellAnnotationVariant.Header ? AnnotationAnchorKind.DateHeader : AnnotationAnchorKind.ShiftSlot;
        var labels = await LabelsAsync(culture, variant, kind, kind == AnnotationAnchorKind.DateHeader ? 0 : 100, includeAnchor: variant == CellAnnotationVariant.Header);

        labels.Should().BeEquivalentTo(new[] { notes, show, edit }, "marker, expand button and pencil carry exactly the short label: the context is composed in the browser");
    }

    [Fact]
    public async Task NoLabelCarriesTheDateOrARowText_InAnyVariant()
    {
        foreach (var variant in new[] { CellAnnotationVariant.Cell, CellAnnotationVariant.Compact, CellAnnotationVariant.Header })
        {
            var labels = await LabelsAsync("en-US", variant, variant == CellAnnotationVariant.Header ? AnnotationAnchorKind.DateHeader : AnnotationAnchorKind.PersonDay, 7, includeAnchor: true);
            labels.Should().OnlyContain(l => !l.Contains("13/12") && !l.Contains("2026") && !l.Contains(','), $"{variant}: no date, no joining comma");
        }
    }

    [Fact]
    public void TheComposition_LivesInTheClientScript_NotInThePartial()
    {
        var partial = CssTestHelpers.ReadRepoFile("Pages", "Shared", "Components", "ExcelCalendarTable", "_CellAnnotation.cshtml");
        var script = CssTestHelpers.ReadRepoFile("wwwroot", "js", "calendar-annotation-expand.js");

        partial.Should().NotContain("RowLabel", "the partial has no row label (and the fragment endpoint has none to give)");
        Regex.IsMatch(partial, @"aria-label=""@\(.*\+").Should().BeFalse("no concatenated name in the markup");
        script.Should().Contain("data-annot-label").And.Contain("data-annot-name").And.Contain("excel-calendar__row-label-name").And.Contain("excel-calendar__day-name");
    }
}
