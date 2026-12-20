using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Security.Claims;

namespace ShiftManager.Pages.Api.Calendar;

/// <summary>
/// API endpoint for shadow refresh of Shifts calendar data.
/// Returns cell-level data for the current view without requiring full page reload.
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires [Authorize];
// assignments are filtered by molecule/jobType-scoped instanceIds; no cross-tenant data leak
[Authorize]
[IgnoreAntiforgeryToken]
public class GetShiftsDataModel : PageModel
{
    private readonly IShiftCalendarService _shiftCalendarService;
    private readonly IScopeFilterService _scopeFilterService;
    private readonly AppDbContext _db;
    private readonly ILogger<GetShiftsDataModel> _logger;
    private readonly ICompanyLocalizationService _companyLocalizationService;
    private readonly ITenantResolver _tenantResolver;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly IShiftTabService _tabService;

    public GetShiftsDataModel(
        IShiftCalendarService shiftCalendarService,
        IScopeFilterService scopeFilterService,
        AppDbContext db,
        ILogger<GetShiftsDataModel> logger,
        ICompanyLocalizationService companyLocalizationService,
        ITenantResolver tenantResolver,
        IStringLocalizer<SharedResources> localizer,
        IShiftTabService tabService)
    {
        _shiftCalendarService = shiftCalendarService;
        _scopeFilterService = scopeFilterService;
        _db = db;
        _logger = logger;
        _companyLocalizationService = companyLocalizationService;
        _tenantResolver = tenantResolver;
        _localizer = localizer;
        _tabService = tabService;
    }

    public async Task<IActionResult> OnGetAsync(
        [FromQuery] int moleculeId,
        [FromQuery] int? jobTypeId,
        [FromQuery] string startDate,
        [FromQuery] string endDate,
        [FromQuery] int? tab)
    {
        try
        {
            // Validate user
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var currentUserId))
            {
                return new JsonResult(new { success = false, message = "Not authenticated" }) { StatusCode = 401 };
            }

            // Validate dates
            if (!DateOnly.TryParse(startDate, out var start) || !DateOnly.TryParse(endDate, out var end))
            {
                return new JsonResult(new { success = false, message = "Invalid date format" }) { StatusCode = 400 };
            }

            // Validate scope parameters (jobTypeId is nullable for Tech molecules)
            if (moleculeId <= 0 || (jobTypeId.HasValue && jobTypeId.Value <= 0))
            {
                return new JsonResult(new { success = false, message = "Invalid scope parameters" }) { StatusCode = 400 };
            }

            // SECURITY: the molecule must be one the Shifts page offers this caller (their own active desk's molecule
            // included), inside the caller's Project — FX-1 (C41). The old own-company fallback is part of that rule now.
            var hasAccess = await _scopeFilterService.ValidateScopeAccessAsync("molecule", moleculeId, "shifts");
            if (!hasAccess)
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to access shifts for molecule {MoleculeId} outside their scope",
                    currentUserId, moleculeId);
                return new JsonResult(new { success = false, message = "Access denied" }) { StatusCode = 403 };
            }

            // Get company IDs for molecule scope
            var companyIds = await _scopeFilterService.ResolveCompanyIdsForScopeAsync("molecule", moleculeId);

            // Fetch users, instances, and overlays
            var users = await _shiftCalendarService.GetUsersForCalendarAsync(moleculeId, jobTypeId);
            var instances = await _shiftCalendarService.GetShiftInstancesAsync(moleculeId, jobTypeId, start, end);
            var overlays = await _shiftCalendarService.GetOverlaysAsync(moleculeId, start, end);

            // Tab (לשונית): keep the shadow refresh aligned with the server render — filter instances to the
            // active tab's effective shift-type set via the ShiftTabShiftType join. Semantics match the page:
            //   tab omitted / tab==0            → "All": no restriction.
            //   real tab with selection         → its shift types ∪ its categories' shift types ∪ shared/HOME/OFFLINE (PF7).
            //   real tab ticking nothing        → all job-type shifts (no restriction).
            //   UNKNOWN / deleted / hidden / foreign id → graceful fallback: return ALL data (never match-nothing) so a
            //                                     peer whose tab was deleted mid-session doesn't blank (CON-4).
            // NOTE: `instances` is already materialized above, so i.ShiftType.IsHome/IsOffline are LINQ-to-objects
            // here (not an EF projection) — safe to use directly.
            if (tab.HasValue && tab.Value != 0)
            {
                // Validate the tab belongs to THIS (molecule, jobtype) — a same-molecule/other-jobtype tab id
                // would otherwise apply the wrong shift-type set to jobtype-scoped instances. Unknown → fall
                // through to no filter (graceful, never match-nothing; molecule-scoped either way).
                // L9: a HIDDEN tab (IsActive false) counts as unknown here, as it does on the Shifts page (the strip omits it and the
                // page falls back to All): the data of All, not the hidden tab's selection.
                var tabExists = await _db.ShiftTabs.IgnoreQueryFilters()
                    .AnyAsync(t => t.Id == tab.Value && t.MoleculeId == moleculeId && t.JobTypeId == jobTypeId && t.IsActive);
                if (tabExists)
                {
                    var tabShiftTypeIds = await _tabService.GetShiftTypeIdsForTabAsync(tab.Value);
                    var tabCategoryIds = await _tabService.GetCategoryIdsForTabAsync(tab.Value);
                    if (tabShiftTypeIds.Count > 0 || tabCategoryIds.Count > 0)
                    {
                        // What the tab shows = its ticked shift types + the shift types of its ticked categories (the page's own rule, once,
                        // in the tab map); a tab that ticks only a category has no explicit ids, so the explicit set alone would show nothing.
                        var shownOnTab = ShiftCalendarQueries.ShiftTypeIdsOnTab(
                            await _tabService.GetShiftTypeTabMapAsync(moleculeId, jobTypeId), tab.Value);
                        // null-jobtype "shared" clause gated on jobTypeId so a Tech calendar (all shifts
                        // null-jobtype) honors the explicit set instead of showing everything (matches page render).
                        instances = instances.Where(i => i.ShiftType != null &&
                            (shownOnTab.Contains(i.ShiftTypeId)
                             || (jobTypeId.HasValue && i.ShiftType.JobTypeId == null)
                             || i.ShiftType.IsHome || i.ShiftType.IsOffline))
                            .ToList();
                    }
                    // nothing ticked (no shift types, no categories) → no filter (all)
                }
                // unknown tab → no filter (graceful fallback)
            }

            // C-07 OPTIMIZED: Batch-load all capacities in 2 queries instead of N+1 per instance
            var capacities = await _shiftCalendarService.GetCapacitiesBatchAsync(moleculeId, jobTypeId, start, end);

            // Get assignments for these instances using projection (avoid loading full User entity)
            var instanceIds = instances.Select(i => i.Id).ToList();
            var assignments = await _db.ShiftAssignments
                .IgnoreQueryFilters()
                .Where(sa => instanceIds.Contains(sa.ShiftInstanceId))
                .Select(sa => new
                {
                    sa.ShiftInstanceId,
                    sa.UserId,
                    UserDisplayName = sa.User != null ? sa.User.DisplayName : null
                })
                .ToListAsync();

            var assignmentsByInstance = assignments
                .GroupBy(a => a.ShiftInstanceId)
                .ToDictionary(g => g.Key, g => g.ToList());

            // Pre-compute localized shift type names
            var companyId = _tenantResolver.GetCurrentTenantId();
            var culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
            var shiftTypeNames = new Dictionary<int, string>();
            foreach (var st in instances.Select(i => i.ShiftType).Where(st => st != null).DistinctBy(st => st.Id))
            {
                shiftTypeNames[st.Id] = await _companyLocalizationService.ResolveShiftTypeNameAsync(st, companyId, culture);
            }

            // Transform to cell data — no per-instance queries needed
            var cells = new List<object>();
            foreach (var instance in instances)
            {
                // Use batch-loaded capacity; fall back to instance's StaffingRequired
                var capacity = capacities.GetValueOrDefault(
                    (instance.ShiftTypeId, instance.WorkDate),
                    instance.StaffingRequired);

                var instanceAssignments = assignmentsByInstance.GetValueOrDefault(instance.Id) ?? new();

                cells.Add(new
                {
                    shiftInstanceId = instance.Id,
                    shiftTypeId = instance.ShiftTypeId,
                    shiftTypeName = shiftTypeNames.GetValueOrDefault(instance.ShiftTypeId, instance.ShiftType?.Name ?? "Unknown"),
                    date = instance.WorkDate.ToString("yyyy-MM-dd"),
                    capacity,
                    assignedCount = instanceAssignments.Count(a => a.UserId.HasValue),
                    assignments = instanceAssignments
                        .Where(a => a.UserId.HasValue)
                        .Select(a => new
                        {
                            userId = a.UserId,
                            userName = a.UserDisplayName ?? "Unknown"
                        })
                        .ToList()
                });
            }

            // Transform overlays (enriched with named items)
            var userOverlays = overlays.Select(kvp => new
            {
                userId = kvp.Key.UserId,
                date = kvp.Key.Date.ToString("yyyy-MM-dd"),
                hasVacation = kvp.Value.HasVacation,
                hasChore = kvp.Value.HasChore,
                hasOnDuty = kvp.Value.HasOnDuty,
                otherShifts = kvp.Value.OtherShifts,
                choreItems = kvp.Value.ChoreItems.Select(c => new { name = c.Name, color = c.Color }).ToList(),
                onDutyItems = kvp.Value.OnDutyItems.Select(d => new { name = d.Name, color = d.Color }).ToList()
            }).ToList();

            _logger.LogDebug("GetShiftsData: Returned {CellCount} cells for molecule {MoleculeId}, job {JobTypeId}",
                cells.Count, moleculeId, jobTypeId);

            return new JsonResult(new
            {
                success = true,
                data = new
                {
                    cells,
                    overlays = userOverlays,
                    users = users.Select(u => new { id = u.Id, name = u.DisplayName }).ToList(),
                    timestamp = DateTime.UtcNow.ToString("o")
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in GetShiftsData");
            return new JsonResult(
                ShiftManager.Models.ApiErrorResponse.Create(
                    "ERROR_CALENDAR_GET_SHIFTS_FAILED",
                    _localizer["Error_CalendarApi_GetShiftsFailed"].Value)
                .WithCorrelationId(HttpContext.TraceIdentifier))
            { StatusCode = 500 };
        }
    }
}
