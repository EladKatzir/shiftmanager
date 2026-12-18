using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Pages.Owner.Hub;

/// <summary>
/// OwnerHub Audit Log Search - Cross-tenant audit log search with filtering and pagination.
/// Provides entity type, user, date range, and action type filtering with paginated results.
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — OwnerHub requires Grant:AdminAccess (all ~132 grants)
[Authorize(Policy = "Grant:AdminAccess")]
public class AuditSearchModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly ILogger<AuditSearchModel> _logger;
    private readonly IAuditReferenceResolver _referenceResolver;

    // PT-24: the resolver is optional so the page works whether or not it is registered in DI (a default parameter value is honoured
    // by the page activator); without a registration it reads through this request's own context.
    public AuditSearchModel(AppDbContext db, ILogger<AuditSearchModel> logger, IAuditReferenceResolver? referenceResolver = null)
    {
        _db = db;
        _logger = logger;
        _referenceResolver = referenceResolver ?? new AuditReferenceResolver(db);
    }

    // Results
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

    // Dropdown data
    public List<UserOption> Users { get; set; } = new();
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

            // Load dropdown data across all tenants. PT-24: inactive people stay selectable (their rows are still in the log);
            // the action and entity-type lists come from ONE distinct query.
            Users = await _db.Users
                .IgnoreQueryFilters()
                .AsNoTracking()
                .OrderBy(u => u.DisplayName)
                .Select(u => new UserOption { Id = u.Id, DisplayName = u.DisplayName, IsActive = u.IsActive })
                .ToListAsync();

            var options = await _db.AuditLogs
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Select(a => new { a.Action, a.EntityType })
                .Distinct()
                .ToListAsync();
            Actions = options.Select(o => o.Action).Distinct().OrderBy(a => a, StringComparer.Ordinal).ToList();
            // PT-26 (B3): "Company" and "company" are ONE entry (the capture and ten hand-written sites spell some types differently); the entity
            // filter ignores case, so either spelling finds both. Sorted first, so the kept spelling does not depend on the order the database returns.
            EntityTypes = options.Select(o => o.EntityType).OrderBy(e => e, StringComparer.Ordinal).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Build query with filters (cross-tenant)
            var query = BuildQuery();

            // Get total count
            TotalRecords = await query.CountAsync();
            TotalPages = (int)Math.Ceiling((double)TotalRecords / PageSize);

            // Clamp current page
            if (CurrentPage < 1) CurrentPage = 1;
            if (CurrentPage > TotalPages && TotalPages > 0) CurrentPage = TotalPages;

            // Get paginated results
            AuditLogs = await query
                .OrderByDescending(a => a.Timestamp)
                .Skip((CurrentPage - 1) * PageSize)
                .Take(PageSize)
                .ToListAsync();

            var rendered = await _referenceResolver.RenderAsync(AuditLogs, crossDesk: true);
            for (var i = 0; i < AuditLogs.Count && i < rendered.Count; i++)
                RenderedDescriptions[AuditLogs[i].Id] = rendered[i];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading audit search results");
        }
    }

    public async Task<IActionResult> OnGetExportCsvAsync()
    {
        try
        {
            var logs = await BuildQuery()
                .OrderByDescending(a => a.Timestamp)
                .Take(10000)
                .ToListAsync();
            var descriptions = await _referenceResolver.RenderAsync(logs, crossDesk: true);

            // PT-24: every field goes through CsvSafe (quoted, quotes doubled, formula characters neutralised).
            var csv = new System.Text.StringBuilder();
            // The screen shows local time; the file keeps the stored UTC time, and its header says so.
            csv.AppendLine("Timestamp (UTC),User,Email,Action,Entity Type,Entity ID,Description,IP Address,Company ID");

            for (var i = 0; i < logs.Count; i++)
            {
                var log = logs[i];
                var description = i < descriptions.Count ? descriptions[i] : log.Description;
                csv.AppendLine(string.Join(",",
                    CsvSafe.Field(log.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
                    CsvSafe.Field(log.UserDisplayName),
                    CsvSafe.Field(log.UserEmail),
                    CsvSafe.Field(log.Action),
                    CsvSafe.Field(log.EntityType),
                    CsvSafe.Field(log.EntityId?.ToString()),
                    CsvSafe.Field(description),
                    CsvSafe.Field(log.IpAddress),
                    CsvSafe.Field(log.CompanyId.ToString())));
            }

            var fileName = $"AuditSearch_Export_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv";

            // Add UTF-8 BOM for Hebrew Excel compatibility
            var preamble = System.Text.Encoding.UTF8.GetPreamble();
            var csvBytes = System.Text.Encoding.UTF8.GetBytes(csv.ToString());
            var bomResult = new byte[preamble.Length + csvBytes.Length];
            preamble.CopyTo(bomResult, 0);
            csvBytes.CopyTo(bomResult, preamble.Length);
            return File(bomResult, "text/csv", fileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting audit search to CSV");
            return RedirectToPage();
        }
    }

    /// <summary>The cross-tenant rows with the filters applied: the SAME query the screen and the CSV use (PT-24 search parity, local dates).</summary>
    private IQueryable<AuditLog> BuildQuery()
        => AuditLogFilter.Apply(
            _db.AuditLogs.IgnoreQueryFilters().AsNoTracking().Include(a => a.User).AsQueryable(),
            StartDate, EndDate, UserId, Action, EntityType, SearchTerm, searchDetails: true, DisplayZone, HideAutomatic);

    // Lightweight view model for user dropdown
    public class UserOption
    {
        public int Id { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
    }
}
