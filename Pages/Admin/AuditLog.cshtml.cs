using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Linq;

namespace ShiftManager.Pages.Admin;

[Authorize(Policy = "Grant:ManagerHomeAccess")]
public class AuditLogModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly ITenantResolver _tenantResolver;
    private readonly ILogger<AuditLogModel> _logger;
    private readonly ICompanyCacheService _companyCacheService;
    private readonly IAuditReferenceResolver _referenceResolver;

    // PT-24: the resolver is optional so the page works whether or not it is registered in DI (a default parameter value is honoured
    // by the page activator); without a registration it reads through this request's own context.
    public AuditLogModel(IStringLocalizer<SharedResources> localizer, AppDbContext db, ITenantResolver tenantResolver, ILogger<AuditLogModel> logger, ICompanyCacheService companyCacheService, IAuditReferenceResolver? referenceResolver = null)
        : base(localizer)
    {
        _db = db;
        _tenantResolver = tenantResolver;
        _logger = logger;
        _companyCacheService = companyCacheService;
        _referenceResolver = referenceResolver ?? new AuditReferenceResolver(db);
    }

    public List<AuditLog> AuditLogs { get; set; } = new();
    public int CurrentPage { get; set; } = 1;
    public int TotalPages { get; set; }
    public int TotalRecords { get; set; }
    public int PageSize { get; set; } = 50;

    // Filters
    [BindProperty(SupportsGet = true)]
    public DateTime? StartDate { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateTime? EndDate { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? UserId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Action { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? EntityType { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? SearchTerm { get; set; }

    /// <summary>PT-26 (B3): hide the rows the automatic change capture wrote (<c>Auto:...</c> actions).</summary>
    [BindProperty(SupportsGet = true)]
    public bool HideAutomatic { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    // Lists for dropdowns
    public List<AppUser> Users { get; set; } = new();
    public List<string> Actions { get; set; } = new();
    public List<string> EntityTypes { get; set; } = new();

    /// <summary>PT-24: the zone the date filters are read in (the page shows server-local times, so a day is a LOCAL day).</summary>
    internal TimeZoneInfo DisplayZone { get; set; } = TimeZoneInfo.Local;

    /// <summary>PT-24: the description of each shown row with its old bare references named (by row id). Stored rows are never rewritten.</summary>
    public Dictionary<int, string> RenderedDescriptions { get; } = new();

    /// <summary>The description to show for <paramref name="log"/>: the named text, else the stored one.</summary>
    public string DescriptionFor(AuditLog log)
        => RenderedDescriptions.TryGetValue(log.Id, out var text) ? text : log.Description;

    public async Task OnGetAsync()
    {
        try
        {
            CurrentPage = PageNumber;

            // Load dropdown data. PT-24: inactive people stay selectable (their rows are still in the log); the action and
            // entity-type lists come from ONE distinct query.
            Users = await _db.Users
                .AsNoTracking()
                .OrderBy(u => u.DisplayName)
                .ToListAsync();

            var options = await _db.AuditLogs
                .AsNoTracking()
                .Select(a => new { a.Action, a.EntityType })
                .Distinct()
                .ToListAsync();
            Actions = options.Select(o => o.Action).Distinct().OrderBy(a => a, StringComparer.Ordinal).ToList();
            // PT-26 (B3): "Company" and "company" are ONE entry (the capture and ten hand-written sites spell some types differently); the entity
            // filter ignores case, so either spelling finds both. Sorted first, so the kept spelling does not depend on the order the database returns.
            EntityTypes = options.Select(o => o.EntityType).OrderBy(e => e, StringComparer.Ordinal).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var query = BuildQuery();

            // Get total count
            TotalRecords = await query.CountAsync();
            TotalPages = (int)Math.Ceiling((double)TotalRecords / PageSize);

            // Get paginated results
            AuditLogs = await query
                .OrderByDescending(a => a.Timestamp)
                .Skip((CurrentPage - 1) * PageSize)
                .Take(PageSize)
                .ToListAsync();

            var rendered = await _referenceResolver.RenderAsync(AuditLogs, crossDesk: false);
            for (var i = 0; i < AuditLogs.Count && i < rendered.Count; i++)
                RenderedDescriptions[AuditLogs[i].Id] = rendered[i];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading audit logs");
            TempData["ErrorMessage"] = _localizer["Error_LoadingAuditLogs"].Value;
        }
    }

    public async Task<IActionResult> OnGetExportCsvAsync()
    {
        try
        {
            var logs = await BuildQuery()
                .OrderByDescending(a => a.Timestamp)
                .Take(10000) // Limit to 10,000 records for export
                .ToListAsync();
            var descriptions = await _referenceResolver.RenderAsync(logs, crossDesk: false);

            // Generate CSV. PT-24: every field goes through CsvSafe (quoted, quotes doubled, formula characters neutralised).
            var csv = new System.Text.StringBuilder();
            // The screen shows local time; the file keeps the stored UTC time, and its header says so.
            csv.AppendLine("Timestamp (UTC),User,Action,Entity Type,Entity ID,Description,IP Address");

            for (var i = 0; i < logs.Count; i++)
            {
                var log = logs[i];
                var description = i < descriptions.Count ? descriptions[i] : log.Description;
                csv.AppendLine(string.Join(",",
                    CsvSafe.Field(log.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
                    CsvSafe.Field(log.UserDisplayName),
                    CsvSafe.Field(log.Action),
                    CsvSafe.Field(log.EntityType),
                    CsvSafe.Field(log.EntityId?.ToString()),
                    CsvSafe.Field(description),
                    CsvSafe.Field(log.IpAddress)));
            }

            var company = await _companyCacheService.GetCompanyAsync(_tenantResolver.GetCurrentTenantId());
            var fileName = $"AuditLog_{company?.Name.Replace(" ", "_")}_{DateTime.UtcNow:yyyyMMdd}.csv";

            // Add UTF-8 BOM for Hebrew Excel compatibility (fixes G-07)
            var preamble = System.Text.Encoding.UTF8.GetPreamble();
            var csvBytes = System.Text.Encoding.UTF8.GetBytes(csv.ToString());
            var bomResult = new byte[preamble.Length + csvBytes.Length];
            preamble.CopyTo(bomResult, 0);
            csvBytes.CopyTo(bomResult, preamble.Length);
            return File(bomResult, "text/csv", fileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting audit logs to CSV");
            TempData["ErrorMessage"] = _localizer["Error_ExportingAuditLogs"].Value;
            return RedirectToPage();
        }
    }

    /// <summary>The page's rows with the filters applied: the SAME query the screen and the CSV use (PT-24 search parity, local dates).</summary>
    private IQueryable<AuditLog> BuildQuery()
        => AuditLogFilter.Apply(
            _db.AuditLogs.AsNoTracking().Include(a => a.User).AsQueryable(),
            StartDate, EndDate, UserId, Action, EntityType, SearchTerm, searchDetails: false, DisplayZone, HideAutomatic);
}
