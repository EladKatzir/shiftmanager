using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// Interface for "Day Shifts" management (user-facing term: "משמרות יומיות" / "Day Shifts").
///
/// TERMINOLOGY NOTE: Named "IOnDutyService" for historical reasons.
/// See TERMINOLOGY.md for UI vs. code terminology mapping.
/// </summary>
public interface IOnDutyService
{
    Task<(bool Success, string Message, OnDuty? OnDuty, BusyValidation? Validation, string? OverrideToken)> CreateOnDutyAsync(int assigneeId, DateOnly date, OnDutyType type, string? notes = null, bool forceAssign = false, int? moleculeId = null, string? overrideToken = null);
    Task<(bool Success, string Message)> CancelOnDutyAsync(int onDutyId, string? reason = null);

    /// <summary>
    /// Commit-path overload of <see cref="CreateOnDutyAsync"/>: the acting user is passed EXPLICITLY
    /// instead of read from the HttpContext claim. Draft Mode commit (sub-project D) reconciles staged
    /// on-duty rows outside the per-cell request pipeline, so it must supply the actor itself. Same
    /// grant/officer-rank/BusyService validation as the interactive path.
    /// </summary>
    Task<(bool Success, string Message, OnDuty? OnDuty, BusyValidation? Validation, string? OverrideToken)> CreateForActorAsync(int actingUserId, int assigneeId, DateOnly date, OnDutyType type, string? notes = null, bool forceAssign = false, int? moleculeId = null, string? overrideToken = null);

    /// <summary>
    /// Commit-path overload of <see cref="CancelOnDutyAsync"/> with an explicit acting user
    /// (see <see cref="CreateForActorAsync"/>).
    /// </summary>
    Task<(bool Success, string Message)> CancelForActorAsync(int actingUserId, int onDutyId, string? reason = null);
    Task<List<OnDuty>> GetOnDutiesAsync(DateOnly? startDate = null, DateOnly? endDate = null, int? userId = null, OnDutyType? type = null, bool? includeCanceled = false);
    Task<OnDuty?> GetOnDutyByIdAsync(int onDutyId);
    Task<bool> HasActiveOnDutyOnDateAsync(int userId, DateOnly date, OnDutyType type);
    Task<bool> HasVacationConflictAsync(int userId, DateOnly date);
    Task<(bool HasConflict, DateOnly? StartDate, DateOnly? EndDate, TimeOffType? Type)> GetVacationConflictDetailsAsync(int userId, DateOnly date);

    /// <summary>
    /// P0-07 (DEF-ODX): THE per-target rule every duty writer calls. True iff the actor may create, change or delete
    /// <paramref name="targetUserId"/>'s duties: the actor holds AdminAccess, or one of AssignHakamDuties /
    /// AssignKatzinDuties / ManageOnDuty / EditOnCallCalendar through
    /// <c>IGrantService.HasGrantWithScopeAsync(actor, grant, companyId: targetHomeDesk, targetUserId: target)</c>.
    /// The target's home desk is <see cref="AppUser.CompanyId"/> (never a CompanyMembership row). A target without a
    /// desk is refused (never an all-null scope); a target that no longer exists is AdminAccess only.
    /// </summary>
    Task<bool> CanManageDutyForUserAsync(int actorUserId, int targetUserId);

    /// <summary>
    /// The set form of <see cref="CanManageDutyForUserAsync"/> (same rule, one target-desk lookup): the subset of
    /// <paramref name="targetUserIds"/> the actor may manage. Used by the On-Call assignee picker and the per-chip ×.
    /// </summary>
    Task<IReadOnlySet<int>> GetManageableUserIdsAsync(int actorUserId, IEnumerable<int> targetUserIds);

    /// <summary>
    /// P0-07: the On-Call page rule (edit mode, draft entry). True iff the actor holds AdminAccess, or one of the four
    /// on-call grants whose scope covers <paramref name="areaId"/> or a molecule/desk inside it, computed over the
    /// actor's grant rows EXCLUDING self-scoped (all-null) grants. No area ("all areas") → false unless AdminAccess.
    /// </summary>
    Task<bool> CanEditOnCallAreaAsync(int actorUserId, int? areaId);

    Task<List<AppUser>> GetEligibleAssigneesAsync();

    /// <summary>
    /// Get users eligible for a specific duty type, optionally requiring officer rank.
    /// </summary>
    Task<List<AppUser>> GetEligibleUsersForDutyAsync(OnDutyType dutyType, bool requireOfficer = false);

    /// <summary>
    /// Check if a specific user is eligible for a duty type.
    /// </summary>
    Task<bool> IsUserEligibleForDutyAsync(int userId, OnDutyType dutyType, bool requireOfficer = false);

    /// <summary>
    /// Check if a duty type requires officer rank.
    /// </summary>
    Task<bool> RequiresOfficerForDutyTypeAsync(OnDutyType type);

    /// <summary>
    /// Check if a duty type value is valid (either a built-in enum or a custom OnDutyTypeConfig).
    /// </summary>
    Task<bool> IsValidDutyTypeAsync(int typeValue);

    /// <summary>
    /// Phase 2d: validate a hypothetical on-duty assignment without writing. Used by the Justice
    /// drawer's eligibility ranking on the OnCall calendar. Delegates to <see cref="IBusyService.ValidateAsync"/>.
    /// The <paramref name="moleculeId"/> is used only for HMAC token scoping — OnDuty is global by design
    /// and has no MoleculeId column on the entity. The molecule boundary is gated at the page-handler
    /// level via grant verification.
    /// </summary>
    Task<ShiftManager.Models.Validation.OnDutyAssignmentValidation> ValidateOnDutyAssignmentAsync(
        int userId,
        DateOnly date,
        OnDutyType type,
        int moleculeId,
        string? overrideToken = null,
        CancellationToken ct = default);
}

/// <summary>
/// Service for managing "Day Shifts" (user-facing term: "משמרות יומיות" / "Day Shifts").
///
/// TERMINOLOGY NOTE: The service is named "OnDutyService" for historical reasons.
/// In the user interface, these are presented as "Day Shifts" to be more inclusive
/// of all workers (not just official "on-duty" roles like Hakam/Lead).
///
/// Day shifts are:
/// - Full day-length assignments (no specific start/end times, just dates)
/// - Global/cross-company (unlike scheduled shifts which are company-scoped)
/// - One person per type per date
/// - Support types: Hakam, Lead, and custom types
///
/// See TERMINOLOGY.md for complete terminology mapping.
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — OnDuty is cross-company by design;
// lookups scoped by explicit userId/date/type parameters; called only from authorized endpoints
public class OnDutyService : IOnDutyService
{
    private readonly AppDbContext _db;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IDirectorService _directorService;
    private readonly IGrantService _grantService;
    private readonly ILogger<OnDutyService> _logger;
    private readonly IFeatureFlagService _featureFlagService;
    private readonly IBusyService _busyService;
    private readonly IOnCallBroadcaster? _onCallBroadcaster;

    public OnDutyService(
        AppDbContext db,
        IHttpContextAccessor httpContextAccessor,
        IDirectorService directorService,
        IGrantService grantService,
        ILogger<OnDutyService> logger,
        IFeatureFlagService featureFlagService,
        IBusyService busyService,
        IOnCallBroadcaster? onCallBroadcaster = null)
    {
        _db = db;
        _httpContextAccessor = httpContextAccessor;
        _directorService = directorService;
        _grantService = grantService;
        _logger = logger;
        _featureFlagService = featureFlagService;
        _busyService = busyService;
        _onCallBroadcaster = onCallBroadcaster;
    }

    /// <summary>
    /// OD-02: one <c>OnCallChanged</c> for a duty write that has just been saved. Skipped while a transaction of the caller is still
    /// open (the draft commit writes every cell inside one): its reconciler broadcasts once per area after the commit instead, so
    /// a peer is never told about rows that a rollback can still undo. Best effort, switch-gated: see <see cref="IOnCallBroadcaster"/>.
    /// </summary>
    private async Task BroadcastAsync(OnDuty onDuty, string changeType)
    {
        if (_onCallBroadcaster is null || _db.Database.CurrentTransaction is not null)
            return;
        await _onCallBroadcaster.NotifyDutyAsync(onDuty, changeType);
    }

    private int GetCurrentUserId()
    {
        var userIdClaim = _httpContextAccessor.HttpContext?.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(userIdClaim, out var userId) ? userId : 0;
    }

    private Task<AppUser?> GetCurrentUserAsync() => GetUserByIdAsync(GetCurrentUserId());

    private async Task<AppUser?> GetUserByIdAsync(int userId)
    {
        if (userId <= 0) return null;

        // Must use IgnoreQueryFilters since we need to access users across all companies
        // SECURITY-AUDITED: SAFE — scoped by an explicit userId (authenticated claim OR an actingUserId the
        // Draft commit engine passes); returns only that one user's record. OnDuty is cross-company by design.
        return await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == userId);
    }

    // P0-07 (DEF-ODX): the grants that authorize on-call writes. The scope of each grant row decides WHOSE duties
    // it covers (see CanManageDutyForUserAsync); holding one somewhere no longer authorizes writing anyone's duty.
    // internal: the annotation scope resolver reads the same set for the On-Duty areas a caller may open (FND-01, R91).
    // FX-6 (FND-01 review M1): read-only (it was a mutable array any internal caller could write into); every user only enumerates it.
    internal static readonly IReadOnlyList<string> OnCallEditGrantKeys =
        new[] { "AssignHakamDuties", "AssignKatzinDuties", "ManageOnDuty", "EditOnCallCalendar" };

    /// <inheritdoc/>
    public async Task<bool> CanManageDutyForUserAsync(int actorUserId, int targetUserId)
        => (await EvaluateDutyScopeAsync(actorUserId, new[] { targetUserId })).Contains(targetUserId);

    /// <inheritdoc/>
    public Task<IReadOnlySet<int>> GetManageableUserIdsAsync(int actorUserId, IEnumerable<int> targetUserIds)
        => EvaluateDutyScopeAsync(actorUserId, targetUserIds);

    /// <summary>
    /// The single implementation of the per-target rule (P0-07). The grant evaluation depends only on the target's
    /// home desk and on whether the target is the actor (a self-scoped grant matches only the holder's own duties),
    /// so it runs once per (desk, isSelf) pair, always with an explicit desk and the target's id.
    /// </summary>
    private async Task<IReadOnlySet<int>> EvaluateDutyScopeAsync(int actorUserId, IEnumerable<int> targetUserIds)
    {
        var allowed = new HashSet<int>();
        var targets = targetUserIds.Where(id => id > 0).Distinct().ToList();
        if (actorUserId <= 0 || targets.Count == 0)
            return allowed;

        // AdminAccess (unscoped, as everywhere else: accepted limitation DEF-PRJ / RD-04) covers every target,
        // including the duty rows of a user who no longer exists.
        if (await _grantService.HasGrantAsync(actorUserId, "AdminAccess"))
        {
            allowed.UnionWith(targets);
            return allowed;
        }

        var heldKeys = new List<string>();
        foreach (var key in OnCallEditGrantKeys)
        {
            if (await _grantService.HasGrantAsync(actorUserId, key))
                heldKeys.Add(key);
        }
        if (heldKeys.Count == 0)
            return allowed;

        // SECURITY-AUDITED: SAFE — reads only (Id, CompanyId) of the explicit target ids, to resolve each target's
        // HOME desk across companies (on-call is cross-company by design). It authorizes nothing by itself: the
        // desk only feeds the scoped grant check below. A target that is not found (deleted) stays refused.
        var homeDesks = await _db.Users.IgnoreQueryFilters()
            .Where(u => targets.Contains(u.Id))
            .Select(u => new { u.Id, u.CompanyId })
            .ToDictionaryAsync(u => u.Id, u => u.CompanyId);

        // One representative request per (desk, isSelf) group: the group's first target, as before (the answer of
        // HasGrantWithScopeAsync depends on the target id only through "is it the actor").
        var groupOf = new Dictionary<int, (int Desk, bool IsSelf)>();
        var representative = new Dictionary<(int Desk, bool IsSelf), (int CompanyId, int? TargetUserId)>();
        foreach (var targetId in targets)
        {
            // No desk → no scope to check. Never fall back to an all-null scope.
            if (!homeDesks.TryGetValue(targetId, out var desk) || desk <= 0)
                continue;

            var group = (desk, targetId == actorUserId);
            groupOf[targetId] = group;
            representative.TryAdd(group, (desk, targetId));
        }

        // OC-PERF: a group is allowed when ANY held key covers it - the same OR as asking each key per group in turn,
        // but one batched evaluation per held key (a constant number of queries, whatever the number of desks).
        var allowedGroups = new HashSet<(int Desk, bool IsSelf)>();
        foreach (var key in heldKeys)
        {
            var undecided = representative.Where(kv => !allowedGroups.Contains(kv.Key)).ToList();
            if (undecided.Count == 0)
                break;

            var matched = await _grantService.GetCompanyScopeMatchesAsync(actorUserId, key, undecided.Select(kv => kv.Value));
            foreach (var kv in undecided)
            {
                if (matched.Contains(kv.Value))
                    allowedGroups.Add(kv.Key);
            }
        }

        foreach (var targetId in targets)
        {
            if (groupOf.TryGetValue(targetId, out var group) && allowedGroups.Contains(group))
                allowed.Add(targetId);
        }

        return allowed;
    }

    /// <inheritdoc/>
    public async Task<bool> CanEditOnCallAreaAsync(int actorUserId, int? areaId)
    {
        if (actorUserId <= 0)
            return false;

        if (await _grantService.HasGrantAsync(actorUserId, "AdminAccess"))
            return true;

        // "All areas" is read-only for everyone but AdminAccess holders.
        if (!areaId.HasValue || areaId.Value <= 0)
            return false;

        // SECURITY-AUDITED: SAFE — reads one Area row by an explicit id to learn its Project; the area is only
        // compared against the actor's own grant rows below and is never returned.
        var area = await _db.Areas.IgnoreQueryFilters()
            .Where(a => a.Id == areaId.Value)
            .Select(a => new { a.Id, a.ProjectId })
            .FirstOrDefaultAsync();
        if (area == null)
            return false;

        // SECURITY-AUDITED: SAFE — the molecule and desk ids inside this one area, used only to test whether one of
        // the actor's grant rows points inside it.
        var moleculeIdsInArea = await _db.Molecules.IgnoreQueryFilters()
            .Where(m => m.AreaId == area.Id)
            .Select(m => m.Id)
            .ToListAsync();
        // SECURITY-AUDITED: SAFE — see above.
        var deskIdsInArea = await _db.Companies.IgnoreQueryFilters()
            .Where(c => c.MoleculeId.HasValue && moleculeIdsInArea.Contains(c.MoleculeId.Value))
            .Select(c => c.Id)
            .ToListAsync();

        foreach (var key in OnCallEditGrantKeys)
        {
            var grantType = await _grantService.GetGrantTypeByKeyAsync(key);
            if (grantType == null)
                continue;

            var rows = await _grantService.GetUserGrantsByTypeAsync(actorUserId, grantType.Id);
            foreach (var g in rows.Where(r => r.CanOwn))
            {
                // A self-scoped (all-null) grant covers only the holder's own duties (per-target rule); it never
                // opens an area's edit mode.
                var selfScoped = !g.ProjectId.HasValue && !g.AreaId.HasValue && !g.MoleculeId.HasValue
                    && !g.DepartmentId.HasValue && !g.CompanyId.HasValue && !g.JobTypeId.HasValue;
                if (selfScoped)
                    continue;

                if (g.ProjectId.HasValue && g.ProjectId.Value == area.ProjectId)
                    return true;
                if (g.AreaId.HasValue && g.AreaId.Value == area.Id)
                    return true;
                if (g.MoleculeId.HasValue && moleculeIdsInArea.Contains(g.MoleculeId.Value))
                    return true;
                // A desk grant counts only without a JobType restriction, matching the per-target rule
                // (HasGrantWithScopeAsync honours a Company grant only when it has no JobTypeId).
                if (g.CompanyId.HasValue && !g.JobTypeId.HasValue && deskIdsInArea.Contains(g.CompanyId.Value))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Get list of users eligible for on-duty assignment.
    /// ✅ Grant-based: Uses AssignHakamDuties/AssignKatzinDuties grant scopes to determine visible users.
    /// Directors can be assigned OnDuty (unlike Chores).
    /// </summary>
    public async Task<List<AppUser>> GetEligibleAssigneesAsync()
    {
        var currentUserId = GetCurrentUserId();
        if (currentUserId <= 0)
        {
            return new List<AppUser>();
        }

        // Get accessible company IDs based on duty assignment grant scopes
        var hakamCompanyIds = await _grantService.GetAccessibleCompanyIdsForGrantAsync(currentUserId, "AssignHakamDuties");
        var katzinCompanyIds = await _grantService.GetAccessibleCompanyIdsForGrantAsync(currentUserId, "AssignKatzinDuties");

        // Combine accessible company IDs from both grants
        var accessibleCompanyIds = hakamCompanyIds.Union(katzinCompanyIds).Distinct().ToList();

        if (!accessibleCompanyIds.Any())
        {
            // No grant = no access
            return new List<AppUser>();
        }

        // Query users in accessible companies
        // SECURITY-AUDITED: SAFE — re-scoped by grant-derived accessibleCompanyIds
        var query = _db.Users.IgnoreQueryFilters()
            .Where(u => u.IsActive && accessibleCompanyIds.Contains(u.CompanyId));

        return await query
            .OrderBy(u => u.DisplayName)
            .Select(u => new AppUser
            {
                Id = u.Id,
                DisplayName = u.DisplayName,
                Email = u.Email,
                Role = u.Role,
                CompanyId = u.CompanyId
            })
            .ToListAsync();
    }

    /// <summary>
    /// Check if user has an active on-duty assignment on a specific date and type
    /// </summary>
    public async Task<bool> HasActiveOnDutyOnDateAsync(int userId, DateOnly date, OnDutyType type)
    {
        // OnDuty is global - must use IgnoreQueryFilters
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; scoped by userId + date + type
        return await _db.OnDuties.IgnoreQueryFilters()
            .AnyAsync(o => o.UserId == userId && o.Date == date && o.Type == type && o.CanceledAt == null);
    }

    /// <summary>
    /// Check if user has an approved vacation that overlaps with the given date
    /// COLLISION RULE: OnDuty assignments cannot overlap with approved vacations
    /// </summary>
    public async Task<bool> HasVacationConflictAsync(int userId, DateOnly date)
    {
        // Get user to find their company (needed for vacation query)
        // SECURITY-AUDITED: SAFE — scoped by specific userId parameter; no data exposure
        var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null) return false;

        // Check for approved time off requests that include this date
        // Vacation logic: StartDate 00:00 to EndDate+1 13:00
        // After logic: StartDate 16:00 to StartDate+1 13:00
        // SECURITY-AUDITED: SAFE — scoped by userId + companyId + date; returns boolean only
        var hasConflict = await _db.TimeOffRequests.IgnoreQueryFilters()
            .AnyAsync(t => t.UserId == userId &&
                          t.CompanyId == user.CompanyId &&
                          t.Status == RequestStatus.Approved &&
                          t.StartDate <= date &&
                          t.EndDate >= date);

        return hasConflict;
    }

    /// <summary>
    /// Get vacation details if user has an approved vacation that overlaps with the given date
    /// Returns (hasConflict, startDate, endDate, type)
    /// </summary>
    public async Task<(bool HasConflict, DateOnly? StartDate, DateOnly? EndDate, TimeOffType? Type)>
        GetVacationConflictDetailsAsync(int userId, DateOnly date)
    {
        // SECURITY-AUDITED: SAFE — scoped by specific userId parameter; no data exposure
        var user = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null) return (false, null, null, null);

        // SECURITY-AUDITED: SAFE — scoped by userId + companyId + date; returns only conflict dates/type
        var vacation = await _db.TimeOffRequests.IgnoreQueryFilters()
            .Where(t => t.UserId == userId &&
                       t.CompanyId == user.CompanyId &&
                       t.Status == RequestStatus.Approved &&
                       t.StartDate <= date &&
                       t.EndDate >= date)
            .FirstOrDefaultAsync();

        if (vacation == null)
            return (false, null, null, null);

        return (true, vacation.StartDate, vacation.EndDate, vacation.Type);
    }

    /// <summary>
    /// Create a new on-duty assignment
    /// </summary>
    public Task<(bool Success, string Message, OnDuty? OnDuty, BusyValidation? Validation, string? OverrideToken)> CreateOnDutyAsync(
        int assigneeId,
        DateOnly date,
        OnDutyType type,
        string? notes = null,
        bool forceAssign = false,
        int? moleculeId = null,
        string? overrideToken = null)
        => CreateForActorAsync(GetCurrentUserId(), assigneeId, date, type, notes, forceAssign, moleculeId, overrideToken);

    /// <inheritdoc/>
    public async Task<(bool Success, string Message, OnDuty? OnDuty, BusyValidation? Validation, string? OverrideToken)> CreateForActorAsync(
        int actingUserId,
        int assigneeId,
        DateOnly date,
        OnDutyType type,
        string? notes = null,
        bool forceAssign = false,
        int? moleculeId = null,
        string? overrideToken = null)
    {
        var currentUserId = actingUserId;
        int? companyId = null;
        try
        {
            var currentUser = await GetUserByIdAsync(currentUserId);
            companyId = currentUser?.CompanyId;

            if (currentUser == null)
                return (false, "User not authenticated.", null, null, null);

            // P0-07 (DEF-ODX): authorized for THIS assignee, not "holds an on-call grant somewhere". Authorization
            // only — the officer-rank and BusyService rules below are unchanged.
            if (!await CanManageDutyForUserAsync(currentUserId, assigneeId))
                return (false, "You do not have permission to create on-duty assignments.", null, null, null);

            // Officer-rank enforcement (kept here — molecule/feature-flag gate is OnDutyService-specific)
            var enforceRankEligibility = await _featureFlagService.IsEnabledAsync(FeatureFlagSeed.Flags.EnforceRankEligibility);
            if (enforceRankEligibility)
            {
                var requiresOfficer = await RequiresOfficerForDutyTypeAsync(type);
                if (requiresOfficer)
                {
                    var isEligible = await IsUserEligibleForDutyAsync(assigneeId, type, requireOfficer: true);
                    if (!isEligible)
                    {
                        _logger.LogWarning(
                            "User {UserId} is not eligible for duty type {DutyType} - officer rank required",
                            assigneeId, type);
                        return (false, "OFFICER_RANK_REQUIRED", null, null, null);
                    }
                }
            }

            var target = new BusyTarget.OnDuty(date, type, moleculeId ?? 0);

            var validation = await _busyService.ValidateAsync(target, assigneeId, currentUserId, overrideToken);
            if (!validation.CanProceed)
            {
                var firstErr = validation.Errors.FirstOrDefault();
                return (false, firstErr?.Key ?? "VALIDATION_FAILED", null, validation, null);
            }
            if (validation.Warnings.Count > 0 && !forceAssign)
            {
                var token = _busyService.GenerateOverrideToken(
                    target, assigneeId, validation.Warnings.Select(w => w.Key).ToList());
                return (false, "BUSY_OVERRIDE_REQUIRED", null, validation, token);
            }

            var onDuty = new OnDuty
            {
                UserId = assigneeId,
                Date = date,
                Type = type,
                Notes = notes?.Trim(),
                CreatedBy = currentUserId,
                CreatedAt = DateTime.UtcNow
            };

            _db.OnDuties.Add(onDuty);
            await _db.SaveChangesAsync();

            _logger.LogInformation("OnDuty {OnDutyId} ({Type}) created by user {CreatedBy} for user {UserId} on {Date}",
                onDuty.Id, type, currentUserId, assigneeId, date);

            if (forceAssign || !string.IsNullOrEmpty(overrideToken))
            {
                _logger.LogWarning("OnDuty {OnDutyId} was FORCE-ASSIGNED by user {CreatedBy} despite warnings for user {UserId} on {Date}",
                    onDuty.Id, currentUserId, assigneeId, date);
            }

            await BroadcastAsync(onDuty, OnCallChange.Assigned);

            return (true, "On-duty assignment created successfully.", onDuty, validation, null);
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, "Database error creating on-duty. CompanyId={CompanyId}, CreatedBy={CreatedBy}, AssigneeId={AssigneeId}, Date={Date}, Type={Type}",
                companyId, currentUserId, assigneeId, date, type);
            return (false, "An error occurred while creating the on-duty assignment.", null, null, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error creating on-duty. CompanyId={CompanyId}, CreatedBy={CreatedBy}, AssigneeId={AssigneeId}, Date={Date}, Type={Type}",
                companyId, currentUserId, assigneeId, date, type);
            return (false, "An error occurred while creating the on-duty assignment.", null, null, null);
        }
    }

    /// <summary>
    /// Cancel (soft delete) an on-duty assignment
    /// </summary>
    public Task<(bool Success, string Message)> CancelOnDutyAsync(int onDutyId, string? reason = null)
        => CancelForActorAsync(GetCurrentUserId(), onDutyId, reason);

    /// <inheritdoc/>
    public async Task<(bool Success, string Message)> CancelForActorAsync(int actingUserId, int onDutyId, string? reason = null)
    {
        var currentUserId = actingUserId;
        int? companyId = null;
        try
        {
            var currentUser = await GetUserByIdAsync(currentUserId);
            companyId = currentUser?.CompanyId;

            if (currentUser == null)
            {
                return (false, "User not authenticated.");
            }

            // OnDuty is global - must use IgnoreQueryFilters
            // SECURITY-AUDITED: SAFE — OnDuty is global by design; scoped by specific onDutyId; grant check follows
            var onDuty = await _db.OnDuties.IgnoreQueryFilters()
                .FirstOrDefaultAsync(o => o.Id == onDutyId);

            if (onDuty == null)
            {
                return (false, "On-duty assignment not found.");
            }

            // Check if already canceled
            if (onDuty.CanceledAt != null)
            {
                return (false, "On-duty assignment is already canceled.");
            }

            // P0-07 (DEF-ODX): authorized for the duty's person (home desk). This replaces the old mix of a
            // company-scoped Hakam/Katzin check and UNSCOPED ManageOnDuty/EditOnCallCalendar checks, which let any
            // holder cancel anyone's duty across areas and Projects (BV-13e). A row whose user no longer exists is
            // AdminAccess only.
            if (!await CanManageDutyForUserAsync(currentUserId, onDuty.UserId))
            {
                return (false, "You do not have permission to cancel this on-duty assignment.");
            }

            // Cancel the on-duty assignment
            onDuty.CanceledAt = DateTime.UtcNow;
            onDuty.CanceledBy = currentUserId;

            await _db.SaveChangesAsync();

            _logger.LogInformation("OnDuty {OnDutyId} canceled by user {CanceledBy}. Reason: {Reason}",
                onDutyId, currentUserId, reason ?? "None");

            await BroadcastAsync(onDuty, OnCallChange.Unassigned);

            return (true, "On-duty assignment canceled successfully.");
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, "Database error canceling on-duty. CompanyId={CompanyId}, CanceledBy={CanceledBy}, OnDutyId={OnDutyId}, Reason={Reason}",
                companyId, currentUserId, onDutyId, reason ?? "None");
            return (false, "An error occurred while canceling the on-duty assignment.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error canceling on-duty. CompanyId={CompanyId}, CanceledBy={CanceledBy}, OnDutyId={OnDutyId}, Reason={Reason}",
                companyId, currentUserId, onDutyId, reason ?? "None");
            return (false, "An error occurred while canceling the on-duty assignment.");
        }
    }

    /// <summary>
    /// Get on-duty assignments with optional filtering
    /// </summary>
    public async Task<List<OnDuty>> GetOnDutiesAsync(
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        int? userId = null,
        OnDutyType? type = null,
        bool? includeCanceled = false)
    {
        // OnDuty is global - must use IgnoreQueryFilters
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; re-filtered by date/userId/type parameters
        var query = _db.OnDuties.IgnoreQueryFilters()
            .Include(o => o.User)
            .Include(o => o.Creator)
            .Include(o => o.Canceler)
            .AsQueryable();

        if (startDate.HasValue)
        {
            query = query.Where(o => o.Date >= startDate.Value);
        }

        if (endDate.HasValue)
        {
            query = query.Where(o => o.Date <= endDate.Value);
        }

        if (userId.HasValue)
        {
            query = query.Where(o => o.UserId == userId.Value);
        }

        if (type.HasValue)
        {
            query = query.Where(o => o.Type == type.Value);
        }

        if (includeCanceled == false)
        {
            query = query.Where(o => o.CanceledAt == null);
        }

        return await query
            .OrderBy(o => o.Date)
            .ThenBy(o => o.Type)
            .ThenBy(o => o.CreatedAt)
            .ToListAsync();
    }

    /// <summary>
    /// Get an on-duty assignment by ID
    /// </summary>
    public async Task<OnDuty?> GetOnDutyByIdAsync(int onDutyId)
    {
        // OnDuty is global - must use IgnoreQueryFilters
        // SECURITY-AUDITED: SAFE — OnDuty is global by design; scoped by specific onDutyId
        return await _db.OnDuties.IgnoreQueryFilters()
            .Include(o => o.User)
            .Include(o => o.Creator)
            .Include(o => o.Canceler)
            .FirstOrDefaultAsync(o => o.Id == onDutyId);
    }

    /// <summary>
    /// Get users eligible for a specific duty type, optionally requiring officer rank.
    /// </summary>
    public async Task<List<AppUser>> GetEligibleUsersForDutyAsync(OnDutyType dutyType, bool requireOfficer = false)
    {
        // SECURITY-AUDITED: SAFE — OnDuty is global/cross-company by design; filtered by IsActive and optional rank
        var query = _db.Users
            .IgnoreQueryFilters() // OnDuty is cross-company
            .Where(u => u.IsActive);

        if (requireOfficer)
        {
            // Officers have rank >= 9 (SegenMishne)
            query = query.Where(u => (int)u.Rank >= 9);
        }

        return await query
            .OrderBy(u => u.DisplayName)
            .ToListAsync();
    }

    /// <summary>
    /// Check if a duty type requires officer rank.
    /// </summary>
    public async Task<bool> RequiresOfficerForDutyTypeAsync(OnDutyType type)
    {
        // Built-in Lead type (Katzin) requires officer
        if (type == OnDutyType.Lead)
            return true;

        // Check custom types
        var customConfig = await _db.OnDutyTypeConfigs
            .FirstOrDefaultAsync(c => c.TypeValue == (int)type && c.IsActive);

        return customConfig?.RequiresOfficerRank ?? false;
    }

    public async Task<bool> IsValidDutyTypeAsync(int typeValue)
    {
        // Built-in types are always valid
        if (Enum.IsDefined(typeof(OnDutyType), typeValue))
            return true;

        // Check custom types in OnDutyTypeConfig
        return await _db.OnDutyTypeConfigs.AnyAsync(c => c.TypeValue == typeValue && c.IsActive);
    }

    /// <summary>
    /// Check if a specific user is eligible for a duty type.
    /// </summary>
    public async Task<bool> IsUserEligibleForDutyAsync(int userId, OnDutyType dutyType, bool requireOfficer = false)
    {
        // SECURITY-AUDITED: SAFE — scoped by specific userId; returns boolean eligibility check only
        var user = await _db.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == userId);

        if (user == null || !user.IsActive)
            return false;

        if (requireOfficer && !user.Rank.IsOfficer())
            return false;

        return true;
    }

    /// <inheritdoc/>
    public async Task<ShiftManager.Models.Validation.OnDutyAssignmentValidation> ValidateOnDutyAssignmentAsync(
        int userId,
        DateOnly date,
        OnDutyType type,
        int moleculeId,
        string? overrideToken = null,
        CancellationToken ct = default)
    {
        // SECURITY-AUDITED: moleculeId is used ONLY for HMAC token scoping (BusyService.TargetCanonical
        // encodes it for OnDuty), not for a boundary check. OnDuty is global by design — no MoleculeId
        // column on the entity. The molecule boundary is enforced at the page-handler layer via
        // grant verification (Justice eligibility handler resolves moleculeId from caller's company).
        var target = new BusyTarget.OnDuty(date, type, moleculeId);
        var v = await _busyService.ValidateAsync(target, userId, actorUserId: 0, overrideToken);
        return new ShiftManager.Models.Validation.OnDutyAssignmentValidation(v.CanProceed, v.Errors, v.Warnings);
    }
}
