using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations.Draft;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/Draft/Note</c> with <c>{ draftSessionId, scope, kind, date, target, text }</c>
/// (05 §6): stages a new Cell Note → 200 <c>{ changeId, staged }</c> · 400 · 403 · 404 · 409 <c>DRAFT_INACTIVE</c>.
/// Same order as <see cref="DraftFreeTextModel"/>, with the live rule <c>CanCreateNote</c> (V ∧ N).
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(TextBodyBytes)]
public class DraftNoteModel : DraftAnnotationEndpointModel
{
    public DraftNoteModel(AnnotationEndpointServices services, IDraftAnnotationStaging staging)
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
        if (body.DraftSessionId is not > 0 || body.Text is null)
            return BadRequestError("INVALID_REQUEST", "draftSessionId and text are required.");
        if (!TryParseAnchor(body.Scope, body.Kind, body.Date, body.Target, out var anchor, out var invalid))
            return invalid;

        return StageResultOf(await Staging.StageNoteAddAsync(body.DraftSessionId.Value, anchor, body.Text, userId), userId);
    }

    private sealed class StageRequest
    {
        public int? DraftSessionId { get; set; }
        public string? Scope { get; set; }
        public string? Kind { get; set; }
        public string? Date { get; set; }
        public int? Target { get; set; }
        public string? Text { get; set; }
    }
}
