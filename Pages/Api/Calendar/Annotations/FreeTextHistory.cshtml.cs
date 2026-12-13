using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/FreeTextHistory?scope&amp;kind&amp;date&amp;target</c> (05 §6, PDR-15): every revision of
/// the viewed level's Free Text, newest first — every reader of the cell sees them all. Order: switch 404 → caller 401 →
/// anchor 400 → resolver 404 (M-6) → <c>CanRead</c>.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class FreeTextHistoryModel : AnnotationEndpointModel
{
    public FreeTextHistoryModel(AnnotationEndpointServices services) : base(services) { }

    public async Task<IActionResult> OnGetAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        if (!TryParseAnchor(Query("scope"), Query("kind"), Query("date"), QueryInt("target"), out var anchor, out var invalid))
            return invalid;

        var resolved = await ResolveForReadAsync(anchor.Calendar.ScopeKey, userId);
        if (resolved is not { } read || !read.Permissions.CanRead(anchor))
            return NotFound();

        // SEC-1: a person the Team page does not list has no history, as an unknown id has none.
        var revisions = await Services.TeamRoster.HidesAsync(read.Context, anchor)
            ? Array.Empty<FreeTextRevisionView>()
            : await Services.Annotations.GetFreeTextHistoryAsync(anchor);
        return Json(revisions.Select(r => new
        {
            version = r.Version,
            text = r.Text,
            changeKind = r.ChangeKind,
            editorName = r.EditorName,
            editedAt = r.EditedAt,
            restoredFromVersion = r.RestoredFromVersion
        }));
    }
}
