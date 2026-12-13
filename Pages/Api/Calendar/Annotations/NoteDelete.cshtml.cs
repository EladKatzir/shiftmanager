using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/NoteDelete</c> with <c>{ noteId }</c> (05 §6): soft delete → 200
/// <c>{ deletedAs: "author" | "moderator", note }</c>. The author deletes as author, a moderator of the note's cell as
/// moderator (<see cref="CalendarAnnotationPermissions.CanDeleteNote"/>; the deletion records which — R107); everyone
/// else 403. Row-id invariant as in <see cref="NoteEditModel"/>: an unknown or foreign note is 404. Unlike edit and
/// restore, the anchor validator is not re-run (R111): the row's scope, the resolver's 404 and the read-only 403 apply.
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
        // R111: a delete does NOT re-run the anchor validator, so a note whose cell no longer validates (date out of
        // the window, subject moved, shift type gone) can still be cleaned up. The row's scope is still resolved (not
        // viewable → 404, as for an unknown id) and a read-only level (Team projection, inactive tab) still refuses.
        var resolved = await ResolveForReadAsync(note.Anchor.Calendar.ScopeKey, userId);
        if (resolved is not { } read || !read.Permissions.CanRead(note.Anchor))
            return NotFound();
        // SEC-1: before the read-only 403 — a note on a person the Team page does not list is the answer for an unknown id.
        if (await Services.TeamRoster.HidesAsync(read.Context, note.Anchor))
            return NotFound();
        if (read.Context.ReadOnlyReason is not null)
            return Forbidden();
        var (allowed, asModerator) = read.Permissions.CanDeleteNote(note);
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
