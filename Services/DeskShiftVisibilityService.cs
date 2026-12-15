using ShiftManager.Data;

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
    public Task<IReadOnlySet<int>> GetHiddenShiftTypeIdsAsync()
        => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

    /// <inheritdoc />
    public Task<bool> SetHiddenAsync(int shiftTypeId, bool hidden, int hiddenByUserId)
        => Task.FromResult(false);
}
