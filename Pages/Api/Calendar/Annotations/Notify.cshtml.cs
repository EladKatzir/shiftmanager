using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/Notify</c> with <c>{ token }</c> (LEG-04, D38): sends exactly what
/// <c>GET NotifyPreview</c> showed. The token names the cell, the source and its version, the recipients and the
/// sender; the server resolves everything again and sends only when it still matches. 200
/// <c>{ sent, alreadyNotified }</c> (a repeated send notifies nobody twice); 400 a bad token; 409
/// <c>ANNOTATION_NOTIFY_STALE</c> (preview again); 429 the hourly limit; 403 / 404 as the preview.
/// <para>Order: switch 404 → caller 401 → body 400 → the service (token → re-resolution → limit → send → audit).</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(SmallBodyBytes)]
public class NotifyModel : NotifyEndpointModel
{
    public NotifyModel(AnnotationEndpointServices services, IAnnotationNotifyService notify) : base(services, notify) { }

    /// <summary>POST only.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var (body, bodyError) = await ReadBodyAsync<NotifyRequest>();
        if (body is null)
            return bodyError!;

        var result = await Notify.SendAsync(body.Token, userId);
        if (MapRefusal(result.Status, result.Rejection) is { } refused)
            return refused;

        // failed: how many of the confirmed people were not reached this time (a count only; a retry serves them).
        return Json(new { sent = result.Sent, alreadyNotified = result.AlreadyNotified, failed = result.Failed });
    }

    private sealed class NotifyRequest
    {
        public string? Token { get; set; }
    }
}
