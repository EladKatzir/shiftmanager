using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <inheritdoc />
public sealed class DeskShiftVisibilityService : IDeskShiftVisibilityService
{
    private readonly AppDbContext _db;
    private readonly ITenantResolver _tenantResolver;

    public DeskShiftVisibilityService(AppDbContext db, ITenantResolver tenantResolver)
    {
        _db = db;
        _tenantResolver = tenantResolver;
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<int>> GetHiddenShiftTypeIdsAsync()
    {
        // The tenant query filter already confines the table to the current desk; the explicit predicate keeps that true on a context
        // built without the filters (a unit-test or tool context) and costs nothing.
        var desk = _tenantResolver.GetCurrentTenantId();
        var ids = await _db.DeskHiddenShiftTypes.AsNoTracking()
            .Where(h => h.CompanyId == desk)
            .Select(h => h.ShiftTypeId)
            .ToListAsync();
        return ids.ToHashSet();
    }

    /// <inheritdoc />
    public async Task<bool> SetHiddenAsync(int shiftTypeId, bool hidden, int hiddenByUserId)
    {
        // The desk is the request's tenant (the viewed desk of a switched user), never a value the caller passes.
        var desk = _tenantResolver.GetCurrentTenantId();
        if (desk <= 0)
            throw new InvalidOperationException("Hiding a shift type needs a current desk.");

        var existing = await _db.DeskHiddenShiftTypes
            .FirstOrDefaultAsync(h => h.CompanyId == desk && h.ShiftTypeId == shiftTypeId);

        if (!hidden)
        {
            if (existing is null)
                return false;
            _db.DeskHiddenShiftTypes.Remove(existing);
            await _db.SaveChangesAsync();
            return true;
        }

        if (existing is not null)
            return false;
        // Nothing to hide: a shift type that does not exist is not stored (the foreign key would refuse it anyway).
        if (!await _db.ShiftTypes.AnyAsync(s => s.Id == shiftTypeId))
            return false;

        var row = new DeskHiddenShiftType
        {
            CompanyId = desk,
            ShiftTypeId = shiftTypeId,
            HiddenByUserId = hiddenByUserId,
            HiddenAt = DateTime.UtcNow
        };
        _db.DeskHiddenShiftTypes.Add(row);
        try
        {
            await _db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException)
        {
            // A second request hid the same type between our read and our write: the unique (desk, shift type) index refused the
            // duplicate. The desk is in the state it asked for, so this is "no change", not a failure - any other cause is rethrown.
            _db.Entry(row).State = EntityState.Detached;
            if (await _db.DeskHiddenShiftTypes.AsNoTracking().AnyAsync(h => h.CompanyId == desk && h.ShiftTypeId == shiftTypeId))
                return false;
            throw;
        }
    }
}
