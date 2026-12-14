using System.Reflection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>POST /Api/Calendar/Annotations/NoteRestore</c> with <c>{ noteId, version, baseVersion }</c> (05 §6, §7, R107, R110): the
/// author restores (and undoes their own deletion); only a moderator undoes a moderator deletion; a moderator never
/// restores someone else's live note; a note the caller cannot see is 404.
/// </summary>
public sealed class NoteRestoreEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>FX-FINAL (M-2): the panel's base version is the stored version unless a test names another one.</summary>
    private async Task<IActionResult> PostAsync(int userId, int noteId, int? version, int? switchedDesk = null)
    {
        var current = await _h.World.Db.CalendarCellNotes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.Id == noteId).Select(n => n.Version).FirstOrDefaultAsync();
        return await _h.PostAsync(userId,
            new Dictionary<string, object?> { ["noteId"] = noteId, ["version"] = version, ["baseVersion"] = Math.Max(current, 1) },
            s => new NoteRestoreModel(s), p => p.OnPostAsync(), switchedDesk);
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a", W.PEmployee);
        await _h.EditNoteAsync(note, "b", 1, W.PEmployee);
        _h.SwitchOn = false;

        H.StatusOf(await PostAsync(W.PEmployee, note, 1)).Should().Be(404);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_SkipsAntiforgery_AndCapsTheBody()
    {
        typeof(NoteRestoreModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(NoteRestoreModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
        typeof(NoteRestoreModel).GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task TheAuthorRestoresAnEarlierVersion_200_OneEvent_OneAuditRow()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "Alpha text", W.PEmployee);
        await _h.EditNoteAsync(note, "Beta text", 1, W.PEmployee);

        var result = await PostAsync(W.PEmployee, note, 1);

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result).GetProperty("note");
        json.GetProperty("text").GetString().Should().Be("Alpha text");
        json.GetProperty("version").GetInt32().Should().Be(3);
        var evt = _h.SingleEvent(H.ShiftsM1, "Alpha text", "Beta text");
        evt.ChangeType.Should().Be("restored");
        evt.Version.Should().Be(3);
        var audit = await _h.SingleAuditAsync("CalendarCellNoteRestored", "CalendarCellNote", note, "Alpha text", "Beta text");
        audit.Description.Should().Contain("restoredFrom=1");
    }

    [Fact]
    public async Task TheAuthorUndoesTheirOwnDeletion()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "back again", W.PEmployee);
        await _h.DeleteNoteAsync(note, W.PEmployee, asModerator: false);

        var result = await PostAsync(W.PEmployee, note, 2);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("note").GetProperty("deleted").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task R107_OnlyAModeratorUndoesAModeratorDeletion()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "moderated", W.PEmployee);
        await _h.DeleteNoteAsync(note, W.PMoleculeAdmin, asModerator: true);

        H.StatusOf(await PostAsync(W.PEmployee, note, 2)).Should().Be(403, "the author cannot undo a moderator deletion");
        await _h.ShouldHaveNoSideEffectsAsync();

        H.StatusOf(await PostAsync(W.PMoleculeAdmin, note, 2)).Should().Be(200);
    }

    [Fact]
    public async Task R110_AModeratorUndeletingSomeoneElsesNote_MayOnlyUseTheCurrentVersion()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "v1", W.PEmployee);
        await _h.DeleteNoteAsync(note, W.PMoleculeAdmin, asModerator: true);

        H.ShouldBeBadRequest(await PostAsync(W.PMoleculeAdmin, note, 1), AnnotationErrorKeys.VersionNotFound);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AModeratorNeverRestoresSomeoneElsesLiveNote()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a", W.PEmployee);
        await _h.EditNoteAsync(note, "b", 1, W.PEmployee);

        H.StatusOf(await PostAsync(W.PMoleculeAdmin, note, 1)).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AForeignNoteId_Is404_Not403()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a", W.PEmployee);
        await _h.EditNoteAsync(note, "b", 1, W.PEmployee);

        H.StatusOf(await PostAsync(W.POtherMoleculeAdmin, note, 1)).Should().Be(404);
        H.StatusOf(await PostAsync(W.PP2Manager, note, 1)).Should().Be(404);
        H.StatusOf(await PostAsync(W.PEmployee, 31337, 1)).Should().Be(404);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AnUnknownVersion_Is400_AndAMissingOne_Is400()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a", W.PEmployee);

        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, note, 7), AnnotationErrorKeys.VersionNotFound);
        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, note, null), "INVALID_REQUEST");
        await _h.ShouldHaveNoSideEffectsAsync();
    }
}
