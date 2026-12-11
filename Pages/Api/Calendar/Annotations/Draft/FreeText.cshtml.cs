using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations.Draft;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/Draft/FreeText</c> with <c>{ draftSessionId, scope, kind, date, target, text }</c>
/// (05 §6; a <c>baseVersion</c> as on the live body is accepted and ignored — staging records the live version itself
/// at first staging): 200 <c>{ changeId, staged }</c> (no live write, no event) · 400 · 403 · 404 · 409
/// <c>DRAFT_INACTIVE</c>. Order: switch 404 → caller 401 → body / anchor 400 → session 404 / 409 → the cell in the
/// draft's calendar and week 400 → the live write gate (404 / 403 / 400) → <c>CanWriteFreeText</c> 403 → length 400.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(TextBodyBytes)]
public class DraftFreeTextModel : DraftAnnotationEndpointModel
{
    public DraftFreeTextModel(AnnotationEndpointServices services, IDraftAnnotationStaging staging)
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

        return StageResultOf(await Staging.StageFreeTextAsync(body.DraftSessionId.Value, anchor, body.Text, userId));
    }

    private sealed class StageRequest
    {
        public int? DraftSessionId { get; set; }
        public string? Scope { get; set; }
        public string? Kind { get; set; }
        public string? Date { get; set; }
        public int? Target { get; set; }
        public string? Text { get; set; }
        public int? BaseVersion { get; set; }
    }
}
