using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations.Draft;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/Draft/NoteDelete</c> with <c>{ draftSessionId, noteId }</c> (05 §6): stages the
/// deletion of a live note → 200 <c>{ changeId, staged }</c> · 400 · 403 · 404 · 409 <c>DRAFT_INACTIVE</c>. As the live
/// delete (R111) the anchor validator is not re-run: row scope → resolver 404 → read-only 403 → author ∨ moderator 403.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(SmallBodyBytes)]
public class DraftNoteDeleteModel : DraftAnnotationEndpointModel
{
    public DraftNoteDeleteModel(AnnotationEndpointServices services, IDraftAnnotationStaging staging)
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
        if (body.DraftSessionId is not > 0 || body.NoteId is not int noteId)
            return BadRequestError("INVALID_REQUEST", "draftSessionId and noteId are required.");

        return StageResultOf(await Staging.StageNoteDeleteAsync(body.DraftSessionId.Value, noteId, userId), userId);
    }

    private sealed class StageRequest
    {
        public int? DraftSessionId { get; set; }
        public int? NoteId { get; set; }
    }
}
