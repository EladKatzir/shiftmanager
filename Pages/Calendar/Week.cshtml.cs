using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.ViewModels;
using ShiftManager.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Localization;
using ShiftManager.Resources;
using System.Globalization;
using System.Security.Claims;

namespace ShiftManager.Pages.Calendar;

/// <summary>
/// ✅ PHASE 20: Weekly calendar view - Read-only unified view of shifts, chores, and on-duty
/// ✅ A-018: Scope switcher integration for filtering by mine/company/molecule/area
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires [Authorize];
// OnDuty is global by design; data is re-scoped via scope switcher
[Authorize]
public class WeekModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly ICompanyContext _companyContext;
    private readonly ILogger<WeekModel> _logger;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly IDirectorService _directorService;
    private readonly IUserPreferenceService _userPreferenceService;
    private readonly IChoreService _choreService;
    private readonly IScopeFilterService _scopeFilterService;
    private readonly IGrantService _grantService;
    private readonly ILocalizationService _localization;
    private readonly ICompanyLocalizationService _companyLocalizationService;
    private readonly ITenantResolver _tenantResolver;

    public WeekModel(
        AppDbContext db,
        ICompanyContext companyContext,
        ILogger<WeekModel> logger,
        IStringLocalizer<SharedResources> localizer,
        IDirectorService directorService,
        IUserPreferenceService userPreferenceService,
        IChoreService choreService,
        IScopeFilterService scopeFilterService,
        IGrantService grantService,
        ILocalizationService localization,
        ICompanyLocalizationService companyLocalizationService,
        ITenantResolver tenantResolver)
    {
        _db = db;
        _companyContext = companyContext;
        _logger = logger;
        _localizer = localizer;
        _directorService = directorService;
        _userPreferenceService = userPreferenceService;
        _choreService = choreService;
        _scopeFilterService = scopeFilterService;
        _grantService = grantService;
        _localization = localization;
        _companyLocalizationService = companyLocalizationService;
        _tenantResolver = tenantResolver;
    }

    public DateOnly CurrentWeekStart { get; set; }
    public (DateOnly WeekStart, string Label) Previous { get; set; }
    public (DateOnly WeekStart, string Label) Next { get; set; }
    public List<DayVM> Days { get; set; } = new();
    public bool ShowMyItemsOnly { get; set; }
    public int CurrentUserId { get; set; }

    // ✅ PHASE 20: Dropdown data for quick-add functionality
    public List<AppUser> EligibleAssignees { get; set; } = new();
    public List<OnDutyTypeConfig> CustomOnDutyTypes { get; set; } = new();

    // ✅ PHASE 7: Calendar header contextual metrics
    public int VisibleShiftCount { get; set; }
    public int VisibleChoreCount { get; set; }
    public int VisibleOnDutyCount { get; set; }
    public int TotalItemCount { get; set; }
    public int PendingItemsCount { get; set; }
    public double CoveragePercent { get; set; }

    // Grant-based access flag (set in OnGetAsync)
    public bool HasAdminAccess { get; set; }

    public class DayVM
    {
        public DateOnly Date { get; set; }
        public string DayName { get; set; } = "";
        public List<CalendarItemViewModel> Items { get; set; } = new();
    }

    public async Task OnGetAsync(int? year, int? month, int? day)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var target = today;

        // Validate and parse date parameters with proper boundary handling
        if (year.HasValue && month.HasValue && day.HasValue)
        {
            target = TryCreateValidDate(year.Value, month.Value, day.Value) ?? today;
        }

        // Find Sunday of week
        int daysFromSunday = (int)target.DayOfWeek; // Sunday = 0
        var weekStart = target.AddDays(-daysFromSunday);
        CurrentWeekStart = weekStart;

        Previous = (weekStart.AddDays(-7), _localization.FormatMediumDate(weekStart.AddDays(-7)));
        Next = (weekStart.AddDays(7), _localization.FormatMediumDate(weekStart.AddDays(7)));

        // Get current user
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            _logger.LogError("Invalid or missing NameIdentifier claim");
            return;
        }
        CurrentUserId = currentUserId;

        // Grant-based access check (never use User.IsInRole)
        HasAdminAccess = await _grantService.HasGrantAsync(currentUserId, "AccessAdminNavigation");

        // ✅ A-018: Get scope from URL/cookie and resolve company IDs for filtering
        var (scopeType, scopeId) = _scopeFilterService.GetCurrentScope("shifts");
        
        // Validate user has access to the requested scope
        if (!await _scopeFilterService.ValidateScopeAccessAsync(scopeType, scopeId, "shifts"))
        {
            _logger.LogWarning("User {UserId} does not have access to scope {ScopeType}", currentUserId, scopeType);
            scopeType = "company";
            scopeId = null;
        }

        // Resolve scope to company IDs for data filtering
        var companyIds = await _scopeFilterService.ResolveCompanyIdsForScopeAsync(scopeType, scopeId);
        
        // Handle edge case: no companies for scope
        if (!companyIds.Any())
        {
            var fallbackCompanyId = _companyContext.CompanyId;
            if (fallbackCompanyId.HasValue && fallbackCompanyId.Value > 0)
            {
                companyIds = new List<int> { fallbackCompanyId.Value };
            }
        }

        // Determine if we should filter to current user only
        ShowMyItemsOnly = _scopeFilterService.ShouldFilterToCurrentUserOnly(scopeType);

        _logger.LogInformation("✅ A-018: Week calendar for User {UserId}, Scope={Scope}, CompanyIds=[{CompanyIds}], ShowMyItemsOnly={ShowMyItemsOnly}",
            currentUserId, scopeType, string.Join(",", companyIds), ShowMyItemsOnly);

        // Build 7-day list
        var dates = Enumerable.Range(0, 7).Select(i => weekStart.AddDays(i)).ToList();

        // ✅ A-018: Load calendar items using scope-filtered company IDs
        var shifts = await LoadShiftsAsync(companyIds, dates, currentUserId);
        var chores = await LoadChoresAsync(companyIds, dates, currentUserId);
        var onDuties = await LoadOnDutiesAsync(companyIds, dates, currentUserId);

        // Combine all items
        var allItems = new List<CalendarItemViewModel>();
        allItems.AddRange(shifts);
        allItems.AddRange(chores);
        allItems.AddRange(onDuties);

        // Apply "My Items Only" filter if enabled
        if (ShowMyItemsOnly)
        {
            allItems = allItems.Where(item => item.IsCurrentUser).ToList();
        }

        // Group items by date
        var itemsByDate = allItems.GroupBy(item => item.Date)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Build day list with day names
        foreach (var date in dates)
        {
            Days.Add(new DayVM
            {
                Date = date,
                DayName = date.ToString("dddd", CultureInfo.CurrentCulture),
                Items = itemsByDate.ContainsKey(date) ? itemsByDate[date] : new List<CalendarItemViewModel>()
            });
        }

        // ✅ PHASE 7: Calculate header metrics after Days population
        CalculateHeaderMetrics();

        // ✅ PHASE 20: Load dropdown data for quick-add (users with AccessAdminNavigation grant)
        if (HasAdminAccess)
        {
            EligibleAssignees = await _choreService.GetEligibleAssigneesAsync();

            // OnDutyTypeConfig is global - no company filter needed
            CustomOnDutyTypes = await _db.OnDutyTypeConfigs
                .Where(t => t.IsActive)
                .OrderBy(t => t.TypeValue)
                .ToListAsync();
        }
    }

    /// <summary>
    /// ✅ A-018: Load shifts for multiple company IDs (scope-aware)
    /// </summary>
    private async Task<List<CalendarItemViewModel>> LoadShiftsAsync(List<int> companyIds, List<DateOnly> dates, int currentUserId)
    {
        var items = new List<CalendarItemViewModel>();

        if (!companyIds.Any())
            return items;

        // PT-15 (PD-1): a desk's shifts are the assignments stamped with the desk. ShiftInstance.CompanyId is provenance
        // (the desk whose user created the molecule-wide row), so selecting instances by it hid the desk's own shifts on
        // instances stamped with another desk and listed other desks' people on the instances that did show.
        // companyIds were already scoped by ScopeFilterService; the instance filter is dropped by PersonShiftQueries.
        var instances = await PersonShiftQueries.InstancesOfDesks(_db, companyIds, dates.First(), dates.Last())
            .Include(si => si.ShiftType)
            .ToListAsync();

        var instanceIds = instances.Select(i => i.Id).ToList();

        // Listed names: the desks' own rows only (users may belong to different companies of the scope)
        var assignments = await (from a in PersonShiftQueries.AssignmentsOfDesks(_db, companyIds)
                                join u in _db.Users.IgnoreQueryFilters() on a.UserId equals u.Id
                                where instanceIds.Contains(a.ShiftInstanceId)
                                select new { a.ShiftInstanceId, a.UserId, UserName = u.DisplayName, a.TraineeUserId })
                                .ToListAsync();

        // Staffing numerator: filled slots of the whole instance (all desks), counts only
        var filledByInstance = await PersonShiftQueries.FilledSlotCountsAsync(_db, instanceIds);

        var assignmentsByInstance = assignments.GroupBy(a => a.ShiftInstanceId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Pre-compute localized shift type names
        var companyId = _tenantResolver.GetCurrentTenantId();
        var culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
        var shiftTypeNames = new Dictionary<int, string>();
        foreach (var st in instances.Select(i => i.ShiftType).Where(st => st != null).DistinctBy(st => st.Id))
        {
            shiftTypeNames[st.Id] = await _companyLocalizationService.ResolveShiftTypeNameAsync(st, companyId, culture);
        }

        foreach (var instance in instances)
        {
            if (assignmentsByInstance.TryGetValue(instance.Id, out var shiftAssignments))
            {
                foreach (var assignment in shiftAssignments)
                {
                    var isCurrentUser = assignment.UserId == currentUserId;
                    var isTrainee = assignment.TraineeUserId.HasValue && assignment.TraineeUserId.Value == currentUserId;

                    items.Add(new CalendarItemViewModel
                    {
                        Type = CalendarItemType.Shift,
                        Id = instance.Id,
                        EntityId = instance.Id,
                        Date = instance.WorkDate,
                        Title = shiftTypeNames.GetValueOrDefault(instance.ShiftTypeId, instance.ShiftType.Name),
                        AssigneeName = assignment.UserName,
                        TimeRange = FormattableString.Invariant($"{instance.ShiftType.Start:HH:mm} - {instance.ShiftType.End:HH:mm}"),
                        ColorClass = ShiftTypeColors.ItemClass(instance.ShiftType),
                        // Plan 11 (A2): the fill and its text colour of a CUSTOM type that carries a colour (null for every other type).
                        TypeColor = ShiftTypeColors.FillOf(instance.ShiftType),
                        TypeText = ShiftTypeColors.InkOf(instance.ShiftType),
                        Icon = GetShiftIcon(instance.ShiftType.Key),
                        IsCurrentUser = isCurrentUser || isTrainee,
                        ManagementUrl = FormattableString.Invariant($"/Calendar/Table?date={instance.WorkDate:yyyy-MM-dd}"),
                        Details = string.IsNullOrEmpty(instance.Name) ? shiftTypeNames.GetValueOrDefault(instance.ShiftTypeId, instance.ShiftType.Name) : instance.Name,
                        StaffingInfo = $"{filledByInstance.GetValueOrDefault(instance.Id)}/{instance.StaffingRequired}",
                        IsTrainee = isTrainee
                    });
                }
            }
            else if (instance.StaffingRequired > 0)
            {
                items.Add(new CalendarItemViewModel
                {
                    Type = CalendarItemType.Shift,
                    Id = instance.Id,
                    EntityId = instance.Id,
                    Date = instance.WorkDate,
                    Title = shiftTypeNames.GetValueOrDefault(instance.ShiftTypeId, instance.ShiftType.Name),
                    AssigneeName = _localizer["Unassigned"].Value,
                    TimeRange = FormattableString.Invariant($"{instance.ShiftType.Start:HH:mm} - {instance.ShiftType.End:HH:mm}"),
                    ColorClass = ShiftTypeColors.ItemClass(instance.ShiftType),
                    // Plan 11 (A2): the fill and its text colour of a CUSTOM type that carries a colour (null for every other type).
                    TypeColor = ShiftTypeColors.FillOf(instance.ShiftType),
                    TypeText = ShiftTypeColors.InkOf(instance.ShiftType),
                    Icon = GetShiftIcon(instance.ShiftType.Key),
                    IsCurrentUser = false,
                    ManagementUrl = FormattableString.Invariant($"/Calendar/Table?date={instance.WorkDate:yyyy-MM-dd}"),
                    Details = shiftTypeNames.GetValueOrDefault(instance.ShiftTypeId, instance.ShiftType.Name),
                    StaffingInfo = $"{filledByInstance.GetValueOrDefault(instance.Id)}/{instance.StaffingRequired}"
                });
            }
        }

        return items;
    }

    /// <summary>
    /// ✅ A-018: Load chores for multiple company IDs (scope-aware)
    /// </summary>
    private async Task<List<CalendarItemViewModel>> LoadChoresAsync(List<int> companyIds, List<DateOnly> dates, int currentUserId)
    {
        if (!companyIds.Any())
            return new List<CalendarItemViewModel>();

        // IgnoreQueryFilters: companyIds already scoped — tenant filter would break multi-company views
        var chores = await _db.Chores
            .IgnoreQueryFilters()
            .Include(c => c.User)
            .Where(c => companyIds.Contains(c.CompanyId)
                     && c.Date >= dates.First()
                     && c.Date <= dates.Last()
                     && c.CanceledAt == null)
            .ToListAsync();

        return chores.Select(chore => new CalendarItemViewModel
        {
            Type = CalendarItemType.Chore,
            Id = chore.Id,
            EntityId = chore.Id,
            Date = chore.Date,
            Title = chore.Title,
            AssigneeName = chore.User?.DisplayName ?? "Unknown",
            TimeRange = "",
            ColorClass = "chore-green",
            Icon = "sparkles",
            IsCurrentUser = chore.UserId == currentUserId,
            ManagementUrl = $"/Public/Chores?year={chore.Date.Year}&month={chore.Date.Month}",
            Details = string.IsNullOrEmpty(chore.Notes) ? chore.Title : $"{chore.Title} - {chore.Notes}"
        }).ToList();
    }

    /// <summary>
    /// ✅ A-018: Load on-duties - global scope (not filtered by company)
    /// </summary>
    private async Task<List<CalendarItemViewModel>> LoadOnDutiesAsync(List<int> companyIds, List<DateOnly> dates, int currentUserId)
    {
        // OnDuty is global - must use IgnoreQueryFilters
        var onDuties = await _db.OnDuties.IgnoreQueryFilters()
            .Include(od => od.User)
            .Where(od => od.Date >= dates.First()
                      && od.Date <= dates.Last()
                      && od.CanceledAt == null)
            .ToListAsync();

        // OnDutyTypeConfig is also global
        var customTypes = await _db.OnDutyTypeConfigs
            .Where(t => t.IsActive)
            .ToListAsync();

        var customTypeDict = customTypes.ToDictionary(t => t.TypeValue, t => t);

        return onDuties.Select(onDuty =>
        {
            var (typeName, icon, colorClass) = GetOnDutyTypeInfo(onDuty.Type, customTypeDict);

            return new CalendarItemViewModel
            {
                Type = CalendarItemType.OnDuty,
                Id = onDuty.Id,
                EntityId = onDuty.Id,
                Date = onDuty.Date,
                Title = typeName,
                AssigneeName = onDuty.User?.DisplayName ?? "Unknown",
                TimeRange = "",
                ColorClass = colorClass,
                Icon = icon,
                IsCurrentUser = onDuty.UserId == currentUserId,
                ManagementUrl = $"/Public/OnDuty?year={onDuty.Date.Year}&month={onDuty.Date.Month}",
                Details = string.IsNullOrEmpty(onDuty.Notes) ? typeName : $"{typeName} - {onDuty.Notes}"
            };
        }).ToList();
    }

    private string GetShiftIcon(string shiftKey)
    {
        return shiftKey.ToLowerInvariant() switch
        {
            "morning" => "🌅",
            "middle" => "☀️",
            "noon" => "🌤️",
            "night" => "🌙",
            _ => "📋"
        };
    }

    private (string Name, string Icon, string ColorClass) GetOnDutyTypeInfo(
        OnDutyType type,
        Dictionary<int, OnDutyTypeConfig> customTypes)
    {
        if (type == OnDutyType.Hakam)
        {
            return (_localizer["OnDuty_Hakam"].Value, "🛡️", "onduty-hakam");
        }
        else if (type == OnDutyType.Lead)
        {
            return (_localizer["OnDuty_Lead"].Value, "⭐", "onduty-lead");
        }
        else if (customTypes.ContainsKey((int)type))
        {
            var customType = customTypes[(int)type];
            var cultureName = System.Globalization.CultureInfo.CurrentUICulture.Name;
            var name = cultureName.StartsWith("he", StringComparison.Ordinal) ? customType.NameHe : customType.NameEn;
            return (name, customType.Icon, $"onduty-custom-{(int)type}");
        }
        else
        {
            return ("On-Duty", "📋", "onduty-default");
        }
    }

    /// <summary>
    /// ✅ PHASE 7: Calculate contextual metrics for calendar header
    /// </summary>
    private void CalculateHeaderMetrics()
    {
        var allItems = Days.SelectMany(d => d.Items).ToList();

        VisibleShiftCount = allItems.Count(i => i.Type == CalendarItemType.Shift);
        VisibleChoreCount = allItems.Count(i => i.Type == CalendarItemType.Chore);
        VisibleOnDutyCount = allItems.Count(i => i.Type == CalendarItemType.OnDuty);
        TotalItemCount = allItems.Count;

        // Pending = unfilled shift slots
        PendingItemsCount = allItems
            .Where(i => i.Type == CalendarItemType.Shift && !string.IsNullOrEmpty(i.StaffingInfo))
            .Count(i => {
                var parts = i.StaffingInfo!.Split('/');
                return parts.Length == 2 &&
                       int.TryParse(parts[0], out var filled) &&
                       int.TryParse(parts[1], out var total) &&
                       filled < total;
            });

        // Coverage % (users with AccessAdminNavigation grant only)
        if (HasAdminAccess)
        {
            var shiftsWithStaffing = allItems
                .Where(i => i.Type == CalendarItemType.Shift && !string.IsNullOrEmpty(i.StaffingInfo))
                .ToList();

            if (shiftsWithStaffing.Any())
            {
                int totalSlots = 0, filledSlots = 0;
                foreach (var shift in shiftsWithStaffing)
                {
                    var parts = shift.StaffingInfo!.Split('/');
                    if (parts.Length == 2 &&
                        int.TryParse(parts[0], out var filled) &&
                        int.TryParse(parts[1], out var total))
                    {
                        totalSlots += total;
                        filledSlots += filled;
                    }
                }
                CoveragePercent = totalSlots > 0 ? Math.Round((double)filledSlots / totalSlots * 100, 1) : 100.0;
            }
            else
            {
                CoveragePercent = 100.0;
            }
        }
    }

    /// <summary>
    /// ✅ A-019: Safely creates a valid DateOnly from parameters, handling edge cases like:
    /// - Month boundaries (Jan 31 -> Feb navigation)
    /// - Year boundaries (Dec -> Jan)
    /// - Leap years (Feb 29)
    /// - Invalid date values
    /// Returns null if the date cannot be created.
    /// </summary>
    private static DateOnly? TryCreateValidDate(int year, int month, int day)
    {
        // Validate year range (reasonable bounds for a scheduling app)
        if (year < 1900 || year > 2100)
            return null;

        // Validate month range
        if (month < 1 || month > 12)
            return null;

        // Validate day range (accounting for varying days per month and leap years)
        if (day < 1)
            return null;

        // Get the actual number of days in the specified month/year
        int daysInMonth = DateTime.DaysInMonth(year, month);

        // If day exceeds valid range for this month, clamp to the last valid day
        // This handles cases like navigating from Jan 31 to Feb (which only has 28/29 days)
        if (day > daysInMonth)
            day = daysInMonth;

        try
        {
            return new DateOnly(year, month, day);
        }
        catch (ArgumentOutOfRangeException)
        {
            // Final safety catch for any edge cases we missed
            return null;
        }
    }
}
