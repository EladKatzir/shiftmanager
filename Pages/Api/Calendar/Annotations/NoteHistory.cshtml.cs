using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/NoteHistory?noteId</c> (05 §6, PDR-15): a note's revisions, newest first. Every
/// reader of the note's cell sees them; the text of a DELETED note — in every revision — only its author and the
/// moderators (<see cref="CalendarAnnotationPermissions.CanSeeDeletedNoteText"/>); others get <c>text: null</c>.
/// <para>Row-id invariant: the note is loaded first, its scope derived from the row, then resolved (not viewable → 404,
/// the same as an unknown id) — the read path's only context source (M-6).</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class NoteHistoryModel : AnnotationEndpointModel
{
    public NoteHistoryModel(AnnotationEndpointServices services) : base(services) { }

    public async Task<IActionResult> OnGetAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        if (QueryInt("noteId") is not int noteId || noteId <= 0)
            return BadRequestError("INVALID_REQUEST", "noteId must be a positive integer.");

        var note = await LoadNoteAsync(noteId);
        if (note is null)
            return NotFound();
        var resolved = await ResolveForReadAsync(note.Anchor.Calendar.ScopeKey, userId);
        if (resolved is not { } read || !read.Permissions.CanRead(note.Anchor))
            return NotFound();
        // SEC-1: a note on a person the Team page does not list is no note to this viewer: the answer for an unknown id.
        if (await Services.TeamRoster.HidesAsync(read.Context, note.Anchor))
            return NotFound();

        var revisions = await Services.Annotations.GetNoteHistoryAsync(noteId,
            includeDeletedText: read.Permissions.CanSeeDeletedNoteText(note));
        if (revisions is null)
            return NotFound();
        return Json(revisions.Select(r => new
        {
            version = r.Version,
            text = r.Text,
            changeKind = r.ChangeKind,
            editorName = r.EditorName,
            editedAt = r.EditedAt
        }));
    }
}
