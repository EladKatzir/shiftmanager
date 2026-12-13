using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>The wire error names of the two LEG-04 endpoints. Each is also the resource key of its message.</summary>
public static class AnnotationNotifyErrorKeys
{
    /// <summary>400: a date header has nobody in particular to notify.</summary>
    public const string NotOffered = "ANNOTATION_NOTIFY_NOT_OFFERED";

    /// <summary>400: the cell has no stored note and no stored Free Text.</summary>
    public const string Nothing = "ANNOTATION_NOTIFY_NOTHING";

    /// <summary>400: the preview token is missing, malformed, tampered with or another user's.</summary>
    public const string InvalidToken = "ANNOTATION_NOTIFY_INVALID_TOKEN";

    /// <summary>409: the preview is out of date (recipients or text changed, or it expired): preview again.</summary>
    public const string Stale = "ANNOTATION_NOTIFY_STALE";

    /// <summary>429: too many sends in the last hour.</summary>
    public const string RateLimited = "ANNOTATION_NOTIFY_RATE_LIMITED";
}

/// <summary>
/// LEG-04: what <c>GET NotifyPreview</c> and <c>POST Notify</c> share — the one mapping of a refusal of
/// <see cref="IAnnotationNotifyService"/> to a status: not viewable 404 (never a hint), not allowed 403, a malformed
/// anchor 400, not offered / nothing stored / a bad token 400, an out-of-date preview 409, the rate limit 429.
/// </summary>
public abstract class NotifyEndpointModel : AnnotationEndpointModel
{
    protected NotifyEndpointModel(AnnotationEndpointServices services, IAnnotationNotifyService notify) : base(services)
    {
        Notify = notify ?? throw new ArgumentNullException(nameof(notify));
    }

    protected IAnnotationNotifyService Notify { get; }

    /// <summary>Null when <paramref name="status"/> is <see cref="NotifyStatus.Ok"/>.</summary>
    protected IActionResult? MapRefusal(NotifyStatus status, AnchorRejection rejection) => status switch
    {
        NotifyStatus.Ok => null,
        NotifyStatus.NotFound => NotFound(),
        NotifyStatus.Forbidden => Forbidden(),
        NotifyStatus.Invalid => AnnotationError(rejection == AnchorRejection.DateOutOfRange
            ? AnnotationErrorKeys.DateOutOfRange
            : AnnotationErrorKeys.InvalidAnchor),
        NotifyStatus.NotOffered => AnnotationError(AnnotationNotifyErrorKeys.NotOffered),
        NotifyStatus.NothingToNotify => AnnotationError(AnnotationNotifyErrorKeys.Nothing),
        NotifyStatus.InvalidToken => AnnotationError(AnnotationNotifyErrorKeys.InvalidToken),
        NotifyStatus.Stale => Error(AnnotationNotifyErrorKeys.Stale, StatusCodes.Status409Conflict),
        NotifyStatus.RateLimited => Error(AnnotationNotifyErrorKeys.RateLimited, StatusCodes.Status429TooManyRequests),
        _ => throw new InvalidOperationException($"Unknown notify status {status}.")
    };

    private JsonResult Error(string key, int status) =>
        Json(new { error = key, message = Services.Localizer[key].Value }, status);
}
