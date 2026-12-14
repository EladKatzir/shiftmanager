using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>
/// Service for resolving scope-based filtering of calendar data.
/// </summary>
public class ScopeFilterService : IScopeFilterService
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly AppDbContext _db;
    private readonly IGrantService _grantService;
    private readonly IHierarchyService _hierarchyService;
    private readonly IUserPreferenceService _userPreferenceService;
    private readonly ITenantResolver _tenantResolver;
    private readonly ILogger<ScopeFilterService> _logger;

    public ScopeFilterService(
        IHttpContextAccessor httpContextAccessor,
        AppDbContext db,
        IGrantService grantService,
        IHierarchyService hierarchyService,
        IUserPreferenceService userPreferenceService,
        ITenantResolver tenantResolver,
        ILogger<ScopeFilterService> logger)
    {
        _httpContextAccessor = httpContextAccessor;
        _db = db;
        _grantService = grantService;
        _hierarchyService = hierarchyService;
        _userPreferenceService = userPreferenceService;
        _tenantResolver = tenantResolver;
        _logger = logger;
    }

    private ClaimsPrincipal? CurrentUser => _httpContextAccessor.HttpContext?.User;
    private HttpContext? HttpContext => _httpContextAccessor.HttpContext;

    private int? CurrentUserId
    {
        get
        {
            var userIdClaim = CurrentUser?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            return userIdClaim != null && int.TryParse(userIdClaim, out var id) ? id : null;
        }
    }

    /// <inheritdoc />
    public (string scopeType, int? scopeId) GetCurrentScope(string calendarType = "shifts")
    {
        var httpContext = HttpContext;
        if (httpContext == null)
            return ("company", null);

        // 1. Check URL query string first (highest priority)
        if (httpContext.Request.Query.TryGetValue("scope", out var queryScope) && !string.IsNullOrEmpty(queryScope))
        {
            var scopeType = queryScope.ToString().ToLowerInvariant();
            
            // Check for scope ID in query string
            int? scopeId = null;
            if (httpContext.Request.Query.TryGetValue("scopeId", out var queryScopeId) 
                && int.TryParse(queryScopeId.ToString(), out var parsedId))
            {
                scopeId = parsedId;
            }
            
            return (scopeType, scopeId);
        }

        // 2. Check cookie for saved preference
        var cookieKey = $"ShiftyScope_{calendarType}";
        if (httpContext.Request.Cookies.TryGetValue(cookieKey, out var cookieScope) && !string.IsNullOrEmpty(cookieScope))
        {
            return (cookieScope.ToLowerInvariant(), null);
        }

        // 3. Default to company view
        return ("company", null);
    }

    /// <inheritdoc />
    public async Task<List<int>> ResolveCompanyIdsForScopeAsync(string scopeType, int? scopeId = null)
    {
        var userId = CurrentUserId;
        if (userId == null)
        {
            _logger.LogWarning("ScopeFilterService: No current user ID");
            return new List<int>();
        }

        var user = await _db.Users.FindAsync(userId.Value);
        if (user == null)
        {
            _logger.LogWarning("ScopeFilterService: User {UserId} not found", userId);
            return new List<int>();
        }

        switch (scopeType.ToLowerInvariant())
        {
            case "mine":
                // Return user's company ID - the IsCurrentUser filter handles the user-specific filtering
                return user.CompanyId > 0 ? new List<int> { user.CompanyId } : new List<int>();

            case "company":
                // Return user's company
                return user.CompanyId > 0 ? new List<int> { user.CompanyId } : new List<int>();

            case "department":
                // For tech users - return no companies (they filter by department)
                // This is a placeholder - actual implementation depends on how tech calendars work
                return new List<int>();

            case "molecule":
                return await GetCompanyIdsForMoleculeAsync(userId.Value, scopeId);

            case "area":
                return await GetCompanyIdsForAreaAsync(userId.Value, scopeId);

            default:
                _logger.LogWarning("ScopeFilterService: Unknown scope type '{ScopeType}'", scopeType);
                return user.CompanyId > 0 ? new List<int> { user.CompanyId } : new List<int>();
        }
    }

    /// <inheritdoc />
    public async Task<bool> ValidateScopeAccessAsync(string scopeType, int? scopeId, string calendarType = "shifts")
    {
        var userId = CurrentUserId;
        if (userId == null)
            return false;

        // Organizational identity checks — determines data scope, not authorization
        var isOwner = CurrentUser?.IsInRole("Owner") ?? false;
        var isDirector = (CurrentUser?.IsInRole("Director") ?? false) || (CurrentUser?.IsInRole("AreaAdmin") ?? false);

        switch (scopeType.ToLowerInvariant())
        {
            case "mine":
            case "company":
                // Everyone has access to these scopes
                return true;

            case "molecule":
                // A CONCRETE molecule (a data endpoint's request) is bounded by the page's own rule and the caller's
                // Project; a role claim or a View*Molecule grant of any scope level opens nothing by itself (FX-1, C41).
                if (scopeId.HasValue)
                    return await CanViewMoleculeDataAsync(userId.Value, scopeId.Value, calendarType);

                // No target named: "may this caller use the molecule scope at all" (unchanged).
                if (isOwner || isDirector)
                    return true;
                    
                var moleculeGrantKey = $"View{ToTitleCase(calendarType)}Molecule";
                return await _grantService.HasGrantAsync(userId.Value, moleculeGrantKey);

            case "area":
                if (scopeId.HasValue)
                    return await CanViewAreaDataAsync(userId.Value, scopeId.Value, calendarType, isOwner);

                if (isOwner)
                    return true;
                    
                var areaGrantKey = $"View{ToTitleCase(calendarType)}Area";
                return await _grantService.HasGrantAsync(userId.Value, areaGrantKey);

            default:
                return false;
        }
    }

    /// <summary>
    /// FX-1 (C41): a data endpoint answers exactly for the molecules the corresponding PAGE offers the caller, and only
    /// inside the caller's Project (the Project of the ACTIVE, switcher-aware desk — the same bound the annotation
    /// resolver applies, <see cref="CalendarActiveDesk"/>). Shifts and Chores use the page's own shared rule
    /// (<see cref="ShiftCalendarAccess"/>, <see cref="ChoreCalendarAccess"/>: grant reach plus the ACTIVE desk's molecule);
    /// On-Call follows the molecule's area through the On-Call page's rule (<see cref="OnCallCalendarAccess"/>). A calendar
    /// type without a page rule answers false (fail closed).
    /// </summary>
    private async Task<bool> CanViewMoleculeDataAsync(int userId, int moleculeId, string calendarType)
    {
        var desk = await CalendarActiveDesk.ResolveAsync(_db, _tenantResolver);
        if (desk is null)
            return false;

        // Molecule has no tenant query filter; an inactive molecule is never offered by a page.
        var molecule = await _db.Molecules
            .Where(m => m.Id == moleculeId && m.IsActive)
            .Select(m => new { m.AreaId, m.Area.ProjectId })
            .FirstOrDefaultAsync();
        if (molecule is null || molecule.ProjectId != desk.ProjectId)
            return false;

        switch (calendarType.ToLowerInvariant())
        {
            case "shifts":
                return (await ShiftCalendarAccess.GetViewableMoleculeIdsAsync(_db, _grantService, userId, desk.MoleculeId))
                    .Contains(moleculeId);

            case "chores":
                return (await ChoreCalendarAccess.GetViewableMoleculeIdsAsync(_db, _grantService, userId, desk.MoleculeId))
                    .Contains(moleculeId);

            case "oncall":
                return (await OnCallCalendarAccess.GetViewableAreaIdsAsync(_db, _grantService, userId))
                    .Contains(molecule.AreaId);

            default:
                _logger.LogWarning("ScopeFilterService: no page rule for calendar type '{CalendarType}'; molecule {MoleculeId} refused",
                    calendarType, moleculeId);
                return false;
        }
    }

    /// <summary>
    /// FX-1 (C41, review I-1): an area request is bounded by the caller's Project as well. On-Call follows the areas the
    /// On-Call page offers. Any other calendar type is the legacy Day/Week/Month scope switcher, which offers
    /// <c>scope=area</c> WITHOUT an id — the caller's own area, resolved from the home desk's hierarchy path — so a concrete
    /// area id there is answered only for that own area (and only with the <c>View{Type}Area</c> grant), plus any area of
    /// the Project for the Owner (DEF-PRJ). Another area of the same Project is refused.
    /// </summary>
    private async Task<bool> CanViewAreaDataAsync(int userId, int areaId, string calendarType, bool isOwner)
    {
        var desk = await CalendarActiveDesk.ResolveAsync(_db, _tenantResolver);
        if (desk is null)
            return false;

        // Area has no tenant query filter.
        var areaProjectId = await _db.Areas
            .Where(a => a.Id == areaId && a.IsActive)
            .Select(a => (int?)a.ProjectId)
            .FirstOrDefaultAsync();
        if (areaProjectId != desk.ProjectId)
            return false;

        if (string.Equals(calendarType, "oncall", StringComparison.OrdinalIgnoreCase))
            return (await OnCallCalendarAccess.GetViewableAreaIdsAsync(_db, _grantService, userId)).Contains(areaId);

        if (isOwner)
            return true;

        if (!await _grantService.HasGrantAsync(userId, $"View{ToTitleCase(calendarType)}Area"))
            return false;

        // The same area the switcher's id-less area scope resolves to (GetCompanyIdsForAreaAsync with a null id).
        var ownArea = (await _hierarchyService.GetUserHierarchyContextAsync(userId))?.Path?.Area;
        return ownArea is not null && ownArea.Id == areaId;
    }

    /// <inheritdoc />
    public async Task<(string scopeType, int? scopeId)> GetDefaultScopeAsync()
    {
        var userId = CurrentUserId;
        if (userId == null)
            return ("company", null);

        var user = await _db.Users.FindAsync(userId.Value);
        if (user == null)
            return ("company", null);

        // Default is company scope for workforce users
        if (user.CompanyId > 0)
            return ("company", user.CompanyId);

        // For tech users with department
        if (user.DepartmentId.HasValue)
            return ("department", user.DepartmentId);

        return ("mine", userId);
    }

    /// <inheritdoc />
    public bool ShouldFilterToCurrentUserOnly(string scopeType)
    {
        // For "mine" scope, always filter to current user
        if (scopeType.Equals("mine", StringComparison.OrdinalIgnoreCase))
            return true;

        // For other scopes, use user's preference
        return _userPreferenceService.GetShowMyItemsOnly();
    }

    /// <summary>
    /// Gets all company IDs within the user's molecule.
    /// </summary>
    private async Task<List<int>> GetCompanyIdsForMoleculeAsync(int userId, int? moleculeId)
    {
        // Get user's hierarchy context to find their molecule
        var userContext = await _hierarchyService.GetUserHierarchyContextAsync(userId);
        
        int targetMoleculeId;
        if (moleculeId.HasValue)
        {
            targetMoleculeId = moleculeId.Value;
        }
        else if (userContext?.Path?.Molecule != null)
        {
            targetMoleculeId = userContext.Path.Molecule.Id;
        }
        else
        {
            _logger.LogWarning("ScopeFilterService: Cannot determine molecule for user {UserId}", userId);
            // Fall back to user's company
            var user = await _db.Users.FindAsync(userId);
            return user?.CompanyId > 0 ? new List<int> { user.CompanyId } : new List<int>();
        }

        // Get all companies in the molecule
        var companyIds = await _db.Companies
            .Where(c => c.MoleculeId.HasValue && c.MoleculeId.Value == targetMoleculeId)
            .Select(c => c.Id)
            .ToListAsync();

        _logger.LogDebug("ScopeFilterService: Molecule {MoleculeId} contains companies: [{CompanyIds}]", 
            targetMoleculeId, string.Join(", ", companyIds));

        return companyIds;
    }

    /// <summary>
    /// Gets all company IDs within the user's area (all molecules in the area).
    /// </summary>
    private async Task<List<int>> GetCompanyIdsForAreaAsync(int userId, int? areaId)
    {
        // Get user's hierarchy context to find their area
        var userContext = await _hierarchyService.GetUserHierarchyContextAsync(userId);
        
        int targetAreaId;
        if (areaId.HasValue)
        {
            targetAreaId = areaId.Value;
        }
        else if (userContext?.Path?.Area != null)
        {
            targetAreaId = userContext.Path.Area.Id;
        }
        else
        {
            _logger.LogWarning("ScopeFilterService: Cannot determine area for user {UserId}", userId);
            // Fall back to molecule scope
            return await GetCompanyIdsForMoleculeAsync(userId, null);
        }

        // Get all molecules in the area, then all companies in those molecules
        var moleculeIds = await _db.Molecules
            .Where(m => m.AreaId == targetAreaId && m.IsActive)
            .Select(m => m.Id)
            .ToListAsync();

        var companyIds = await _db.Companies
            .Where(c => c.MoleculeId.HasValue && moleculeIds.Contains(c.MoleculeId.Value))
            .Select(c => c.Id)
            .ToListAsync();

        _logger.LogDebug("ScopeFilterService: Area {AreaId} contains companies: [{CompanyIds}]", 
            targetAreaId, string.Join(", ", companyIds));

        return companyIds;
    }

    private static string ToTitleCase(string str)
    {
        if (string.IsNullOrEmpty(str))
            return str;

        return char.ToUpper(str[0]) + str.Substring(1).ToLower();
    }
}
