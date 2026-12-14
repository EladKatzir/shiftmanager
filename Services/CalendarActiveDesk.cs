using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>The caller's ACTIVE desk with its molecule and Project.</summary>
/// <param name="DeskId">The active (switcher-aware) desk.</param>
/// <param name="MoleculeId">The desk's molecule — "the caller's own molecule" of every calendar page.</param>
/// <param name="ProjectId">The desk's Project — the bound of every calendar read (PDR-09).</param>
public sealed record ActiveDeskScope(int DeskId, int MoleculeId, int ProjectId);

/// <summary>
/// The one lookup of the Project bound the calendar reads share: the Project of the caller's ACTIVE, switcher-aware desk
/// (Owner selector, member cookie validated against the MemberCompanyIds claim, else the login desk) — for everyone, an
/// Owner or a Project-scoped grant holder included. Used by the annotation scope resolver (FND-01), the realtime hub's
/// Shifts rule and the data endpoints' <see cref="IScopeFilterService.ValidateScopeAccessAsync"/> (FX-1, C41), so the
/// bound cannot drift between them.
/// </summary>
public static class CalendarActiveDesk
{
    /// <summary>The active desk, or null when no desk is established (no tenant, a desk outside the hierarchy): every
    /// caller treats null as "no access" (fail closed).</summary>
    public static async Task<ActiveDeskScope?> ResolveAsync(AppDbContext db, ITenantResolver tenantResolver)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(tenantResolver);

        var activeDeskId = tenantResolver.GetCurrentTenantId();
        if (activeDeskId <= 0)
            return null;

        // Company, Molecule and Area have no tenant query filter.
        var desk = await db.Companies
            .Where(c => c.Id == activeDeskId && c.Molecule != null)
            .Select(c => new { MoleculeId = c.MoleculeId!.Value, c.Molecule!.Area.ProjectId })
            .FirstOrDefaultAsync();
        return desk is null ? null : new ActiveDeskScope(activeDeskId, desk.MoleculeId, desk.ProjectId);
    }
}
