using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/NoteEdit</c> with <c>{ noteId, text, baseVersion }</c> (05 §6): 200 <c>{ note }</c>
/// · 200 <c>{ noChange, note }</c> · 409 <c>{ server }</c> · 403 · 404.
/// <para>Row-id invariant: the note is loaded FIRST and its anchor derived from the stored row (never from the request);
/// then the write gate resolves that anchor (not viewable → 404 — a foreign note is never 403, so its existence does
/// not leak), refuses a read-only level (403) and validates the cell; then the author rule
/// (<see cref="CalendarAnnotationPermissions.CanEditNote"/>, 403).</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(TextBodyBytes)]
public class NoteEditModel : AnnotationEndpointModel
{
    public NoteEditModel(AnnotationEndpointServices services) : base(services) { }

    /// <summary>POST only.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var (body, bodyError) = await ReadBodyAsync<NoteEditRequest>();
        if (body is null)
            return bodyError!;
        if (body.NoteId is not int noteId || body.Text is null || body.BaseVersion is not int baseVersion || baseVersion < 0)
            return BadRequestError("INVALID_REQUEST", "noteId, text and a non-negative baseVersion are required.");

        var note = await LoadNoteAsync(noteId);
        if (note is null)
            return NotFound();
        var access = await Services.Authorizer.AuthorizeWriteAsync(note.Anchor, userId);
        // SEC-1: before the read-only 403 — a note on a person the Team page does not list is the answer for an unknown id.
        if (await Services.TeamRoster.HidesAsync(access.Context, note.Anchor))
            return NotFound();
        if (MapGate(access) is { } refused)
            return refused;
        if (!access.Permissions.CanEditNote(note))
            return Forbidden();

        var result = await Services.Annotations.EditNoteAsync(noteId, body.Text, baseVersion, userId);
        return await NoteResultAsync(note.Anchor, result, userId, "CalendarCellNoteEdited", "edited");
    }

    private sealed class NoteEditRequest
    {
        public int? NoteId { get; set; }
        public string? Text { get; set; }
        public int? BaseVersion { get; set; }
    }
}
