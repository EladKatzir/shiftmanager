using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations.Draft;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/Draft/CommitPreview?draftSessionId</c> (05 §6, §8 step 1): the clashes the commit
/// would ask about now → 200 <c>{ clashes:[{ changeId, op, anchor, live:{ text, version, updatedByName, updatedAt,
/// deleted } | null, draft:{ text }, keepLiveOnly }] }</c> · 400 · 404 (unknown or another user's session) · 409
/// <c>DRAFT_INACTIVE</c>. A preview is advisory: the commit re-checks inside its transaction and answers 409
/// <c>ANNOTATION_CLASHES</c> if a new clash appeared meanwhile.
/// <para>FX-6 (TM-01 review M-4): like <c>Draft/Changes</c> it answers for the OWNER's whole session, with no roster gate. Safe today
/// because no staging entry point writes an Overview-scope row (all four call <c>IsInDraft</c>, and <c>DraftCalendarOf</c> never yields
/// Overview); it needs the gate of <c>CellFragment</c> / <c>Cell</c> the day Overview drafts are allowed.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class DraftCommitPreviewModel : DraftAnnotationEndpointModel
{
    public DraftCommitPreviewModel(AnnotationEndpointServices services, IDraftAnnotationStaging staging)
        : base(services, staging) { }

    public async Task<IActionResult> OnGetAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;
        if (DraftSessionIdFromQuery() is not int draftSessionId)
            return BadRequestError("INVALID_REQUEST", "draftSessionId is required.");
        if (await CheckSessionAsync(draftSessionId, userId) is { } refused)
            return refused;

        var clashes = await Staging.PreviewClashesAsync(draftSessionId);
        return Json(new { clashes = clashes.Select(DraftAnnotationWire.Clash) });
    }
}
