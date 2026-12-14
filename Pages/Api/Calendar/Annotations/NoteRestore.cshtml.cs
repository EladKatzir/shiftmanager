using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/NoteRestore</c> with <c>{ noteId, version, baseVersion }</c> (05 §6, §7): restores a
/// revision as a new one and, for a deleted note, undeletes it → 200 <c>{ note }</c>. <c>baseVersion</c> is the note
/// version the history panel was showing (FX-FINAL, final server review M-2): a stale panel → 409 <c>{ server }</c>, as a
/// stale <c>NoteEdit</c>, and nothing is written. Who may (<see cref="CalendarAnnotationPermissions.CanRestoreNote"/>):
/// the author for a live note or their own deletion; only a moderator undoes a moderator deletion (R107) — and then only
/// with the current version (R110, the service's rule → 400). Row-id invariant as in <see cref="NoteEditModel"/>.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(SmallBodyBytes)]
public class NoteRestoreModel : AnnotationEndpointModel
{
    public NoteRestoreModel(AnnotationEndpointServices services) : base(services) { }

    /// <summary>POST only.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var (body, bodyError) = await ReadBodyAsync<NoteRestoreRequest>();
        if (body is null)
            return bodyError!;
        if (body.NoteId is not int noteId || body.Version is not int version || version <= 0
            || body.BaseVersion is not int baseVersion || baseVersion < 0)
            return BadRequestError("INVALID_REQUEST", "noteId, a positive version and a non-negative baseVersion are required.");

        var note = await LoadNoteAsync(noteId);
        if (note is null)
            return NotFound();
        var access = await Services.Authorizer.AuthorizeWriteAsync(note.Anchor, userId);
        // SEC-1: before the read-only 403 — a note on a person the Team page does not list is the answer for an unknown id.
        if (await Services.TeamRoster.HidesAsync(access.Context, note.Anchor))
            return NotFound();
        if (MapGate(access) is { } refused)
            return refused;
        if (!access.Permissions.CanRestoreNote(note))
            return Forbidden();

        var result = await Services.Annotations.RestoreNoteAsync(noteId, version, userId, baseVersion);
        return await NoteResultAsync(note.Anchor, result, userId, "CalendarCellNoteRestored", "restored",
            auditExtra: string.Create(CultureInfo.InvariantCulture, $"restoredFrom={version}"));
    }

    private sealed class NoteRestoreRequest
    {
        public int? NoteId { get; set; }
        public int? Version { get; set; }
        public int? BaseVersion { get; set; }
    }
}
