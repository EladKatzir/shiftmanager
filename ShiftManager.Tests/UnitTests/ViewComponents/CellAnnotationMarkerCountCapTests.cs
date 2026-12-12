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
/// budget, 05 section 14, is unchanged). A count over 99 is written through Razor's HtmlEncoder, which encodes the + as <c>&amp;#x2B;</c>:
/// <c>99&amp;#x2B;</c> is 8 bytes against the 3 or 4 of the digits it replaces (+5 / +4). No budget case reaches 100 notes, and the
/// encoder stays on (it is the HTML boundary: the literal is not turned into a raw string to save the bytes).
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

    private async Task<string> MarkerAsync(string culture, CellAnnotationVariant variant, int notes) =>
        System.Net.WebUtility.HtmlDecode(await RawMarkerAsync(culture, variant, notes));

    private async Task<string> RawMarkerAsync(string culture, CellAnnotationVariant variant, int notes)
    {
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        var header = variant == CellAnnotationVariant.Header;
        var view = new CellAnnotationView { Preview = "Gate closed", NoteCount = notes, CanWrite = false, Version = 1 };
        var html = await _renderer.RenderAsync(new CellAnnotationPartialModel(
            header ? AnnotationAnchorKind.DateHeader : AnnotationAnchorKind.ShiftSlot, Day, header ? 0 : 100, variant, view, includeAnchor: false));
        var marker = Regex.Match(html, @"<button type=""button"" class=""cal-notes-marker""[^>]*>[^<]*</button>");
        marker.Success.Should().BeTrue($"{variant}: a marker for {notes} notes in: {html}");
        return marker.Value;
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

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task TheCappedMarker_IsWrittenWithTheEncodedPlus_FiveBytesLongerThanThreeDigits(CellAnnotationVariant variant)
    {
        // Razor's HtmlEncoder writes + as &#x2B; (N3 of the re-review): the capped text is 8 bytes, "100" is 3. Pinned so the comment
        // in the partial and the budget note stay true; the encoder stays on.
        var raw = await RawMarkerAsync("en-US", variant, 100);

        raw.Should().EndWith(">99&#x2B;</button>");
        "99&#x2B;".Length.Should().Be(8);
        ("99&#x2B;".Length - "100".Length).Should().Be(5);
    }

    [Fact]
    public async Task InHebrew_TheNameKeepsTheFullCountToo()
    {
        (await MarkerAsync("he-IL", CellAnnotationVariant.Cell, 250)).Should().Be(
            "<button type=\"button\" class=\"cal-notes-marker\" aria-label=\"הערות: 250\">99+</button>");
    }
}
