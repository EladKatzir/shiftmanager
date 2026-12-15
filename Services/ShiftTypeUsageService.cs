using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// PT-06: counts what hangs on a shift type across every desk. The queries run with <c>IgnoreQueryFilters()</c> because the tenant
/// filters of <see cref="ShiftInstance"/>, <see cref="ShiftAssignment"/> and <see cref="ShiftProgram"/> would show the caller's desk
/// only, while deleting the shift type cascades through all of them. Only counts leave the service, never a row.
/// </summary>
public sealed class ShiftTypeUsageService : IShiftTypeUsageService
{
    private readonly AppDbContext _db;

    public ShiftTypeUsageService(AppDbContext db) => _db = db;

    /// <summary>True for the built-in status types HOME, HOME_AM, HOME_PM and OFFLINE (they carry no job type and are never deleted).</summary>
    public static bool IsSystemKey(string? key) => ShiftType.IsHomeKey(key) || key == ShiftType.KEY_OFFLINE;

    public async Task<ShiftTypeUsage> GetUsageAsync(int shiftTypeId)
    {
        // ShiftType has no tenant filter (scope-based visibility), so this lookup needs no IgnoreQueryFilters.
        var key = await _db.ShiftTypes.AsNoTracking()
            .Where(st => st.Id == shiftTypeId)
            .Select(st => st.Key)
            .FirstOrDefaultAsync();
        if (key == null)
            return new ShiftTypeUsage(0, 0, 0, 0, 0, false);

        // SECURITY-AUDITED: IgnoreQueryFilters replaces the viewer's-desk tenant filter by the bound ShiftTypeId == shiftTypeId on
        // every query below; the caller authorizes the shift type itself, and nothing but counts leaves this method.
        var instances = _db.ShiftInstances.IgnoreQueryFilters().AsNoTracking().Where(i => i.ShiftTypeId == shiftTypeId);
        var assignments = _db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.ShiftInstance.ShiftTypeId == shiftTypeId && (a.UserId != null || a.TraineeUserId != null));
        var programs = _db.ShiftPrograms.IgnoreQueryFilters().AsNoTracking().Where(p => p.ShiftTypeId == shiftTypeId);
        var overrides = _db.ShiftCapacityOverrides.IgnoreQueryFilters().AsNoTracking().Where(o => o.ShiftTypeId == shiftTypeId);

        var desks = new HashSet<int>(await instances.Select(i => i.CompanyId).Distinct().ToListAsync());
        desks.UnionWith(await assignments.Select(a => a.CompanyId).Distinct().ToListAsync());
        desks.UnionWith(await programs.Select(p => p.CompanyId).Distinct().ToListAsync());

        return new ShiftTypeUsage(
            Instances: await instances.CountAsync(),
            Assignments: await assignments.CountAsync(),
            Desks: desks.Count,
            Programs: await programs.CountAsync(),
            CapacityOverrides: await overrides.CountAsync(),
            IsSystem: IsSystemKey(key));
    }
}
