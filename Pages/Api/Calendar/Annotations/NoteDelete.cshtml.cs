using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/NoteDelete</c> with <c>{ noteId }</c> (05 §6): soft delete → 200
/// <c>{ deletedAs: "author" | "moderator", note }</c>. The author deletes as author, a moderator of the note's cell as
/// moderator (<see cref="CalendarAnnotationPermissions.CanDeleteNote"/>; the deletion records which — R107); everyone
/// else 403. Row-id invariant as in <see cref="NoteEditModel"/>: an unknown or foreign note is 404.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(SmallBodyBytes)]
public class NoteDeleteModel : AnnotationEndpointModel
{
    public NoteDeleteModel(AnnotationEndpointServices services) : base(services) { }

    /// <summary>POST only.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var (body, bodyError) = await ReadBodyAsync<NoteDeleteRequest>();
        if (body is null)
            return bodyError!;
        if (body.NoteId is not int noteId)
            return BadRequestError("INVALID_REQUEST", "noteId is required.");

        var note = await LoadNoteAsync(noteId);
        if (note is null)
            return NotFound();
        var access = await Services.Authorizer.AuthorizeWriteAsync(note.Anchor, userId);
        if (MapGate(access) is { } refused)
            return refused;
        var (allowed, asModerator) = access.Permissions.CanDeleteNote(note);
        if (!allowed)
            return Forbidden();

        var deletedAs = asModerator ? "moderator" : "author";
        var result = await Services.Annotations.DeleteNoteAsync(noteId, userId, asModerator);
        return await NoteResultAsync(note.Anchor, result, userId, "CalendarCellNoteDeleted", "deleted",
            auditExtra: "as=" + deletedAs, shape: json => new { deletedAs, note = json });
    }

    private sealed class NoteDeleteRequest
    {
        public int? NoteId { get; set; }
    }
}
