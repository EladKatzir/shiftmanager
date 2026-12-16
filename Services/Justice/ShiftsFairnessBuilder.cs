using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>
/// B1 stub of the Shifts builder: an empty view and no focus items, so the façade, the page and the tests can be wired
/// before the real builder exists. B3 replaces the bodies (and deletes the stub test of this tab); the constructor is final.
/// </summary>
internal sealed class ShiftsFairnessBuilder : IFairnessBuilder
{
    private readonly AppDbContext _db;
    private readonly TimeProvider _time;
    private readonly ICompanyLocalizationService? _names;
    private readonly ITenantResolver? _tenantResolver;

    public ShiftsFairnessBuilder(AppDbContext db, TimeProvider time, ICompanyLocalizationService? names, ITenantResolver? tenantResolver)
    {
        _db = db;
        _time = time;
        _names = names;
        _tenantResolver = tenantResolver;
    }

    public Task<FairnessView> BuildAsync(FairnessQuery query, FairnessAccess access, CancellationToken ct)
        => Task.FromResult(FairnessView.Empty(query));

    public Task<IReadOnlyList<FocusItem>> FocusAsync(FairnessQuery query, int? hostMoleculeId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<FocusItem>>([]);
}
