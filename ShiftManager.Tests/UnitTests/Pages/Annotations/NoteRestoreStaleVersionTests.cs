using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FX-FINAL (final server review M-2): a Cell Note restore names the version the history panel was showing
/// (<c>baseVersion</c>), exactly as <c>NoteEdit</c> and the Free Text restore do. A panel that went stale in a second
/// tab can no longer roll the note back over a newer edit: the answer is the edit path's own 409 <c>{ server }</c>
/// and nothing is written.
/// </summary>
public sealed class NoteRestoreStaleVersionTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> PostAsync(int userId, int noteId, int version, int? baseVersion) =>
        _h.PostAsync(userId,
            new Dictionary<string, object?> { ["noteId"] = noteId, ["version"] = version, ["baseVersion"] = baseVersion },
            s => new NoteRestoreModel(s), p => p.OnPostAsync());

    [Fact]
    public async Task ARestoreFromAStalePanel_Is409_WithTheServerNote_AndWritesNothing()
    {
        // Tab B still shows version 2 (it was loaded before tab A edited the note to version 3) and asks for "restore v1".
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "v1 text", W.PEmployee);
        await _h.EditNoteAsync(note, "v2 text", 1, W.PEmployee);
        await _h.EditNoteAsync(note, "v3 text", 2, W.PEmployee);

        var result = await PostAsync(W.PEmployee, note, version: 1, baseVersion: 2);

        H.StatusOf(result).Should().Be(409, "the panel was out of date: the same answer as a stale NoteEdit");
        var server = H.JsonOf(result).GetProperty("server");
        server.GetProperty("text").GetString().Should().Be("v3 text");
        server.GetProperty("version").GetInt32().Should().Be(3);
        await _h.ShouldHaveNoSideEffectsAsync();

        // Nothing was written: a restore from the CURRENT version still works and is the next revision (v4).
        var again = await PostAsync(W.PEmployee, note, version: 1, baseVersion: 3);
        H.StatusOf(again).Should().Be(200);
        var json = H.JsonOf(again).GetProperty("note");
        json.GetProperty("text").GetString().Should().Be("v1 text");
        json.GetProperty("version").GetInt32().Should().Be(4, "the refused attempt did not bump the version");
    }

    [Fact]
    public async Task ARestoreOfTheCurrentVersionOfADeletedNote_NeedsTheCurrentBaseVersionToo()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "gone", W.PEmployee);
        await _h.DeleteNoteAsync(note, W.PEmployee, asModerator: false);   // version 2

        H.StatusOf(await PostAsync(W.PEmployee, note, version: 2, baseVersion: 1)).Should().Be(409);
        await _h.ShouldHaveNoSideEffectsAsync();
        H.StatusOf(await PostAsync(W.PEmployee, note, version: 2, baseVersion: 2)).Should().Be(200);
    }

    [Fact]
    public async Task ABaseVersionIsRequired_AMissingOrNegativeOneIs400()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a", W.PEmployee);
        await _h.EditNoteAsync(note, "b", 1, W.PEmployee);

        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, note, version: 1, baseVersion: null), "INVALID_REQUEST");
        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, note, version: 1, baseVersion: -1), "INVALID_REQUEST");
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task TheServiceItself_RefusesAStaleBase_WithTheEditPathsConflictShape()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "one", W.PEmployee);
        await _h.EditNoteAsync(note, "two", 1, W.PEmployee);

        var service = _h.Service();
        var stale = await service.RestoreNoteAsync(note, 1, W.PEmployee, baseVersion: 1);

        var conflict = stale.Should().BeOfType<NoteResult.Conflict>().Subject;
        conflict.Server.Version.Should().Be(2);
        conflict.Server.Text.Should().Be("two");

        var fresh = await service.RestoreNoteAsync(note, 1, W.PEmployee, baseVersion: 2);
        fresh.Should().BeOfType<NoteResult.Saved>();
    }
}
