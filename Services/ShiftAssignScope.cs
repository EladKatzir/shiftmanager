using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// P0-09 (DEF-AES): the single rule for WHO may assign, clear or reshape a shift type's cells and WHICH desk a new
/// instance of it is stamped on. Every assignment path delegates here (live Calendar/Table handlers, Draft Mode
/// staging + commit, /Assignments/Manage) so the rule cannot drift between them.
/// </summary>
public interface IShiftAssignScope
{
    /// <summary>
    /// True when <paramref name="userId"/> may assign in <paramref name="shiftType"/>'s OWN scope and job type:
    /// AdminAccess (accepted unscoped, RD-04); a type with a CompanyId → the company check only (ShiftScopeRedesign
    /// left rows with both a CompanyId and Scope = Molecule); Area scope → any AssignShifts grant covering the area or a
    /// molecule/desk inside it (RD-03); Molecule scope → the molecule check, or a desk-scoped grant whose desk belongs to
    /// the molecule (RD-11). Never the caller's desk, never an all-null scope; a type with no scope → false.
    /// </summary>
    Task<bool> CanAssignAsync(int userId, ShiftType shiftType);

    /// <summary>
    /// True when <paramref name="userId"/> may assign on the (molecule, job type) board — the Draft Mode entry rule:
    /// AdminAccess, the molecule check for that job type, or a job-type-compatible desk grant inside the molecule (RD-11).
    /// </summary>
    Task<bool> CanAssignForCalendarAsync(int userId, int moleculeId, int? jobTypeId);

    /// <summary>
    /// The desk a NEW instance of <paramref name="shiftType"/> is stamped on, deterministically and always inside the
    /// type's scope: the type's own CompanyId; else the actor's active desk (switcher-aware when the actor is the
    /// current request's user, otherwise their home desk) if it lies inside the scope; else the assignee's home desk if
    /// it does; else the scope's lowest-Id non-headquarters desk; else its lowest-Id desk. Null when no desk lies inside
    /// the scope — callers must then refuse to create the instance (never default a desk).
    /// </summary>
    Task<int?> ResolveInstanceCompanyIdAsync(ShiftType shiftType, int actorUserId, int? assigneeUserId);

    /// <summary>
    /// True when desk <paramref name="companyId"/> lies inside <paramref name="shiftType"/>'s scope — the type's own
    /// CompanyId; else a desk of its molecule; for an Area type, a desk of any molecule of its area. The same bound the
    /// stamp uses (P0-09 fix round 1, R79: /Assignments/Manage offers the caller's active desk's people only when that
    /// desk is inside the scope).
    /// </summary>
    Task<bool> IsDeskInScopeAsync(ShiftType shiftType, int companyId);
}

/// <inheritdoc cref="IShiftAssignScope"/>
public sealed class ShiftAssignScope : IShiftAssignScope
{
    private const string AssignShiftsKey = "AssignShifts";

    private readonly AppDbContext _db;
    private readonly IGrantService _grantService;
    private readonly ITenantResolver _tenantResolver;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public ShiftAssignScope(AppDbContext db, IGrantService grantService, ITenantResolver tenantResolver,
        IHttpContextAccessor httpContextAccessor)
    {
        _db = db;
        _grantService = grantService;
        _tenantResolver = tenantResolver;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <inheritdoc/>
    public async Task<bool> CanAssignAsync(int userId, ShiftType shiftType)
    {
        ArgumentNullException.ThrowIfNull(shiftType);
        if (userId <= 0)
            return false;

        if (await _grantService.HasGrantAsync(userId, "AdminAccess"))
            return true;

        // Company first: the type's own desk is its scope, whatever Scope says.
        if (shiftType.CompanyId.HasValue)
        {
            return await _grantService.HasGrantWithScopeAsync(userId, AssignShiftsKey,
                companyId: shiftType.CompanyId.Value, jobTypeId: shiftType.JobTypeId);
        }

        if (shiftType.Scope == ShiftScope.Area && shiftType.AreaId.HasValue)
            return await HoldsAssignShiftsInAreaAsync(userId, shiftType.AreaId.Value, shiftType.JobTypeId);

        // Molecule scope (and an Area-scoped legacy row without an AreaId but with a creator molecule — the narrower
        // molecule bound is used rather than none).
        if (shiftType.MoleculeId.HasValue)
            return await CanAssignInMoleculeAsync(userId, shiftType.MoleculeId.Value, shiftType.JobTypeId);

        return false;
    }

    /// <inheritdoc/>
    public async Task<bool> CanAssignForCalendarAsync(int userId, int moleculeId, int? jobTypeId)
    {
        if (userId <= 0 || moleculeId <= 0)
            return false;

        if (await _grantService.HasGrantAsync(userId, "AdminAccess"))
            return true;

        return await CanAssignInMoleculeAsync(userId, moleculeId, jobTypeId);
    }

    /// <inheritdoc/>
    public async Task<int?> ResolveInstanceCompanyIdAsync(ShiftType shiftType, int actorUserId, int? assigneeUserId)
    {
        ArgumentNullException.ThrowIfNull(shiftType);

        if (shiftType.CompanyId.HasValue)
            return shiftType.CompanyId.Value;

        var desks = await ScopeDesksAsync(shiftType);
        if (desks.Count == 0)
            return null;

        var deskIds = desks.Select(d => d.Id).ToHashSet();

        var actorDesk = await ActiveDeskOfAsync(actorUserId);
        if (actorDesk is int a && deskIds.Contains(a))
            return a;

        if (assigneeUserId is int assigneeId && assigneeId > 0)
        {
            var assigneeDesk = await HomeDeskOfAsync(assigneeId);
            if (assigneeDesk is int b && deskIds.Contains(b))
                return b;
        }

        // Headquarters desks are excluded from Justice, so a non-HQ desk is preferred; HQ only when nothing else exists.
        var nonHq = desks.Where(d => !d.IsHeadquarters).Select(d => d.Id).ToList();
        return nonHq.Count > 0 ? nonHq.Min() : desks.Min(d => d.Id);
    }

    /// <inheritdoc/>
    public async Task<bool> IsDeskInScopeAsync(ShiftType shiftType, int companyId)
    {
        ArgumentNullException.ThrowIfNull(shiftType);
        if (companyId <= 0)
            return false;

        if (shiftType.CompanyId.HasValue)
            return shiftType.CompanyId.Value == companyId;

        return (await ScopeDesksAsync(shiftType)).Exists(d => d.Id == companyId);
    }

    // ---------------------------------------------------------------------------------------------------------------

    private readonly record struct ScopeDesk(int Id, bool IsHeadquarters);

    /// <summary>The desks inside a type WITHOUT a CompanyId: its area's molecules' desks (Area scope with an AreaId),
    /// else its molecule's desks; empty when the type has neither bound.</summary>
    private async Task<List<ScopeDesk>> ScopeDesksAsync(ShiftType shiftType)
    {
        List<int> moleculeIds;
        if (shiftType.Scope == ShiftScope.Area && shiftType.AreaId.HasValue)
        {
            var areaId = shiftType.AreaId.Value;
            // SECURITY-AUDITED: SAFE — Molecule has no tenant filter; reads the molecule ids of the shift type's own
            // area to bound the scope. Nothing is returned to the caller but desk ids inside that bound.
            moleculeIds = await _db.Molecules.IgnoreQueryFilters()
                .Where(m => m.AreaId == areaId)
                .Select(m => m.Id)
                .ToListAsync();
        }
        else if (shiftType.MoleculeId.HasValue)
        {
            moleculeIds = new List<int> { shiftType.MoleculeId.Value };
        }
        else
        {
            return new List<ScopeDesk>();
        }

        // SECURITY-AUDITED: SAFE — Company has no tenant filter; the desks inside the shift type's own scope (id + HQ
        // flag only), used to pick or test one of them.
        var desks = await _db.Companies.IgnoreQueryFilters()
            .Where(c => c.MoleculeId.HasValue && moleculeIds.Contains(c.MoleculeId.Value))
            .Select(c => new { c.Id, c.IsHeadquarters })
            .ToListAsync();
        return desks.Select(d => new ScopeDesk(d.Id, d.IsHeadquarters)).ToList();
    }

    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Molecule rule: the GrantService molecule check for this job type, or (RD-11) a desk-scoped grant whose
    /// desk belongs to the molecule — HasGrantWithScopeAsync has no desk → molecule cascade.</summary>
    private async Task<bool> CanAssignInMoleculeAsync(int userId, int moleculeId, int? jobTypeId)
    {
        if (await _grantService.HasGrantWithScopeAsync(userId, AssignShiftsKey, moleculeId: moleculeId, jobTypeId: jobTypeId))
            return true;

        var rows = await AssignShiftsRowsAsync(userId);
        var deskRows = rows.Where(r => r.CompanyId.HasValue && JobTypeCompatible(r, jobTypeId))
            .Select(r => r.CompanyId!.Value)
            .Distinct()
            .ToList();
        if (deskRows.Count == 0)
            return false;

        // SECURITY-AUDITED: SAFE — Company has no tenant filter; tests whether one of the caller's OWN grant desks
        // belongs to the molecule. No row is returned.
        return await _db.Companies.IgnoreQueryFilters()
            .AnyAsync(c => deskRows.Contains(c.Id) && c.MoleculeId == moleculeId);
    }

    /// <summary>RD-03 area rule: an AssignShifts row, job-type compatible, whose scope covers the area — a Project row
    /// of the area's project, the area itself, a molecule inside it or a desk inside it.</summary>
    private async Task<bool> HoldsAssignShiftsInAreaAsync(int userId, int areaId, int? jobTypeId)
    {
        var rows = (await AssignShiftsRowsAsync(userId)).Where(r => JobTypeCompatible(r, jobTypeId)).ToList();
        if (rows.Count == 0)
            return false;

        // SECURITY-AUDITED: SAFE — Area has no tenant filter; one row by explicit id, to learn its project.
        var area = await _db.Areas.IgnoreQueryFilters()
            .Where(x => x.Id == areaId)
            .Select(x => new { x.Id, x.ProjectId })
            .FirstOrDefaultAsync();
        if (area == null)
            return false;

        if (rows.Any(r => (r.ProjectId.HasValue && r.ProjectId.Value == area.ProjectId)
                          || (r.AreaId.HasValue && r.AreaId.Value == area.Id)))
            return true;

        // SECURITY-AUDITED: SAFE — the molecule ids inside this one area, compared with the caller's own grant rows.
        var moleculeIds = await _db.Molecules.IgnoreQueryFilters()
            .Where(m => m.AreaId == area.Id)
            .Select(m => m.Id)
            .ToListAsync();
        if (rows.Any(r => r.MoleculeId.HasValue && moleculeIds.Contains(r.MoleculeId.Value)))
            return true;

        var grantDesks = rows.Where(r => r.CompanyId.HasValue).Select(r => r.CompanyId!.Value).Distinct().ToList();
        if (grantDesks.Count == 0)
            return false;

        // SECURITY-AUDITED: SAFE — tests whether one of the caller's OWN grant desks lies inside the area.
        return await _db.Companies.IgnoreQueryFilters()
            .AnyAsync(c => grantDesks.Contains(c.Id) && c.MoleculeId.HasValue && moleculeIds.Contains(c.MoleculeId.Value));
    }

    /// <summary>The caller's usable AssignShifts rows: CanOwn, and never a self-scoped (all-null) row.</summary>
    private async Task<List<Grant>> AssignShiftsRowsAsync(int userId)
    {
        var grantType = await _grantService.GetGrantTypeByKeyAsync(AssignShiftsKey);
        if (grantType == null)
            return new List<Grant>();

        var rows = await _grantService.GetUserGrantsByTypeAsync(userId, grantType.Id);
        return rows.Where(r => r.CanOwn && !IsSelfScoped(r)).ToList();
    }

    private static bool IsSelfScoped(Grant g)
        => !g.ProjectId.HasValue && !g.AreaId.HasValue && !g.MoleculeId.HasValue
           && !g.DepartmentId.HasValue && !g.CompanyId.HasValue && !g.JobTypeId.HasValue;

    /// <summary>Grant job type null, or equal to the shift's; a shift without a job type is matched only by grants
    /// without one.</summary>
    private static bool JobTypeCompatible(Grant g, int? jobTypeId)
        => !g.JobTypeId.HasValue || (jobTypeId.HasValue && g.JobTypeId.Value == jobTypeId.Value);

    /// <summary>The switcher-aware active desk when <paramref name="userId"/> is the current request's user; otherwise
    /// (no HTTP context, or another actor) the user's home desk.</summary>
    private async Task<int?> ActiveDeskOfAsync(int userId)
    {
        if (userId <= 0)
            return null;

        if (CurrentRequestUserId() == userId)
        {
            var tenantId = _tenantResolver.GetCurrentTenantId();
            if (tenantId > 0)
                return tenantId;
        }

        return await HomeDeskOfAsync(userId);
    }

    private async Task<int?> HomeDeskOfAsync(int userId)
    {
        // SECURITY-AUDITED: SAFE — one user's home desk by explicit id (the actor or the assignee, possibly on another
        // desk than the request's tenant); only the desk id is read and it is only compared with the scope's desks.
        var desk = await _db.Users.IgnoreQueryFilters()
            .Where(u => u.Id == userId)
            .Select(u => (int?)u.CompanyId)
            .FirstOrDefaultAsync();
        return desk is > 0 ? desk : null;
    }

    private int? CurrentRequestUserId()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user == null)
            return null;

        // Cookie / Griffin sign-in issues NameIdentifier; the REST API key middleware adds "UserId".
        var raw = user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.FindFirst("UserId")?.Value;
        return int.TryParse(raw, out var id) ? id : null;
    }
}
