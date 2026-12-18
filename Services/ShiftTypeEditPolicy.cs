using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// PT-37: the edit check that used to live inside the Blueprints page (<c>CheckEditGrantForShiftTypeAsync</c>), moved here unchanged
/// so the legacy Table page can ask the same question. Two steps:
/// <list type="number">
///   <item>Scope: the user needs an EditShiftTypes grant that covers the shift's scope (Area / Molecule / Company); for an Area-scope
///   type the grant must really reach that area (see <c>HasGrantReachingAreaAsync</c>, L1).</item>
///   <item>Job type: for a shift with a specific JobTypeId the user needs at least one EditShiftTypes grant whose JobTypeId is null
///   (cross-job-type, e.g. a director) or equals the shift's. Global shifts (JobTypeId null) skip this step.</item>
/// </list>
/// </summary>
public sealed class ShiftTypeEditPolicy : IShiftTypeEditPolicy
{
    private readonly IGrantService _grantService;
    private readonly AppDbContext _db;
    private readonly ITenantResolver _tenantResolver;

    public ShiftTypeEditPolicy(IGrantService grantService, AppDbContext db, ITenantResolver tenantResolver)
    {
        _grantService = grantService;
        _db = db;
        _tenantResolver = tenantResolver;
    }

    /// <summary>The generic refusal text, in the viewer's language.</summary>
    public static string InsufficientPermissionsMessage()
        => IsHebrewUi() ? "אין לך הרשאה לערוך את סוג המשמרת הזה" : "Insufficient permissions";

    public async Task<(bool Allowed, string? Reason)> CanEditAsync(int userId, ShiftType shiftType)
    {
        bool hasScopeGrant = shiftType.Scope switch
        {
            ShiftScope.Area => shiftType.AreaId.HasValue &&
                await _grantService.HasGrantWithScopeAsync(userId, "EditShiftTypes", areaId: shiftType.AreaId) &&
                await HasGrantReachingAreaAsync(userId, shiftType.AreaId.Value),
            ShiftScope.Molecule => shiftType.MoleculeId.HasValue &&
                await _grantService.HasGrantWithScopeAsync(userId, "EditShiftTypes", moleculeId: shiftType.MoleculeId),
            ShiftScope.Company => await _grantService.HasGrantWithScopeAsync(userId, "EditShiftTypes",
                companyId: shiftType.CompanyId ?? _tenantResolver.GetCurrentTenantId()),
            _ => false
        };

        if (!hasScopeGrant)
            return (false, InsufficientPermissionsMessage());

        // Global shifts (no JobType binding) - any holder of the scope grant may edit
        if (!shiftType.JobTypeId.HasValue)
            return (true, null);

        // JobType-specific shift - look up the user's EditShiftTypes grants and verify at least one
        // covers this JobType (either cross-JobType via JobTypeId=null, or an exact match).
        // Note: HasGrantWithScopeAsync's Molecule/Area/Project branches do not enforce grant.JobTypeId,
        // so this explicit check is where useOwnJobType actually gates behavior for Lead/Director.
        var grantType = await _grantService.GetGrantTypeByKeyAsync("EditShiftTypes");
        if (grantType == null)
            return (false, InsufficientPermissionsMessage());

        var userGrants = await _grantService.GetUserGrantsByTypeAsync(userId, grantType.Id);
        bool hasJobTypeAccess = userGrants.Any(g => g.CanOwn &&
            (!g.JobTypeId.HasValue || g.JobTypeId == shiftType.JobTypeId));
        if (hasJobTypeAccess)
            return (true, null);

        var jobType = await _db.JobTypes.FirstOrDefaultAsync(jt => jt.Id == shiftType.JobTypeId);
        var name = !string.IsNullOrWhiteSpace(jobType?.DisplayName) ? jobType!.DisplayName
                 : !string.IsNullOrWhiteSpace(jobType?.Name) ? jobType!.Name
                 : (IsHebrewUi() ? "זה" : "this");
        var msg = IsHebrewUi()
            ? $"זו אינה משמרת {name} — אין לך הרשאה לערוך משמרות מסוג אחר"
            : $"This isn't a {name} shift — you don't have permission to edit shifts of a different JobType";
        return (false, msg);
    }

    /// <summary>
    /// L1: an Area-scope shift type is "cross-molecule, AreaAdmin-level management only", but the answer of
    /// <see cref="IGrantService.HasGrantWithScopeAsync"/> to "areaId = X" also says yes to a holder of a MOLECULE-scoped grant at their own
    /// molecule (its own-molecule fallback does not look at the area), whichever area X is. So the scope answer alone is not enough:
    /// the user also needs a CanOwn EditShiftTypes grant that really reaches the type's area - an Area grant on that very area, or a
    /// Project grant on the project the area belongs to. This only ever takes a yes away; the grant service itself is unchanged
    /// (a change there touches every grant check and needs its own audited batch).
    /// </summary>
    private async Task<bool> HasGrantReachingAreaAsync(int userId, int areaId)
    {
        var grantType = await _grantService.GetGrantTypeByKeyAsync("EditShiftTypes");
        if (grantType == null)
            return false;

        var grants = await _grantService.GetUserGrantsByTypeAsync(userId, grantType.Id);
        if (grants.Any(g => g.CanOwn && g.AreaId == areaId))
            return true;

        var projectGrantIds = grants.Where(g => g.CanOwn && g.ProjectId.HasValue).Select(g => g.ProjectId!.Value).ToList();
        if (projectGrantIds.Count == 0)
            return false;

        // Area has no tenant query filter; the area is the shift type's own, so this reads nothing the caller did not name.
        var areaProjectId = await _db.Areas.AsNoTracking()
            .Where(a => a.Id == areaId)
            .Select(a => (int?)a.ProjectId)
            .FirstOrDefaultAsync();
        return areaProjectId.HasValue && projectGrantIds.Contains(areaProjectId.Value);
    }

    private static bool IsHebrewUi()
        => CultureInfo.CurrentUICulture.Name.StartsWith("he", StringComparison.OrdinalIgnoreCase);
}
