using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations.Draft;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/Draft/FreeText</c> with
/// <c>{ draftSessionId, scope, kind, date, target, text, baseVersion }</c> (05 §6; <c>baseVersion</c> is required as on
/// the live body — the version the editor was opened on, 0 = none; R139): 200 <c>{ changeId, staged }</c> (no live
/// write, no event) · 400 · 403 · 404 · 409 <c>DRAFT_INACTIVE</c> · 409 <c>{ server }</c> when the editor was opened on
/// an older version than the live one (the live save's conflict shape; nothing staged). Order: switch 404 → caller 401
/// → body / anchor 400 → session 404 / 409 → the cell in the draft's calendar and week 400 → the live write gate
/// (404 / 403 / 400) → <c>CanWriteFreeText</c> 403 → length 400 → the version 409.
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
        if (body.DraftSessionId is not > 0 || body.Text is null || body.BaseVersion is not int baseVersion || baseVersion < 0)
            return BadRequestError("INVALID_REQUEST", "draftSessionId, text and a non-negative baseVersion are required.");
        if (!TryParseAnchor(body.Scope, body.Kind, body.Date, body.Target, out var anchor, out var invalid))
            return invalid;

        return StageResultOf(
            await Staging.StageFreeTextAsync(body.DraftSessionId.Value, anchor, body.Text, userId, baseVersion), userId);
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
