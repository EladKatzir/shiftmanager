using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using System.Security.Claims;

namespace ShiftManager.Pages.Admin.DutyRotation;

[Authorize(Policy = "Grant:ManageOnDuty")]
public class IndexModel : LocalizedPageModel
{
    private readonly IDutyRotationService _dutyRotationService;
    private readonly AppDbContext _db;
    private readonly ILogger<IndexModel> _logger;
    private readonly IFeatureFlagService _featureFlagService;
    private readonly IAuditLogService? _auditLog;

    public IndexModel(
        IStringLocalizer<SharedResources> localizer,
        IDutyRotationService dutyRotationService,
        AppDbContext db,
        ILogger<IndexModel> logger,
        IFeatureFlagService featureFlagService,
        IAuditLogService? auditLog = null) : base(localizer)
    {
        _dutyRotationService = dutyRotationService;
        _db = db;
        _logger = logger;
        _featureFlagService = featureFlagService;
        _auditLog = auditLog;
    }

    /// <summary>
    /// D27: the person a queue row is about, named from the viewed desk's own people (the tenant query filter applies: the posted id is
    /// not trusted, so someone from another desk is not named and is not the row's subject). Null when not found.
    /// </summary>
    private async Task<(int Id, string DisplayName)?> PersonOfThisDeskAsync(int userId)
    {
        var person = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Id, u.DisplayName })
            .FirstOrDefaultAsync();
        return person is null ? null : (person.Id, person.DisplayName);
    }

    /// <summary>
    /// The rotation of a queue change, read through the service BEFORE the change. A queue entry carries no desk of its own and the service
    /// finds entries by the rotation's id alone, so this read (which goes through the desk filter) is what proves the rotation is one this
    /// desk can see; a rotation of another desk gives null and the handler must stop without calling the service.
    /// </summary>
    private Task<ShiftManager.Models.DutyRotation?> VisibleRotationAsync(int rotationId)
        => _dutyRotationService.GetRotationAsync(rotationId);

    /// <summary>D27: one queue row (a person added to or removed from the already loaded <paramref name="rotation"/>).</summary>
    private async Task AuditQueueChangeAsync(string action, bool added, ShiftManager.Models.DutyRotation rotation, int personId)
    {
        var person = await PersonOfThisDeskAsync(personId);
        var personText = AuditText.Person(personId, person?.DisplayName);
        var rotationText = AuditText.Entity(rotation.Id, rotation.Name);
        await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
            action, "DutyRotation", rotation.Id,
            added ? $"Added {personText} to duty rotation {rotationText}" : $"Removed {personText} from duty rotation {rotationText}",
            SubjectUserId: person?.Id));
    }

    // View Models
    public record RotationVM(
        int Id,
        string Name,
        OnDutyType DutyType,
        RotationFrequency Frequency,
        bool IsActive,
        bool IncludeWeekends,
        int MaxConsecutiveDays,
        int QueueSize,
        DateOnly? LastAssignedDate,
        string? CreatorName);

    public record QueueEntryVM(int UserId, string DisplayName, int Position);
    public record UserOption(int Id, string DisplayName);

    // Data
    public List<RotationVM> Rotations { get; set; } = new();
    public Models.DutyRotation? SelectedRotation { get; set; }
    public List<QueueEntryVM> QueueEntries { get; set; } = new();
    public List<UserOption> AvailableUsers { get; set; } = new();
    public int? SelectedRotationId { get; set; }

    // Create form bindings
    [BindProperty] public string RotationName { get; set; } = string.Empty;
    [BindProperty] public OnDutyType SelectedDutyType { get; set; }
    [BindProperty] public RotationFrequency SelectedFrequency { get; set; }
    [BindProperty] public bool FormIncludeWeekends { get; set; }
    [BindProperty] public int FormMaxConsecutive { get; set; } = 1;

    // Update form bindings
    [BindProperty] public int EditRotationId { get; set; }
    [BindProperty] public string EditName { get; set; } = string.Empty;
    [BindProperty] public RotationFrequency EditFrequency { get; set; }
    [BindProperty] public bool EditIncludeWeekends { get; set; }
    [BindProperty] public int EditMaxConsecutive { get; set; } = 1;
    [BindProperty] public bool EditIsActive { get; set; }

    // Queue management bindings
    [BindProperty] public int QueueRotationId { get; set; }
    [BindProperty] public int QueueUserId { get; set; }
    [BindProperty] public string? ReorderUserIds { get; set; }

    public async Task<IActionResult> OnGetAsync(int? rotationId)
    {
        if (!await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.DutyRotationEnabled))
            return NotFound();

        await LoadDataAsync(rotationId);
        return Page();
    }

    private async Task LoadDataAsync(int? rotationId)
    {
        var allRotations = await _dutyRotationService.GetAllRotationsAsync(includeInactive: true);

        Rotations = allRotations.Select(r => new RotationVM(
            r.Id,
            r.Name,
            r.DutyType,
            r.Frequency,
            r.IsActive,
            r.IncludeWeekends,
            r.MaxConsecutiveDays,
            r.Entries.Count(e => e.IsActive),
            r.LastAssignedDate,
            r.Creator?.DisplayName
        )).ToList();

        // Load queue for selected rotation
        if (rotationId.HasValue)
        {
            SelectedRotationId = rotationId.Value;
            SelectedRotation = allRotations.FirstOrDefault(r => r.Id == rotationId.Value);

            if (SelectedRotation != null)
            {
                var queue = await _dutyRotationService.GetQueueAsync(rotationId.Value);
                QueueEntries = queue.Select(e => new QueueEntryVM(
                    e.UserId,
                    e.User?.DisplayName ?? $"User #{e.UserId}",
                    e.Position
                )).ToList();
            }
        }

        // Load available users for the company (tenant-filtered via EF query filters)
        AvailableUsers = await _db.Users
            .Where(u => u.IsActive)
            .OrderBy(u => u.DisplayName)
            .Select(u => new UserOption(u.Id, u.DisplayName))
            .ToListAsync();
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (string.IsNullOrWhiteSpace(RotationName))
        {
            TempData["ErrorMessage"] = _localizer["Error_RotationNameRequired"].Value;
            return RedirectToPage();
        }

        if (FormMaxConsecutive < 1) FormMaxConsecutive = 1;

        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var currentUserId))
        {
            _logger.LogWarning("Invalid or missing NameIdentifier claim");
            return RedirectToPage("/Auth/Login");
        }

        try
        {
            var rotation = await _dutyRotationService.CreateRotationAsync(
                RotationName.Trim(),
                SelectedDutyType,
                SelectedFrequency,
                FormIncludeWeekends,
                FormMaxConsecutive,
                currentUserId);

            // D27: one row naming the rotation (after the service call succeeded; a failed create throws before this point).
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                "DutyRotationCreated", "DutyRotation", rotation.Id,
                $"Created duty rotation {AuditText.Entity(rotation.Id, rotation.Name)}"));

            _logger.LogInformation("DutyRotation {RotationId} created by user {UserId}", rotation.Id, currentUserId);

            TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_RotationCreated"].Value, rotation.Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating DutyRotation");
            TempData["ErrorMessage"] = _localizer["Error_CreatingRotation"].Value;
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUpdateAsync()
    {
        if (EditRotationId <= 0)
        {
            TempData["ErrorMessage"] = _localizer["Error_RotationNotFound"].Value;
            return RedirectToPage();
        }

        if (string.IsNullOrWhiteSpace(EditName))
        {
            TempData["ErrorMessage"] = _localizer["Error_RotationNameRequired"].Value;
            return RedirectToPage(new { rotationId = EditRotationId });
        }

        if (EditMaxConsecutive < 1) EditMaxConsecutive = 1;

        // D27: the values before the update (the service changes this same tracked entity), so the row can say what changed.
        var before = await _dutyRotationService.GetRotationAsync(EditRotationId);
        var oldName = before?.Name;
        var oldFrequency = before?.Frequency;
        var oldIncludeWeekends = before?.IncludeWeekends;
        var oldMaxConsecutive = before?.MaxConsecutiveDays;
        var oldIsActive = before?.IsActive;

        var success = await _dutyRotationService.UpdateRotationAsync(
            EditRotationId,
            EditName.Trim(),
            EditFrequency,
            EditIncludeWeekends,
            EditMaxConsecutive,
            EditIsActive);

        if (success)
        {
            if (before != null)
            {
                var changed = new List<string>();
                if (!string.Equals(oldName, EditName.Trim(), StringComparison.Ordinal))
                    changed.Add("Name");
                if (oldFrequency != EditFrequency)
                    changed.Add("Frequency");
                if (oldIncludeWeekends != EditIncludeWeekends)
                    changed.Add("IncludeWeekends");
                if (oldMaxConsecutive != EditMaxConsecutive)
                    changed.Add("MaxConsecutiveDays");
                if (oldIsActive != EditIsActive)
                    changed.Add("Active");
                await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                    "DutyRotationUpdated", "DutyRotation", before.Id,
                    $"Updated duty rotation {AuditText.Entity(before.Id, EditName.Trim())}"
                    + (changed.Count > 0 ? $" (changed: {string.Join(", ", changed)})" : string.Empty)));
            }

            TempData["SuccessMessage"] = _localizer["Success_RotationUpdated"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_RotationNotFound"].Value;
        }

        return RedirectToPage(new { rotationId = EditRotationId });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        // D27: the name is read BEFORE the delete (the rotation is gone afterwards).
        var doomed = await _dutyRotationService.GetRotationAsync(id);
        var doomedName = doomed?.Name;

        var success = await _dutyRotationService.DeleteRotationAsync(id);

        if (success)
        {
            if (doomed != null)
            {
                await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                    "DutyRotationDeleted", "DutyRotation", id,
                    $"Deleted duty rotation {AuditText.Entity(id, doomedName)}"));
            }

            TempData["SuccessMessage"] = _localizer["Success_RotationDeleted"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_RotationNotFound"].Value;
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAddUserAsync()
    {
        if (QueueRotationId <= 0 || QueueUserId <= 0)
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidSelection"].Value;
            return RedirectToPage(new { rotationId = QueueRotationId });
        }

        // A rotation of another desk is not found: the service is never called (it would change that desk's queue, and no row could name it).
        var rotation = await VisibleRotationAsync(QueueRotationId);
        if (rotation == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_RotationNotFound"].Value;
            return RedirectToPage();
        }

        var success = await _dutyRotationService.AddUserToQueueAsync(QueueRotationId, QueueUserId);

        if (success)
        {
            // D27: one row for the person added (none when they were already in the queue).
            await AuditQueueChangeAsync("DutyRotationMemberAdded", added: true, rotation, QueueUserId);
            TempData["SuccessMessage"] = _localizer["Success_UserAddedToQueue"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_UserAlreadyInQueue"].Value;
        }

        return RedirectToPage(new { rotationId = QueueRotationId });
    }

    public async Task<IActionResult> OnPostRemoveUserAsync()
    {
        if (QueueRotationId <= 0 || QueueUserId <= 0)
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidSelection"].Value;
            return RedirectToPage(new { rotationId = QueueRotationId });
        }

        // A rotation of another desk is not found: the service is never called (see OnPostAddUserAsync).
        var rotation = await VisibleRotationAsync(QueueRotationId);
        if (rotation == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_RotationNotFound"].Value;
            return RedirectToPage();
        }

        var success = await _dutyRotationService.RemoveUserFromQueueAsync(QueueRotationId, QueueUserId);

        if (success)
        {
            // D27: one row for the person removed (none when they were not in the queue).
            await AuditQueueChangeAsync("DutyRotationMemberRemoved", added: false, rotation, QueueUserId);
            TempData["SuccessMessage"] = _localizer["Success_UserRemovedFromQueue"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_UserNotInQueue"].Value;
        }

        return RedirectToPage(new { rotationId = QueueRotationId });
    }

    public async Task<IActionResult> OnPostReorderQueueAsync()
    {
        if (QueueRotationId <= 0 || string.IsNullOrWhiteSpace(ReorderUserIds))
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidSelection"].Value;
            return RedirectToPage(new { rotationId = QueueRotationId });
        }

        var userIds = new List<int>();
        foreach (var idStr in ReorderUserIds.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(idStr.Trim(), out var id))
            {
                userIds.Add(id);
            }
        }

        if (!userIds.Any())
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidSelection"].Value;
            return RedirectToPage(new { rotationId = QueueRotationId });
        }

        // A rotation of another desk is not found: the service is never called (see OnPostAddUserAsync).
        var rotation = await VisibleRotationAsync(QueueRotationId);
        if (rotation == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_RotationNotFound"].Value;
            return RedirectToPage();
        }

        var success = await _dutyRotationService.ReorderQueueAsync(QueueRotationId, userIds);

        if (success)
        {
            // D27: one row for the new order, with the number of people IN the queue (its active entries, which a reorder never changes; the
            // posted list may name people who are not in it) and never their list.
            var memberCount = rotation.Entries.Count(e => e.IsActive);
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                "DutyRotationReordered", "DutyRotation", rotation.Id,
                string.Create(CultureInfo.InvariantCulture,
                    $"Reordered the queue of duty rotation {AuditText.Entity(rotation.Id, rotation.Name)}: new order of {memberCount} {(memberCount == 1 ? "member" : "members")}")));

            TempData["SuccessMessage"] = _localizer["Success_QueueReordered"].Value;
        }
        else
        {
            TempData["ErrorMessage"] = _localizer["Error_ReorderFailed"].Value;
        }

        return RedirectToPage(new { rotationId = QueueRotationId });
    }

    // Display helpers

    public string GetDutyTypeDisplay(OnDutyType type)
    {
        return type switch
        {
            OnDutyType.Hakam => _localizer["OnDuty_Hakam"],
            OnDutyType.Lead => _localizer["OnDuty_Lead"],
            _ => type.ToString()
        };
    }

    public string GetFrequencyDisplay(RotationFrequency freq)
    {
        return freq switch
        {
            RotationFrequency.Daily => _localizer["Frequency_Daily"],
            RotationFrequency.Weekly => _localizer["Frequency_Weekly"],
            RotationFrequency.Biweekly => _localizer["Frequency_Biweekly"],
            RotationFrequency.Monthly => _localizer["Frequency_Monthly"],
            _ => freq.ToString()
        };
    }
}
