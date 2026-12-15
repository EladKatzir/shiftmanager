using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Security.Claims;
using System.Text.Json;

namespace ShiftManager.Pages.Api.Calendar;

[Authorize]
[IgnoreAntiforgeryToken]
public class QuickAddTextEntryModel : PageModel
{
    private readonly ICalendarTextEntryService _textEntryService;
    private readonly IAuditLogService _auditLogService;
    private readonly IGrantService _grantService;
    private readonly ICalendarNotificationService _notificationService;
    private readonly INotificationService _persistentNotifications;
    private readonly AppDbContext _db;
    private readonly ILogger<QuickAddTextEntryModel> _logger;
    private readonly IStringLocalizer<SharedResources> _localizer;
    // CH-01: FF_CALENDAR_ANNOTATIONS. While it is on, this legacy create endpoint writes nothing (05 section 6, MIG-04).
    private readonly ShiftManager.Services.Annotations.IAnnotationFeature? _annotationFeature;

    public QuickAddTextEntryModel(
        ICalendarTextEntryService textEntryService,
        IAuditLogService auditLogService,
        IGrantService grantService,
        ICalendarNotificationService notificationService,
        INotificationService persistentNotifications,
        AppDbContext db,
        ILogger<QuickAddTextEntryModel> logger,
        IStringLocalizer<SharedResources> localizer,
        ShiftManager.Services.Annotations.IAnnotationFeature? annotationFeature = null)
    {
        _annotationFeature = annotationFeature;
        _textEntryService = textEntryService;
        _auditLogService = auditLogService;
        _grantService = grantService;
        _notificationService = notificationService;
        _persistentNotifications = persistentNotifications;
        _db = db;
        _logger = logger;
        _localizer = localizer;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        // CH-01 / MIG-04: with the annotation switch on, person-day text is written as Free Text or a Cell Note; no new
        // type-B entry is created. A browser tab that still runs the old script gets 400 with a localized "reload" message
        // (the status the old client shows verbatim), before the body is read: nothing is validated, nothing is written.
        if (_annotationFeature is not null && await _annotationFeature.IsEnabledAsync())
        {
            return new JsonResult(new
            {
                success = false,
                error = "LEGACY_WRITE_DISABLED",
                message = _localizer["LegacyWrite_Disabled"].Value
            })
            { StatusCode = 400 };
        }

        try
        {
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync();
            var data = JsonSerializer.Deserialize<CreateTextEntryRequest>(body, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (data == null)
            {
                return new JsonResult(new { success = false, message = "Invalid request data" })
                    { StatusCode = 400 };
            }

            if (data.UserId <= 0)
            {
                return new JsonResult(new { success = false, message = "Invalid user" })
                    { StatusCode = 400 };
            }

            if (string.IsNullOrWhiteSpace(data.Text))
            {
                return new JsonResult(new { success = false, message = "Text is required" })
                    { StatusCode = 400 };
            }

            if (data.Text.Length > 200)
            {
                return new JsonResult(new { success = false, message = "Text must not exceed 200 characters" })
                    { StatusCode = 400 };
            }

            if (!DateOnly.TryParse(data.Date, out var entryDate))
            {
                return new JsonResult(new { success = false, message = "Invalid date format" })
                    { StatusCode = 400 };
            }

            if (entryDate > DateOnly.FromDateTime(DateTime.Today.AddYears(2)))
            {
                return new JsonResult(new { success = false, message = "Cannot create entries more than 2 years in the future" })
                    { StatusCode = 400 };
            }

            if (entryDate < DateOnly.FromDateTime(DateTime.Today))
            {
                return new JsonResult(new { success = false, message = "Cannot create entries in the past" })
                    { StatusCode = 400 };
            }

            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var currentUserId))
            {
                return new JsonResult(new { success = false, message = "User not authenticated" })
                    { StatusCode = 401 };
            }

            // SECURITY: caller must have note-writing permission (WriteOverviewNotes OR any calendar-edit grant)
            if (!await _grantService.HasCalendarNotePermissionAsync(currentUserId))
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to create text entry without note permission", currentUserId);
                return new JsonResult(new { success = false, message = "You do not have permission to create text entries" })
                    { StatusCode = 403 };
            }

            // SECURITY: verify the target user is within the caller's accessible scope. The check is scope-driven
            // and molecule-wide, NOT "own company": self is always allowed; otherwise the target's company must lie
            // inside the caller's resolved WriteOverviewNotes scope (every molecule member holds it at molecule
            // scope — Issue 3 — so a note-only user reaches any company in their molecule; a company-scoped grant
            // reaches only that company), or inside the companies an assign grant reaches (can extend further,
            // e.g. an AreaAdmin's area-wide reach). See GrantService.CanReachUserForNoteAsync.
            // Keeping this molecule-wide add rule is a deliberate decision (chores calendar revisions, D1 = A).
            if (!await _grantService.CanReachUserForNoteAsync(currentUserId, data.UserId))
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to write note on out-of-scope user {TargetUserId}",
                    currentUserId, data.UserId);
                return new JsonResult(new { success = false, message = "Target user is outside your accessible scope" })
                    { StatusCode = 403 };
            }

            var entry = await _textEntryService.AddAsync(data.UserId, entryDate, data.Text.Trim(), currentUserId);

            await _auditLogService.LogAsync(new AuditEntry(
                "TextEntryCreated",
                "CalendarTextEntry",
                entry.Id,
                $"Created text entry '{data.Text}' for {await AuditNameLookup.PersonAsync(_db, data.UserId, _logger)} on {entryDate:yyyy-MM-dd} via Quick Entry",
                SubjectUserId: data.UserId));

            // Persisted notification (in-app + gated email) to the affected user — they should know
            // an entry landed on their calendar. Skip self-entries. Informational (not actionable).
            if (data.UserId != currentUserId)
            {
                await _persistentNotifications.NotifyAsync(data.UserId,
                    ShiftManager.Models.Support.NotificationType.CalendarEntryAdded,
                    ShiftManager.Services.Notifications.NotificationCategory.CalendarEntry,
                    _localizer["Notif_CalendarEntryAddedTitle"].Value,
                    string.Format(_localizer["Notif_CalendarEntryAddedMessage"].Value, entryDate.ToString("yyyy-MM-dd"), data.Text.Trim()),
                    personallyActionable: false,
                    relatedEntityId: entry.Id,
                    relatedEntityType: "CalendarTextEntry");
            }

            try
            {
                var moleculeId = await _db.Companies
                    .IgnoreQueryFilters()
                    .Where(c => c.Id == entry.CompanyId)
                    .Select(c => c.MoleculeId)
                    .FirstOrDefaultAsync();

                if (moleculeId.HasValue)
                {
                    // No entry text on the wire: the molecule's hub group is wider than the set of people who may read
                    // this cell, and peers refresh without reading the payload (nothing reads the text) (P0-11, AC-09).
                    await _notificationService.NotifyTextEntryChangedAsync(
                        CalendarGroups.Shifts(moleculeId.Value, null),
                        new CalendarTextEntryChangedEvent(entry.Id, entry.UserId, entry.Date, null, "created"));
                }
                else
                {
                    _logger.LogWarning("TextEntry {EntryId} has CompanyId={CompanyId} with no Molecule — SignalR notification skipped",
                        entry.Id, entry.CompanyId);
                }
            }
            catch (Exception signalREx)
            {
                _logger.LogWarning(signalREx, "SignalR notification failed for text entry {EntryId}", entry.Id);
            }

            return new JsonResult(new
            {
                success = true,
                textEntryId = entry.Id,
                message = "Text entry created successfully"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating text entry via Quick Entry");
            return new JsonResult(
                ShiftManager.Models.ApiErrorResponse.Create(
                    "ERROR_CALENDAR_CREATE_TEXT_ENTRY_FAILED",
                    _localizer["Error_CalendarApi_CreateTextEntryFailed"].Value)
                .WithCorrelationId(HttpContext.TraceIdentifier))
                { StatusCode = 500 };
        }
    }

    private class CreateTextEntryRequest
    {
        public int UserId { get; set; }
        public string Date { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
    }
}
