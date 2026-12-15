using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>PT-06 (skeleton for the RED commit): reports nothing in use.</summary>
public sealed class ShiftTypeUsageService : IShiftTypeUsageService
{
    private readonly AppDbContext _db;

    public ShiftTypeUsageService(AppDbContext db) => _db = db;

    public Task<ShiftTypeUsage> GetUsageAsync(int shiftTypeId)
        => Task.FromResult(new ShiftTypeUsage(0, 0, 0, 0, 0, false));
}
