using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Housekeeping;

namespace ShiftManager.Pages.Owner;

/// <summary>
/// PT-27 (Q25, Q1 c): the Owner's view of the storage housekeeping. Mode, last run, what is in each archived table, the monthly zips
/// (the Owner downloads them, nobody else can), disk figures, and the "Run dry-run now" button.
/// </summary>
[Authorize(Policy = "Grant:AdminAccess")]
public class HousekeepingModel : PageModel
{
    public HousekeepingModel(
        IHousekeepingRunner runner,
        IMonthlyArchiver archiver,
        HousekeepingSettings settings,
        IAuditLogService audit,
        AppDbContext db,
        IConfiguration configuration,
        IDiskSpace disk,
        IStringLocalizer<SharedResources> localizer,
        ILogger<HousekeepingModel> logger)
    {
    }

    /// <summary>The audit row of the last run (system row, from the database: it survives a restart).</summary>
    public sealed record LastRunInfo(DateTime WhenUtc, string Description, string? Details);

    /// <summary>The disk figures; a figure that cannot be read is null.</summary>
    public sealed record StorageInfo(long? DiskFreeBytes, long DatabaseBytes, long BackupsBytes, long ArchivesBytes);

    public HousekeepingOptions Options { get; private set; } = null!;

    public IReadOnlyList<HousekeepingTableStats> Stats { get; private set; } = Array.Empty<HousekeepingTableStats>();

    public IReadOnlyList<ArchiveInfo> Archives { get; private set; } = Array.Empty<ArchiveInfo>();

    public LastRunInfo? LastRun { get; private set; }

    public StorageInfo Storage { get; private set; } = new(null, 0, 0, 0);

    public Task OnGetAsync() => throw new NotImplementedException();

    public Task<IActionResult> OnPostRunDryRunAsync() => throw new NotImplementedException();

    public Task<IActionResult> OnGetDownloadAsync(string? table, string? month) => throw new NotImplementedException();
}
