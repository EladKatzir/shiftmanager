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
/// UI-02-FX fix round 1 (review minor): a note marker is a 16-20 px pill, and a 3-digit count widened it (the month column's
/// marker and the + overlapped again by 2 px). The marker DISPLAYS at most "99+"; its accessible name keeps the FULL count
/// ("Notes: 250"), so nothing is lost for a screen reader. Counts up to 99 render exactly the bytes they always did (the markup
/// budget, 05 section 14, is unchanged: only a count over 99 changes, by a character or two, and that is not a budget case).
/// The partial is shared by the grid and the cell fragment, so both show the same cap.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CellAnnotationMarkerCountCapTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 13);
    private readonly IServiceScope _scope;
    private readonly ICellAnnotationHtmlRenderer _renderer;

    public CellAnnotationMarkerCountCapTests(RazorPartialRenderer host)
    {
        _scope = host.Services.CreateScope();
        _renderer = _scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
    }

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
        _scope.Dispose();
    }

    private async Task<string> MarkerAsync(string culture, CellAnnotationVariant variant, int notes)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        var header = variant == CellAnnotationVariant.Header;
        var view = new CellAnnotationView { Preview = "Gate closed", NoteCount = notes, CanWrite = false, Version = 1 };
        var html = await _renderer.RenderAsync(new CellAnnotationPartialModel(
            header ? AnnotationAnchorKind.DateHeader : AnnotationAnchorKind.ShiftSlot, Day, header ? 0 : 100, variant, view, includeAnchor: false));
        var marker = Regex.Match(html, @"<button type=""button"" class=""cal-notes-marker""[^>]*>[^<]*</button>");
        marker.Success.Should().BeTrue($"{variant}: a marker for {notes} notes in: {html}");
        return System.Net.WebUtility.HtmlDecode(marker.Value);
    }

    public static IEnumerable<object[]> Variants() =>
        new[] { CellAnnotationVariant.Cell, CellAnnotationVariant.Compact, CellAnnotationVariant.Header }.Select(v => new object[] { v });

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task UpTo99_TheMarkerShowsTheCountAsItAlwaysDid(CellAnnotationVariant variant)
    {
        foreach (var notes in new[] { 1, 9, 10, 99 })
            (await MarkerAsync("en-US", variant, notes)).Should().Be(
                $"<button type=\"button\" class=\"cal-notes-marker\" aria-label=\"Notes: {notes}\">{notes}</button>");
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task Over99_TheMarkerShows99Plus_AndTheNameKeepsTheFullCount(CellAnnotationVariant variant)
    {
        foreach (var notes in new[] { 100, 101, 250, 1234 })
            (await MarkerAsync("en-US", variant, notes)).Should().Be(
                $"<button type=\"button\" class=\"cal-notes-marker\" aria-label=\"Notes: {notes}\">99+</button>");
    }

    [Fact]
    public async Task InHebrew_TheNameKeepsTheFullCountToo()
    {
        (await MarkerAsync("he-IL", CellAnnotationVariant.Cell, 250)).Should().Be(
            "<button type=\"button\" class=\"cal-notes-marker\" aria-label=\"הערות: 250\">99+</button>");
    }
}
