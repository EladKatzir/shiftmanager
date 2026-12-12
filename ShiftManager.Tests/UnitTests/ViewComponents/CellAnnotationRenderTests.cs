using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// UI-02: <c>Pages/Shared/Components/ExcelCalendarTable/_CellAnnotation.cshtml</c> — the ONE partial that draws an
/// anchor's annotation layer (full grid render and <c>GET CellFragment</c> alike), rendered by the app's real view engine.
/// The partial is a pure function of <see cref="CellAnnotationPartialModel"/>: every rule behind a pencil or a marker is
/// the authorizer's and arrives as data (<see cref="CellAnnotationView.CanWrite"/>), so what is asserted here is the
/// markup contract of 05 §9 — encoding, which control exists when, the variants, the inherited line with its tab dots, the
/// draft marker and the data attributes the client reads.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CellAnnotationRenderTests
{
    private const string Partial = "~/Pages/Shared/Components/ExcelCalendarTable/_CellAnnotation.cshtml";

    private static readonly DateOnly Day = new(2026, 12, 13);
    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private readonly RazorPartialRenderer _renderer;

    public CellAnnotationRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private Task<string> RenderAsync(CellAnnotationView view,
        AnnotationAnchorKind kind = AnnotationAnchorKind.ShiftSlot, int target = 100,
        CellAnnotationVariant variant = CellAnnotationVariant.Cell, bool includeAnchor = true, CultureInfo? culture = null) =>
        _renderer.RenderAsync(Partial, new CellAnnotationPartialModel(kind, Day, target, variant, view, includeAnchor), culture);

    private static CellAnnotationView Text(string preview, bool hasMore = false, int notes = 0, bool canWrite = false,
        int version = 3, IReadOnlyList<InheritedAnnotationView>? inherited = null, StagedFreeTextView? staged = null) => new()
        {
            Preview = preview,
            HasMore = hasMore,
            Version = version,
            NoteCount = notes,
            CanWrite = canWrite,
            Inherited = inherited ?? Array.Empty<InheritedAnnotationView>(),
            Staged = staged
        };

    // ---- the preview -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ThePreview_IsHtmlEncoded_AndNeverMarkup()
    {
        var html = await RenderAsync(Text("<b>bold</b> & <img src=x onerror=alert(1)>"));

        html.Should().Contain("&lt;b&gt;bold&lt;/b&gt;").And.Contain("&amp;");
        html.Should().NotContain("<b>").And.NotContain("<img");
        WebUtility.HtmlDecode(html).Should().Contain("<b>bold</b> & <img src=x onerror=alert(1)>");
    }

    [Fact]
    public async Task ThePreview_IsABidiIsolate_ForMixedHebrewAndEnglish()
    {
        var html = await RenderAsync(Text("סגור until 09:00 (שער B)"));

        // <bdi> isolates with dir=auto by default (HTML spec), so the markup carries no dir attribute (markup budget).
        Regex.IsMatch(html, "<bdi class=\"cal-annot__text\">[^<]*09:00[^<]*</bdi>").Should().BeTrue();
        WebUtility.HtmlDecode(html).Should().Contain("סגור until 09:00 (שער B)");
    }

    [Fact]
    public async Task TheExpandButton_IsVisibleWhenTheTextHasMore_AndHiddenAndUnnamedOtherwise()
    {
        var more = await RenderAsync(Text("first line", hasMore: true));
        var fits = await RenderAsync(Text("short", hasMore: false));

        var moreButton = Regex.Match(more, "<button[^>]*cal-annot__expand[^>]*>").Value;
        moreButton.Should().NotContain("hidden").And.Contain("aria-label=\"Show full text\"");
        var fitsButton = Regex.Match(fits, "<button[^>]*cal-annot__expand[^>]*>").Value;
        fitsButton.Should().Contain(" hidden", "calendar-annotation-expand.js reveals it only when the two-line clamp overflows")
            .And.NotContain("aria-label", "a hidden control has nothing to say; the script names it when it shows it");
    }

    [Fact]
    public async Task WithoutText_NoPreviewAndNoExpandButton_Render()
    {
        var html = await RenderAsync(Text("", notes: 1));

        html.Should().NotContain("cal-annot__text").And.NotContain("cal-annot__expand");
    }

    // ---- the note marker ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    public async Task TheNoteMarker_RendersOnlyWhenTheViewedLevelHasLiveNotes(int notes, bool expected)
    {
        var html = await RenderAsync(Text("x", notes: notes));

        (html.Contains("cal-notes-marker", StringComparison.Ordinal)).Should().Be(expected);
        if (expected)
        {
            Regex.IsMatch(html, $"<button type=\"button\" class=\"cal-notes-marker\" aria-label=\"Notes: {notes}\">{notes}</button>")
                .Should().BeTrue("a real <button> whose accessible name carries the count");
        }
    }

    [Fact]
    public async Task TheMarker_CountsOnlyTheViewedLevel_InheritedNotesGetTheirOwnIndicator()
    {
        var view = Text("", notes: 0, inherited: new[]
        {
            new InheritedAnnotationView("calendar", null, null, false, null, false, 4)
        });

        var html = await RenderAsync(view);

        html.Should().NotContain("cal-notes-marker", "markers count the viewed level only (PDR-01)");
        html.Should().Contain("cal-annot--inherited").And.Contain("cal-annot__inh-notes").And.Contain("from All");
    }

    [Fact]
    public async Task OnAll_NotesOfTabLevelsAreSummarisedAsFromTabsWithTheirCount()
    {
        var view = Text("", inherited: new[]
        {
            new InheritedAnnotationView("tab", 1, "Geo", false, null, false, 2),
            new InheritedAnnotationView("tab", 2, "Tacti", false, null, false, 1)
        });

        var html = await RenderAsync(view);

        html.Should().Contain("from tabs (3)");
    }

    // ---- the pencil --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePencil_RendersOnlyForAWriter(bool canWrite)
    {
        var html = await RenderAsync(Text("x", canWrite: canWrite));

        html.Contains("cal-annot__edit", StringComparison.Ordinal).Should().Be(canWrite);
        if (canWrite)
            html.Should().Contain("<button type=\"button\" class=\"cal-annot__edit\" aria-label=\"Edit free text\"></button>");
    }

    // ---- variants ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheHeaderVariant_IsRealButtons_WithAnAriaHiddenPreview_AndNamedControls()
    {
        var html = await RenderAsync(Text("Holiday closure", notes: 2, canWrite: true), AnnotationAnchorKind.DateHeader, 0,
            CellAnnotationVariant.Header);

        html.Should().Contain("class=\"cal-annot cal-annot--header\"");
        // the preview is aria-hidden (a <th> is re-announced for every cell of its column) ...
        Regex.IsMatch(html, "<bdi class=\"cal-annot__text\" aria-hidden=\"true\">Holiday closure</bdi>").Should().BeTrue();
        // ... so the buttons carry the accessible names
        Regex.IsMatch(html, "<button type=\"button\" class=\"cal-annot__expand\" aria-label=\"Show full text\">").Should().BeTrue();
        html.Should().Contain("aria-label=\"Notes: 2\"").And.Contain("aria-label=\"Edit free text\"");
        Regex.Matches(html, "<button ").Count.Should().Be(3, "marker, expand and pencil: every header control is a focusable <button>");
        html.Should().NotContain("hidden>", "a header's expand control is always shown");
    }

    [Fact]
    public async Task AnEmptyHeader_ForAWriter_StillRendersThePencil()
    {
        var html = await RenderAsync(CalendarAnnotationGridBuilder.Blank(canWrite: true, canAddNote: true),
            AnnotationAnchorKind.DateHeader, 0, CellAnnotationVariant.Header);

        html.Should().Contain("cal-annot__edit").And.NotContain("cal-annot__text").And.NotContain("cal-notes-marker");
    }

    [Fact]
    public async Task TheCompactVariant_IsGlyphAndCountOnly_WithoutAnyTextInTheMarkup()
    {
        var html = await RenderAsync(Text("Secret preview text", hasMore: true, notes: 3, canWrite: true), variant: CellAnnotationVariant.Compact);

        html.Should().Contain("cal-annot--compact").And.Contain("cal-annot__expand").And.Contain(">3</button>");
        html.Should().NotContain("Secret preview text", "the preview of a 60 px month cell lives in the popover")
            .And.NotContain("cal-annot__text");
        html.Should().Contain("cal-annot__edit");
    }

    // ---- inherited levels --------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnATab_TheCalendarLevelRendersAsOneInheritedLine_NamedAll()
    {
        var html = await RenderAsync(Text("tab text", inherited: new[]
        {
            new InheritedAnnotationView("calendar", null, null, false, "closed all day", false, 0)
        }));

        html.Should().Contain("<div class=\"cal-annot--inherited\">");
        WebUtility.HtmlDecode(html).Should().Contain("All: closed all day");
        Regex.Matches(html, "cal-annot--inherited").Count.Should().Be(1, "ONE compact line, however many levels");
    }

    [Fact]
    public async Task OnAll_TheTabLevelsShareOneLine_SeparatedByADot_WithSafeTabDots()
    {
        var html = await RenderAsync(Text("", inherited: new[]
        {
            new InheritedAnnotationView("tab", 1, "Geo", false, "geo text", false, 0, "#F0C14B"),
            new InheritedAnnotationView("tab", 2, "Tacti", false, "tacti text", false, 0, "red;background:url(//evil/x)")
        }));
        var decoded = WebUtility.HtmlDecode(html);

        decoded.Should().Contain("Geo: geo text").And.Contain("Tacti: tacti text");
        decoded.IndexOf("Geo: geo text", StringComparison.Ordinal).Should().BeLessThan(decoded.IndexOf("Tacti: tacti text", StringComparison.Ordinal));
        decoded.Should().Contain(" · ", "entries are separated by a real text node, not only by CSS");
        html.Should().Contain("style=\"background:#F0C14B\"", "a valid #RRGGBB reaches the dot through ColorUtilities.SanitizeHexColor");
        html.Should().NotContain("evil").And.NotContain("url(", "a stored colour that is not #RRGGBB renders no style at all");
        Regex.Matches(html, "<i class=\"cal-annot__dot\"></i>").Count.Should().Be(1, "the unsafe colour left a bare dot");
    }

    [Fact]
    public async Task ARemovedTab_KeepsItsName_AndSaysSo()
    {
        var html = await RenderAsync(Text("", inherited: new[]
        {
            new InheritedAnnotationView("tab", 9, "Gone", true, "old value", false, 0)
        }));

        WebUtility.HtmlDecode(html).Should().Contain("Gone (removed tab): old value");
    }

    [Fact]
    public async Task TheInheritedLine_IsEncoded()
    {
        var html = await RenderAsync(Text("", inherited: new[]
        {
            new InheritedAnnotationView("tab", 1, "<i>Geo</i>", false, "<script>x</script>", false, 0)
        }));

        html.Should().NotContain("<script>").And.NotContain("<i>Geo</i>");
        html.Should().Contain("&lt;script&gt;");
    }

    [Fact]
    public async Task InHebrew_TheNamesAndTheAllLabelAreHebrew()
    {
        var html = await RenderAsync(Text("טקסט", notes: 2, canWrite: true, inherited: new[]
        {
            new InheritedAnnotationView("calendar", null, null, false, "סגור", false, 0)
        }), culture: Hebrew);
        var decoded = WebUtility.HtmlDecode(html);

        decoded.Should().Contain("הערות: 2").And.Contain("עריכת טקסט חופשי").And.Contain("הכל: סגור");
    }

    // ---- the draft marker --------------------------------------------------------------------------------------------

    [Fact]
    public async Task AStagedValue_RendersWithADraftMarker_AndShowsTheStagedText()
    {
        var html = await RenderAsync(Text("live value", staged: new StagedFreeTextView("staged <b>value</b>", 7)));

        html.Should().Contain("cal-annot--draft").And.Contain("<span class=\"cal-annot__draft\">Draft</span>");
        html.Should().Contain("staged &lt;b&gt;value&lt;/b&gt;").And.NotContain("live value");
    }

    [Fact]
    public async Task WithoutAStagedValue_NoDraftMarkerRenders()
    {
        var html = await RenderAsync(Text("live value"));

        html.Should().NotContain("cal-annot__draft").And.NotContain("cal-annot--draft");
    }

    // ---- data attributes ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AnnotationAnchorKind.DateHeader, 0, "header")]
    [InlineData(AnnotationAnchorKind.PersonDay, 55, "person")]
    [InlineData(AnnotationAnchorKind.ShiftSlot, 100, "slot")]
    [InlineData(AnnotationAnchorKind.DutySlot, 1, "duty")]
    public async Task TheContainer_CarriesTheAnchorAndTheVersion(AnnotationAnchorKind kind, int target, string wire)
    {
        var html = await RenderAsync(Text("x", canWrite: true, version: 4), kind, target);

        html.Should().Contain($"data-anchor-kind=\"{wire}\" data-anchor-target=\"{target}\" data-anchor-writable=\"true\" data-annot-v=\"4\"");
    }

    [Fact]
    public async Task TheWritableFlag_IsTheViewsAuthorizerVerdict_NotAFunctionOfAnythingElse()
    {
        var html = await RenderAsync(Text("x", canWrite: false));

        html.Should().Contain("data-anchor-writable=\"false\"");
    }

    [Fact]
    public async Task InAGridRender_TheContainerCarriesOnlyItsVersion_TheRowCarriesTheAnchor()
    {
        var html = await RenderAsync(Text("x", canWrite: true, version: 4), includeAnchor: false);

        html.Should().Contain("<div class=\"cal-annot\" data-annot-v=\"4\">")
            .And.NotContain("data-anchor-kind").And.NotContain("data-anchor-writable");
    }
}
