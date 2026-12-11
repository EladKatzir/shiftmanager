using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>POST /Api/Calendar/Annotations/NoteEdit</c> with <c>{ noteId, text, baseVersion }</c> (05 §6). Row-id
/// invariant: the note is loaded first and its scope derived FROM THE ROW → resolver (a note the caller cannot see is
/// 404, never 403 — no existence oracle) → the author rule (403) → 409 on a stale base.
/// </summary>
public sealed class NoteEditEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> PostAsync(int userId, int noteId, string? text, int? baseVersion, int? switchedDesk = null) =>
        _h.PostAsync(userId, new Dictionary<string, object?> { ["noteId"] = noteId, ["text"] = text, ["baseVersion"] = baseVersion },
            s => new NoteEditModel(s), p => p.OnPostAsync(), switchedDesk);

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "orig", W.PEmployee);
        _h.SwitchOn = false;

        H.StatusOf(await PostAsync(W.PEmployee, note, "new", 1)).Should().Be(404);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_SkipsAntiforgery_AndCapsTheBody()
    {
        typeof(NoteEditModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(NoteEditModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
        typeof(NoteEditModel).GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task TheAuthorEdits_200V2_OneEvent_OneAuditRowWithTheNoteId()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "Original wording", W.PEmployee);

        var result = await PostAsync(W.PEmployee, note, "Changed wording", 1);

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result).GetProperty("note");
        json.GetProperty("id").GetInt32().Should().Be(note);
        json.GetProperty("version").GetInt32().Should().Be(2);
        json.GetProperty("text").GetString().Should().Be("Changed wording");
        var evt = _h.SingleEvent(H.ShiftsM1, "Original wording", "Changed wording");
        evt.Kind.Should().Be("note");
        evt.ChangeType.Should().Be("edited");
        evt.Version.Should().Be(2);
        await _h.SingleAuditAsync("CalendarCellNoteEdited", "CalendarCellNote", note, "Original wording", "Changed wording");
    }

    [Fact]
    public async Task TheSameText_IsNoChange_WithoutEventOrAudit()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "same", W.PEmployee);

        var result = await PostAsync(W.PEmployee, note, "same", 1);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("noChange").GetBoolean().Should().BeTrue();
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AStaleBase_Is409_WithTheServerNote()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "v1", W.PEmployee);
        await _h.EditNoteAsync(note, "v2", 1, W.PEmployee);

        var result = await PostAsync(W.PEmployee, note, "mine", 1);

        H.StatusOf(result).Should().Be(409);
        var server = H.JsonOf(result).GetProperty("server");
        server.GetProperty("text").GetString().Should().Be("v2");
        server.GetProperty("version").GetInt32().Should().Be(2);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task SomeoneElsesNote_Is403_EvenForAModerator()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "orig", W.PEmployee);

        H.StatusOf(await PostAsync(W.PLead, note, "rewrite", 1)).Should().Be(403);
        H.StatusOf(await PostAsync(W.PMoleculeAdmin, note, "rewrite", 1)).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AForeignNoteId_Is404_Not403_AndAnUnknownIdToo()
    {
        var shiftsNote = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "orig", W.PEmployee);
        var p2Note = await _h.CreateNoteAsync(H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job)), "p2", W.PP2Manager);

        H.StatusOf(await PostAsync(W.POtherMoleculeAdmin, shiftsNote, "x", 1)).Should().Be(404);
        H.StatusOf(await PostAsync(W.PP2Manager, shiftsNote, "x", 1)).Should().Be(404);
        H.StatusOf(await PostAsync(W.PMoleculeAdmin, p2Note, "x", 1)).Should().Be(404);
        H.StatusOf(await PostAsync(W.Owner, p2Note, "x", 1)).Should().Be(404);
        H.StatusOf(await PostAsync(W.PEmployee, 987654, "x", 1)).Should().Be(404);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task TheAuthorsOwnNoteOnATeamVisibleDesk_Is403()
    {
        // Desk1's Overview is a read-only Team projection for POtherDeskDirector (active desk Desk2): even their own
        // note there is not writable (PDR-04).
        var note = await _h.CreateNoteAsync(H.Header(H.OverviewDesk1), "mine", W.POtherDeskDirector);

        H.StatusOf(await PostAsync(W.POtherDeskDirector, note, "edited", 1)).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AnEmptyText_Is400_AndAMissingBase_Is400()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "orig", W.PEmployee);

        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, note, "", 1), AnnotationErrorKeys.Empty);
        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, note, "x", null), "INVALID_REQUEST");
        await _h.ShouldHaveNoSideEffectsAsync();
    }
}
