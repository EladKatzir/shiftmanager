using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations.Draft;

/// <summary>
/// FND-07: the base of <c>/Api/Calendar/Annotations/Draft/*</c> (05 §6). Same order as every annotation endpoint
/// (switch 404 → caller 401 → request 400 → …) plus the draft rule: the session must be the caller's — an unknown or
/// another user's session is 404 (no oracle), the caller's own session that is no longer active is 409
/// <c>DRAFT_INACTIVE</c> (precedent <c>OnCall.cshtml.cs</c> OwnsActiveDraftAsync). Staging writes nothing live and
/// publishes nothing.
/// </summary>
public abstract class DraftAnnotationEndpointModel : AnnotationEndpointModel
{
    protected DraftAnnotationEndpointModel(AnnotationEndpointServices services, IDraftAnnotationStaging staging)
        : base(services)
    {
        Staging = staging ?? throw new ArgumentNullException(nameof(staging));
    }

    protected IDraftAnnotationStaging Staging { get; }

    /// <summary>The session gate: null = the caller's own active session.</summary>
    protected async Task<IActionResult?> CheckSessionAsync(int draftSessionId, int userId) =>
        await Staging.CheckSessionAsync(draftSessionId, userId) switch
        {
            DraftSessionAccess.Active => null,
            DraftSessionAccess.Inactive => DraftInactive(),
            _ => NotFound()
        };

    /// <summary>409 <c>DRAFT_INACTIVE</c> with the existing localized draft message.</summary>
    protected JsonResult DraftInactive() =>
        Json(new { error = DraftAnnotationWire.DraftInactiveError, message = Services.Localizer["Calendar_Error_DraftInactive"].Value },
            StatusCodes.Status409Conflict);

    /// <summary>A required positive <c>draftSessionId</c> query value; null = 400.</summary>
    protected int? DraftSessionIdFromQuery()
    {
        var id = QueryInt("draftSessionId");
        return id is > 0 ? id : null;
    }

    /// <summary>200 <c>{ changeId, staged: true }</c> · 404 · 409 <c>DRAFT_INACTIVE</c> · 403 · 400 data rule · 409
    /// <c>{ server }</c> for a stale editor, in the live write's conflict shape (R139).</summary>
    protected IActionResult StageResultOf(StageResult result, int userId) => result switch
    {
        StageResult.FreeTextConflict conflict =>
            Json(new { server = FreeTextJson(conflict.Server) }, StatusCodes.Status409Conflict),
        StageResult.NoteConflict conflict =>
            Json(new { server = NoteJson(conflict.Server, userId) }, StatusCodes.Status409Conflict),
        StageResult.Staged staged => Json(new { changeId = staged.ChangeId, staged = true }),
        StageResult.NotFound => NotFound(),
        StageResult.Inactive => DraftInactive(),
        StageResult.Forbidden => Forbidden(),
        StageResult.Invalid invalid => AnnotationError(invalid.ErrorKey),
        _ => throw new InvalidOperationException($"Unknown stage result {result.GetType().Name}.")
    };
}
