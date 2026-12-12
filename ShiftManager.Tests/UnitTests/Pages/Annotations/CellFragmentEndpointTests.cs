using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-02: <c>GET /Api/Calendar/Annotations/CellFragment?scope&amp;kind&amp;date&amp;target[&amp;draftSessionId]</c> (05 §6) —
/// <c>{ version, html, indicators }</c>, the server-rendered <c>_CellAnnotation</c> of ONE anchor for both levels. Same
/// pipeline as <c>GET Cell</c> (FND-05): switch 404 → caller 401 → request 400 → the draft gate → the Project-bounded
/// resolver 404, so a calendar the caller may not view (another Project, another molecule, another desk's Overview) is
/// answered exactly as if it did not exist. <c>html</c> is the partial itself: the test renders the same data through the
/// partial and compares. A <c>draftSessionId</c> is owner-only (another user's session is 404 — never another drafter's
/// staged text), on <c>GET Cell</c> as on the fragment.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CellFragmentEndpointTests : IAsyncLifetime
{
    private readonly RazorPartialRenderer _host;
    private IServiceScope _scope = null!;
    private ICellAnnotationHtmlRenderer _renderer = null!;
    private DraftAnnotationTestKit _kit = null!;

    public CellFragmentEndpointTests(RazorPartialRenderer host)
    {
        _host = host;
        English();
    }

    /// <summary>The localizer resolves against the thread's UI culture; the assertions read the English strings. Set
    /// synchronously in the caller's frame (a culture set inside an awaited async method does not flow back out).</summary>
    private static void English() => CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;

    private H _h => _kit.H;

    public async Task InitializeAsync()
    {
        _scope = _host.Services.CreateScope();
        _renderer = _scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
        _kit = await DraftAnnotationTestKit.CreateAsync();
    }

    public Task DisposeAsync()
    {
        _kit.Dispose();
        _scope.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> GetAsync(int userId, string query, int? switchedDesk = null)
    {
        English();
        return _h.GetAsync(userId, query, s => new CellFragmentModel(s, _renderer, DraftAnnotationTestKit.Staging(s)),
            p => p.OnGetAsync(), switchedDesk);
    }

    private Task<IActionResult> GetAsync(int userId, CellAnchor a, string extra = "") =>
        GetAsync(userId, H.CellQuery(a) + extra);

    private Task<IActionResult> GetCellAsync(int userId, string query) =>
        _h.GetAsync(userId, query, s => new CellModel(s, DraftAnnotationTestKit.Staging(s)), p => p.OnGetAsync());

    private static CellAnchor Slot(CalendarRef? cal = null, int type = W.AlhutMorning) => H.Slot(cal ?? H.ShiftsM1, type);

    private static string HtmlOf(IActionResult result) => H.JsonOf(result).GetProperty("html").GetString()!;

    // ---- the pipeline ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404_ForEverything()
    {
        _h.SwitchOn = false;

        H.StatusOf(await GetAsync(W.PEmployee, Slot())).Should().Be(404);
        H.StatusOf(await GetAsync(W.PEmployee, "?scope=nonsense")).Should().Be(404);
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_AndSkipsAntiforgery()
    {
        typeof(CellFragmentModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(CellFragmentModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task WithoutAUserInThePrincipal_Is401()
    {
        var result = await _h.AnonymousAsync(null, H.CellQuery(Slot()),
            s => new CellFragmentModel(s, _renderer, DraftAnnotationTestKit.Staging(s)), p => p.OnGetAsync());

        H.StatusOf(result).Should().Be(401);
    }

    [Theory]
    [InlineData("?scope=shifts:1:1&kind=duty&date=2026-12-13&target=0", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("?scope=shifts:1:1&kind=header&date=2026-12-13&target=4", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("?scope=shifts:1:1&kind=slot&date=2026-13-40&target=100", "INVALID_DATE")]
    [InlineData("?scope=SHIFTS:1:1&kind=slot&date=2026-12-13&target=100", "INVALID_SCOPE")]
    [InlineData("?scope=shifts:1:1&kind=slot&date=2026-12-13&target=100&draftSessionId=abc", "INVALID_REQUEST")]
    [InlineData("?scope=shifts:1:1&kind=slot&date=2026-12-13&target=100&draftSessionId=0", "INVALID_REQUEST")]
    public async Task AMalformedQuery_Is400(string query, string error)
    {
        H.ShouldBeBadRequest(await GetAsync(W.PEmployee, query), error);
    }

    [Fact]
    public async Task ACalendarTheCallerMayNotView_Is404_AcrossProjectsMoleculesAndDesks()
    {
        await _h.SaveFreeTextAsync(Slot(), "hidden", 0, W.PMoleculeAdmin);

        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, Slot())).Should().Be(404, "another molecule");
        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, H.Header(H.OverviewDesk1))).Should().Be(404, "another desk's Overview");
        H.StatusOf(await GetAsync(W.PP2Manager, Slot())).Should().Be(404, "another Project");
        H.StatusOf(await GetAsync(W.Owner, H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job)))).Should().Be(404, "an Owner is bounded by the Project too");
        H.StatusOf(await GetAsync(W.PMoleculeAdmin, H.Slot(CalendarRef.Shifts(W.Molecule4, W.P2Job), W.P2Shift))).Should().Be(404);
        H.StatusOf(await GetAsync(W.PEmployee, Slot(), "")).Should().Be(200, "control: the same request as a viewer");
    }

    // ---- the answer --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheAnswer_IsVersionHtmlAndIndicators_AndHtmlIsExactlyThePartialForTheSameData()
    {
        var slot = Slot();
        await _h.SaveFreeTextAsync(slot, "Gate <closed> & locked", 0, W.PMoleculeAdmin);
        await _h.CreateNoteAsync(slot, "a note", W.PEmployee);
        await _h.CreateNoteAsync(slot, "another", W.PLead);

        var result = await GetAsync(W.PMoleculeAdmin, slot);

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("version").GetInt32().Should().Be(1);
        var html = json.GetProperty("html").GetString()!;
        html.Should().Contain("Gate &lt;closed&gt; &amp; locked").And.NotContain("<closed>");
        html.Should().Contain("aria-label=\"Notes: 2\"").And.Contain("cal-annot__edit");

        // The same partial, the same data: byte for byte.
        var expected = await _renderer.RenderAsync(new CellAnnotationPartialModel(
            AnnotationAnchorKind.ShiftSlot, W.D, W.AlhutMorning, CellAnnotationVariant.Cell,
            new CellAnnotationView { Preview = "Gate <closed> & locked", Version = 1, NoteCount = 2, CanWrite = true, CanAddNote = true }));
        html.Should().Be(expected);
    }

    [Fact]
    public async Task AReader_GetsNoPencil_AndTheWritableFlagIsFalse()
    {
        var slot = Slot();
        await _h.SaveFreeTextAsync(slot, "slot text", 0, W.PMoleculeAdmin);

        var html = HtmlOf(await GetAsync(W.PEmployee, slot));

        html.Should().Contain("slot text").And.NotContain("cal-annot__edit").And.Contain("data-anchor-writable=\"false\"");
    }

    [Fact]
    public async Task AnEmptyCell_IsAnswered200_WithVersionZero_AndNoPreview()
    {
        var result = await GetAsync(W.PEmployee, Slot());

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("version").GetInt32().Should().Be(0);
        json.GetProperty("html").GetString().Should().NotContain("cal-annot__text");
    }

    [Fact]
    public async Task OnATab_TheCalendarLevelRendersAsTheInheritedLine_ForBothLevels()
    {
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "whole calendar", 0, W.PMoleculeAdmin);
        var geoHeader = H.Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo));
        await _h.SaveFreeTextAsync(geoHeader, "geo only", 0, W.PMoleculeAdmin);

        var html = WebUtility.HtmlDecode(HtmlOf(await GetAsync(W.PEmployee, geoHeader)));

        html.Should().Contain("geo only").And.Contain("All: whole calendar");
        html.Should().Contain("cal-annot cal-annot--header", "a date header is always the header variant");
        html.Should().Contain("aria-hidden=\"true\"");
    }

    [Fact]
    public async Task TheCompactParameter_GivesTheMonthVariant()
    {
        var slot = Slot();
        await _h.SaveFreeTextAsync(slot, "month text", 0, W.PMoleculeAdmin);

        var html = HtmlOf(await GetAsync(W.PEmployee, slot, "&compact=1"));

        html.Should().Contain("cal-annot--compact").And.NotContain("month text");
    }

    [Fact]
    public async Task TheWorstFragment_StaysUnderFiveKilobytes()
    {
        // 05 §14: GET CellFragment <= 5 KB. The worst cell: a preview at its 200-character cap, a pile of notes (only counted),
        // every tab of the calendar inherited with its own long preview, a draft marker is not in the live answer.
        var tabs = new[] { W.TabGeo, W.TabTacti };
        await _h.SaveFreeTextAsync(Slot(), new string('א', 400), 0, W.PMoleculeAdmin);
        foreach (var tab in tabs)
            await _h.SaveFreeTextAsync(Slot(CalendarRef.Shifts(W.Molecule1, W.Alhut, tab)), new string('x', 400), 0, W.PMoleculeAdmin);
        for (var i = 0; i < 25; i++)
            await _h.CreateNoteAsync(Slot(), "note " + i, W.PEmployee);

        var result = await GetAsync(W.PMoleculeAdmin, Slot());

        var body = System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(H.JsonOf(result)));
        body.Should().BeLessThanOrEqualTo(5 * 1024);
        HtmlOf(result).Should().Contain("Notes: 25");
    }

    // ---- indicators --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AShiftSlot_DrivesTheByPersonChipIndicators_OfItsShiftType()
    {
        var slot = Slot();
        await _h.SaveFreeTextAsync(slot, "slot text", 0, W.PMoleculeAdmin);

        var indicators = H.JsonOf(await GetAsync(W.PEmployee, slot)).GetProperty("indicators").EnumerateArray().ToList();

        indicators.Should().HaveCount(1);
        indicators[0].GetProperty("rowId").GetString().Should().Be($"shift-{W.AlhutMorning}");
        indicators[0].GetProperty("shiftTypeId").GetInt32().Should().Be(W.AlhutMorning);
        indicators[0].GetProperty("hasAnnotations").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task APersonDay_DrivesTheByShiftChipIndicators_OfThatPerson()
    {
        var day = H.Person(H.ShiftsM1, W.PEmployee);
        await _h.CreateNoteAsync(day, "my note", W.PEmployee);

        var indicators = H.JsonOf(await GetAsync(W.PEmployee, day)).GetProperty("indicators").EnumerateArray().ToList();

        indicators.Should().HaveCount(1);
        indicators[0].GetProperty("rowId").GetString().Should().Be($"user-{W.PEmployee}");
        indicators[0].TryGetProperty("shiftTypeId", out _).Should().BeFalse();
        indicators[0].GetProperty("hasAnnotations").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AnIndicator_CountsTheViewedLevelOnly_NotInheritedNorDeletedContent()
    {
        var slot = Slot(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo));
        await _h.SaveFreeTextAsync(Slot(), "calendar level", 0, W.PMoleculeAdmin);
        var note = await _h.CreateNoteAsync(slot, "gone soon", W.PEmployee);
        await _h.DeleteNoteAsync(note, W.PEmployee, asModerator: false);

        var result = await GetAsync(W.PEmployee, slot);

        H.JsonOf(result).GetProperty("indicators")[0].GetProperty("hasAnnotations").GetBoolean()
            .Should().BeFalse("the inherited calendar-level text and a deleted note do not light the chip (R106)");
    }

    [Fact]
    public async Task AHeader_DrivesNoIndicator()
    {
        await _h.SaveFreeTextAsync(H.Header(H.ShiftsM1), "x", 0, W.PMoleculeAdmin);

        H.JsonOf(await GetAsync(W.PEmployee, H.Header(H.ShiftsM1))).GetProperty("indicators").GetArrayLength().Should().Be(0);
    }

    // ---- the draft overlay ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnotherUsersDraftSession_Is404_OnTheFragment_AndOnGetCell()
    {
        var session = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        await _kit.StageFreeTextAsync(session, Slot(), "secret staged text", W.PMoleculeAdmin);

        var asOther = await GetAsync(W.PLead, Slot(), $"&draftSessionId={session}");
        H.StatusOf(asOther).Should().Be(404);
        H.StatusOf(await GetCellAsync(W.PLead, H.CellQuery(Slot()) + $"&draftSessionId={session}")).Should().Be(404,
            "the same probe on GET Cell");
        H.StatusOf(await GetAsync(W.PLead, Slot(), "&draftSessionId=999999")).Should().Be(404, "an unknown session is the same answer");
    }

    [Fact]
    public async Task TheOwnersActiveDraft_RendersTheStagedValueWithADraftMarker_AndOnlyWithTheParameter()
    {
        var mine = await _kit.AddSessionAsync(W.PMoleculeAdmin);
        await _kit.StageFreeTextAsync(mine, Slot(), "my staged text", W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(Slot(), "live text", 0, W.PMoleculeAdmin);

        var html = HtmlOf(await GetAsync(W.PMoleculeAdmin, Slot(), $"&draftSessionId={mine}"));
        var plain = HtmlOf(await GetAsync(W.PMoleculeAdmin, Slot()));

        html.Should().Contain("my staged text").And.Contain("cal-annot__draft").And.Contain("cal-annot--draft");
        html.Should().NotContain("live text", "the drafter sees their staged value in place of the live preview");
        plain.Should().Contain("live text").And.NotContain("staged text").And.NotContain("cal-annot__draft",
            "without draftSessionId a staged value is never drawn");
    }

    [Fact]
    public async Task TheOwnersInactiveDraft_Is409_DraftInactive()
    {
        var session = await _kit.AddSessionAsync(W.PMoleculeAdmin, status: ShiftManager.Models.DraftSessionStatus.Committed);

        var result = await GetAsync(W.PMoleculeAdmin, Slot(), $"&draftSessionId={session}");

        H.StatusOf(result).Should().Be(409);
        H.JsonOf(result).GetProperty("error").GetString().Should().Be(DraftAnnotationWire.DraftInactiveError);
    }
}
