using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>PT-16 RED stub: compiles, does not release anything yet. The C19-1 rule below is the purge's own query, moved here unchanged.</summary>
public sealed class ShiftInstanceDeskReleaseService : IShiftInstanceDeskReleaseService
{
    private readonly AppDbContext _db;

    public ShiftInstanceDeskReleaseService(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>The C19-1 rule: which of <paramref name="instanceIds"/> (all stamped with <paramref name="companyId"/>) carry an assignment of another desk.</summary>
    public static async Task<List<int>> FindInstanceIdsCarryingOtherDesksAssignmentsAsync(AppDbContext db, List<int> instanceIds, int companyId)
    {
        // SECURITY-AUDITED: SAFE — read-only; the tenant filter would hide exactly the rows this check is for (other
        // desks' assignments). It is bounded by explicit instance ids that the caller's own desk-scoped query returned and
        // by CompanyId != this desk, and it returns only instance ids that stay inside the caller: they decide which
        // of this desk's instances to keep. No other desk's data is read out, changed or deleted.
        return await db.ShiftAssignments
            .IgnoreQueryFilters()
            .Where(sa => sa.CompanyId != companyId && instanceIds.Contains(sa.ShiftInstanceId))
            .Select(sa => sa.ShiftInstanceId)
            .Distinct()
            .ToListAsync();
    }

    public Task<DeskShiftRelease> PreviewDeskShiftReleaseAsync(int companyId) =>
        throw new NotImplementedException("PT-16 RED stub");

    public Task<DeskShiftRelease> ReleaseDeskShiftsAsync(int companyId) =>
        throw new NotImplementedException("PT-16 RED stub");
}
