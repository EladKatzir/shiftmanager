using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Pages.Api.Calendar.Annotations.Draft;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using K = ShiftManager.Tests.Helpers.DraftAnnotationTestKit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-07: <c>/Api/Calendar/Annotations/Draft/{FreeText,Note,NoteEdit,NoteDelete,Changes,CommitPreview}</c> and
/// <c>GET Cell?draftSessionId</c> (05 §6) over the real SQLite world: owner only — an unknown or another user's session
/// is 404, the caller's own committed/discarded session 409 <c>DRAFT_INACTIVE</c>; staging writes nothing live and
/// publishes nothing; 404 for everything while the switch is off.
/// </summary>
public sealed class DraftEndpointsTests : IAsyncLifetime
{
    private K _k = null!;

    public async Task InitializeAsync() => _k = await K.CreateAsync();

    public Task DisposeAsync()
    {
        _k.Dispose();
        return Task.CompletedTask;
    }

    private H Harness => _k.H;

    private static CellAnchor Header(DateOnly? date = null) => H.Header(K.ShiftsM1, date);

    private static Dictionary<string, object?> StageBody(int session, CellAnchor a, string text)
    {
        var body = H.AnchorBody(a);
        body["draftSessionId"] = session;
        body["text"] = text;
        body["baseVersion"] = 0; // R139: required on the staging bodies, as on the live ones
        return body;
    }

    private Task<IActionResult> PostFreeTextAsync(int userId, object body) =>
        Harness.PostAsync(userId, body, s => new DraftFreeTextModel(s, K.Staging(s)), p => p.OnPostAsync());

    private Task<IActionResult> PostNoteAsync(int userId, object body) =>
        Harness.PostAsync(userId, body, s => new DraftNoteModel(s, K.Staging(s)), p => p.OnPostAsync());

    private Task<IActionResult> PostNoteEditAsync(int userId, object body) =>
        Harness.PostAsync(userId, body, s => new DraftNoteEditModel(s, K.Staging(s)), p => p.OnPostAsync());

    private Task<IActionResult> PostNoteDeleteAsync(int userId, object body) =>
        Harness.PostAsync(userId, body, s => new DraftNoteDeleteModel(s, K.Staging(s)), p => p.OnPostAsync());

    private Task<IActionResult> GetChangesAsync(int userId, string query) =>
        Harness.GetAsync(userId, query, s => new DraftChangesModel(s, K.Staging(s)), p => p.OnGetAsync());

    private Task<IActionResult> GetPreviewAsync(int userId, string query) =>
        Harness.GetAsync(userId, query, s => new DraftCommitPreviewModel(s, K.Staging(s)), p => p.OnGetAsync());

    private Task<IActionResult> GetCellAsync(int userId, string query) =>
        Harness.GetAsync(userId, query, s => new CellModel(s, K.Staging(s)), p => p.OnGetAsync());

    private static void ShouldBeDraftInactive(IActionResult result)
    {
        H.StatusOf(result).Should().Be(409);
        H.ErrorOf(result).Should().Be("DRAFT_INACTIVE");
    }

    // =================================================================================================================
    // Switch, attributes
    // =================================================================================================================

    [Fact]
    public async Task WhileTheSwitchIsOff_EveryDraftEndpointIs404()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        _k.SwitchOn = false;

        H.StatusOf(await PostFreeTextAsync(W.PMoleculeAdmin, StageBody(session, Header(), "x"))).Should().Be(404);
        H.StatusOf(await PostNoteAsync(W.PMoleculeAdmin, StageBody(session, Header(), "x"))).Should().Be(404);
        H.StatusOf(await PostNoteEditAsync(W.PMoleculeAdmin, new { draftSessionId = session, noteId = 1, text = "x" })).Should().Be(404);
        H.StatusOf(await PostNoteDeleteAsync(W.PMoleculeAdmin, new { draftSessionId = session, noteId = 1 })).Should().Be(404);
        H.StatusOf(await GetChangesAsync(W.PMoleculeAdmin, $"?draftSessionId={session}")).Should().Be(404);
        H.StatusOf(await GetPreviewAsync(W.PMoleculeAdmin, $"?draftSessionId={session}")).Should().Be(404);
        (await _k.ChangesAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(typeof(DraftFreeTextModel), true)]
    [InlineData(typeof(DraftNoteModel), true)]
    [InlineData(typeof(DraftNoteEditModel), true)]
    [InlineData(typeof(DraftNoteDeleteModel), true)]
    [InlineData(typeof(DraftChangesModel), false)]
    [InlineData(typeof(DraftCommitPreviewModel), false)]
    public void EveryDraftEndpoint_IsAuthorized_AndSkipsAntiforgery_PostsCapTheBody(Type page, bool post)
    {
        page.GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        page.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
        if (post)
            page.GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task ARequestWithoutAUser_Is401()
    {
        var result = await Harness.AnonymousAsync("{}", null, s => new DraftFreeTextModel(s, K.Staging(s)), p => p.OnPostAsync());
        H.StatusOf(result).Should().Be(401);
    }

    // =================================================================================================================
    // Session rules
    // =================================================================================================================

    [Fact]
    public async Task AnUnknownOrAnotherUsersSession_Is404_OnEveryDraftEndpoint_AndOnTheCellOverlay()
    {
        var foreign = await _k.AddSessionAsync(W.PLead);
        var note = await Harness.CreateNoteAsync(Header(), "n", W.PMoleculeAdmin);

        foreach (var session in new[] { foreign, 777777 })
        {
            H.StatusOf(await PostFreeTextAsync(W.PMoleculeAdmin, StageBody(session, Header(), "x"))).Should().Be(404);
            H.StatusOf(await PostNoteAsync(W.PMoleculeAdmin, StageBody(session, Header(), "x"))).Should().Be(404);
            H.StatusOf(await PostNoteEditAsync(W.PMoleculeAdmin, new { draftSessionId = session, noteId = note, text = "x", baseVersion = 1 })).Should().Be(404);
            H.StatusOf(await PostNoteDeleteAsync(W.PMoleculeAdmin, new { draftSessionId = session, noteId = note })).Should().Be(404);
            H.StatusOf(await GetChangesAsync(W.PMoleculeAdmin, $"?draftSessionId={session}")).Should().Be(404);
            H.StatusOf(await GetPreviewAsync(W.PMoleculeAdmin, $"?draftSessionId={session}")).Should().Be(404);
            H.StatusOf(await GetCellAsync(W.PMoleculeAdmin, H.CellQuery(Header()) + $"&draftSessionId={session}")).Should().Be(404);
        }
        (await _k.ChangesAsync()).Should().BeEmpty();
        await Harness.ShouldHaveNoSideEffectsAsync();
    }

    [Theory]
    [InlineData(DraftSessionStatus.Committed)]
    [InlineData(DraftSessionStatus.Discarded)]
    public async Task TheCallersOwnInactiveSession_Is409DraftInactive(DraftSessionStatus status)
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin, status: status);
        var note = await Harness.CreateNoteAsync(Header(), "n", W.PMoleculeAdmin);

        ShouldBeDraftInactive(await PostFreeTextAsync(W.PMoleculeAdmin, StageBody(session, Header(), "x")));
        ShouldBeDraftInactive(await PostNoteAsync(W.PMoleculeAdmin, StageBody(session, Header(), "x")));
        ShouldBeDraftInactive(await PostNoteEditAsync(W.PMoleculeAdmin, new { draftSessionId = session, noteId = note, text = "x", baseVersion = 1 }));
        ShouldBeDraftInactive(await PostNoteDeleteAsync(W.PMoleculeAdmin, new { draftSessionId = session, noteId = note }));
        ShouldBeDraftInactive(await GetChangesAsync(W.PMoleculeAdmin, $"?draftSessionId={session}"));
        ShouldBeDraftInactive(await GetPreviewAsync(W.PMoleculeAdmin, $"?draftSessionId={session}"));
        ShouldBeDraftInactive(await GetCellAsync(W.PMoleculeAdmin, H.CellQuery(Header()) + $"&draftSessionId={session}"));
    }

    [Theory]
    [InlineData("?draftSessionId=abc")]
    [InlineData("?draftSessionId=0")]
    [InlineData("")]
    public async Task AMissingOrMalformedSessionId_Is400(string query)
    {
        H.ShouldBeBadRequest(await GetChangesAsync(W.PMoleculeAdmin, query), "INVALID_REQUEST");
        H.ShouldBeBadRequest(await GetPreviewAsync(W.PMoleculeAdmin, query), "INVALID_REQUEST");
        H.ShouldBeBadRequest(await PostFreeTextAsync(W.PMoleculeAdmin, H.With(H.AnchorBody(Header()), "text", "x")), "INVALID_REQUEST");
    }

    [Fact]
    public async Task GetCell_WithAMalformedSessionId_Is400()
    {
        H.ShouldBeBadRequest(await GetCellAsync(W.PMoleculeAdmin, H.CellQuery(Header()) + "&draftSessionId=x"), "INVALID_REQUEST");
    }

    // =================================================================================================================
    // Staging
    // =================================================================================================================

    [Fact]
    public async Task StagingFreeText_Is200_WithTheChangeId_NoLiveWrite_NoEvent_NoAudit()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);

        var result = await PostFreeTextAsync(W.PMoleculeAdmin,
            H.With(StageBody(session, Header(), "Avi all day"), "baseVersion", 0));

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("staged").GetBoolean().Should().BeTrue();
        json.GetProperty("changeId").GetInt32().Should().Be((await _k.ChangesAsync(session)).Single().Id);
        (await Harness.FreeTextCountAsync()).Should().Be(0);
        await Harness.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task StagingANote_AnEdit_AndADelete_Are200()
    {
        var session = await _k.AddSessionAsync(W.PEmployee);
        var mine = await Harness.CreateNoteAsync(Header(), "mine", W.PEmployee);
        var other = await Harness.CreateNoteAsync(Header(), "other", W.PEmployee);

        H.StatusOf(await PostNoteAsync(W.PEmployee, StageBody(session, Header(), "new"))).Should().Be(200);
        H.StatusOf(await PostNoteEditAsync(W.PEmployee, new { draftSessionId = session, noteId = mine, text = "mine 2", baseVersion = 1 })).Should().Be(200);
        H.StatusOf(await PostNoteDeleteAsync(W.PEmployee, new { draftSessionId = session, noteId = other })).Should().Be(200);

        (await _k.ChangesAsync(session)).Select(c => c.Op).Should().Equal(
            DraftAnnotationOp.NoteAdd, DraftAnnotationOp.NoteEdit, DraftAnnotationOp.NoteDelete);
        (await Harness.NoteCountAsync()).Should().Be(2);
        await Harness.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task StagingOutsideTheDraftWeek_Is400_OutsideDraft()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        H.ShouldBeBadRequest(await PostFreeTextAsync(W.PMoleculeAdmin, StageBody(session, Header(K.WeekEnd.AddDays(1)), "x")),
            DraftAnnotationErrorKeys.OutsideDraft);
    }

    [Fact]
    public async Task StagingWithoutTheWriteRight_Is403_AndANoteOfAnotherProject_Is404()
    {
        var session = await _k.AddSessionAsync(W.PEmployee);
        var p2Note = await Harness.CreateNoteAsync(H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job)), "p2", W.PP2Manager);

        H.StatusOf(await PostFreeTextAsync(W.PEmployee, StageBody(session, Header(), "x"))).Should().Be(403);
        H.StatusOf(await PostNoteEditAsync(W.PEmployee, new { draftSessionId = session, noteId = p2Note, text = "x", baseVersion = 1 })).Should().Be(404);
        H.StatusOf(await PostNoteDeleteAsync(W.PEmployee, new { draftSessionId = session, noteId = p2Note })).Should().Be(404);
    }

    // =================================================================================================================
    // Changes, preview, overlay
    // =================================================================================================================

    [Fact]
    public async Task Changes_ListsTheStagedChanges_WithStringOps()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "Avi all day", W.PMoleculeAdmin);

        var result = await GetChangesAsync(W.PMoleculeAdmin, $"?draftSessionId={session}");

        H.StatusOf(result).Should().Be(200);
        var change = H.JsonOf(result).GetProperty("changes").EnumerateArray().Single();
        change.GetProperty("changeId").GetInt32().Should().Be(changeId);
        change.GetProperty("op").GetString().Should().Be("freeTextSet");
        change.GetProperty("text").GetString().Should().Be("Avi all day");
        change.GetProperty("baseVersion").GetInt32().Should().Be(0);
        var anchor = change.GetProperty("anchor");
        anchor.GetProperty("scope").GetString().Should().Be(K.ShiftsM1.ScopeKey);
        anchor.GetProperty("kind").GetString().Should().Be("header");
        anchor.GetProperty("date").GetString().Should().Be("2026-12-13");
        anchor.GetProperty("target").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task CommitPreview_ReturnsTheClashShapeOf05()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "draft text", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "live text", W.PLead);

        var result = await GetPreviewAsync(W.PMoleculeAdmin, $"?draftSessionId={session}");

        H.StatusOf(result).Should().Be(200);
        var clash = H.JsonOf(result).GetProperty("clashes").EnumerateArray().Single();
        clash.GetProperty("changeId").GetInt32().Should().Be(changeId);
        clash.GetProperty("op").GetString().Should().Be("freeTextSet");
        clash.GetProperty("anchor").GetProperty("kind").GetString().Should().Be("header");
        var live = clash.GetProperty("live");
        live.GetProperty("text").GetString().Should().Be("live text");
        live.GetProperty("version").GetInt32().Should().Be(1);
        live.GetProperty("updatedByName").GetString().Should().NotBeNullOrEmpty();
        live.TryGetProperty("updatedAt", out _).Should().BeTrue();
        clash.GetProperty("draft").GetProperty("text").GetString().Should().Be("draft text");
        clash.GetProperty("keepLiveOnly").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task CommitPreview_AVanishedNote_HasANullLiveSide()
    {
        var note = await Harness.CreateNoteAsync(Header(), "x", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);
        var changeId = await _k.StageNoteDeleteAsync(session, note, W.PEmployee);
        await _k.World.Db.Database.ExecuteSqlRawAsync(
            "UPDATE DraftAnnotationChanges SET CellNoteId = NULL WHERE Id = {0}", changeId);

        var clash = H.JsonOf(await GetPreviewAsync(W.PEmployee, $"?draftSessionId={session}"))
            .GetProperty("clashes").EnumerateArray().Single();

        clash.GetProperty("live").ValueKind.Should().Be(JsonValueKind.Null);
        clash.GetProperty("keepLiveOnly").GetBoolean().Should().BeTrue();
        clash.GetProperty("op").GetString().Should().Be("noteDelete");
    }

    [Fact]
    public async Task GetCell_WithTheDraftersSession_OverlaysTheStagedValues_ForThatCellOnly()
    {
        await Harness.SaveFreeTextAsync(Header(), "live", 0, W.PLead);
        var note = await Harness.CreateNoteAsync(Header(), "live note", W.PMoleculeAdmin);
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var ft = await _k.StageFreeTextAsync(session, Header(), "staged text", W.PMoleculeAdmin);
        var add = await _k.StageNoteAddAsync(session, Header(), "staged note", W.PMoleculeAdmin);
        var edit = await _k.StageNoteEditAsync(session, note, "staged edit", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, Header(W.D.AddDays(1)), "another cell", W.PMoleculeAdmin);

        var result = await GetCellAsync(W.PMoleculeAdmin, H.CellQuery(Header()) + $"&draftSessionId={session}");

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.GetProperty("freeText").GetProperty("text").GetString().Should().Be("live", "the live value is unchanged");
        var staged = json.GetProperty("staged");
        staged.GetProperty("freeText").GetProperty("changeId").GetInt32().Should().Be(ft);
        staged.GetProperty("freeText").GetProperty("text").GetString().Should().Be("staged text");
        staged.GetProperty("freeText").GetProperty("baseVersion").GetInt32().Should().Be(1);
        var notes = staged.GetProperty("notes").EnumerateArray().ToList();
        notes.Select(n => n.GetProperty("changeId").GetInt32()).Should().Equal(add, edit);
        notes.Select(n => n.GetProperty("op").GetString()).Should().Equal("noteAdd", "noteEdit");
        notes[1].GetProperty("noteId").GetInt32().Should().Be(note);
        await Harness.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task GetCell_WithoutASession_IsUnchanged_NoStagedProperty()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "staged text", W.PMoleculeAdmin);

        var json = H.JsonOf(await GetCellAsync(W.PMoleculeAdmin, H.CellQuery(Header())));

        json.TryGetProperty("staged", out _).Should().BeFalse();
        json.EnumerateObject().Select(p => p.Name).Should().Equal(
            "anchor", "level", "freeText", "notes", "inherited", "permissions");
    }
}
