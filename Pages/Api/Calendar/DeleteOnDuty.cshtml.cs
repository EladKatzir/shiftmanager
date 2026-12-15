using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Security.Claims;
using System.Text.Json;

namespace ShiftManager.Pages.Api.Calendar;

/// <summary>
/// ✅ PHASE 20: API endpoint to delete on-duty assignments from calendar views
/// </summary>
// 2026-04-15: widened from [Authorize(Policy = "Grant:ManageOnDuty")] to plain [Authorize]
// so EditOnCallCalendar-grant holders can reach the handler. The in-handler per-target rule
// IOnDutyService.CanManageDutyForUserAsync (P0-07: scoped to the duty's person) is the auth gate.
[Authorize]
[IgnoreAntiforgeryToken]
public class DeleteOnDutyModel : PageModel
{
    private readonly IOnDutyService _onDutyService;
    private readonly INotificationService _notificationService;
    private readonly IAuditLogService _auditLogService;
    private readonly ILogger<DeleteOnDutyModel> _logger;
    private readonly IStringLocalizer<SharedResources> _localizer;

    public DeleteOnDutyModel(
        IOnDutyService onDutyService,
        INotificationService notificationService,
        IAuditLogService auditLogService,
        ILogger<DeleteOnDutyModel> logger,
        IStringLocalizer<SharedResources> localizer)
    {
        _onDutyService = onDutyService;
        _notificationService = notificationService;
        _auditLogService = auditLogService;
        _logger = logger;
        _localizer = localizer;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        try
        {
            // Log request start
            _logger.LogInformation("DeleteOnDuty: Request received from {UserAgent}, Auth={IsAuth}",
                Request.Headers["User-Agent"].ToString(),
                User.Identity?.IsAuthenticated ?? false);

            // Parse JSON body
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync();
            var data = JsonSerializer.Deserialize<DeleteOnDutyRequest>(body, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            // Validate input
            if (data == null || data.Id <= 0)
            {
                return new JsonResult(new { success = false, message = "Invalid on-duty ID" })
                {
                    StatusCode = 400
                };
            }

            // Get current user
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var currentUserId))
            {
                _logger.LogWarning("DeleteOnDuty: User not authenticated - IsAuth={IsAuth}, NameId={NameId}",
                    User.Identity?.IsAuthenticated ?? false,
                    userIdClaim ?? "null");
                return new JsonResult(new { success = false, message = "User not authenticated" })
                {
                    StatusCode = 401
                };
            }

            // Get the on-duty before deleting (row-id invariant: load the row → 404, THEN authorize → 403)
            var onDuty = await _onDutyService.GetOnDutyByIdAsync(data.Id);
            if (onDuty == null)
            {
                return new JsonResult(new { success = false, message = "On-duty assignment not found" })
                {
                    StatusCode = 404
                };
            }

            // P0-07 (DEF-ODX): the actor must be allowed to manage THIS duty's person, not merely hold an on-call
            // grant somewhere (BV-13e: a Project-1 admin deleted a Project-2 user's duty).
            if (!await _onDutyService.CanManageDutyForUserAsync(currentUserId, onDuty.UserId))
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to delete on-duty {OnDutyId} of user {TargetUserId} outside their scope",
                    currentUserId, data.Id, onDuty.UserId);
                return new JsonResult(new { success = false, message = "You do not have permission to delete on-duty assignments" })
                {
                    StatusCode = 403
                };
            }

            // Delete the on-duty assignment
            var result = await _onDutyService.CancelOnDutyAsync(data.Id);

            if (!result.Success)
            {
                return new JsonResult(new { success = false, message = result.Message })
                {
                    StatusCode = 400
                };
            }

            // Notify user and audit log
            await _notificationService.CreateOnDutyCanceledNotificationAsync(
                userId: onDuty.UserId,
                onDutyType: onDuty.Type,
                onDutyDate: onDuty.Date,
                onDutyId: data.Id);

            await _auditLogService.LogAsync(new AuditEntry(
                "OnDutyDeletedQuick",
                "OnDuty",
                data.Id,
                $"Deleted on-duty {onDuty.Type} for {AuditText.Person(onDuty.UserId, onDuty.User?.DisplayName)} on {onDuty.Date:yyyy-MM-dd} via calendar quick-delete",
                JsonSerializer.Serialize(new
                {
                    OnDutyId = data.Id,
                    OnDutyType = onDuty.Type,
                    UserId = onDuty.UserId,
                    OnDutyDate = onDuty.Date,
                    Source = "CalendarQuickDelete"
                }),
                SubjectUserId: onDuty.UserId));

            _logger.LogInformation("On-duty deleted via quick-delete: OnDutyId={OnDutyId}, UserId={UserId}",
                data.Id, currentUserId);

            return new JsonResult(new
            {
                success = true,
                message = "On-duty assignment deleted successfully"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting on-duty via quick-delete");
            return new JsonResult(
                ShiftManager.Models.ApiErrorResponse.Create(
                    "ERROR_CALENDAR_DELETE_ONDUTY_FAILED",
                    _localizer["Error_CalendarApi_DeleteOnDutyFailed"].Value)
                .WithCorrelationId(HttpContext.TraceIdentifier))
            {
                StatusCode = 500
            };
        }
    }

    private class DeleteOnDutyRequest
    {
        public int Id { get; set; }
    }
}
