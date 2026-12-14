using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using ShiftManager.Data;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services.Notifications;

namespace ShiftManager.Services.Annotations;

/// <inheritdoc cref="IAnnotationNotifyService"/>
/// <remarks>
/// <para><b>One resolution, used twice.</b> <see cref="PreviewAsync"/> and <see cref="SendAsync"/> run the same
/// <see cref="ResolveAsync"/>: the sender's write gate (resolver 404 → read-only 403 → validator), <c>CanNotify</c>
/// (= may create a note on the cell), the stored source, the candidates of the cell and the recipient filter. A send
/// never trusts the token for anything but "this is what the sender saw": the token is an HMAC over the sender, the
/// cell, the source row and its version, the recipient ids and an expiry; a send whose fresh resolution differs is
/// <see cref="NotifyStatus.Stale"/> and sends nothing.</para>
/// <para><b>One notification per recipient per event.</b> The event is (source row, source version, sender); it is
/// written into the notification itself (<c>RelatedEntityId</c> = the row id, <c>RelatedEntityType</c> =
/// <c>CellNote:v{version}:s{sender}</c> or <c>FreeText:…</c>), so a retry, a double submit or a second preview of the
/// same unchanged text finds the stored notification and skips that recipient. Sends of one sender run one at a time
/// (a per-sender lock in this process), so two overlapping submits cannot both pass the check.</para>
/// <para><b>No text.</b> Neither the stored notification nor the mail nor the audit row is ever given the annotation
/// text: the service does not read it (it reads ids, versions and whether a Free Text is empty).</para>
/// </remarks>
public sealed class AnnotationNotifyService : IAnnotationNotifyService
{
    /// <summary>The notification's <c>RelatedEntityType</c> prefix for a Cell Note source.</summary>
    public const string NoteSource = "CellNote";

    /// <summary>The notification's <c>RelatedEntityType</c> prefix for a Free Text source.</summary>
    public const string FreeTextSource = "FreeText";

    /// <summary>The audit action of a send.</summary>
    public const string AuditAction = "CalendarAnnotationNotifySent";

    /// <summary>How long a preview can be confirmed.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    private const string TokenVersion = "n1";
    private const string TokenPurpose = "annotation-notify|";
    private const int TokenFields = 12;
    private const int MaxTokenLength = 4096;
    private const int MaxTitleLength = 500;     // UserNotification.Title
    private const int MaxMessageLength = 1000;  // UserNotification.Message

    /// <summary>One send at a time per sender (see the remarks). One small entry per user who ever sent.</summary>
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> SenderLocks = new();

    private readonly AppDbContext _db;
    private readonly ICalendarAnnotationAuthorizer _authorizer;
    private readonly ICellLabelService _labels;
    private readonly INotificationService _notifications;
    private readonly INotificationPreferenceService _preferences;
    private readonly IMailService _mail;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly IAuditLogService _audit;
    private readonly AnnotationNotifyRateLimiter _limiter;
    private readonly TimeProvider _time;
    private readonly ILogger<AnnotationNotifyService> _logger;
    private readonly byte[] _key;
    private readonly string _baseUrl;
    private readonly string _defaultCulture;

    public AnnotationNotifyService(AppDbContext db, ICalendarAnnotationAuthorizer authorizer,
        ICellLabelService labels, INotificationService notifications,
        INotificationPreferenceService preferences, IMailService mail, IStringLocalizer<SharedResources> localizer,
        IConfiguration configuration, IAuditLogService audit, AnnotationNotifyRateLimiter limiter, TimeProvider time,
        IOptions<RequestLocalizationOptions> localization, ILogger<AnnotationNotifyService> logger)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(localization);
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
        _labels = labels ?? throw new ArgumentNullException(nameof(labels));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _mail = mail ?? throw new ArgumentNullException(nameof(mail));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _limiter = limiter ?? throw new ArgumentNullException(nameof(limiter));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // The same server secret the busy-override token is signed with (BusyService); the purpose prefix keeps the two
        // token families apart. The public ApiAuthenticationMiddleware.HmacSecret fallback is reachable in Development only:
        // outside Development the host refuses to start without ApiKeyHmacSecret (Program.cs, "Configure HMAC secret"), and
        // each site must set its own — a token signed with another site's secret is refused here (FX-FINAL, review M-3;
        // docs/notes-excel/release/RUNBOOK.md). Same fallback as BusyService and ShiftAssignmentService, on purpose.
        _key = Encoding.UTF8.GetBytes(configuration["ApiKeyHmacSecret"] ?? Middleware.ApiAuthenticationMiddleware.HmacSecret);
        // The mail service builds its own links from the same setting (MailService.InjectOptOutFooter).
        _baseUrl = (configuration["BaseUrl"] ?? configuration["App:BaseUrl"] ?? string.Empty).TrimEnd('/');
        _defaultCulture = localization.Value.DefaultRequestCulture.UICulture.Name;
    }

    /// <summary>The local link of a notification of this kind (ids only: <c>/Calendar/NoteLink?note=…</c> or
    /// <c>?freeText=…</c>, a page that authorizes its reader again), or null for anything else.</summary>
    public static string? DeepLinkFor(string? relatedEntityType, int? relatedEntityId)
    {
        if (relatedEntityId is not int id || id <= 0 || string.IsNullOrEmpty(relatedEntityType))
            return null;
        var colon = relatedEntityType.IndexOf(':', StringComparison.Ordinal);
        var kind = colon < 0 ? relatedEntityType : relatedEntityType[..colon];
        return kind switch
        {
            NoteSource => string.Create(CultureInfo.InvariantCulture, $"/Calendar/NoteLink?note={id}"),
            FreeTextSource => string.Create(CultureInfo.InvariantCulture, $"/Calendar/NoteLink?freeText={id}"),
            _ => null
        };
    }

    /// <inheritdoc/>
    public async Task<NotifyPreview> PreviewAsync(CellAnchor anchor, int? noteId, int userId)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        var resolved = await ResolveAsync(anchor, noteId, userId);
        if (resolved.Status != NotifyStatus.Ok)
            return NotifyPreview.Refused(resolved.Status, resolved.Rejection);

        // Names go to a dialog: one plain line each, without bidi / format characters (Plain).
        var recipients = resolved.Recipients.Select(p => new NotifyPerson(p.Id, Plain(p.Name))).ToList();
        var cannotSee = resolved.CannotSee.Select(p => new NotifyPerson(p.Id, Plain(p.Name))).ToList();
        if (recipients.Count == 0)
            return new NotifyPreview(NotifyStatus.Ok, recipients, cannotSee, null, null);

        var expires = DateTimeOffset.FromUnixTimeSeconds((_time.GetUtcNow() + TokenLifetime).ToUnixTimeSeconds());
        var token = WriteToken(new TokenData(userId, anchor, noteId, resolved.Source!,
            resolved.Recipients.Select(p => p.Id).ToList(), expires));
        return new NotifyPreview(NotifyStatus.Ok, recipients, cannotSee, token, expires.UtcDateTime);
    }

    /// <inheritdoc/>
    public async Task<NotifySendResult> SendAsync(string? previewToken, int userId)
    {
        if (!TryReadToken(previewToken, out var token) || token.UserId != userId)
            return NotifySendResult.Refused(NotifyStatus.InvalidToken);
        if (_time.GetUtcNow() >= token.ExpiresAt)
            return NotifySendResult.Refused(NotifyStatus.Stale);

        // Everything again, as of now: the sender's rights, the source, who is on the cell, who can read it.
        var resolved = await ResolveAsync(token.Anchor, token.NoteId, userId);
        if (resolved.Status != NotifyStatus.Ok)
            return NotifySendResult.Refused(resolved.Status, resolved.Rejection);
        var source = resolved.Source!;
        var recipientIds = resolved.Recipients.Select(p => p.Id).ToList();
        if (source != token.Source || recipientIds.Count == 0 || !recipientIds.SequenceEqual(token.RecipientIds))
            return NotifySendResult.Refused(NotifyStatus.Stale);

        // One send of a sender at a time in this process (a double click, two tabs).
        var gate = SenderLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            // The dedupe check, the hourly count, the inserts and the audit row share ONE transaction. On SQLite a
            // transaction takes the database's write lock when it begins (BEGIN IMMEDIATE), so a second worker process
            // sending the same event waits here and then reads the rows this one wrote. Without a unique index this
            // still rests on that lock: see the release notes (one worker process).
            await using var transaction = _db.Database.CurrentTransaction is null
                ? await _db.Database.BeginTransactionAsync()
                : null;

            var eventKey = EventKey(source, userId);
            // SECURITY-AUDITED: SAFE — existence only, of this very event's notifications of the explicit recipients
            // just resolved (a notification is stored under its recipient's desk, not the sender's).
            var already = await _db.UserNotifications.IgnoreQueryFilters().AsNoTracking()
                .Where(n => n.Type == NotificationType.CalendarNoteNotify && n.RelatedEntityId == source.Id
                            && n.RelatedEntityType == eventKey && recipientIds.Contains(n.UserId))
                .Select(n => n.UserId).Distinct().ToListAsync();
            var fresh = resolved.Recipients.Where(p => !already.Contains(p.Id)).ToList();
            if (fresh.Count == 0)
                return new NotifySendResult(NotifyStatus.Ok, 0, already.Count);

            // Only a send that reaches somebody counts against the hourly limit (a retry notifies nobody new). The count
            // that holds across restarts and processes is the audit trail's; the in-memory limiter is the backstop for a
            // send whose audit row could not be written.
            if (await AuditedSendsOfTheLastHourAsync(userId) >= AnnotationNotifyRateLimiter.MaxSendsPerHour
                || !_limiter.TryAcquire(userId))
                return NotifySendResult.Refused(NotifyStatus.RateLimited);

            // SECURITY-AUDITED: SAFE — the display name of the sender (the authenticated caller) by explicit id; the
            // sender's home desk may differ from the request's active desk.
            var senderName = await _db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(u => u.Id == userId).Select(u => u.DisplayName).FirstOrDefaultAsync() ?? string.Empty;

            var notified = new List<int>();
            var mails = new List<PendingMail>();
            try
            {
                foreach (var recipient in fresh)
                {
                    var served = false;
                    try
                    {
                        var (stored, mail) = await DeliverAsync(recipient, token.Anchor, resolved.Context!, source, eventKey, senderName);
                        served = stored;
                        if (stored)
                        {
                            notified.Add(recipient.Id);
                            if (mail is not null)
                                mails.Add(mail);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // One recipient's failure does not lose the others; a retry serves whoever is still missing.
                        _logger.LogError(ex, "Annotation notify: notifying user {UserId} failed", recipient.Id);
                    }
                    if (!served)
                    {
                        // Also when the notification service swallowed a failed insert and answered false: the failed
                        // row is still tracked, and the next save (the next recipient, the audit row) would fail on it.
                        foreach (var entry in _db.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
                            entry.State = EntityState.Detached;
                    }
                }
            }
            finally
            {
                // Whatever happened in the loop: the audit row names the people actually served, and what was served
                // is committed. Only then is the mail handed over: the mail queue is in memory, so a mail queued before
                // a commit that fails would go out without its notification and without its audit row.
                await _audit.LogUserActionAsync(userId, AuditAction,
                    source.Kind == NoteSource ? "CalendarCellNote" : "CalendarFreeText", source.Id,
                    string.Create(CultureInfo.InvariantCulture,
                        $"{AuditAction}: scope={token.Anchor.Calendar.ScopeKey} anchor={(int)token.Anchor.Kind} date={token.Anchor.Date:yyyy-MM-dd} target={token.Anchor.TargetId} version={source.Version} recipients={string.Join(',', notified)}"));
                if (transaction is not null)
                    await transaction.CommitAsync();
                foreach (var mail in mails)
                {
                    try
                    {
                        await _mail.SendMailAsync(mail.To, mail.Subject, mail.Html, recipientUserId: mail.UserId);
                    }
                    catch (Exception ex)
                    {
                        // A failing mail never undoes the in-app notification.
                        _logger.LogWarning(ex, "Annotation notify: mail to user {UserId} failed", mail.UserId);
                    }
                }
            }
            // Failed is a count, never names: who was not reached this time (a retry serves them).
            return new NotifySendResult(NotifyStatus.Ok, notified.Count, already.Count, fresh.Count - notified.Count);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The sender's audited sends of the last sliding hour, whatever desk was active when each was sent.</summary>
    private async Task<int> AuditedSendsOfTheLastHourAsync(int userId)
    {
        var since = _time.GetUtcNow().UtcDateTime - AnnotationNotifyRateLimiter.Window;
        // SECURITY-AUDITED: SAFE — a COUNT of the caller's own audit rows of this one action. An audit row is stored
        // under the desk that was active when it was written, so the request's desk filter would let a sender who
        // switches desks start a new hour. Nothing of a row is read.
        return await _db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(a => a.UserId == userId && a.Action == AuditAction && a.Timestamp > since);
    }

    // ---- the one resolution -------------------------------------------------------------------------------------------

    private sealed record Source(string Kind, int Id, int Version);

    private sealed record Person(int Id, string Name, string Email, string? Language, int CompanyId);

    private sealed record Resolution(NotifyStatus Status, AnchorRejection Rejection, CalendarContext? Context,
        Source? Source, IReadOnlyList<Person> Recipients, IReadOnlyList<Person> CannotSee)
    {
        public static Resolution Refused(NotifyStatus status, AnchorRejection rejection = AnchorRejection.None) =>
            new(status, rejection, null, null, Array.Empty<Person>(), Array.Empty<Person>());
    }

    private async Task<Resolution> ResolveAsync(CellAnchor anchor, int? noteId, int userId)
    {
        // From the request alone: a date header belongs to nobody in particular.
        if (anchor.Kind == AnnotationAnchorKind.DateHeader)
            return Resolution.Refused(NotifyStatus.NotOffered);

        // The sender: resolver (404) → read-only level (403) → validator (404 / 403 / 400), then CanNotify (403).
        var access = await _authorizer.AuthorizeWriteAsync(anchor, userId);
        switch (access.Status)
        {
            case AnnotationAccessStatus.Ok:
                break;
            case AnnotationAccessStatus.NotFound:
                return Resolution.Refused(NotifyStatus.NotFound);
            case AnnotationAccessStatus.Forbidden:
                return Resolution.Refused(NotifyStatus.Forbidden);
            default:
                return Resolution.Refused(NotifyStatus.Invalid, access.Rejection);
        }
        if (!access.Permissions.CanNotify(anchor))
            return Resolution.Refused(NotifyStatus.Forbidden);

        // What the notification points at: a STORED note or stored Free Text (a staged Draft change is neither).
        var source = await SourceAsync(anchor, noteId);
        if (source is null)
            return Resolution.Refused(noteId.HasValue ? NotifyStatus.NotFound : NotifyStatus.NothingToNotify);

        // The people of the cell, minus the sender (nobody is notified of their own action).
        var candidates = (await CandidateIdsAsync(anchor))
            .Where(id => id > 0 && id != userId).Distinct().OrderBy(id => id).ToList();
        if (candidates.Count == 0)
            return new Resolution(NotifyStatus.Ok, AnchorRejection.None, access.Context, source,
                Array.Empty<Person>(), Array.Empty<Person>());

        // Each candidate in their OWN context: active, can open the calendar, can read the cell, and — for a recipient
        // who sees the calendar as a Team projection — the cell's person is one the Team page lists (SEC-1).
        var readers = (await _authorizer.FilterRecipientsAsync(anchor, candidates)).ToHashSet();

        // SECURITY-AUDITED: SAFE — the people ON the cell the sender may write to (its subject, or the people assigned
        // to its shift / duty that day, whom the sender's own calendar names), by explicit id; they belong to other
        // desks than the request's. Name, address, language and home desk only.
        var people = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => candidates.Contains(u.Id))
            .Select(u => new Person(u.Id, u.DisplayName, u.Email, u.PreferredLanguage, u.CompanyId))
            .ToListAsync();
        var ordered = people.OrderBy(p => p.Id).ToList();
        return new Resolution(NotifyStatus.Ok, AnchorRejection.None, access.Context, source,
            ordered.Where(p => readers.Contains(p.Id)).ToList(),
            ordered.Where(p => !readers.Contains(p.Id)).ToList());
    }

    /// <summary>The stored row a notification is about: the given note when it is a LIVE note of exactly this cell;
    /// without a note id whichever of the cell's non-empty Free Text and its live notes was changed last (the Free Text
    /// on a tie), so a new note or a new text is a new event; null when the cell has neither.
    /// The annotation tables carry no tenant query filter (not IBelongsToCompany). The text is never selected.</summary>
    private async Task<Source?> SourceAsync(CellAnchor anchor, int? noteId)
    {
        var scopeKey = anchor.Calendar.ScopeKey;
        var kind = anchor.Kind;
        var date = anchor.Date;
        var target = anchor.TargetId;

        var notes = _db.CalendarCellNotes.AsNoTracking()
            .Where(n => n.ScopeKey == scopeKey && n.AnchorKind == kind && n.Date == date && n.TargetId == target
                        && n.DeletedAt == null);
        if (noteId is int id)
        {
            var note = await notes.Where(n => n.Id == id).Select(n => new { n.Id, n.Version }).FirstOrDefaultAsync();
            return note is null ? null : new Source(NoteSource, note.Id, note.Version);
        }

        var freeText = await _db.CalendarFreeTexts.AsNoTracking()
            .Where(f => f.ScopeKey == scopeKey && f.AnchorKind == kind && f.Date == date && f.TargetId == target
                        && f.Text != "")
            .Select(f => new { f.Id, f.Version, f.UpdatedAt }).FirstOrDefaultAsync();
        var newest = await notes.OrderByDescending(n => n.UpdatedAt).ThenByDescending(n => n.Id)
            .Select(n => new { n.Id, n.Version, n.UpdatedAt }).FirstOrDefaultAsync();

        if (freeText is not null && (newest is null || freeText.UpdatedAt >= newest.UpdatedAt))
            return new Source(FreeTextSource, freeText.Id, freeText.Version);
        return newest is null ? null : new Source(NoteSource, newest.Id, newest.Version);
    }

    /// <summary>The people of the cell. The anchor has passed the validator, so its target is a row of this calendar.</summary>
    private async Task<List<int>> CandidateIdsAsync(CellAnchor anchor)
    {
        var date = anchor.Date;
        var target = anchor.TargetId;
        switch (anchor.Kind)
        {
            case AnnotationAnchorKind.PersonDay:
                return new List<int> { target };

            case AnnotationAnchorKind.ShiftSlot:
            {
                if (anchor.Calendar.MoleculeId is not int moleculeId)
                    return new List<int>();
                // SECURITY-AUDITED: SAFE — explicit scope: the calendar's molecule and job type, through the Shifts
                // page's OWN read (ShiftCalendarQueries.AssignmentsForCalendar, as ShiftCalendarService.GetAssignmentsAsync
                // calls it), narrowed to one shift type on one date. "The people on the cell" are the people this
                // calendar shows on it: the validator also accepts the row of an area-scoped type, whose assignments
                // (of the whole area) the page does not read - such a cell has no candidates. Assignments of a
                // molecule's calendar span its desks, so the request's desk filter must not hide them. Ids only.
                var rows = await ShiftCalendarQueries.AssignmentsForCalendar(
                        _db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking(), moleculeId, anchor.Calendar.JobTypeId)
                    .Where(sa => sa.ShiftInstance.ShiftTypeId == target && sa.ShiftInstance.WorkDate == date)
                    .Select(sa => new { sa.UserId, sa.TraineeUserId })
                    .ToListAsync();
                return rows.SelectMany(r => new[] { r.UserId, r.TraineeUserId })
                    .Where(id => id.HasValue).Select(id => id!.Value).ToList();
            }

            case AnnotationAnchorKind.DutySlot:
            {
                if (anchor.Calendar.AreaId is not int areaId)
                    return new List<int>();
                var type = (OnDutyType)target;
                // SECURITY-AUDITED: SAFE — OnDuty is global by design (no desk column); narrowed to one duty on one date
                // and to holders whose home desk lies in the calendar's area, as the On-Call page lists them
                // (OnCall.cshtml.cs, BuildDutyTypeBasedCalendarAsync). Ids only. Company and Molecule have no filter.
                return await _db.OnDuties.IgnoreQueryFilters().AsNoTracking()
                    .Where(o => o.Date == date && o.Type == type && o.CanceledAt == null
                                && o.User != null
                                && _db.Companies.Any(c => c.Id == o.User.CompanyId && c.Molecule != null && c.Molecule.AreaId == areaId))
                    .Select(o => o.UserId)
                    .ToListAsync();
            }

            default:
                return new List<int>();
        }
    }

    // ---- delivery: one recipient, in the recipient's language -------------------------------------------------------

    /// <summary>A mail decided and written for one recipient, to hand over after the commit.</summary>
    private sealed record PendingMail(int UserId, string To, string Subject, string Html);

    private async Task<(bool Stored, PendingMail? Mail)> DeliverAsync(Person recipient, CellAnchor anchor, CalendarContext senderContext, Source source,
        string eventKey, string senderName)
    {
        // The recipient's learned language, else the app's default — never the sender's request culture.
        using var defaultCulture = new CultureScope(_defaultCulture);
        using var culture = new CultureScope(recipient.Language);

        // The labels of the cell (calendar, tab, date, row), in the recipient's language. They name the calendar and the
        // row of a cell this recipient can read; a person's-day row is the recipient's own row (the only candidate of a
        // PersonDay is its subject). No text of the annotation is involved.
        var labels = await _labels.GetLabelsAsync(anchor, senderContext);
        var calendar = anchor.Calendar.TabId is null || string.IsNullOrWhiteSpace(labels.Level)
            ? labels.Calendar
            : labels.Calendar + " / " + labels.Level;
        var title = Plain(_localizer["CalendarNotify_Title"].Value, MaxTitleLength);
        var message = Plain(string.Format(CultureInfo.CurrentCulture, _localizer["CalendarNotify_Message"].Value,
            Plain(senderName), Plain(calendar), Plain(labels.Date), Plain(labels.Row)), MaxMessageLength);

        // In-app: stored under the recipient's own desk (NotificationService looks the recipient up across desks).
        if (!await _notifications.CreateNotificationAsync(recipient.Id, NotificationType.CalendarNoteNotify, title, message,
                source.Id, eventKey))
            return (false, null);

        // Mail: per the recipient's existing preferences (engagement mode, category mute). R140: a colleague's "look at
        // this note" is not personally actionable, so a recipient in Quiet mode gets no mail for it. The mail is written
        // here (in the recipient's language) and handed over by the caller after the commit. A mail that cannot be
        // decided or written never undoes the in-app notification.
        try
        {
            if (!string.IsNullOrWhiteSpace(recipient.Email)
                && await _preferences.ShouldSendEmailAsync(recipient.Id, recipient.CompanyId, NotificationCategory.CalendarEntry,
                    personallyActionable: false, securityCritical: false))
            {
                var html = BuildMail(recipient.Name, title, message, DeepLinkFor(eventKey, source.Id));
                return (true, new PendingMail(recipient.Id, recipient.Email, title, html));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Annotation notify: mail to user {UserId} could not be prepared", recipient.Id);
        }
        return (true, null);
    }

    /// <summary>The mail body: every value HTML-encoded, direction from the recipient's language, the link absolute
    /// (ids only) when the app knows its own address. The one-click preferences footer is added by the mail service.</summary>
    private string BuildMail(string recipientName, string title, string message, string? link)
    {
        static string E(string value) => WebUtility.HtmlEncode(value);

        var dir = _localizer["Dir"].Value == "rtl" ? "rtl" : "ltr";
        var hello = string.Format(CultureInfo.CurrentCulture, E(_localizer["Email_Hello"].Value),
            "<strong>" + E(Plain(recipientName)) + "</strong>");
        var open = _baseUrl.Length > 0 && link is not null
            ? $"<p><a href='{E(_baseUrl + link)}' style='display:inline-block;background:#4f46e5;color:#fff;padding:10px 16px;border-radius:6px;text-decoration:none;'>{E(_localizer["CalendarNotify_EmailOpen"].Value)}</a></p>"
            : string.Empty;
        return $@"<!DOCTYPE html>
<html dir='{dir}'>
<head><meta charset='utf-8'></head>
<body style='font-family:Arial,sans-serif;line-height:1.6;color:#333;'>
  <div style='max-width:600px;margin:0 auto;padding:20px;'>
    <div style='background:#4f46e5;color:#fff;padding:15px;text-align:center;border-radius:6px 6px 0 0;'>
      <h2 style='margin:0;'>{E(title)}</h2>
    </div>
    <div style='padding:20px;background:#f9f9f9;border-radius:0 0 6px 6px;'>
      <p>{hello},</p>
      <p>{E(message)}</p>
      {open}
      <p style='color:#666;font-size:13px;'>{E(_localizer["CalendarNotify_NoText"].Value)}</p>
      <p style='color:#666;font-size:13px;'>{E(_localizer["Email_AutomatedMessage"].Value)}</p>
    </div>
  </div>
</body>
</html>";
    }

    /// <summary>One line of plain text: every control character (line breaks first of all - a mail subject is a header)
    /// becomes a space, runs of spaces collapse, format characters (Unicode category Cf: the bidi overrides, isolates and
    /// marks, zero-width characters) are dropped so a name cannot reorder the sentence around it, and the result is cut to
    /// <paramref name="maxLength"/>.</summary>
    internal static string Plain(string? value, int maxLength = int.MaxValue)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        var builder = new StringBuilder(value.Length);
        var space = false;
        foreach (var ch in value)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '\u2028' or '\u2029')
            {
                space = builder.Length > 0;
                continue;
            }
            if (char.GetUnicodeCategory(ch) == UnicodeCategory.Format)
                continue;
            if (space)
                builder.Append(' ');
            space = false;
            builder.Append(ch);
        }
        var text = builder.ToString();
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static string EventKey(Source source, int senderId) =>
        string.Create(CultureInfo.InvariantCulture, $"{source.Kind}:v{source.Version}:s{senderId}");

    // ---- the preview token --------------------------------------------------------------------------------------------

    private sealed record TokenData(int UserId, CellAnchor Anchor, int? NoteId, Source Source,
        IReadOnlyList<int> RecipientIds, DateTimeOffset ExpiresAt);

    private string WriteToken(TokenData data)
    {
        var payload = string.Join('|',
            TokenVersion,
            data.UserId.ToString(CultureInfo.InvariantCulture),
            data.Anchor.Calendar.ScopeKey,
            ((int)data.Anchor.Kind).ToString(CultureInfo.InvariantCulture),
            data.Anchor.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            data.Anchor.TargetId.ToString(CultureInfo.InvariantCulture),
            (data.NoteId ?? 0).ToString(CultureInfo.InvariantCulture),
            data.Source.Kind,
            data.Source.Id.ToString(CultureInfo.InvariantCulture),
            data.Source.Version.ToString(CultureInfo.InvariantCulture),
            string.Join(',', data.RecipientIds.Select(id => id.ToString(CultureInfo.InvariantCulture))),
            data.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        return ToBase64Url(Encoding.UTF8.GetBytes(payload)) + "." + ToBase64Url(Sign(payload));
    }

    private byte[] Sign(string payload)
    {
        using var hmac = new HMACSHA256(_key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(TokenPurpose + payload));
    }

    private bool TryReadToken(string? token, out TokenData data)
    {
        data = null!;
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
            return false;
        var parts = token.Split('.');
        if (parts.Length != 2 || !TryFromBase64Url(parts[0], out var payloadBytes) || !TryFromBase64Url(parts[1], out var signature))
            return false;

        string payload;
        try
        {
            payload = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(payloadBytes);
        }
        catch (ArgumentException)
        {
            return false;
        }
        // The signature first: nothing of an unsigned payload is interpreted.
        if (!CryptographicOperations.FixedTimeEquals(Sign(payload), signature))
            return false;

        var f = payload.Split('|');
        if (f.Length != TokenFields || f[0] != TokenVersion)
            return false;
        if (!TryInt(f[1], out var userId) || userId <= 0
            || !CalendarRef.TryParse(f[2], out var calendar)
            || !TryInt(f[3], out var kindValue) || !Enum.IsDefined(typeof(AnnotationAnchorKind), kindValue)
            || !CalendarAnchorValidator.IsAnchorKindOf(calendar.Kind, (AnnotationAnchorKind)kindValue)
            || !DateOnly.TryParseExact(f[4], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || !TryInt(f[5], out var target)
            || !TryInt(f[6], out var noteId)
            || f[7] is not (NoteSource or FreeTextSource)
            || !TryInt(f[8], out var sourceId) || !TryInt(f[9], out var sourceVersion)
            || !long.TryParse(f[11], NumberStyles.None, CultureInfo.InvariantCulture, out var expires))
            return false;

        var recipients = new List<int>();
        foreach (var part in f[10].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryInt(part, out var id))
                return false;
            recipients.Add(id);
        }

        DateTimeOffset expiresAt;
        try
        {
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(expires);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        data = new TokenData(userId, new CellAnchor(calendar, (AnnotationAnchorKind)kindValue, date, target),
            noteId > 0 ? noteId : null, new Source(f[7], sourceId, sourceVersion), recipients, expiresAt);
        return true;
    }

    private static bool TryInt(string value, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryFromBase64Url(string value, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (value.Length == 0 || value.Length % 4 == 1)
            return false;
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        var buffer = new byte[padded.Length];
        if (!Convert.TryFromBase64String(padded, buffer, out var written))
            return false;
        bytes = buffer[..written];
        return true;
    }
}
