using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations.Draft;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/Draft/NoteEdit</c> with <c>{ draftSessionId, noteId, text, baseVersion }</c>
/// (05 §6; <c>baseVersion</c> is required as on the live edit — the note version the editor was opened on; R139): stages
/// an edit of a live note → 200 <c>{ changeId, staged }</c> · 400 · 403 · 404 · 409 <c>DRAFT_INACTIVE</c> · 409
/// <c>{ server }</c> when the editor was opened on an older version (the live edit's conflict shape; nothing staged).
/// Row-id invariant: the note is loaded first and its anchor derived from the stored row; the live write gate
/// (404 / 403 / 400) and the author rule (403) run on it before the draft's calendar and week are compared (so a note
/// the caller cannot see is 404, never 400), and the version is compared last (never 409 for such a note).
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(TextBodyBytes)]
public class DraftNoteEditModel : DraftAnnotationEndpointModel
{
    public DraftNoteEditModel(AnnotationEndpointServices services, IDraftAnnotationStaging staging)
        : base(services, staging) { }

    /// <summary>POST only.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var (body, bodyError) = await ReadBodyAsync<StageRequest>();
        if (body is null)
            return bodyError!;
        if (body.DraftSessionId is not > 0 || body.NoteId is not int noteId || body.Text is null
            || body.BaseVersion is not int baseVersion || baseVersion < 0)
            return BadRequestError("INVALID_REQUEST", "draftSessionId, noteId, text and a non-negative baseVersion are required.");

        return StageResultOf(
            await Staging.StageNoteEditAsync(body.DraftSessionId.Value, noteId, body.Text, userId, baseVersion), userId);
    }

    private sealed class StageRequest
    {
        public int? DraftSessionId { get; set; }
        public int? NoteId { get; set; }
        public string? Text { get; set; }
        public int? BaseVersion { get; set; }
    }
}
