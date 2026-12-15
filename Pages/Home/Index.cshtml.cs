using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace ShiftManager.Pages.Home
{
    [Authorize]
    public class IndexModel : PageModel
    {
        private readonly AppDbContext _context;
        private readonly ICompanyContext _companyContext;
        private readonly IGrantService _grantService;
        private readonly ILogger<IndexModel> _logger;
        private readonly IWhoIsOnShiftService _whoIsOnShiftService;
        private readonly IAnnouncementService _announcementService;
        private readonly ICompanyLocalizationService _names;
        private readonly ITenantResolver _tenantResolver;

        public IndexModel(AppDbContext context, ICompanyContext companyContext, IGrantService grantService, ILogger<IndexModel> logger, IWhoIsOnShiftService whoIsOnShiftService, IAnnouncementService announcementService, ICompanyLocalizationService names, ITenantResolver tenantResolver)
        {
            _context = context;
            _companyContext = companyContext;
            _grantService = grantService;
            _logger = logger;
            _whoIsOnShiftService = whoIsOnShiftService;
            _announcementService = announcementService;
            _names = names;
            _tenantResolver = tenantResolver;
        }

        // Common properties (all users)
        public ShiftAssignment? NextShift { get; set; }

        /// <summary>The next shift's type name for the badge. PT-12b: in the viewer's language (see LoadCommonDataAsync).</summary>
        public string? NextShiftName { get; set; }
        public int UnreadNotificationsCount { get; set; }
        public List<UserNotification> RecentNotifications { get; set; } = new();
        public int ShiftsThisWeek { get; set; }
        public int DaysWithShiftsThisWeek { get; set; }
        public int OfflineDaysThisWeek { get; set; }
        public int VacationDaysThisWeek { get; set; }

        // Employee properties
        public int PendingRequestsCount { get; set; }
        public int ApprovedRequestsCount { get; set; }
        public int DeclinedRequestsCount { get; set; }

        // Manager properties
        public int UnassignedShiftsCount { get; set; }
        public int UnderstaffedDaysCount { get; set; }
        public int PendingTimeOffCount { get; set; }
        public int PendingSwapsCount { get; set; }

        // Director/Owner properties
        public int TotalCompaniesCount { get; set; }
        public int ActiveCompaniesCount { get; set; }

        // ✅ PHASE 18: Owner analytics summary properties
        public int TotalUsersCount { get; set; }
        public int TotalShiftsThisMonth { get; set; }
        public double AverageStaffingRate { get; set; }

        // User info
        public bool IsAdmin { get; set; }
        public bool IsDirector { get; set; }
        public bool IsOwner { get; set; }
        public string UserName { get; set; } = "";
        public string FirstName { get; set; } = "";

        // Company announcements — carried over from the legacy "/" landing so the consolidated Home
        // (now the only landing under the domain-hub nav) doesn't lose them.
        public List<Announcement> RecentAnnouncements { get; set; } = new();

        public async Task OnGetAsync()
        {
            UserName = User.FindFirst(ClaimTypes.Name)?.Value ?? "";
            // GivenName claim is populated from user.PreferredName ?? first-token-of-DisplayName
            // by GriffinService.BuildPrincipalFromClaimsAsync. Splitting UserName is the fallback
            // for non-Griffin auth paths that don't emit GivenName.
            var given = User.FindFirst(ClaimTypes.GivenName)?.Value;
            FirstName = !string.IsNullOrWhiteSpace(given)
                ? given
                : (UserName.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? UserName);

            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(userIdClaim, out var userId))
            {
                _logger.LogWarning("Invalid or missing NameIdentifier claim on {Page}", "Home/Index");
                Response.Redirect("/Auth/Login");
                return;
            }

            // Grant-based access checks (never use User.IsInRole)
            IsAdmin = await _grantService.HasGrantAsync(userId, "AccessAdminNavigation");
            IsDirector = await _grantService.HasGrantAsync(userId, "DirectorHubAccess");
            IsOwner = await _grantService.HasGrantAsync(userId, "AdminAccess");

            var companyId = _companyContext.GetCompanyIdOrThrow();

            var now = DateTime.UtcNow;
            var today = DateOnly.FromDateTime(DateTime.Today);
            var startOfWeek = today.AddDays(-(int)DateTime.Today.DayOfWeek);
            var endOfWeek = startOfWeek.AddDays(7);

            // Common data for all users
            await LoadCommonDataAsync(userId, companyId, today, startOfWeek, endOfWeek);

            // PT-15 fix (M-2): the manager card is about the VIEWED desk (the switcher-aware resolver), not the home claim desk; the
            // employee card and the common data keep the claim desk, as before.
            var viewedDeskId = _tenantResolver.GetCurrentTenantId();

            // Role-specific data
            if (!IsAdmin)
            {
                await LoadEmployeeDataAsync(userId, companyId);
            }
            else if (IsAdmin && !IsDirector)
            {
                await LoadManagerDataAsync(viewedDeskId, today);
            }
            else if (IsDirector)
            {
                await LoadDirectorDataAsync(viewedDeskId, today, userId);
            }

            // Active company announcements (everyone) — preserved from the legacy landing.
            RecentAnnouncements = await _announcementService.GetActiveAnnouncementsAsync(userId);
        }

        internal async Task LoadCommonDataAsync(int userId, int companyId, DateOnly today, DateOnly startOfWeek, DateOnly endOfWeek)
        {
            // Phase 2C: Parallelize independent queries using Task.WhenAll
            // PT-13a (PD-1, Q5 = A): "my shifts" are the person's own assignments, any desk, read by the person.
            // The viewed/home desk is NOT a filter here: ShiftInstance.CompanyId is provenance (the desk that created
            // the molecule-wide row), and the tenant filter on the required ShiftInstance navigation used to drop every
            // shift on an instance stamped with another desk.
            var nextShiftTask = PersonShiftQueries.AssignmentsOf(_context, userId)
                .Include(sa => sa.ShiftInstance)
                    .ThenInclude(si => si.ShiftType)
                .Include(sa => sa.User)
                .Where(sa => sa.ShiftInstance.WorkDate >= today)
                .OrderBy(sa => sa.ShiftInstance.WorkDate)
                .FirstOrDefaultAsync();

            // A user owns all their notifications regardless of which company generated them.
            // Filtering by CompanyId would silently drop notifications from secondary companies
            // for multi-company members — consistent with bell widget and NotificationCenter.
            var notificationsTask = _context.UserNotifications
                .Where(n => n.UserId == userId)
                .OrderByDescending(n => n.CreatedAt)
                .Take(5)
                .ToListAsync();

            var weekShiftsTask = PersonShiftQueries.AssignmentsOf(_context, userId)
                .Include(sa => sa.ShiftInstance)
                    .ThenInclude(si => si.ShiftType)
                .Where(sa => sa.ShiftInstance.WorkDate >= startOfWeek && sa.ShiftInstance.WorkDate < endOfWeek)
                .ToListAsync();

            // Wait for all queries to complete in parallel
            await Task.WhenAll(nextShiftTask, notificationsTask, weekShiftsTask);

            // Extract results
            NextShift = nextShiftTask.Result;
            // PT-12b: the badge names the shift type in the viewer's language, resolved for the VIEWED desk (an override a desk
            // set reads under that desk's tenant; the instance's stamp is provenance, not the desk being looked at).
            NextShiftName = NextShift?.ShiftInstance?.ShiftType is { } nextType
                ? await _names.ResolveShiftTypeNameAsync(nextType, _tenantResolver.GetCurrentTenantId(), CultureInfo.CurrentUICulture.Name)
                : null;
            var notifications = notificationsTask.Result;
            var weekShifts = weekShiftsTask.Result;

            RecentNotifications = notifications;
            UnreadNotificationsCount = notifications.Count(n => !n.IsRead);

            // Set-based classification: each of the 7 week days lands in exactly ONE disjoint
            // bucket (real shift / vacation / offline) by precedence. A day can carry BOTH an
            // approved vacation AND a HOME shift (HOME shifts are materialized from approved
            // TimeOffRequests — see ShiftAssignment.SourceTimeOffRequestId), so computing offline
            // via subtraction (7 - shifts - vacation) would double-count that day and could go
            // negative. HOME/OFFLINE are presence statuses, not real shifts, so they never claim
            // the shiftDay bucket.
            var weekDays = Enumerable.Range(0, 7).Select(i => startOfWeek.AddDays(i)).ToList();
            // Pre-computed as plain locals (not indexed inline) because EF Core compiles the
            // .Where() below into an expression tree, and the '^'/indexer Range syntax is not
            // legal inside an expression tree (CS8790/CS8791).
            var weekFirstDay = weekDays[0];
            var weekLastDay = weekDays[^1];

            var shiftDays = weekShifts
                .Where(sa => sa.ShiftInstance.ShiftType != null
                          && !sa.ShiftInstance.ShiftType.IsHome && !sa.ShiftInstance.ShiftType.IsOffline)
                .Select(sa => sa.ShiftInstance.WorkDate)
                .ToHashSet();

            // Approved vacation requests overlapping this week — fresh query scoped to the common
            // path. The TimeOffRequests reference in LoadEmployeeDataAsync is employee-only and has
            // no date filter, so it isn't reusable here.
            var approvedVac = await _context.TimeOffRequests
                .Where(r => r.UserId == userId && r.CompanyId == companyId && r.Status == RequestStatus.Approved
                         && r.StartDate <= weekLastDay && r.EndDate >= weekFirstDay)
                .Select(r => new { r.StartDate, r.EndDate })
                .ToListAsync();

            // Precedence: a real shift beats an overlapping vacation on the same day.
            var vacationDays = weekDays
                .Where(d => !shiftDays.Contains(d) && approvedVac.Any(v => v.StartDate <= d && v.EndDate >= d))
                .ToHashSet();

            ShiftsThisWeek = weekShifts.Count(sa => sa.ShiftInstance.ShiftType != null
                && !sa.ShiftInstance.ShiftType.IsHome && !sa.ShiftInstance.ShiftType.IsOffline);
            DaysWithShiftsThisWeek = shiftDays.Count;
            VacationDaysThisWeek = vacationDays.Count;
            OfflineDaysThisWeek = weekDays.Count(d => !shiftDays.Contains(d) && !vacationDays.Contains(d));
        }

        private async Task LoadEmployeeDataAsync(int userId, int companyId)
        {
            // My requests stats
            var requests = await _context.TimeOffRequests
                .Where(r => r.UserId == userId && r.CompanyId == companyId)
                .ToListAsync();

            PendingRequestsCount = requests.Count(r => r.Status == RequestStatus.Pending);
            ApprovedRequestsCount = requests.Count(r => r.Status == RequestStatus.Approved);
            DeclinedRequestsCount = requests.Count(r => r.Status == RequestStatus.Declined);
        }

        internal async Task LoadManagerDataAsync(int companyId, DateOnly today)
        {
            var next30Days = today.AddDays(30);

            // Phase 2C: Parallelize independent queries using Task.WhenAll
            // PT-15 (PD-1): the desk's shifts are the instances of the assignments stamped with the desk (plus never-staffed
            // instances stamped with it). ShiftInstance.CompanyId is provenance, so comparing the instance's desk with the
            // assignment's desk counted a shift as unassigned whenever the two differed.
            var shiftsInPeriodTask = PersonShiftQueries.InstancesOfDesks(_context, new[] { companyId }, today, next30Days.AddDays(-1))
                .Include(si => si.ShiftType)
                .ToListAsync();

            var pendingTimeOffTask = _context.TimeOffRequests
                .Where(r => r.CompanyId == companyId && r.Status == RequestStatus.Pending)
                .CountAsync();

            var pendingSwapsTask = _context.SwapRequests
                .Where(r => r.CompanyId == companyId && r.Status == RequestStatus.Pending)
                .CountAsync();

            // Wait for all queries to complete in parallel
            await Task.WhenAll(shiftsInPeriodTask, pendingTimeOffTask, pendingSwapsTask);

            // Extract results
            var shiftsInPeriod = shiftsInPeriodTask.Result;
            PendingTimeOffCount = pendingTimeOffTask.Result;
            PendingSwapsCount = pendingSwapsTask.Result;

            // "Assigned" is the whole instance's filled slots (all desks): a shared molecule-wide instance is staffed when
            // all of its slots are, not when the viewed desk's own rows reach StaffingRequired. Counts only.
            var assignmentsByShift = await PersonShiftQueries.FilledSlotCountsAsync(_context, shiftsInPeriod.Select(si => si.Id).ToList());

            UnassignedShiftsCount = shiftsInPeriod.Count(si =>
            {
                var assigned = assignmentsByShift.GetValueOrDefault(si.Id, 0);
                return assigned < si.StaffingRequired;
            });

            UnderstaffedDaysCount = shiftsInPeriod
                .Where(si =>
                {
                    var assigned = assignmentsByShift.GetValueOrDefault(si.Id, 0);
                    return assigned < si.StaffingRequired;
                })
                .Select(si => si.WorkDate)
                .Distinct()
                .Count();
        }

        /// <summary>
        /// PRG handler: saves the user's monitored shift selection for the Who-Is-On-Shift widget.
        /// Gated to EditArea or AdminAccess grant holders; silently redirects others.
        /// </summary>
        public async Task<IActionResult> OnPostSaveMonitoredShiftsAsync(List<int>? shiftTypeIds)
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(userIdClaim, out var userId))
                return RedirectToPage();

            var hasEditArea = await _grantService.HasGrantAsync(userId, "EditArea");
            var hasEditMolecule = await _grantService.HasGrantAsync(userId, "EditMolecule");
            var hasAdminAccess = await _grantService.HasGrantAsync(userId, "AdminAccess");
            if (!hasEditArea && !hasEditMolecule && !hasAdminAccess)
                return RedirectToPage();

            await _whoIsOnShiftService.SaveSelectedShiftsAsync(userId, shiftTypeIds ?? new List<int>());
            return RedirectToPage();
        }

        private async Task LoadDirectorDataAsync(int companyId, DateOnly today, int userId)
        {
            // Load manager data first
            await LoadManagerDataAsync(companyId, today);

            // Companies overview (for Directors/Owners)
            if (IsOwner)
            {
                var startOfMonth = new DateOnly(today.Year, today.Month, 1);
                var endOfMonth = startOfMonth.AddMonths(1);

                // SECURITY-AUDITED: IgnoreQueryFilters() below are SAFE — Owner-only analytics (gated by IsOwner check); aggregate counts only, no sensitive data
                // Phase 2C: Parallelize Owner analytics queries
                var totalCompaniesTask = _context.Companies.CountAsync();
                var totalUsersTask = _context.Users
                    .IgnoreQueryFilters()
                    .Where(u => u.IsActive)
                    .CountAsync();
                var totalShiftsTask = _context.ShiftInstances
                    .IgnoreQueryFilters()
                    .Where(si => si.WorkDate >= startOfMonth && si.WorkDate < endOfMonth)
                    .CountAsync();
                var shiftsThisMonthTask = _context.ShiftInstances
                    .IgnoreQueryFilters()
                    .Where(si => si.WorkDate >= startOfMonth && si.WorkDate < endOfMonth)
                    .ToListAsync();
                var assignmentsThisMonthTask = _context.ShiftAssignments
                    .IgnoreQueryFilters()
                    .Where(sa => sa.ShiftInstance.WorkDate >= startOfMonth && sa.ShiftInstance.WorkDate < endOfMonth)
                    .GroupBy(sa => sa.ShiftInstanceId)
                    .Select(g => new { ShiftInstanceId = g.Key, Count = g.Count() })
                    .ToListAsync();

                // Wait for all queries to complete in parallel
                await Task.WhenAll(totalCompaniesTask, totalUsersTask, totalShiftsTask, shiftsThisMonthTask, assignmentsThisMonthTask);

                // Extract results
                TotalCompaniesCount = totalCompaniesTask.Result;
                ActiveCompaniesCount = TotalCompaniesCount;
                TotalUsersCount = totalUsersTask.Result;
                TotalShiftsThisMonth = totalShiftsTask.Result;
                var shiftsThisMonth = shiftsThisMonthTask.Result;
                var assignmentsThisMonth = assignmentsThisMonthTask.Result;

                var assignmentDict = assignmentsThisMonth.ToDictionary(a => a.ShiftInstanceId, a => a.Count);

                if (shiftsThisMonth.Any())
                {
                    var totalRequired = shiftsThisMonth.Sum(s => s.StaffingRequired);
                    var totalAssigned = shiftsThisMonth.Sum(s => assignmentDict.GetValueOrDefault(s.Id, 0));
                    AverageStaffingRate = totalRequired > 0 ? (totalAssigned / (double)totalRequired) * 100 : 100;
                }
                else
                {
                    AverageStaffingRate = 100;
                }
            }
            else
            {
                // Directors see companies they manage
                var directorCompanyIds = await _context.DirectorCompanies
                    .Where(dc => dc.UserId == userId && !dc.IsDeleted)
                    .Select(dc => dc.CompanyId)
                    .ToListAsync();

                TotalCompaniesCount = directorCompanyIds.Count;
                ActiveCompaniesCount = TotalCompaniesCount; // All assigned companies are considered active
            }
        }
    }
}
