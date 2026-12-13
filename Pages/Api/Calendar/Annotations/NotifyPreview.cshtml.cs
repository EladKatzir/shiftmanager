using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/NotifyPreview?scope&amp;kind&amp;date&amp;target[&amp;noteId]</c> (LEG-04, D38): who
/// "Notify relevant people" would notify about this cell — and nothing is sent. 200
/// <c>{ recipients:[{ id, name }], cannotSee:[{ id, name }], token, expiresAt, channels:["inApp","email"] }</c>;
/// <c>token</c> is null when nobody would be notified. <c>cannotSee</c> are the people of the cell who cannot read it
/// with their own permissions: they are told nothing.
/// <para>Order: switch 404 → caller 401 → anchor / noteId 400 → the service: not offered for a date header (400, from
/// the request alone) → the write gate (404 not viewable / 403 read-only / 400 anchor) → <c>CanNotify</c> (403) → the
/// source (404 for a note that is not a live note of this cell, 400 when nothing is stored).</para>
/// <para>The answer never carries annotation text, and <c>channels</c> is the same for everybody: a recipient's own mail
/// preferences are theirs and are not shown to the sender.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class NotifyPreviewModel : NotifyEndpointModel
{
    private static readonly string[] Channels = { "inApp", "email" };

    public NotifyPreviewModel(AnnotationEndpointServices services, IAnnotationNotifyService notify) : base(services, notify) { }

    /// <summary>GET only.</summary>
    public IActionResult OnPost() => NotFound();

    public async Task<IActionResult> OnGetAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        if (!TryParseAnchor(Query("scope"), Query("kind"), Query("date"), QueryInt("target"), out var anchor, out var invalid))
            return invalid;
        int? noteId = null;
        if (Request.Query.ContainsKey("noteId"))
        {
            if (QueryInt("noteId") is not int id || id <= 0)
                return BadRequestError("INVALID_REQUEST", "noteId must be a positive integer.");
            noteId = id;
        }

        var preview = await Notify.PreviewAsync(anchor, noteId, userId);
        if (MapRefusal(preview.Status, preview.Rejection) is { } refused)
            return refused;

        return Json(new
        {
            recipients = preview.Recipients.Select(p => new { id = p.Id, name = p.Name }),
            cannotSee = preview.CannotSee.Select(p => new { id = p.Id, name = p.Name }),
            token = preview.Token,
            expiresAt = preview.ExpiresAt,
            channels = Channels
        });
    }
}
