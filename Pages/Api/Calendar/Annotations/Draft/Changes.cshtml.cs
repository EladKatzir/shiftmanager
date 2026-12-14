using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations.Draft;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/Draft/Changes?draftSessionId</c> (05 §6): the session's staged changes for the
/// drafter's overlay → 200 <c>{ changes:[{ changeId, op, anchor, noteId, stagedNoteKey, text, baseVersion, updatedAt }] }</c>
/// · 400 · 404 (unknown or another user's session) · 409 <c>DRAFT_INACTIVE</c>.
/// <para>FX-6 (TM-01 review M-4): the list is the OWNER's whole session, with no roster gate (SEC-1 hides a person the Team page does not
/// list on the cell reads). That is safe today because no staging entry point writes an Overview-scope row (all four call
/// <c>IsInDraft</c>, and <c>DraftCalendarOf</c> never yields Overview), so a session holds only rows of its own Shifts / Chores / On-Call
/// calendar. The day Overview drafts are allowed this list needs the same gate as <c>CellFragment</c> / <c>Cell</c>.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class DraftChangesModel : DraftAnnotationEndpointModel
{
    public DraftChangesModel(AnnotationEndpointServices services, IDraftAnnotationStaging staging)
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

        var staged = await Staging.GetStagedAsync(draftSessionId);
        return Json(new { changes = staged.Select(DraftAnnotationWire.Staged) });
    }
}
