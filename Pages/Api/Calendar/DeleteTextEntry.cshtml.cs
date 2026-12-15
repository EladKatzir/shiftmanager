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
public class DeleteTextEntryModel : PageModel
{
    private readonly ICalendarTextEntryService _textEntryService;
    private readonly IAuditLogService _auditLogService;
    private readonly IGrantService _grantService;
    private readonly ICalendarNotificationService _notificationService;
    private readonly AppDbContext _db;
    private readonly ILogger<DeleteTextEntryModel> _logger;
    private readonly IStringLocalizer<SharedResources> _localizer;

    public DeleteTextEntryModel(
        ICalendarTextEntryService textEntryService,
        IAuditLogService auditLogService,
        IGrantService grantService,
        ICalendarNotificationService notificationService,
        AppDbContext db,
        ILogger<DeleteTextEntryModel> logger,
        IStringLocalizer<SharedResources> localizer)
    {
        _textEntryService = textEntryService;
        _auditLogService = auditLogService;
        _grantService = grantService;
        _notificationService = notificationService;
        _db = db;
        _logger = logger;
        _localizer = localizer;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        try
        {
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync();
            var data = JsonSerializer.Deserialize<DeleteTextEntryRequest>(body, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (data == null || data.Id <= 0)
            {
                return new JsonResult(new { success = false, message = _localizer["DeleteTextEntry_InvalidRequest"].Value })
                    { StatusCode = 400 };
            }

            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var currentUserId))
            {
                return new JsonResult(new { success = false, message = _localizer["DeleteTextEntry_UserNotAuthenticated"].Value })
                    { StatusCode = 401 };
            }

            // SECURITY: caller must have note-writing permission (WriteOverviewNotes OR any calendar-edit grant)
            if (!await _grantService.HasCalendarNotePermissionAsync(currentUserId))
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to delete text entry {EntryId} without note permission",
                    currentUserId, data.Id);
                return new JsonResult(new { success = false, message = _localizer["DeleteTextEntry_NoPermissionDelete"].Value })
                    { StatusCode = 403 };
            }

            // Load entry before deletion for audit context
            var entry = await _textEntryService.GetByIdAsync(data.Id);
            if (entry == null)
            {
                return new JsonResult(new { success = false, message = _localizer["DeleteTextEntry_NotFound"].Value })
                    { StatusCode = 404 };
            }

            // SECURITY: OverviewNote entries must be deleted via the Overview page handler
            // which enforces the WriteOverviewNotes grant — not via this endpoint
            if (entry.EntryType == Models.CalendarTextEntryType.OverviewNote)
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to delete OverviewNote {EntryId} via DeleteTextEntry endpoint",
                    currentUserId, data.Id);
                return new JsonResult(new { success = false, message = _localizer["DeleteTextEntry_CannotDeleteOverviewNotes"].Value })
                    { StatusCode = 403 };
            }

            // SECURITY (spec 2026-10-08, D2): the product says "only on your own row, or as a manager within
            // your scope" (DeleteTextEntry_OwnRowOrManagerOnly). So: the row's owner, the note's author, or an
            // assign-tier user for the row user's company. The broad note-WRITE reach check is NOT enough here.
            var callerOwnsRow = entry.UserId == currentUserId;
            var callerIsAuthor = entry.CreatedByUserId == currentUserId;
            if (!callerOwnsRow && !callerIsAuthor)
            {
                // Intentionally no IsActive filter: an in-scope assigner may remove a note left on a deactivated user's row.
                var rowCompanyId = await _db.Users
                    .IgnoreQueryFilters()
                    .Where(u => u.Id == entry.UserId)
                    .Select(u => (int?)u.CompanyId)
                    .FirstOrDefaultAsync();

                if (rowCompanyId is null
                    || !await _grantService.HasCalendarAssignPermissionForCompanyAsync(currentUserId, rowCompanyId.Value))
                {
                    _logger.LogWarning("SECURITY: User {UserId} cannot delete entry {EntryId} on row {TargetUserId} (not owner/author/assigner)",
                        currentUserId, data.Id, entry.UserId);
                    return new JsonResult(new { success = false, message = _localizer["DeleteTextEntry_OwnRowOrManagerOnly"].Value })
                        { StatusCode = 403 };
                }
            }

            var deleted = await _textEntryService.DeleteAsync(data.Id);
            if (!deleted)
            {
                return new JsonResult(new { success = false, message = _localizer["DeleteTextEntry_NotFound"].Value })
                    { StatusCode = 404 };
            }

            await _auditLogService.LogAsync(new AuditEntry(
                "TextEntryDeleted",
                "CalendarTextEntry",
                data.Id,
                $"Deleted text entry '{entry.Text}' for {await AuditNameLookup.PersonAsync(_db, entry.UserId, _logger)} on {entry.Date:yyyy-MM-dd}",
                SubjectUserId: entry.UserId));

            try
            {
                var moleculeId = await _db.Companies
                    .IgnoreQueryFilters()
                    .Where(c => c.Id == entry.CompanyId)
                    .Select(c => c.MoleculeId)
                    .FirstOrDefaultAsync();

                if (moleculeId.HasValue)
                {
                    await _notificationService.NotifyTextEntryChangedAsync(
                        CalendarGroups.Shifts(moleculeId.Value, null),
                        new CalendarTextEntryChangedEvent(entry.Id, entry.UserId, entry.Date, null, "deleted"));
                }
                else
                {
                    _logger.LogWarning("TextEntry {EntryId} has CompanyId={CompanyId} with no Molecule — SignalR notification skipped",
                        entry.Id, entry.CompanyId);
                }
            }
            catch (Exception signalREx)
            {
                _logger.LogWarning(signalREx, "SignalR notification failed for text entry deletion {EntryId}", entry.Id);
            }

            return new JsonResult(new { success = true, message = _localizer["DeleteTextEntry_Success"].Value });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting text entry");
            return new JsonResult(new { success = false, message = _localizer["DeleteTextEntry_Error"].Value })
                { StatusCode = 500 };
        }
    }

    private class DeleteTextEntryRequest
    {
        public int Id { get; set; }
    }
}
