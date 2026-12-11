using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>POST /Api/Calendar/Annotations/FreeText</c> with <c>{ scope, kind, date, target, text, baseVersion }</c>
/// (05 §6, §8). Order: switch (404) → caller (401) → request shape (400) → the write gate (resolver 404 → read-only
/// level 403 → validator) → the pure Free Text rule (403) → the service (409 stale, 400 data rules) → one audit row and
/// one content-free event → 200.
/// </summary>
public sealed class FreeTextEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> PostAsync(int userId, CellAnchor a, string? text, int? baseVersion, int? switchedDesk = null)
    {
        var body = H.AnchorBody(a);
        body["text"] = text;
        body["baseVersion"] = baseVersion;
        return _h.PostAsync(userId, body, s => new FreeTextModel(s), p => p.OnPostAsync(), switchedDesk);
    }

    private Task<IActionResult> PostRawAsync(int userId, string body) =>
        _h.PostRawAsync(userId, body, s => new FreeTextModel(s), p => p.OnPostAsync());

    private static readonly CellAnchor ShiftsHeader = H.Header(H.ShiftsM1);

    // ---- the switch, the caller, the endpoint ---------------------------------------------------------------------

    [Fact]
    public async Task WhileTheSwitchIsOff_EverythingIs404_AndNothingIsWritten()
    {
        _h.SwitchOn = false;

        H.StatusOf(await PostAsync(W.PMoleculeAdmin, ShiftsHeader, "x", 0)).Should().Be(404);
        H.StatusOf(await PostRawAsync(W.PMoleculeAdmin, "{not json")).Should().Be(404);

        (await _h.FreeTextCountAsync()).Should().Be(0);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task WithoutAUserInThePrincipal_Is401()
    {
        var result = await _h.AnonymousAsync("{}", null, s => new FreeTextModel(s), p => p.OnPostAsync());

        H.StatusOf(result).Should().Be(401);
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_SkipsAntiforgery_CapsTheBody_AndHasNoGet()
    {
        typeof(FreeTextModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(FreeTextModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
        typeof(FreeTextModel).GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
        using var caller = _h.World.As(W.PEmployee);
        new FreeTextModel(_h.ServicesFor(caller)).OnGet().Should().BeOfType<NotFoundResult>();
    }

    // ---- happy path ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAssignerSavesTheHeader_200V1_OneContentFreeEvent_OneAuditRowWithTheRowId_AndGetCellReturnsTheText()
    {
        const string text = "Secret header plan";

        var result = await PostAsync(W.PMoleculeAdmin, ShiftsHeader, text, 0);

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("version").GetInt32().Should().Be(1);
        json.TryGetProperty("savedAt", out _).Should().BeTrue();

        var evt = _h.SingleEvent(H.ShiftsM1, text, "Secret");
        evt.ScopeKey.Should().Be("shifts:1:1");
        evt.CalendarKey.Should().Be("shifts:1:1");
        evt.TabId.Should().BeNull();
        evt.AnchorKind.Should().Be("header");
        evt.Date.Should().Be(W.D);
        evt.TargetId.Should().Be(0);
        evt.Kind.Should().Be("freeText");
        evt.Version.Should().Be(1);
        evt.ChangeType.Should().Be("saved");

        _h.World.Db.ChangeTracker.Clear();
        var rowId = await _h.World.Db.CalendarFreeTexts.Select(f => f.Id).SingleAsync();
        var audit = await _h.SingleAuditAsync("CalendarFreeTextSaved", "CalendarFreeText", rowId, text, "Secret");
        audit.Description.Should().Contain("length=" + text.Length);

        // happy path of the brief: GET Cell returns the text with its version (W2: the UI takes base versions here)
        var cell = await _h.GetAsync(W.PEmployee, H.CellQuery(ShiftsHeader), s => new CellModel(s), p => p.OnGetAsync());
        H.StatusOf(cell).Should().Be(200);
        var freeText = H.JsonOf(cell).GetProperty("freeText");
        freeText.GetProperty("text").GetString().Should().Be(text);
        freeText.GetProperty("version").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task AnEmployeeSavesTheirOwnPersonDay_200()
    {
        var own = H.Person(H.ShiftsM1, W.PEmployee);

        H.StatusOf(await PostAsync(W.PEmployee, own, "away in the morning", 0)).Should().Be(200);

        _h.SingleEvent(H.ShiftsM1, "away").AnchorKind.Should().Be("person");
    }

    [Fact]
    public async Task ATabLevelSave_IsPublishedToTheCalendarsGroup_WithItsTab_NeverFilteredOnTheServer()
    {
        var tabHeader = H.Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo));

        H.StatusOf(await PostAsync(W.PMoleculeAdmin, tabHeader, "geo only", 0)).Should().Be(200);

        var evt = _h.SingleEvent(H.ShiftsM1, "geo only");
        evt.ScopeKey.Should().Be("shifts:1:1:tab1");
        evt.CalendarKey.Should().Be("shifts:1:1");
        evt.TabId.Should().Be(W.TabGeo);
        _h.Events[0].Group.Should().Be("shifts-1-1");
    }

    [Fact]
    public async Task ClearingIsASave_V2_ChangeTypeCleared()
    {
        await _h.SaveFreeTextAsync(ShiftsHeader, "first", 0, W.PMoleculeAdmin);

        var result = await PostAsync(W.PMoleculeAdmin, ShiftsHeader, "", 1);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("version").GetInt32().Should().Be(2);
        _h.SingleEvent(H.ShiftsM1, "first").ChangeType.Should().Be("cleared");
        (await _h.AuditRowsAsync()).Single().Action.Should().Be("CalendarFreeTextCleared");
    }

    [Fact]
    public async Task TheSameTextAgain_IsNoChange_WithoutEventOrAudit()
    {
        await _h.SaveFreeTextAsync(ShiftsHeader, "same", 0, W.PMoleculeAdmin);

        var result = await PostAsync(W.PMoleculeAdmin, ShiftsHeader, "same", 1);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("noChange").GetBoolean().Should().BeTrue();
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    // ---- 409 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AStaleBaseVersion_Is409_WithTheServerState_AndWritesNothing()
    {
        await _h.SaveFreeTextAsync(ShiftsHeader, "theirs", 0, W.PLead);

        var result = await PostAsync(W.PMoleculeAdmin, ShiftsHeader, "mine", 0);

        H.StatusOf(result).Should().Be(409);
        var server = H.JsonOf(result).GetProperty("server");
        server.GetProperty("text").GetString().Should().Be("theirs");
        server.GetProperty("version").GetInt32().Should().Be(1);
        server.TryGetProperty("updatedByName", out _).Should().BeTrue();
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    // ---- 403 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnEmployeeWritingASlot_Is403_AndWritesNothing()
    {
        var result = await PostAsync(W.PEmployee, H.Slot(H.ShiftsM1, W.AlhutMorning), "x", 0);

        H.StatusOf(result).Should().Be(403);
        (await _h.FreeTextCountAsync()).Should().Be(0);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AnEmployeeWritingAColleaguesPersonDay_Is403()
    {
        H.StatusOf(await PostAsync(W.PEmployee, H.Person(H.ShiftsM1, W.Alice), "x", 0)).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task ATeamVisibleOverviewDesk_IsReadOnly_WritesAre403()
    {
        // POtherDeskDirector's active desk is Desk2: Desk1's Overview is a Team projection for them (PDR-04).
        H.StatusOf(await PostAsync(W.POtherDeskDirector, H.Header(H.OverviewDesk1), "x", 0)).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    // ---- 404: out of scope, never an oracle --------------------------------------------------------------------------

    [Fact]
    public async Task CrossMolecule_CrossDesk_AndCrossProject_Are404_EvenForAnOwner()
    {
        // another molecule's admin (Molecule 2) on Molecule 1's Shifts and on Desk1's Overview
        H.StatusOf(await PostAsync(W.POtherMoleculeAdmin, ShiftsHeader, "x", 0)).Should().Be(404);
        H.StatusOf(await PostAsync(W.POtherMoleculeAdmin, H.Header(H.OverviewDesk1), "x", 0)).Should().Be(404);
        // a Project-2 manager on Project 1
        H.StatusOf(await PostAsync(W.PP2Manager, ShiftsHeader, "x", 0)).Should().Be(404);
        // the Owner holds Project-scoped grants in BOTH Projects: still 404 across the Project bound (PDR-09)
        H.StatusOf(await PostAsync(W.Owner, H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job)), "x", 0)).Should().Be(404);
        H.StatusOf(await PostAsync(W.Owner, ShiftsHeader, "x", 0, switchedDesk: W.Desk4)).Should().Be(404);
        // a calendar that does not exist answers the same
        H.StatusOf(await PostAsync(W.PMoleculeAdmin, H.Header(CalendarRef.Shifts(999, W.Alhut)), "x", 0)).Should().Be(404);

        (await _h.FreeTextCountAsync()).Should().Be(0);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    // ---- 400 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OversizedText_Is400_TooLong()
    {
        var result = await PostAsync(W.PMoleculeAdmin, ShiftsHeader, new string('a', 1001), 0);

        H.ShouldBeBadRequest(result, AnnotationErrorKeys.TooLong);
        H.JsonOf(result).GetProperty("message").GetString().Should().Be("L:" + AnnotationErrorKeys.TooLong);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task ADateOutsideTheWindow_Is400()
    {
        var result = await PostAsync(W.PMoleculeAdmin, H.Header(H.ShiftsM1, W.D.AddYears(3)), "x", 0);

        H.ShouldBeBadRequest(result, AnnotationErrorKeys.DateOutOfRange);
    }

    [Theory]
    [InlineData("{not json", "INVALID_REQUEST")]
    [InlineData("[]", "INVALID_REQUEST")]
    [InlineData("{\"scope\":\"shifts:1:1\",\"kind\":\"header\",\"date\":\"2026-12-13\",\"target\":0,\"text\":\"x\"}", "INVALID_REQUEST")] // no baseVersion
    [InlineData("{\"scope\":\"shifts:1:1\",\"kind\":\"header\",\"date\":\"2026-12-13\",\"target\":0,\"baseVersion\":0}", "INVALID_REQUEST")] // no text
    [InlineData("{\"scope\":\"shifts:1:1\",\"kind\":\"header\",\"date\":\"2026-12-13\",\"target\":\"0\",\"text\":\"x\",\"baseVersion\":0}", "INVALID_REQUEST")] // target as string
    [InlineData("{\"scope\":\"shifts:01:1\",\"kind\":\"header\",\"date\":\"2026-12-13\",\"target\":0,\"text\":\"x\",\"baseVersion\":0}", "INVALID_SCOPE")]
    [InlineData("{\"scope\":\"shifts:1:1\",\"kind\":\"Header\",\"date\":\"2026-12-13\",\"target\":0,\"text\":\"x\",\"baseVersion\":0}", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("{\"scope\":\"shifts:1:1\",\"kind\":\"duty\",\"date\":\"2026-12-13\",\"target\":0,\"text\":\"x\",\"baseVersion\":0}", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("{\"scope\":\"shifts:1:1\",\"kind\":\"header\",\"date\":\"2026-12-13\",\"target\":5,\"text\":\"x\",\"baseVersion\":0}", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("{\"scope\":\"shifts:1:1\",\"kind\":\"person\",\"date\":\"2026-12-13\",\"target\":0,\"text\":\"x\",\"baseVersion\":0}", AnnotationErrorKeys.InvalidAnchor)]
    [InlineData("{\"scope\":\"shifts:1:1\",\"kind\":\"header\",\"date\":\"13/12/2026\",\"target\":0,\"text\":\"x\",\"baseVersion\":0}", "INVALID_DATE")]
    public async Task AMalformedRequest_Is400_BeforeAnyCalendarIsLookedAt(string body, string error)
    {
        H.ShouldBeBadRequest(await PostRawAsync(W.PMoleculeAdmin, body), error);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AMalformedRequestForACalendarTheCallerCannotSee_IsStill400_ItSaysNothingAboutTheCalendar()
    {
        // the request checks never read stored data, so they cannot tell "exists" from "not yours"
        var body = "{\"scope\":\"shifts:4:3\",\"kind\":\"duty\",\"date\":\"2026-12-13\",\"target\":0,\"text\":\"x\",\"baseVersion\":0}";

        H.ShouldBeBadRequest(await PostRawAsync(W.PMoleculeAdmin, body), AnnotationErrorKeys.InvalidAnchor);
    }
}
