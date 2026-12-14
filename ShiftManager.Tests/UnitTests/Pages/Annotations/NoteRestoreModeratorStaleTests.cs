using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FX-FINAL re-review (M-4 of the scoped re-review of the M-2 fix): a MODERATOR undoing a deletion from a stale history panel got
/// 400 <c>VERSION_NOT_FOUND</c> instead of the edit path's 409 <c>{ server }</c>. The R110 rule (a non-author may only undelete the CURRENT
/// version: <c>version != note.Version</c> is refused) ran before the staleness check, so a panel that showed an older version of the
/// deleted note hit R110 first. A stale panel is the same situation for everybody: the answer is the stored note (409) and nothing is
/// written; R110 itself stays as it was for a panel that is current.
/// </summary>
public sealed class NoteRestoreModeratorStaleTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> PostAsync(int userId, int noteId, int version, int baseVersion) =>
        _h.PostAsync(userId,
            new Dictionary<string, object?> { ["noteId"] = noteId, ["version"] = version, ["baseVersion"] = baseVersion },
            s => new NoteRestoreModel(s), p => p.OnPostAsync());

    /// <summary>The employee's note, deleted by a moderator (version 2), undone by a moderator (3) and deleted by a moderator again (4):
    /// a moderator panel that was loaded at version 2 is stale.</summary>
    private async Task<int> NoteDeletedTwiceByModeratorsAsync()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "v1", W.PEmployee);
        await _h.DeleteNoteAsync(note, W.PMoleculeAdmin, asModerator: true);
        // setup through the service: the endpoint would publish an event and audit, and the tests assert that a refused request does neither
        (await _h.Service().RestoreNoteAsync(note, 2, W.PMoleculeAdmin, baseVersion: 2)).Should().BeOfType<NoteResult.Saved>("setup: the first moderator undoes it (version 3)");
        await _h.DeleteNoteAsync(note, W.PMoleculeAdmin, asModerator: true);
        return note;
    }

    [Fact]
    public async Task AModeratorsStalePanel_GetsTheEditPathsConflict_NotVersionNotFound()
    {
        var note = await NoteDeletedTwiceByModeratorsAsync();

        var result = await PostAsync(W.PMoleculeAdmin, note, version: 2, baseVersion: 2);

        H.StatusOf(result).Should().Be(409, "the panel is out of date: the same answer as a stale NoteEdit and a stale author restore");
        var server = H.JsonOf(result).GetProperty("server");
        server.GetProperty("version").GetInt32().Should().Be(4, "the stored note, as the edit path answers it (the text of a deleted note is not part of the view)");
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AModeratorsCurrentPanel_StillMeetsR110_OnAnOlderVersion()
    {
        var note = await NoteDeletedTwiceByModeratorsAsync();

        H.ShouldBeBadRequest(await PostAsync(W.PMoleculeAdmin, note, version: 1, baseVersion: 4), AnnotationErrorKeys.VersionNotFound);
        await _h.ShouldHaveNoSideEffectsAsync();
        H.StatusOf(await PostAsync(W.PMoleculeAdmin, note, version: 4, baseVersion: 4)).Should().Be(200, "the current version is what a moderator may undelete");
    }

    [Fact]
    public async Task TheService_RefusesTheStalePanel_BeforeR110()
    {
        var note = await NoteDeletedTwiceByModeratorsAsync();

        var stale = await _h.Service().RestoreNoteAsync(note, 2, W.PMoleculeAdmin, baseVersion: 2);

        stale.Should().BeOfType<NoteResult.Conflict>().Which.Server.Version.Should().Be(4);
    }
}
