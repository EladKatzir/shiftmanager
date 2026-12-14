using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>
/// The single rule for which molecules' Chores calendars a user may view: every active molecule the <c>ViewChores</c>
/// or <c>AssignChores</c> grant reaches, plus the caller's own molecule (the ACTIVE desk's, since R93).
///
/// Shared by the Chores page (which molecules to offer), the annotation scope resolver and the Chores data endpoints
/// (<see cref="IScopeFilterService.ValidateScopeAccessAsync"/>), so the molecules a user can SEE, ANNOTATE and REFRESH
/// cannot drift apart. The Project bound is applied by the callers that need it (<see cref="CalendarActiveDesk"/>).
/// </summary>
public static class ChoreCalendarAccess
{
    public static async Task<HashSet<int>> GetViewableMoleculeIdsAsync(
        AppDbContext db, IGrantService grantService, int userId, int? ownMoleculeId)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(grantService);

        // Grant-based scope resolution that handles all scope levels (Project → Area → Molecule → Company → Self).
        var candidateIds = new HashSet<int>(
            await grantService.GetAccessibleMoleculeIdsForGrantAsync(userId, "ViewChores"));

        // Also the molecules of the AssignChores grant.
        foreach (var id in await grantService.GetAccessibleMoleculeIdsForGrantAsync(userId, "AssignChores"))
            candidateIds.Add(id);

        // Always the user's own molecule as fallback.
        if (ownMoleculeId.HasValue)
            candidateIds.Add(ownMoleculeId.Value);

        if (candidateIds.Count == 0)
            return candidateIds;

        // SECURITY-AUDITED: SAFE — Molecule has no tenant query filter; the id set is already the caller's
        // grant-derived reach plus their own molecule, so this only removes inactive ones.
        var activeIds = await db.Molecules
            .Where(m => candidateIds.Contains(m.Id) && m.IsActive)
            .Select(m => m.Id)
            .ToListAsync();

        return activeIds.ToHashSet();
    }
}
