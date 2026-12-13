namespace ShiftManager.Services.Annotations;

/// <summary>
/// LEG-04 (D38, AC 19): the optional, explicit "Notify relevant people" of a cell's annotation. Nothing is ever sent
/// by a save: the sender asks for a preview, sees exactly who would be notified, and confirms with the preview's token.
/// <para><b>Who is offered</b> (the candidates, by anchor kind): a person's day → that person; a shift slot → the people
/// assigned to that shift type on that date; a duty slot → the people on that duty on that date in the calendar's area;
/// a date header → not offered. The sender is never a candidate (nobody is notified of their own action).</para>
/// <para><b>Who is notified</b>: only a candidate who can READ the cell with their own permissions in their own
/// context (<see cref="ICalendarAnnotationAuthorizer.FilterRecipientsAsync"/>, which applies the SEC-1 Team-projection
/// roster gate per recipient). Everybody else gets nothing at all — never a redacted notification — and is listed to
/// the sender as "cannot see this cell".</para>
/// <para><b>What is sent</b>: the calendar, the date, the cell's row, the sender's name and a link that re-authorizes
/// the reader — never the annotation text. Rendered per recipient in the recipient's language.</para>
/// <para><b>Staged (Draft Mode) changes are never notified</b>: the source of a notification is a STORED note or a
/// stored, non-empty Free Text; a staged change is neither until it is committed.</para>
/// </summary>
public interface IAnnotationNotifyService
{
    /// <summary>Who would be notified about <paramref name="anchor"/> (about the note <paramref name="noteId"/> when
    /// given, else about the cell's Free Text or, without one, its newest note), and the token that confirms exactly
    /// this list. Sends nothing.</summary>
    Task<NotifyPreview> PreviewAsync(CellAnchor anchor, int? noteId, int userId);

    /// <summary>Sends what the preview behind <paramref name="previewToken"/> showed: the token is verified, everything
    /// is resolved again, and nothing is sent unless the result matches the token (same source version, same
    /// recipients). One notification per recipient per event: a repeated send of the same event notifies nobody twice.</summary>
    Task<NotifySendResult> SendAsync(string? previewToken, int userId);
}

/// <summary>How a preview or a send ended, as the API maps it.</summary>
public enum NotifyStatus
{
    /// <summary>The preview is valid / the send went through (possibly to nobody new).</summary>
    Ok = 0,

    /// <summary>404: the calendar is not viewable, or there is no such note on this cell.</summary>
    NotFound = 1,

    /// <summary>403: the sender may not notify here (not allowed to create a note on the cell; a read-only level).</summary>
    Forbidden = 2,

    /// <summary>400: the anchor is not valid for the calendar.</summary>
    Invalid = 3,

    /// <summary>400: a date header has nobody in particular; notifying is not offered there.</summary>
    NotOffered = 4,

    /// <summary>400: the cell has no stored note and no stored Free Text to point at.</summary>
    NothingToNotify = 5,

    /// <summary>400: the token is missing, malformed, tampered with or another user's.</summary>
    InvalidToken = 6,

    /// <summary>409: the token expired, or the recipients or the source changed since the preview — preview again.</summary>
    Stale = 7,

    /// <summary>429: more than <see cref="AnnotationNotifyRateLimiter.MaxSendsPerHour"/> sends in an hour.</summary>
    RateLimited = 8
}

/// <summary>A person in a preview: an id and a display name (the people of the cell the sender is looking at).</summary>
public sealed record NotifyPerson(int Id, string Name);

/// <summary>The answer to <see cref="IAnnotationNotifyService.PreviewAsync"/>. <paramref name="Token"/> is null when
/// nobody would be notified.</summary>
public sealed record NotifyPreview(
    NotifyStatus Status,
    IReadOnlyList<NotifyPerson> Recipients,
    IReadOnlyList<NotifyPerson> CannotSee,
    string? Token,
    DateTime? ExpiresAt,
    AnchorRejection Rejection = AnchorRejection.None)
{
    public static NotifyPreview Refused(NotifyStatus status, AnchorRejection rejection = AnchorRejection.None) =>
        new(status, Array.Empty<NotifyPerson>(), Array.Empty<NotifyPerson>(), null, null, rejection);
}

/// <summary>The answer to <see cref="IAnnotationNotifyService.SendAsync"/>: how many people were notified now and how
/// many had already been notified of this very event (a retry or a double submit).</summary>
public sealed record NotifySendResult(NotifyStatus Status, int Sent, int AlreadyNotified, int Failed = 0,
    AnchorRejection Rejection = AnchorRejection.None)
{
    public static NotifySendResult Refused(NotifyStatus status, AnchorRejection rejection = AnchorRejection.None) =>
        new(status, 0, 0, 0, rejection);
}
