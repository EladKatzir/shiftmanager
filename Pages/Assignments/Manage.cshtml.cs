using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Pages.Assignments;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires Grant:ManagerHomeAccess policy;
// every handler is authorized by the shift type's own scope + job type (IShiftAssignScope, P0-09) before any read
// of the instance's people or any write; cross-company assignment explicitly blocked
[Authorize(Policy = "Grant:ManagerHomeAccess")]
public class ManageModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly IShiftAssignmentService _assignmentService;
    private readonly INotificationService _notificationService;
    private readonly ILogger<ManageModel> _logger;
    private readonly ICompanyContext _companyContext;
    private readonly ITraineeService _traineeService;
    private readonly IBusyUserService _busyUserService;
    private readonly IConcurrencyService _concurrencyService;
    private readonly IAuditLogService _auditLogService;
    private readonly ICompanyLocalizationService _localizationService;
    private readonly IShiftAssignScope _assignScope;
    private readonly ITenantResolver _tenantResolver;
    private readonly IShiftBroadcaster? _shiftBroadcaster;
    private int _activeDeskId;

    public ManageModel(IStringLocalizer<SharedResources> localizer, AppDbContext db, IShiftAssignmentService assignmentService, INotificationService notificationService, ILogger<ManageModel> logger, ICompanyContext companyContext, ITraineeService traineeService, IBusyUserService busyUserService, IConcurrencyService concurrencyService, IAuditLogService auditLogService, ICompanyLocalizationService localizationService, IShiftAssignScope assignScope, ITenantResolver tenantResolver, IShiftBroadcaster? shiftBroadcaster = null)
        : base(localizer)
    {
        _shiftBroadcaster = shiftBroadcaster;
        _db = db;
        _assignmentService = assignmentService;
        _notificationService = notificationService;
        _logger = logger;
        _companyContext = companyContext;
        _traineeService = traineeService;
        _busyUserService = busyUserService;
        _concurrencyService = concurrencyService;
        _auditLogService = auditLogService;
        _localizationService = localizationService;
        _assignScope = assignScope;
        _tenantResolver = tenantResolver;
    }


    [BindProperty(SupportsGet = true)] public DateOnly Date { get; set; }
    [BindProperty(SupportsGet = true)] public int ShiftTypeId { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }

    public ShiftType? Type { get; set; }

    /// <summary>The shift type's name for the page heading (PT-12b: the viewer's language, resolved for the viewer's desk).</summary>
    public string? TypeDisplayName { get; set; }
    public ShiftInstance Instance { get; set; } = default!;
    public List<(int AssignmentId, string UserLabel, int? TraineeUserId, string? TraineeName)> Assigned { get; set; } = new();

    [BindProperty] public int? SelectedUserId { get; set; }
    [BindProperty] public string ShiftName { get; set; } = string.Empty;
    public List<AppUser> ActiveUsers { get; set; } = new();
    public List<AppUser> Trainees { get; set; } = new();
    public HashSet<int> UsersOnTimeOff { get; set; } = new();
    public Dictionary<int, BusyStatus> BusyUsers { get; set; } = new();

    /// <summary>P0-09 fix round 1 (R79): true when the caller's active desk lies inside the shift type's scope, so
    /// its people can be offered and added; false → the page shows a message instead of an empty list.</summary>
    public bool CanAddFromActiveDesk { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        // Load the shift type (across all companies using IgnoreQueryFilters)
        Type = await _db.ShiftTypes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(st => st.Id == ShiftTypeId);

        if (Type == null)
        {
            _logger.LogWarning("ShiftType {ShiftTypeId} not found", ShiftTypeId);
            return RedirectToPage("/Calendar/Month");
        }

        // Validate user identity
        // SECURITY FIX: Use TryParse to prevent crashes from invalid claims
        var userIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            _logger.LogError("Invalid or missing NameIdentifier claim");
            return RedirectToPage("/Error");
        }

        // P0-09 (DEF-AES): authorize FIRST, by the shift type's own scope + job type — not "the caller's desk equals
        // the type's effective desk", which for a molecule type is always the caller's own desk (open to anyone).
        if (!await _assignScope.CanAssignAsync(currentUserId, Type))
        {
            _logger.LogWarning("User {UserId} attempted to access shift type {ShiftTypeId} without the right to assign it", currentUserId, ShiftTypeId);
            return RedirectToPage("/AccessDenied");
        }

        // PT-12b: the heading names the shift type through the company-localization chain (override, resx, NameHe/NameEn, computed
        // name) in the viewer's language for the VIEWED desk - it printed the raw resx key's English text before.
        TypeDisplayName = await _localizationService.ResolveShiftTypeNameAsync(Type, _tenantResolver.GetCurrentTenantId(), CultureInfo.CurrentUICulture.Name);

        // One instance per (shift type, date), whatever desk stamped it — the same lookup as the Calendar/Table assign
        // path; a missing one is created stamped inside the type's scope (never the caller's login desk).
        var existingInstance = await _db.ShiftInstances
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(i => i.ShiftTypeId == ShiftTypeId && i.WorkDate == Date);

        if (existingInstance != null)
        {
            Instance = existingInstance;
        }
        else
        {
            if (await _assignScope.ResolveInstanceCompanyIdAsync(Type, currentUserId, SelectedUserId) is not int stampCompanyId)
                return RedirectToPage("/Calendar/Month");
            Instance = new ShiftInstance { CompanyId = stampCompanyId, WorkDate = Date, ShiftTypeId = ShiftTypeId, StaffingRequired = 0 };
            _db.ShiftInstances.Add(Instance);
            var saveResult = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                () => _db.SaveChangesAsync(), "ShiftInstance");
            if (!saveResult.Success)
            {
                Error = _localizer["Error_ConcurrencyConflict"];
                return RedirectToPage("/Calendar/Month");
            }
        }

        // P0-09 fix round 1 (R79): the people offered (and accepted by the POST) are the caller's ACTIVE desk's —
        // BASE's effective rule — but only when that desk lies inside the shift type's scope. Not the shared
        // instance's desk: it can be any desk of the scope, which locked out every assigner on another one.
        _activeDeskId = _tenantResolver.GetCurrentTenantId();
        CanAddFromActiveDesk = await _assignScope.IsDeskInScopeAsync(Type, _activeDeskId);
        if (!CanAddFromActiveDesk)
            Error = _localizer["AssignmentManage_DeskOutsideScope"].Value;
        var companyId = CanAddFromActiveDesk ? _activeDeskId : Instance.CompanyId;

        var assignments = await _db.ShiftAssignments
            .IgnoreQueryFilters()
            .Where(a => a.ShiftInstanceId == Instance.Id)
            .ToListAsync();

        // Load users and trainees separately to avoid query filter issues
        var userIds = assignments.Where(a => a.UserId.HasValue).Select(a => a.UserId!.Value).ToList();
        var traineeIds = assignments.Where(a => a.TraineeUserId.HasValue).Select(a => a.TraineeUserId!.Value).ToList();
        var allUserIds = userIds.Concat(traineeIds).Distinct().ToList();

        var users = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => allUserIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id);

        Assigned = assignments.Where(a => a.UserId.HasValue).Select(a => (
            a.Id,
            $"{users[a.UserId!.Value].DisplayName} ({users[a.UserId.Value].Email})",
            a.TraineeUserId,
            a.TraineeUserId.HasValue && users.ContainsKey(a.TraineeUserId.Value)
                ? users[a.TraineeUserId.Value].DisplayName
                : null
        )).ToList();

        // Load current shift name for display
        ShiftName = Instance.Name ?? string.Empty;

        // Only show users of the caller's active desk, when it lies inside the type's scope (exclude trainees from
        // the regular user list)
        ActiveUsers = CanAddFromActiveDesk
            ? await _db.Users
                .Where(u => u.IsActive && u.CompanyId == companyId && u.Role != UserRole.Trainee)
                .OrderBy(u => u.DisplayName)
                .ToListAsync()
            : new List<AppUser>();

        // Trainee list is molecule + jobtype wide (PF12). Molecule resolved from the people's desk; page
        // access is already gated above (IShiftAssignScope). IgnoreQueryFilters: the company may be cross-tenant.
        var moleculeId = await _db.Companies.IgnoreQueryFilters()
            .Where(c => c.Id == companyId)
            .Select(c => c.MoleculeId)
            .FirstOrDefaultAsync();
        Trainees = moleculeId.HasValue
            ? await _traineeService.GetMoleculeTraineesAsync(moleculeId.Value, Type.JobTypeId)
            : new List<AppUser>();

        // Check which users have approved time off on this date (from same company)
        UsersOnTimeOff = (await _db.TimeOffRequests
            .IgnoreQueryFilters()
            .Where(r => r.CompanyId == companyId &&
                       r.Status == RequestStatus.Approved &&
                       r.StartDate <= Date &&
                       r.EndDate >= Date)
            .Select(r => r.UserId)
            .ToListAsync())
            .ToHashSet();

        // Load busy user status (vacation, shift, chore) for this date
        BusyUsers = await _busyUserService.GetBusyUsersAsync(
            Date,
            Type.Start,
            Type.End,
            excludeShiftTypeId: ShiftTypeId // Exclude current shift type from busy check
        );

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        // Reload context for Instance; a refusal (AccessDenied, missing type, no desk in scope) ends the POST.
        var context = await OnGetAsync();
        if (context is not PageResult)
            return context;
        // R79: nobody can be added from a desk outside the shift type's scope (the GET already set the message).
        if (!CanAddFromActiveDesk)
            return Page();
        _logger.LogInformation("Attempt add user {UserId} to shiftInstance {InstanceId}", SelectedUserId, Instance.Id);

        if (SelectedUserId is null) { Error = _localizer["Error_SelectUser"].Value; return Page(); }

        // Validate user belongs to the shift's company
        var selectedUser = await _db.Users.FindAsync(SelectedUserId.Value);
        if (selectedUser == null)
        {
            Error = _localizer["Error_SelectedUserNotFound"].Value;
            return Page();
        }

        // R79: the selected user must belong to the caller's active desk (checked above to lie inside the type's scope),
        // not to the shared instance's desk.
        if (selectedUser.CompanyId != _activeDeskId)
        {
            _logger.LogWarning("Attempted cross-company assignment: User {UserId} (Company {UserCompanyId}) from active desk {ActiveDeskId}",
                SelectedUserId.Value, selectedUser.CompanyId, _activeDeskId);
            Error = _localizer["Error_CannotAssignCrossCompany"].Value;
            return Page();
        }

        int assigned = await _db.ShiftAssignments
            .IgnoreQueryFilters()
            .CountAsync(a => a.ShiftInstanceId == Instance.Id);
        if (assigned >= Instance.StaffingRequired)
        {
            Error = _localizer["Error_CannotOverAssign"].Value;
            return Page();
        }

        var validation = await _assignmentService.ValidateShiftAssignmentAsync(SelectedUserId.Value, Instance.Id);
        if (!validation.CanAssign)
        {
            _logger.LogWarning("Validation blocked add user {UserId} to shiftInstance {InstanceId}: {Errors}",
                       SelectedUserId, Instance.Id, string.Join("; ", validation.Errors.Select(e => e.Message)));
            Error = string.Join(" ", validation.Errors.Select(e => e.Message));
            return Page();
        }
        // Show overrideable warnings (for now, log them — UI override flow to be added later)
        if (validation.Warnings.Count > 0)
        {
            _logger.LogInformation("Validation warnings for user {UserId} to shiftInstance {InstanceId}: {Warnings}",
                       SelectedUserId, Instance.Id, string.Join("; ", validation.Warnings.Select(w => w.Message)));
        }

        _db.ShiftAssignments.Add(new ShiftAssignment
        {
            ShiftInstanceId = Instance.Id,
            UserId = SelectedUserId.Value,
            CompanyId = selectedUser.CompanyId  // The assignee's desk (inside the scope), as AssignShiftAsync stamps a slot
        });

        // Set shift name if provided and this is the first assignment
        // Also check for pending shift name from localStorage (from modal creation)
        if (assigned == 0)
        {
            if (!string.IsNullOrWhiteSpace(ShiftName))
            {
                Instance.Name = ShiftName.Trim();
            }
            // Note: Frontend will handle localStorage-based shift names via JavaScript
        }

        {
            var saveResult = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                () => _db.SaveChangesAsync(), "ShiftAssignment");
            if (!saveResult.Success)
            {
                Error = _localizer["Error_ConcurrencyConflict"];
                return Page();
            }
        }

        // FX-2: committed - the slot is filled on the peers' open Shifts calendars (best effort, never throws).
        if (_shiftBroadcaster is not null)
            await _shiftBroadcaster.NotifyInstancesAsync(new[] { Instance.Id }, SelectedUserId.Value, ShiftChange.Assigned);

        // Send notification to the assigned user
        var assignedShiftTypeName = await _localizationService.ResolveShiftTypeNameAsync(Type!, selectedUser.CompanyId, CultureInfo.CurrentUICulture.Name);
        await _notificationService.CreateShiftAddedNotificationAsync(
            SelectedUserId.Value,
            assignedShiftTypeName,
            Date,
            Type!.Start,
            Type!.End
        );

        await _auditLogService.LogAsync(new AuditEntry("ShiftAssignmentManaged", "ShiftAssignment", Instance.Id,
            $"Assigned {AuditText.Person(selectedUser.Id, selectedUser.DisplayName)} to shift '{Type!.Key}' on {Date:yyyy-MM-dd}",
            SubjectUserId: selectedUser.Id));

        return RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId, returnUrl = ReturnUrl });
    }

    public async Task<IActionResult> OnPostRemoveAsync(int assignmentId)
    {
        // SECURITY FIX (HIGH-001) + P0-09: authorize by the slot's shift type (its own scope + job type) — never by the
        // slot's stamped desk, and never skip the check (an unreadable claim is refused).
        var removeUserIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(removeUserIdClaim, out var removeCurrentUserId))
            return RedirectToPage("/AccessDenied");

        // SECURITY-AUDITED: SAFE — lookup by unique id across desks (a slot can be stamped on another desk of the type's
        // scope); authorized by the slot's shift type below before anything is read out or written.
        var a = await _db.ShiftAssignments
            .IgnoreQueryFilters()
            .Include(sa => sa.ShiftInstance)
            .ThenInclude(si => si.ShiftType)
            .FirstOrDefaultAsync(sa => sa.Id == assignmentId);

        if (a != null)
        {
            if (!await _assignScope.CanAssignAsync(removeCurrentUserId, a.ShiftInstance.ShiftType))
            {
                _logger.LogWarning("User {UserId} attempted to remove assignment {AssignmentId} from company {CompanyId} without access",
                    removeCurrentUserId, assignmentId, a.CompanyId);
                return RedirectToPage("/AccessDenied");
            }

            _logger.LogInformation("Removing assignment {AssignmentId} from shiftInstance {InstanceId}", assignmentId, a.ShiftInstanceId);

            // Send notification before removing (only if user is assigned)
            if (a.UserId.HasValue)
            {
                // PT-12b: the VIEWED desk, not the instance's stamp (provenance: the desk of whoever created the row) - the desk's
                // own wording for the shift type is read through the tenant filter and was never found under the instance's desk.
                var shiftTypeName = await _localizationService.ResolveShiftTypeNameAsync(a.ShiftInstance.ShiftType, _tenantResolver.GetCurrentTenantId(), CultureInfo.CurrentUICulture.Name);
                await _notificationService.CreateShiftRemovedNotificationAsync(
                    a.UserId.Value,
                    shiftTypeName,
                    a.ShiftInstance.WorkDate,
                    a.ShiftInstance.ShiftType.Start,
                    a.ShiftInstance.ShiftType.End
                );
            }

            _db.ShiftAssignments.Remove(a);
            {
                var saveResult = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                    () => _db.SaveChangesAsync(), "ShiftAssignment", assignmentId);
                if (!saveResult.Success)
                {
                    Error = _localizer["Error_ConcurrencyConflict"];
                    return RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId });
                }
            }
            _logger.LogInformation("Successfully removed assignment {AssignmentId}", assignmentId);

            // PT-25a: who removed whom from which shift - the row the assign handler above already writes for the opposite change.
            // An empty slot had nobody on it, so there is no person to record.
            if (a.UserId is int removedUserId)
            {
                await _auditLogService.LogUserActionAsync(removeCurrentUserId, new AuditEntry(
                    "ShiftUnassigned", "ShiftAssignment", assignmentId,
                    $"Unassigned {await AuditNameLookup.PersonAsync(_db, removedUserId, _logger)} from {AuditShiftText(a.ShiftInstance)} on the Manage page",
                    SubjectUserId: removedUserId));
            }

            // FX-2: committed - the slot left the peers' open Shifts calendars (best effort, never throws).
            if (_shiftBroadcaster is not null)
                await _shiftBroadcaster.NotifyInstancesAsync(new[] { a.ShiftInstanceId }, a.UserId, ShiftChange.Unassigned);
        }
        else
        {
            _logger.LogWarning("Assignment {AssignmentId} not found for removal", assignmentId);
        }

        return !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? Redirect(ReturnUrl) : RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId });
    }

    public async Task<IActionResult> OnPostAssignTraineeAsync(int assignmentId, int traineeUserId)
    {
        // SECURITY FIX: Use TryParse to prevent crashes from invalid claims
        var userIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidUserClaim"].Value;
            return RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId, returnUrl = ReturnUrl });
        }

        // SECURITY FIX (HIGH-002) + P0-09: authorize by the slot's shift type (its own scope + job type) — never by the
        // slot's desk, and never skip the check (the tenant filter used to hide another desk's slot, so no check ran).
        // SECURITY-AUDITED: SAFE — lookup by unique id across desks; authorized below before the trainee service runs.
        var traineeAssignment = await _db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking()
            .Include(sa => sa.ShiftInstance)
            .ThenInclude(si => si.ShiftType)
            .FirstOrDefaultAsync(sa => sa.Id == assignmentId);
        if (traineeAssignment == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_FailedToAssignTrainee"].Value;
            return RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId, returnUrl = ReturnUrl });
        }
        if (!await _assignScope.CanAssignAsync(currentUserId, traineeAssignment.ShiftInstance.ShiftType))
        {
            _logger.LogWarning("User {UserId} attempted trainee assignment on company {CompanyId} without access",
                currentUserId, traineeAssignment.CompanyId);
            return RedirectToPage("/AccessDenied");
        }

        var success = await _traineeService.AssignTraineeToShiftAsync(assignmentId, traineeUserId, currentUserId);

        if (!success)
        {
            TempData["ErrorMessage"] = _localizer["Error_FailedToAssignTrainee"].Value;
        }
        else
        {
            // PT-25a: who added which trainee to whose slot; the trainee is the subject, as on the Calendar Table page.
            var traineeText = await AuditNameLookup.PersonAsync(_db, traineeUserId, _logger);
            var slotOwnerText = traineeAssignment.UserId is int slotOwnerId
                ? await AuditNameLookup.PersonAsync(_db, slotOwnerId, _logger)
                : "an empty slot";
            await _auditLogService.LogUserActionAsync(currentUserId, new AuditEntry(
                "TraineeAdded", "ShiftAssignment", assignmentId,
                $"Added trainee {traineeText} to {slotOwnerText} on {AuditShiftText(traineeAssignment.ShiftInstance)} on the Manage page",
                SubjectUserId: traineeUserId));
            TempData["SuccessMessage"] = _localizer["Success_TraineeAssigned"].Value;
        }

        return RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId, returnUrl = ReturnUrl });
    }

    public async Task<IActionResult> OnPostRemoveTraineeAsync(int assignmentId)
    {
        // SECURITY FIX: Use TryParse to prevent crashes from invalid claims
        var userIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidUserClaim"].Value;
            return RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId, returnUrl = ReturnUrl });
        }

        // SECURITY FIX (HIGH-002) + P0-09: authorize by the slot's shift type (its own scope + job type) — never by the
        // slot's desk, and never skip the check (the tenant filter used to hide another desk's slot, so no check ran).
        // SECURITY-AUDITED: SAFE — lookup by unique id across desks; authorized below before the trainee service runs.
        var removeTraineeAssignment = await _db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking()
            .Include(sa => sa.ShiftInstance)
            .ThenInclude(si => si.ShiftType)
            .FirstOrDefaultAsync(sa => sa.Id == assignmentId);
        if (removeTraineeAssignment == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_FailedToRemoveTrainee"].Value;
            return RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId, returnUrl = ReturnUrl });
        }
        if (!await _assignScope.CanAssignAsync(currentUserId, removeTraineeAssignment.ShiftInstance.ShiftType))
        {
            _logger.LogWarning("User {UserId} attempted trainee removal on company {CompanyId} without access",
                currentUserId, removeTraineeAssignment.CompanyId);
            return RedirectToPage("/AccessDenied");
        }

        var success = await _traineeService.RemoveTraineeFromShiftAsync(assignmentId, "Manual", currentUserId);

        if (!success)
        {
            TempData["ErrorMessage"] = _localizer["Error_FailedToRemoveTrainee"].Value;
        }
        else
        {
            // PT-25a: who removed which trainee from whose slot (the trainee is the subject). A slot with no trainee changed nothing.
            if (removeTraineeAssignment.TraineeUserId is int removedTraineeId)
            {
                var slotOwnerText = removeTraineeAssignment.UserId is int slotOwnerId
                    ? await AuditNameLookup.PersonAsync(_db, slotOwnerId, _logger)
                    : "an empty slot";
                await _auditLogService.LogUserActionAsync(currentUserId, new AuditEntry(
                    "TraineeRemoved", "ShiftAssignment", assignmentId,
                    $"Removed trainee {await AuditNameLookup.PersonAsync(_db, removedTraineeId, _logger)} from {slotOwnerText} on {AuditShiftText(removeTraineeAssignment.ShiftInstance)} on the Manage page",
                    SubjectUserId: removedTraineeId));
            }
            TempData["SuccessMessage"] = _localizer["Success_TraineeRemoved"].Value;
        }

        return RedirectToPage(new { date = Date, shiftTypeId = ShiftTypeId, returnUrl = ReturnUrl });
    }

    /// <summary>PT-25a: "{shift name} {yyyy-MM-dd} ({id})" for an audit row, from an instance whose shift type is loaded.</summary>
    private static string AuditShiftText(ShiftInstance instance)
        => AuditText.Instance(instance.Id, !string.IsNullOrWhiteSpace(instance.Name) ? instance.Name : instance.ShiftType?.Name, instance.WorkDate);
}
