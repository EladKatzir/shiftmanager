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
using ShiftManager.Models.Validation;
using ShiftManager.Resources;
using ShiftManager.Data.SeedData;
using ShiftManager.Services;
using System.Security.Claims;

namespace ShiftManager.Pages.Requests;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — [Authorize] + grant-based filtering;
// Managers/Directors view all requests across accessible companies; Employees see only their own.
// POST handlers independently verify ManagerHomeAccess grant before allowing approve/decline/delete.
[Authorize]
public partial class IndexModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly IShiftAssignmentService _assignmentService;
    private readonly INotificationService _notificationService;
    private readonly ITraineeService _traineeService;
    private readonly ILogger<IndexModel> _logger;
    private readonly IDirectorService _directorService;
    private readonly IGrantService _grantService;
    private readonly IConcurrencyService _concurrencyService;
    private readonly IVacationApprovalService _vacationApprovalService;
    private readonly IFeatureFlagService _featureFlagService;
    private readonly ICompanyLocalizationService _companyLocalizationService;
    private readonly ITenantResolver _tenantResolver;
    private readonly IShiftBroadcaster? _shiftBroadcaster;
    private readonly IAuditLogService? _auditLogService;

    public IndexModel(
        IStringLocalizer<SharedResources> localizer,
        AppDbContext db,
        IShiftAssignmentService assignmentService,
        INotificationService notificationService,
        ITraineeService traineeService,
        ILogger<IndexModel> logger,
        IDirectorService directorService,
        IGrantService grantService,
        IConcurrencyService concurrencyService,
        IVacationApprovalService vacationApprovalService,
        IFeatureFlagService featureFlagService,
        ICompanyLocalizationService companyLocalizationService,
        ITenantResolver tenantResolver,
        IShiftBroadcaster? shiftBroadcaster = null,
        IAuditLogService? auditLogService = null)
        : base(localizer)
    {
        _shiftBroadcaster = shiftBroadcaster;
        _auditLogService = auditLogService;
        _db = db;
        _assignmentService = assignmentService;
        _notificationService = notificationService;
        _traineeService = traineeService;
        _logger = logger;
        _directorService = directorService;
        _grantService = grantService;
        _concurrencyService = concurrencyService;
        _vacationApprovalService = vacationApprovalService;
        _featureFlagService = featureFlagService;
        _companyLocalizationService = companyLocalizationService;
        _tenantResolver = tenantResolver;
    }

    public record TimeOffVM(int Id, string UserName, DateOnly StartDate, DateOnly EndDate, string? Reason, Guid? LeaveGroupId);
    public List<TimeOffVM> TimeOff { get; set; } = new();

    public record SwapVM(int Id, string FromUser, string When, string ToUser, IReadOnlyList<string> WarningsAtCreation);
    public List<SwapVM> Swaps { get; set; } = new();

    /// <summary>True while the global FF_HIDE_SHIFT_SWAP_REQUESTS flag is ON (the default): the page shows no Pending Swaps tab.</summary>
    public bool SwapRequestsHidden { get; private set; }

    // ✅ Phase 18: Approved Time-Off (consolidated from Admin/TimeOff page)
    public record ApprovedTimeOffVM(int Id, string UserName, DateOnly StartDate, DateOnly EndDate,
                                   string? Reason, DateTime CreatedAt, DateTime ApprovedAt, Guid? LeaveGroupId);
    public List<ApprovedTimeOffVM> ApprovedTimeOffs { get; set; } = new();

    public string? Message { get; set; }

    /// <summary>
    /// True if the user has ManagerHomeAccess grant (can approve/decline/delete requests).
    /// False for employees who can only view their own requests.
    /// </summary>
    public bool IsManager { get; set; }

    /// <summary>
    /// Eligible "specific approver" options for the manager's own time-off request card.
    /// Populated only on the manager path; empty for employees (who don't see the card here).
    /// </summary>
    public List<ApproverOption> AvailableApprovers { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        try
        {
            LogLoadingRequestsPage(_logger);
            // Read first, so every exit that renders the page (even the early error ones) draws no swap tab while swaps are hidden.
            SwapRequestsHidden = await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService);

            // Get current user for company/scope filtering
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var currentUserId))
            {
                Error = _localizer["Error_UserNotAuthenticated"];
                return Page();
            }

            var currentUser = await _db.Users.FindAsync(currentUserId);
            if (currentUser == null)
            {
                Error = _localizer["Error_UserNotFound"];
                return Page();
            }

            // ACCOUNT TYPE GATE: Only Standard accounts may access the Requests surface.
            if (!currentUser.CanAccessRequests())
            {
                TempData["ErrorMessage"] = _localizer["Requests_Locked_AccountType"].Value;
                TempData["ErrorId"] = HttpContext.TraceIdentifier;
                return RedirectToPage("/Index");
            }

            // Check if user has manager-level access (can approve/decline requests)
            IsManager = await _grantService.HasGrantAsync(currentUser.Id, "ManagerHomeAccess");

            if (!IsManager)
            {
                // Employee: show only their OWN requests (pending time-off + pending swaps + approved time-off)
                LogLoadingOwnRequests(_logger, currentUserId);

                TimeOff = await _db.TimeOffRequests
                    .Where(r => r.UserId == currentUserId && r.Status == RequestStatus.Pending)
                    .OrderBy(r => r.CreatedAt)
                    .Select(r => new TimeOffVM(r.Id, currentUser.DisplayName, r.StartDate, r.EndDate, r.Reason, r.LeaveGroupId))
                    .ToListAsync();

                // Shift swaps are hidden for everyone while FF_HIDE_SHIFT_SWAP_REQUESTS is ON (the default): skip their query, the view draws no swap tab.
                if (!SwapRequestsHidden)
                {
                    // IgnoreQueryFilters: need to join across tenant boundaries for swap request details
                    var ownSwaps = await (from s in _db.SwapRequests.IgnoreQueryFilters()
                                   join a in _db.ShiftAssignments.IgnoreQueryFilters() on s.FromAssignmentId equals a.Id
                                   join si in _db.ShiftInstances.IgnoreQueryFilters() on a.ShiftInstanceId equals si.Id
                                   join st in _db.ShiftTypes.IgnoreQueryFilters() on si.ShiftTypeId equals st.Id
                                   join u2 in _db.Users.IgnoreQueryFilters() on s.ToUserId equals u2.Id into toUserJoin
                                   from u2 in toUserJoin.DefaultIfEmpty()
                                   where s.Status == RequestStatus.Pending && a.UserId == currentUserId
                                   orderby s.CreatedAt
                                   select new
                                   {
                                       s.Id,
                                       When = si.WorkDate.ToString("yyyy-MM-dd") + " " + st.Key,
                                       ToUser = u2 != null ? u2.DisplayName : "Open Request",
                                       s.WarningsAtCreation
                                   }).ToListAsync();
                    Swaps = ownSwaps.Select(x => new SwapVM(x.Id, currentUser.DisplayName, x.When, x.ToUser,
                        DeserializeWarnings(x.WarningsAtCreation))).ToList();
                }

                ApprovedTimeOffs = await _db.TimeOffRequests
                    .Where(r => r.UserId == currentUserId && r.Status == RequestStatus.Approved)
                    .OrderByDescending(r => r.StartDate)
                    .Select(r => new ApprovedTimeOffVM(r.Id, currentUser.DisplayName, r.StartDate, r.EndDate, r.Reason, r.CreatedAt, r.CreatedAt, r.LeaveGroupId))
                    .ToListAsync();

                LogLoadedEmployeeSummary(_logger, TimeOff.Count, Swaps.Count, ApprovedTimeOffs.Count);
                return Page();
            }

            // Manager requests time-off for THEMSELVES via the embedded card — load the approver
            // pool scoped to the manager's own member companies (same query as /My/Requests).
            AvailableApprovers = await _vacationApprovalService.GetGrantBasedApproverOptionsAsync(currentUser.Id);

            // Manager/Director/Admin path: determine accessible company IDs based on grants
            List<int> accessibleCompanyIds;
            var isAdmin = await _grantService.HasGrantAsync(currentUser.Id, "AdminAccess");
            if (isAdmin)
            {
                // Admin sees all companies
                // IgnoreQueryFilters: Admin needs ALL company IDs, not just their tenant
                accessibleCompanyIds = await _db.Users.IgnoreQueryFilters().Select(u => u.CompanyId).Distinct().ToListAsync();
            }
            else
            {
                // Get director companies + own company
                var directorCompanyIds = await _directorService.GetDirectorCompanyIdsAsync(currentUser.Id);
                if (directorCompanyIds.Any())
                {
                    // Director sees companies they manage + their own company (union)
                    accessibleCompanyIds = directorCompanyIds.Union(new[] { currentUser.CompanyId }).ToList();
                }
                else
                {
                    // Regular manager sees only their own company
                    accessibleCompanyIds = new List<int> { currentUser.CompanyId };
                }
            }

            // Load pending time-off requests with company filtering and visibility filter
            LogLoadingPendingTimeOff(_logger);
            // IgnoreQueryFilters: accessibleCompanyIds already scoped — tenant filter breaks multi-company views
            // Exclude current user's own requests: self-approval is blocked anyway; hiding them removes confusing UI.
            var pendingTORaw = await (from r in _db.TimeOffRequests.IgnoreQueryFilters()
                                   join u in _db.Users.IgnoreQueryFilters() on r.UserId equals u.Id
                                   where r.Status == RequestStatus.Pending && accessibleCompanyIds.Contains(u.CompanyId)
                                      && (!r.Private || r.ApproverId == currentUserId)
                                      && r.UserId != currentUserId
                                   orderby r.CreatedAt
                                   select new TimeOffVM(r.Id, u.DisplayName, r.StartDate, r.EndDate, r.Reason, r.LeaveGroupId)).ToListAsync();
            // Dedup fan-out copies: keep one representative row per logical leave (shared LeaveGroupId).
            // Rows without a LeaveGroupId are individual leaves; each is kept as-is.
            TimeOff = pendingTORaw
                .GroupBy(v => v.LeaveGroupId.HasValue ? (object)v.LeaveGroupId.Value : (object)v.Id)
                .Select(g => g.First())
                .ToList();
            LogLoadedPendingTimeOff(_logger, TimeOff.Count);

            // Shift swaps are hidden for everyone while FF_HIDE_SHIFT_SWAP_REQUESTS is ON (the default): skip their query, the view draws no swap tab.
            if (!SwapRequestsHidden)
            {
                // Load pending swap requests with company filtering
                LogLoadingPendingSwaps(_logger);
                // IgnoreQueryFilters: all joined tables have tenant filters that break multi-company views
                var pendingSwaps = await (from s in _db.SwapRequests.IgnoreQueryFilters()
                                          join a in _db.ShiftAssignments.IgnoreQueryFilters() on s.FromAssignmentId equals a.Id
                                          join u1 in _db.Users.IgnoreQueryFilters() on a.UserId equals u1.Id
                                          join si in _db.ShiftInstances.IgnoreQueryFilters() on a.ShiftInstanceId equals si.Id
                                          join st in _db.ShiftTypes.IgnoreQueryFilters() on si.ShiftTypeId equals st.Id
                                          join u2 in _db.Users.IgnoreQueryFilters() on s.ToUserId equals u2.Id into toUserJoin
                                          from u2 in toUserJoin.DefaultIfEmpty()
                                          where s.Status == RequestStatus.Pending && accessibleCompanyIds.Contains(u1.CompanyId)
                                          orderby s.CreatedAt
                                          select new
                                          {
                                              s.Id,
                                              FromUser = u1.DisplayName,
                                              When = $"{si.WorkDate:yyyy-MM-dd} {st.Key}",
                                              ToUser = u2 != null ? u2.DisplayName : "Open Request",
                                              s.WarningsAtCreation
                                          }).ToListAsync();

                Swaps = pendingSwaps.Select(x => new SwapVM(x.Id, x.FromUser, x.When, x.ToUser,
                    DeserializeWarnings(x.WarningsAtCreation))).ToList();
                LogLoadedPendingSwaps(_logger, Swaps.Count);
            }

            // Load approved time-off requests
            LogLoadingApprovedTimeOff(_logger);
            // IgnoreQueryFilters: same multi-company scope as pending queries above
            var approvedTORaw = await (from r in _db.TimeOffRequests.IgnoreQueryFilters()
                                     join u in _db.Users.IgnoreQueryFilters() on r.UserId equals u.Id
                                     where r.Status == RequestStatus.Approved && accessibleCompanyIds.Contains(u.CompanyId)
                                     orderby r.StartDate descending
                                     select new ApprovedTimeOffVM(r.Id, u.DisplayName, r.StartDate, r.EndDate, r.Reason, r.CreatedAt, r.CreatedAt, r.LeaveGroupId)).ToListAsync();
            // Dedup fan-out copies: keep one representative row per logical leave (shared LeaveGroupId).
            ApprovedTimeOffs = approvedTORaw
                .GroupBy(v => v.LeaveGroupId.HasValue ? (object)v.LeaveGroupId.Value : (object)v.Id)
                .Select(g => g.First())
                .ToList();

            LogLoadedApprovedTimeOff(_logger, ApprovedTimeOffs.Count);

            LogAdminPageLoaded(_logger);
        }
        catch (Exception ex)
        {
            LogErrorLoadingAdminPage(_logger, ex);
            Error = _localizer["Error_LoadingRequests"];
        }

        return Page();
    }

    /// <summary>
    /// Deserialize the JSON-persisted warnings written at swap-request creation time.
    /// Returns the localized Message of each warning so the approver UI can render
    /// them as a list. Failures are swallowed (return empty list) — a corrupted JSON
    /// blob is non-blocking; the approver still sees the swap and can approve based
    /// on the rest of the request data.
    /// </summary>
    private static IReadOnlyList<string> DeserializeWarnings(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<string>();

        try
        {
            var issues = System.Text.Json.JsonSerializer.Deserialize<List<ValidationIssue>>(json);
            if (issues == null || issues.Count == 0)
                return Array.Empty<string>();
            return issues.Select(i => i.Message).ToList();
        }
        catch (System.Text.Json.JsonException)
        {
            return Array.Empty<string>();
        }
    }

    public async Task<IActionResult> OnPostApproveTimeOffAsync(int id)
    {
        // SECURITY: Only managers can approve requests
        if (!await RequireManagerAccessAsync())
            return Forbid();

        // ✅ SECURITY FIX: Input validation
        if (id <= 0)
        {
            LogInvalidTimeOffRequestId(_logger, id);
            return RedirectToPage();
        }

        if (!await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.VacationApprovalEnabled))
            return NotFound();

        // ✅ SECURITY FIX: Validate authorization before approving request
        // IgnoreQueryFilters: request may be in a different company than current tenant
        var r = await _db.TimeOffRequests.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id);
        if (r == null)
        {
            LogTimeOffRequestNotFound(_logger, id);
            return RedirectToPage();
        }

        // Get current user and validate they have access to this request's company
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            LogInvalidNameIdentifierClaim(_logger);
            Error = _localizer["Error_AuthenticationError"];
            return RedirectToPage();
        }

        var currentUser = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == currentUserId);
        if (currentUser == null)
        {
            return new JsonResult(new { success = false, message = "User not found" }) { StatusCode = 403 };
        }
        var hasAccess = await ValidateAccessToRequestAsync(currentUser, r.CompanyId);
        if (!hasAccess)
        {
            LogSecurityUnauthorizedAction(_logger, currentUserId, currentUser.Role, "approve", "time off", id, r.CompanyId);
            Error = _localizer["Error_NoPermissionApproveRequest"];
            await OnGetAsync();
            return Page();
        }

        // ✅ CONCURRENCY FIX: Check status is still Pending before approving
        if (r.Status != RequestStatus.Pending)
        {
            LogConcurrencyAlreadyProcessed(_logger, currentUserId, "approve", "time off", id, r.Status);
            Error = _localizer["Error_RequestAlreadyProcessed"];
            await OnGetAsync();
            return Page();
        }

        r.Status = RequestStatus.Approved;

        {
            var saveResult = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                () => _db.SaveChangesAsync(), "TimeOffRequest", id);
            if (!saveResult.Success)
            {
                Error = _localizer["Error_ConcurrencyConflict"];
                return RedirectToPage();
            }
        }

        // PT-25a: one audit row for the decision, once it is saved.
        await AuditTimeOffDecisionAsync(currentUserId, "TimeOffRequestApproved", "Approved", r);

        // Process approval side effects (shift removal, trainee cancel, notification)
        try
        {
            await _vacationApprovalService.ProcessApprovalSideEffectsAsync(id);
        }
        catch (Exception ex)
        {
            LogTimeOffSideEffectsFailed(_logger, ex, id);
        }

        // FX-2 round 3 (I-2): the approved leave is drawn on the person's row (and the side effects above freed their shifts) -
        // tell the open calendars (best effort, never throws; the side effects announced the freed instances themselves).
        if (_shiftBroadcaster is not null)
            await _shiftBroadcaster.NotifyPersonAsync(r.UserId, r.StartDate, ShiftChange.Updated);

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeclineTimeOffAsync(int id)
    {
        // SECURITY: Only managers can decline requests
        if (!await RequireManagerAccessAsync())
            return Forbid();

        // ✅ SECURITY FIX: Input validation
        if (id <= 0)
        {
            LogInvalidTimeOffRequestId(_logger, id);
            return RedirectToPage();
        }

        if (!await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.VacationApprovalEnabled))
            return NotFound();

        // ✅ SECURITY FIX: Validate authorization before declining request
        // IgnoreQueryFilters: request may be in a different company than current tenant
        var r = await _db.TimeOffRequests.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id);
        if (r == null)
        {
            LogTimeOffRequestNotFound(_logger, id);
            return RedirectToPage();
        }

        // Get current user and validate they have access to this request's company
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            LogInvalidNameIdentifierClaim(_logger);
            Error = _localizer["Error_AuthenticationError"];
            return RedirectToPage();
        }

        var currentUser = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == currentUserId);
        if (currentUser == null)
        {
            return new JsonResult(new { success = false, message = "User not found" }) { StatusCode = 403 };
        }
        var hasAccess = await ValidateAccessToRequestAsync(currentUser, r.CompanyId);
        if (!hasAccess)
        {
            LogSecurityUnauthorizedAction(_logger, currentUserId, currentUser.Role, "decline", "time off", id, r.CompanyId);
            Error = _localizer["Error_NoPermissionDeclineRequest"];
            await OnGetAsync();
            return Page();
        }

        // ✅ CONCURRENCY FIX: Check status is still Pending before declining
        if (r.Status != RequestStatus.Pending)
        {
            LogConcurrencyAlreadyProcessed(_logger, currentUserId, "decline", "time off", id, r.Status);
            Error = _localizer["Error_RequestAlreadyProcessed"];
            await OnGetAsync();
            return Page();
        }

        r.Status = RequestStatus.Declined;
        {
            var saveResult = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                () => _db.SaveChangesAsync(), "TimeOffRequest", id);
            if (!saveResult.Success)
            {
                Error = _localizer["Error_ConcurrencyConflict"];
                return RedirectToPage();
            }
        }

        // PT-25a: one audit row for the decision, once it is saved.
        await AuditTimeOffDecisionAsync(currentUserId, "TimeOffRequestDeclined", "Declined", r);

        // Send notification to user
        await _notificationService.CreateTimeOffNotificationAsync(r.UserId, RequestStatus.Declined, r.StartDate, r.EndDate, r.Id);

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostApproveSwapAsync(int id)
    {
        // SECURITY: Only managers can approve swaps
        if (!await RequireManagerAccessAsync())
            return Forbid();

        // Hidden feature: a swap request cannot be decided while shift swaps are hidden, not even by a hand-made POST.
        if (await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService))
            return NotFound();

        // ✅ SECURITY FIX: Input validation
        if (id <= 0)
        {
            LogInvalidSwapRequestId(_logger, id);
            return RedirectToPage();
        }

        using var trx = await _db.Database.BeginTransactionAsync();

        // ✅ SECURITY FIX: Validate authorization before approving swap
        // IgnoreQueryFilters: request may be in a different company than current tenant
        var s = await _db.SwapRequests.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id);
        if (s == null)
        {
            LogSwapRequestNotFound(_logger, id);
            return RedirectToPage();
        }

        // Get current user and validate they have access to this request's company
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            LogInvalidNameIdentifierClaim(_logger);
            Error = _localizer["Error_AuthenticationError"];
            await trx.RollbackAsync();
            return RedirectToPage();
        }

        var currentUser = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == currentUserId);
        if (currentUser == null)
        {
            await trx.RollbackAsync();
            return new JsonResult(new { success = false, message = "User not found" }) { StatusCode = 403 };
        }
        var hasAccess = await ValidateAccessToRequestAsync(currentUser, s.CompanyId);
        if (!hasAccess)
        {
            LogSecurityUnauthorizedAction(_logger, currentUserId, currentUser.Role, "approve", "swap", id, s.CompanyId);
            Error = _localizer["Error_NoPermissionApproveRequest"];
            await trx.RollbackAsync();
            await OnGetAsync();
            return Page();
        }

        // ✅ CONCURRENCY FIX: Check status is still Pending before approving
        if (s.Status != RequestStatus.Pending)
        {
            LogConcurrencyAlreadyProcessed(_logger, currentUserId, "approve", "swap", id, s.Status);
            Error = _localizer["Error_RequestAlreadyProcessed"];
            await trx.RollbackAsync();
            await OnGetAsync();
            return Page();
        }

        // IgnoreQueryFilters: these entities may belong to a different company than current tenant
        var assign = await _db.ShiftAssignments.IgnoreQueryFilters().FirstOrDefaultAsync(a => a.Id == s.FromAssignmentId);
        if (assign == null) { s.Status = RequestStatus.Declined; await _concurrencyService.SaveWithConcurrencyHandlingAsync(() => _db.SaveChangesAsync(), "SwapRequest", id); await trx.CommitAsync(); await AuditSwapDecisionAsync(currentUserId, "SwapRequestDeclined", "Declined", s, null, "declined automatically: the shift is gone"); return RedirectToPage(); }

        var si = await _db.ShiftInstances.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == assign.ShiftInstanceId);
        if (si == null) { s.Status = RequestStatus.Declined; await _concurrencyService.SaveWithConcurrencyHandlingAsync(() => _db.SaveChangesAsync(), "SwapRequest", id); await trx.CommitAsync(); await AuditSwapDecisionAsync(currentUserId, "SwapRequestDeclined", "Declined", s, assign.ShiftInstanceId, "declined automatically: the shift is gone"); return RedirectToPage(); }

        var shiftType = await _db.ShiftTypes.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == si.ShiftTypeId);
        if (shiftType == null) { s.Status = RequestStatus.Declined; await _concurrencyService.SaveWithConcurrencyHandlingAsync(() => _db.SaveChangesAsync(), "SwapRequest", id); await trx.CommitAsync(); await AuditSwapDecisionAsync(currentUserId, "SwapRequestDeclined", "Declined", s, si.Id, "declined automatically: the shift type is gone"); return RedirectToPage(); }

        if (!s.ToUserId.HasValue) { s.Status = RequestStatus.Declined; await _concurrencyService.SaveWithConcurrencyHandlingAsync(() => _db.SaveChangesAsync(), "SwapRequest", id); await trx.CommitAsync(); await AuditSwapDecisionAsync(currentUserId, "SwapRequestDeclined", "Declined", s, si.Id, "declined automatically: nobody to swap with"); return RedirectToPage(); }

        var validation = await _assignmentService.ValidateShiftAssignmentAsync(s.ToUserId.Value, si.Id);
        if (!validation.CanAssign)
        {
            Error = _localizer["Error_CannotApproveSwap"] + ": " + string.Join(" ", validation.Errors.Select(e => e.Message));
            await trx.RollbackAsync();
            await OnGetAsync();
            return Page();
        }

        // Get original user for notification
        var originalUserId = assign.UserId;

        // Reassign. PT-18 review I-1: the row now belongs to the desk of the person who receives it (their home desk, the stamp the
        // live assign service writes), not the giver's desk.
        // SECURITY-AUDITED: SAFE — entity lookup by unique ID (the receiver); only the receiver's desk id is read, and it is
        // written onto the assignment of a swap request this manager is already authorized to approve.
        var receiver = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == s.ToUserId.Value);
        assign.UserId = s.ToUserId;
        if (receiver != null)
            assign.CompanyId = receiver.CompanyId;
        s.Status = RequestStatus.Approved;
        {
            var saveResult = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                () => _db.SaveChangesAsync(), "SwapRequest", id);
            if (!saveResult.Success)
            {
                Error = _localizer["Error_ConcurrencyConflict"];
                await trx.RollbackAsync();
                return RedirectToPage();
            }
        }
        await trx.CommitAsync();

        // PT-25a: one audit row for the decision, once it is committed.
        await AuditSwapDecisionAsync(currentUserId, "SwapRequestApproved", "Approved", s, si.Id);

        // FX-2: committed - the shift changed hands on the peers' Shifts grids (best effort). Round 3 (M-2): the person who GAVE the
        // shift up is no longer on the slot, so their desk's Overview / molecule's Chores are told explicitly.
        if (_shiftBroadcaster is not null)
            await _shiftBroadcaster.NotifyInstancesAndPeopleAsync(new[] { si.Id }, s.ToUserId,
                originalUserId.HasValue ? new[] { originalUserId.Value } : Array.Empty<int>(), ShiftChange.Updated);

        // Send notification to original user (if there was one)
        if (originalUserId.HasValue)
        {
            var localizedName = await _companyLocalizationService.ResolveShiftTypeNameAsync(
                shiftType, _tenantResolver.GetCurrentTenantId(),
                System.Globalization.CultureInfo.CurrentUICulture.Name);
            var shiftInfo = $"{localizedName} on {si.WorkDate:MMM dd, yyyy} ({shiftType.Start:HH:mm} - {shiftType.End:HH:mm})";
            await _notificationService.CreateSwapRequestNotificationAsync(originalUserId.Value, RequestStatus.Approved, shiftInfo, s.Id);
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeclineSwapAsync(int id)
    {
        // SECURITY: Only managers can decline swaps
        if (!await RequireManagerAccessAsync())
            return Forbid();

        // Hidden feature: a swap request cannot be decided while shift swaps are hidden, not even by a hand-made POST.
        if (await ShiftSwapVisibility.IsHiddenAsync(_featureFlagService))
            return NotFound();

        // ✅ SECURITY FIX: Input validation
        if (id <= 0)
        {
            LogInvalidSwapRequestId(_logger, id);
            return RedirectToPage();
        }

        // ✅ SECURITY FIX: Validate authorization before declining swap
        // IgnoreQueryFilters: request may be in a different company than current tenant
        var s = await _db.SwapRequests.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id);
        if (s == null)
        {
            LogSwapRequestNotFound(_logger, id);
            return RedirectToPage();
        }

        // Get current user and validate they have access to this request's company
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            LogInvalidNameIdentifierClaim(_logger);
            Error = _localizer["Error_AuthenticationError"];
            return RedirectToPage();
        }

        var currentUser = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == currentUserId);
        if (currentUser == null)
        {
            return new JsonResult(new { success = false, message = "User not found" }) { StatusCode = 403 };
        }
        var hasAccess = await ValidateAccessToRequestAsync(currentUser, s.CompanyId);
        if (!hasAccess)
        {
            LogSecurityUnauthorizedAction(_logger, currentUserId, currentUser.Role, "decline", "swap", id, s.CompanyId);
            Error = _localizer["Error_NoPermissionDeclineRequest"];
            await OnGetAsync();
            return Page();
        }

        // ✅ CONCURRENCY FIX: Check status is still Pending before declining
        if (s.Status != RequestStatus.Pending)
        {
            LogConcurrencyAlreadyProcessed(_logger, currentUserId, "decline", "swap", id, s.Status);
            Error = _localizer["Error_RequestAlreadyProcessed"];
            await OnGetAsync();
            return Page();
        }

        // Get shift information for notification before declining
        // IgnoreQueryFilters: all joined entities may be in a different company
        var shiftData = await (from sr in _db.SwapRequests.IgnoreQueryFilters()
                              join assign in _db.ShiftAssignments.IgnoreQueryFilters() on sr.FromAssignmentId equals assign.Id
                              join si in _db.ShiftInstances.IgnoreQueryFilters() on assign.ShiftInstanceId equals si.Id
                              join st in _db.ShiftTypes.IgnoreQueryFilters() on si.ShiftTypeId equals st.Id
                              where sr.Id == id
                              select new { assign.UserId, ShiftType = st, WorkDate = si.WorkDate, InstanceId = si.Id })
                              .FirstOrDefaultAsync();

        string? resolvedShiftInfo = null;
        int? resolvedUserId = null;
        if (shiftData != null)
        {
            var localizedName = await _companyLocalizationService.ResolveShiftTypeNameAsync(
                shiftData.ShiftType, _tenantResolver.GetCurrentTenantId(),
                System.Globalization.CultureInfo.CurrentUICulture.Name);
            resolvedShiftInfo = $"{localizedName} on {shiftData.WorkDate:MMM dd, yyyy} ({shiftData.ShiftType.Start:HH:mm} - {shiftData.ShiftType.End:HH:mm})";
            resolvedUserId = shiftData.UserId;
        }

        s.Status = RequestStatus.Declined;
        {
            var saveResult = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                () => _db.SaveChangesAsync(), "SwapRequest", id);
            if (!saveResult.Success)
            {
                Error = _localizer["Error_ConcurrencyConflict"];
                return RedirectToPage();
            }
        }

        // PT-25a: one audit row for the decision, once it is saved.
        await AuditSwapDecisionAsync(currentUserId, "SwapRequestDeclined", "Declined", s, shiftData?.InstanceId);

        // Send notification to user (if there was one)
        if (resolvedUserId.HasValue)
        {
            await _notificationService.CreateSwapRequestNotificationAsync(resolvedUserId.Value, RequestStatus.Declined, resolvedShiftInfo!, s.Id);
        }

        return RedirectToPage();
    }

    // ✅ Phase 18: Delete approved time-off (consolidated from Admin/TimeOff page)
    public async Task<IActionResult> OnPostDeleteTimeOffAsync(int id)
    {
        // SECURITY: Only managers can delete time-off requests
        if (!await RequireManagerAccessAsync())
            return Forbid();

        try
        {
            LogAdminAttemptDeleteTimeOff(_logger, id);

            // Get current user for validation
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(userIdClaim, out var currentUserId))
            {
                LogInvalidNameIdentifierClaim(_logger);
                Error = _localizer["Error_AuthenticationError"];
                return RedirectToPage();
            }

            // IgnoreQueryFilters: Owner/Director may be viewing a different company
            var currentUser = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == currentUserId);
            if (currentUser == null)
            {
                Error = _localizer["Error_UserNotFound"];
                return RedirectToPage();
            }

            // Load the time-off request and user for validation
            // IgnoreQueryFilters: request may be in a different company than current tenant
            var request = await _db.TimeOffRequests
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.Id == id);

            if (request == null)
            {
                LogTimeOffNotFoundForDelete(_logger, id);
                Error = _localizer["Error_TimeOffRequestNotFound"];
                await OnGetAsync();
                return Page();
            }

            var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == request.UserId);
            if (user == null)
            {
                Error = _localizer["Error_UserNotFound"];
                await OnGetAsync();
                return Page();
            }

            // Validate access to the request's company
            var hasAccess = await ValidateAccessToRequestAsync(currentUser, user.CompanyId);
            if (!hasAccess)
            {
                LogSecurityUnauthorizedDelete(_logger, currentUserId, currentUser.Role, id);
                Error = _localizer["Error_NoPermissionDeleteTimeOff"];
                await OnGetAsync();
                return Page();
            }

            if (request.Status != RequestStatus.Approved)
            {
                LogAttemptDeleteNonApproved(_logger, id, request.Status);
                Error = _localizer["Error_CanOnlyDeleteApprovedTimeOff"];
                await OnGetAsync();
                return Page();
            }

            // Check if time-off period has started
            if (request.StartDate <= DateOnly.FromDateTime(DateTime.Today))
            {
                LogAttemptDeleteAlreadyStarted(_logger, id);
                Error = _localizer["Error_CannotDeleteStartedTimeOff"];
                await OnGetAsync();
                return Page();
            }

            var userName = user.DisplayName;

            LogDeletingTimeOff(_logger, id, userName, request.StartDate, request.EndDate);

            // Remove the time-off request
            _db.TimeOffRequests.Remove(request);
            {
                var saveResult = await _concurrencyService.SaveWithConcurrencyHandlingAsync(
                    () => _db.SaveChangesAsync(), "TimeOffRequest", id);
                if (!saveResult.Success)
                {
                    Error = _localizer["Error_ConcurrencyConflict"];
                    return RedirectToPage();
                }
            }

            // PT-25a: one audit row for the delete, once it is committed (the request itself is gone; the row keeps what it was).
            await _auditLogService.TryLogUserActionAsync(currentUserId, new AuditEntry(
                "TimeOffRequestDeleted", "TimeOffRequest", request.Id,
                $"Deleted approved {AuditText.TimeOff(request.Type, request.StartDate, request.EndDate)} of {AuditText.Person(request.UserId, userName)}",
                SubjectUserId: request.UserId));

            // FX-2 round 3 (I-2): the leave chip left the person's row - tell the open calendars as soon as the delete is committed
            // (best effort, never throws), before the notification below which may.
            if (_shiftBroadcaster is not null)
                await _shiftBroadcaster.NotifyPersonAsync(request.UserId, request.StartDate, ShiftChange.Updated);

            // Notify the user that their time-off was deleted
            await _notificationService.CreateTimeOffDeletedNotificationAsync(
                userId: request.UserId,
                startDate: request.StartDate,
                endDate: request.EndDate);

            LogSuccessfullyDeletedTimeOff(_logger, id, userName);
            Message = string.Format(CultureInfo.CurrentCulture, _localizer["Success_TimeOffDeleted"], userName, request.StartDate.ToString("yyyy-MM-dd"), request.EndDate.ToString("yyyy-MM-dd"));

            return RedirectToPage();
        }
        catch (Exception ex)
        {
            LogErrorDeletingTimeOff(_logger, ex, id);
            Error = _localizer["Error_DeletingTimeOff"];
            await OnGetAsync();
            return Page();
        }
    }

    /// <summary>PT-25a: one audit row for a decision on a time-off request: who acted, on whose request, which dates.</summary>
    private async Task AuditTimeOffDecisionAsync(int actorUserId, string action, string verb, TimeOffRequest request)
    {
        var person = await AuditNameLookup.PersonAsync(_db, request.UserId, _logger);
        await _auditLogService.TryLogUserActionAsync(actorUserId, new AuditEntry(
            action, "TimeOffRequest", request.Id,
            $"{verb} {AuditText.TimeOff(request.Type, request.StartDate, request.EndDate)} of {person}",
            SubjectUserId: request.UserId));
    }

    /// <summary>PT-25a: one audit row for a decision on a swap request: who acted, who gives which shift to whom. The giver is the subject.</summary>
    private async Task AuditSwapDecisionAsync(int actorUserId, string action, string verb, SwapRequest swap, int? shiftInstanceId, string? note = null)
    {
        var what = await AuditNameLookup.SwapAsync(_db, swap.FromUserId, swap.ToUserId, shiftInstanceId, _logger);
        await _auditLogService.TryLogUserActionAsync(actorUserId, new AuditEntry(
            action, "SwapRequest", swap.Id, $"{verb} swap request: {what}{(note is null ? string.Empty : $" ({note})")}",
            SubjectUserId: swap.FromUserId));
    }

    /// <summary>
    /// Checks if the current user has ManagerHomeAccess grant (required for approve/decline/delete actions).
    /// </summary>
    private async Task<bool> RequireManagerAccessAsync()
    {
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var userId))
            return false;

        var hasGrant = await _grantService.HasGrantAsync(userId, "ManagerHomeAccess");
        if (!hasGrant)
        {
            LogManagerActionWithoutGrant(_logger, userId);
        }
        return hasGrant;
    }

    /// <summary>
    /// Validates that the current user has access to manage requests for the specified company.
    /// Grant-based authorization check (not role-based).
    /// </summary>
    private async Task<bool> ValidateAccessToRequestAsync(AppUser currentUser, int targetCompanyId)
    {
        var isAdmin = await _grantService.HasGrantAsync(currentUser.Id, "AdminAccess");
        if (isAdmin)
        {
            return true; // Admin has access to all companies
        }

        var directorCompanyIds = await _directorService.GetDirectorCompanyIdsAsync(currentUser.Id);
        if (directorCompanyIds.Contains(targetCompanyId))
        {
            return true; // Director has access to companies they manage
        }

        if (currentUser.CompanyId == targetCompanyId)
        {
            return true; // User has access to their own company
        }

        return false;
    }
}
