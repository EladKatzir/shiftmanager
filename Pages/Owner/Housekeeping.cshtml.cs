using System.Globalization;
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
    private readonly IHousekeepingRunner _runner;
    private readonly IMonthlyArchiver _archiver;
    private readonly HousekeepingSettings _settings;
    private readonly IAuditLogService _audit;
    private readonly AppDbContext _db;
    private readonly IConfiguration _configuration;
    private readonly IDiskSpace _disk;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly ILogger<HousekeepingModel> _logger;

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
        _runner = runner;
        _archiver = archiver;
        _settings = settings;
        _audit = audit;
        _db = db;
        _configuration = configuration;
        _disk = disk;
        _localizer = localizer;
        _logger = logger;
    }

    /// <summary>The audit row of the last run (a system row, read from the database so that it survives a restart).</summary>
    public sealed record LastRunInfo(DateTime WhenUtc, string Description, string? Details);

    /// <summary>The disk figures; a figure that cannot be read is null (free space) or 0 (a missing folder).</summary>
    public sealed record StorageInfo(long? DiskFreeBytes, long DatabaseBytes, long BackupsBytes, long ArchivesBytes);

    public HousekeepingOptions Options { get; private set; } = null!;

    public IReadOnlyList<HousekeepingTableStats> Stats { get; private set; } = Array.Empty<HousekeepingTableStats>();

    public IReadOnlyList<ArchiveInfo> Archives { get; private set; } = Array.Empty<ArchiveInfo>();

    public LastRunInfo? LastRun { get; private set; }

    public StorageInfo Storage { get; private set; } = new(null, 0, 0, 0);

    /// <summary>True when a figure could not be read (the page still renders; the log has the reason).</summary>
    public bool LoadFailed { get; private set; }

    /// <summary>The resx key that explains the configured mode.</summary>
    public string ModeKey => Options.Mode switch
    {
        HousekeepingMode.Off => "Housekeeping_Mode_Off",
        HousekeepingMode.Apply => "Housekeeping_Mode_Apply",
        _ => "Housekeeping_Mode_DryRun",
    };

    /// <summary>The resx key of a table's display name.</summary>
    public static string TableKey(HousekeepingTable table) => table switch
    {
        HousekeepingTable.AuditLogs => "Housekeeping_Table_AuditLogs",
        HousekeepingTable.ApiRequestLogs => "Housekeeping_Table_ApiRequestLogs",
        HousekeepingTable.EmailApiLogs => "Housekeeping_Table_EmailApiLogs",
        HousekeepingTable.GriffinApiLogs => "Housekeeping_Table_GriffinApiLogs",
        HousekeepingTable.FreeTextRevisions => "Housekeeping_Table_FreeTextRevisions",
        HousekeepingTable.CellNoteRevisions => "Housekeeping_Table_CellNoteRevisions",
        _ => "Housekeeping_Table",
    };

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostRunDryRunAsync()
    {
        await _audit.LogAsync(new AuditEntry("HousekeepingDryRunRequested", "Housekeeping", null, "Housekeeping dry run requested from the Owner page"));

        var report = await _runner.RunAsync(HousekeepingRunKind.ManualDryRun, HttpContext.RequestAborted);
        if (!report.Ran)
        {
            TempData["ErrorMessage"] = _localizer["Housekeeping_AlreadyRunning"].Value;
            TempData["ErrorId"] = HttpContext.TraceIdentifier;
        }
        else
        {
            TempData["SuccessMessage"] = _localizer["Housekeeping_DryRunDone", report.Archives.Count(a => a.ZipPath != null), report.Errors.Count].Value;
        }

        return RedirectToPage();
    }

    /// <summary>Q28 C: compacts the database now. Audited with the signed-in user; the job writes the result row.</summary>
    public async Task<IActionResult> OnPostVacuumNowAsync()
    {
        await _audit.LogAsync(new AuditEntry("HousekeepingVacuumRequested", "Housekeeping", null, "Housekeeping vacuum requested from the Owner page"));

        var result = await _runner.VacuumNowAsync(HttpContext.RequestAborted);
        switch (result.Outcome)
        {
            case VacuumOutcome.Done:
                TempData["SuccessMessage"] = _localizer["Housekeeping_VacuumDone", FormatBytes(result.BytesBefore), FormatBytes(result.BytesAfter),
                    result.Duration.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)].Value;
                break;
            case VacuumOutcome.Skipped:
                TempData["ErrorMessage"] = result.Skip switch
                {
                    VacuumSkipReason.NotEnoughDiskSpace => _localizer["Housekeeping_VacuumNoRoom"].Value,
                    VacuumSkipReason.NotAFile => _localizer["Housekeeping_VacuumNotAFile"].Value,
                    VacuumSkipReason.DiskSpaceUnknown => _localizer["Housekeeping_VacuumDiskUnknown"].Value,
                    _ => _localizer["Housekeeping_AlreadyRunning"].Value,
                };
                break;
            default:
                _logger.LogWarning("Housekeeping page: the vacuum failed ({Detail})", result.Detail);
                TempData["ErrorMessage"] = _localizer["Housekeeping_VacuumFailed"].Value;
                TempData["ErrorId"] = HttpContext.TraceIdentifier;
                break;
        }

        return RedirectToPage();
    }

    /// <summary>The same size text the cards above use (the Backup page's helper).</summary>
    private static string FormatBytes(long bytes) => BackupModel.BackupFileInfo.FormatBytes(bytes);

    /// <summary>
    /// Downloads one archive zip. The table must be exactly an enum name and the month an exact <c>yyyy-MM</c> (or <c>yyyy-MM-N</c>) id:
    /// anything else is a 400 before a path is built, and the path itself is built by the archiver, never from the request.
    /// </summary>
    public async Task<IActionResult> OnGetDownloadAsync(string? table, string? month)
    {
        var parsed = HousekeepingTables.TryParse(table);
        if (parsed is null || !HousekeepingTables.IsArchiveId(month))
            return BadRequest();

        var path = _archiver.TryGetArchivePath(parsed.Value, month!);
        if (path is null)
            return NotFound();

        var name = $"{parsed.Value}_{month}.zip";
        await _audit.LogAsync(new AuditEntry("HousekeepingArchiveDownloaded", "Housekeeping", null, $"Housekeeping archive downloaded: {name}"));
        return PhysicalFile(path, "application/zip", name);
    }

    private async Task LoadAsync()
    {
        Options = _settings.Current;

        try
        {
            Stats = await _archiver.GetStatsAsync();
            Archives = (await _archiver.ListArchivesAsync())
                .OrderByDescending(a => a.Month, StringComparer.Ordinal)
                .ThenBy(a => a.Table)
                .ThenBy(a => a.ArchiveId, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LoadFailed = true;
            _logger.LogWarning(ex, "Housekeeping page: the tables or the archive list could not be read");
        }

        try
        {
            // SECURITY-AUDITED: Owner-only page (Grant:AdminAccess). The HousekeepingRun rows are system rows filed under the lowest desk id
            // (SystemAuditWriter), which is not necessarily the desk the Owner is viewing, so the tenant filter would hide them. Reads the
            // newest row's time and text only.
            var row = await _db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.Action == "HousekeepingRun")
                .OrderByDescending(a => a.Timestamp)
                .Select(a => new { a.Timestamp, a.Description, a.Details })
                .FirstOrDefaultAsync();
            LastRun = row is null ? null : new LastRunInfo(DateTime.SpecifyKind(row.Timestamp, DateTimeKind.Utc), row.Description, row.Details);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LoadFailed = true;
            _logger.LogWarning(ex, "Housekeeping page: the last run could not be read");
        }

        Storage = ReadStorage();
    }

    private StorageInfo ReadStorage()
    {
        var dbPath = DatabaseBackupService.ExtractDbPath(_configuration.GetConnectionString("Default") ?? "Data Source=app.db");
        var backups = _configuration.GetValue<string>("Backup:Directory") ?? "Backups";
        return new StorageInfo(
            _disk.GetFreeBytes(dbPath),
            FileLength(dbPath),
            FolderBytes(backups, SearchOption.TopDirectoryOnly),
            FolderBytes(Options.ArchiveDirectory, SearchOption.AllDirectories));
    }

    private long FileLength(string path)
    {
        try
        {
            return System.IO.File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Housekeeping page: a file size could not be read");
            return 0;
        }
    }

    private long FolderBytes(string folder, SearchOption option)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", option).Sum(f => new FileInfo(f).Length) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Housekeeping page: a folder size could not be read");
            return 0;
        }
    }
}
