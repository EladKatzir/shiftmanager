using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Housekeeping;

/// <summary>PT-27: see <see cref="IMonthlyArchiver"/>.</summary>
public sealed class MonthlyArchiver : IMonthlyArchiver
{
    public MonthlyArchiver(IServiceScopeFactory scopes, HousekeepingSettings settings, ILogger<MonthlyArchiver> logger, TimeProvider? time = null)
    {
    }

    internal Func<Task>? AfterExportForTests { get; set; }

    internal Action<string>? AfterZipWrittenForTests { get; set; }

    public Task<ArchiveMonthResult> ArchiveMonthAsync(HousekeepingTable table, int year, int month, HousekeepingMode mode, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<IReadOnlyList<string>> GetArchivableMonthsAsync(HousekeepingTable table, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<IReadOnlyList<ArchiveInfo>> ListArchivesAsync(CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<IReadOnlyList<HousekeepingTableStats>> GetStatsAsync(CancellationToken ct = default) =>
        throw new NotImplementedException();

    public string? TryGetArchivePath(HousekeepingTable table, string archiveId) =>
        throw new NotImplementedException();

    public bool HasArchives(HousekeepingTable table) =>
        throw new NotImplementedException();
}
