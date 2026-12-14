using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// The single rule for which areas the On-Call page offers a user: a <c>ViewAllAreas</c> holder sees every active area;
/// everyone else sees the area of their home desk's molecule plus the area of ANY grant row that carries an AreaId.
///
/// Shared by the On-Call page (the area selector) and the On-Call data endpoints
/// (<see cref="IScopeFilterService.ValidateScopeAccessAsync"/>, FX-1 / C41), so the areas a user can SEE and REFRESH
/// cannot drift apart. The rule is deliberately the PAGE's (wider than the annotation resolver's R91 rule, DEF-OCAREA);
/// it spans Projects for a ViewAllAreas holder, so a caller that must stay inside one Project applies the Project bound
/// itself (<see cref="CalendarActiveDesk"/>).
/// </summary>
public static class OnCallCalendarAccess
{
    public static async Task<List<Area>> GetViewableAreasAsync(AppDbContext db, IGrantService grantService, int userId)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(grantService);

        // On-Duty is global but the view can be filtered by area: users with Director+ role see all areas, others see
        // their company's area.
        // SECURITY-AUDITED: SAFE — reads one user's own row by explicit id (the caller's); the home desk may differ from the
        // active desk the tenant filter follows, so the filter must be bypassed.
        var user = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null)
            return new List<Area>();

        var viewable = new List<Area>();
        var canViewAllAreas = await grantService.HasGrantAsync(userId, "ViewAllAreas");
        if (canViewAllAreas)
        {
            // Users with ViewAllAreas grant see all active areas
            return await db.Areas
                .Where(a => a.IsActive)
                .OrderBy(a => a.DisplayName)
                .ToListAsync();
        }

        // Others see areas from their grants or their own company's area (via Molecule)
        var company = await db.Companies
            .Include(c => c.Molecule)
            .FirstOrDefaultAsync(c => c.Id == user.CompanyId);
        if (company?.Molecule?.AreaId != null)
        {
            var area = await db.Areas.FirstOrDefaultAsync(a => a.Id == company.Molecule.AreaId && a.IsActive);
            if (area != null)
                viewable = new List<Area> { area };
        }

        // Also add areas from grants
        var userGrants = await grantService.GetUserGrantsAsync(userId);
        var grantAreaIds = userGrants
            .Where(g => g.AreaId.HasValue)
            .Select(g => g.AreaId!.Value)
            .Distinct()
            .ToList();

        if (grantAreaIds.Any())
        {
            var grantAreas = await db.Areas
                .Where(a => grantAreaIds.Contains(a.Id) && a.IsActive)
                .ToListAsync();

            foreach (var area in grantAreas)
            {
                if (!viewable.Any(a => a.Id == area.Id))
                    viewable.Add(area);
            }

            viewable = viewable.OrderBy(a => a.DisplayName).ToList();
        }

        return viewable;
    }

    /// <summary>The ids of <see cref="GetViewableAreasAsync"/>.</summary>
    public static async Task<HashSet<int>> GetViewableAreaIdsAsync(AppDbContext db, IGrantService grantService, int userId)
        => (await GetViewableAreasAsync(db, grantService, userId)).Select(a => a.Id).ToHashSet();
}
