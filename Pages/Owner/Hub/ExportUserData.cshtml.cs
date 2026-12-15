using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Text.Json;

namespace ShiftManager.Pages.Owner.Hub;

/// <summary>
/// Exports all user data as JSON (GDPR-style data portability).
/// Without a userId: renders a selection UI listing all users.
/// With a userId: immediately downloads single-user JSON export (existing behaviour).
/// QA Item 65 / E-06.
/// </summary>
// SECURITY-AUDITED: IgnoreQueryFilters in UserDataExportService are SAFE — OwnerHub requires Grant:AdminAccess (all ~132 grants)
// SECURITY-AUDITED: User list query uses IgnoreQueryFilters — SAFE — Owner has cross-tenant read access by design (Grant:AdminAccess)
[Authorize(Policy = "Grant:AdminAccess")]
public class ExportUserDataModel : PageModel
{
    private readonly UserDataExportService _exportService;
    private readonly AppDbContext _db;
    private readonly ILogger<ExportUserDataModel> _logger;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly IAuditLogService? _auditLogService;

    public ExportUserDataModel(
        UserDataExportService exportService,
        AppDbContext db,
        ILogger<ExportUserDataModel> logger,
        IStringLocalizer<SharedResources> localizer,
        IAuditLogService? auditLogService = null)
    {
        _auditLogService = auditLogService;
        _exportService = exportService;
        _db = db;
        _logger = logger;
        _localizer = localizer;
    }

    // ── Selection UI state ────────────────────────────────────────────────
    public List<UserListItem> AllUsers { get; set; } = new();

    [BindProperty]
    public List<int> SelectedUserIds { get; set; } = new();

    public record UserListItem(int Id, string DisplayName, string Email, string CompanyName);

    // ── GET: /Owner/Hub/ExportUserData (no userId → show selection UI) ────
    // ── GET: /Owner/Hub/ExportUserData/{userId} (userId > 0 → download) ──
    public async Task<IActionResult> OnGetAsync(int userId = 0)
    {
        if (userId > 0)
        {
            // Existing single-user download behaviour — unchanged
            return await DownloadSingleUserAsync(userId);
        }

        // No userId: load user list for the selection UI
        // SECURITY-AUDITED: IgnoreQueryFilters is SAFE — Owner has cross-tenant read access via Grant:AdminAccess
        var rawUsers = await _db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.IsActive)
            .Join(
                _db.Companies.IgnoreQueryFilters().AsNoTracking(),
                u => u.CompanyId,
                c => c.Id,
                (u, c) => new { u.Id, u.DisplayName, u.Email, CompanyName = c.Name })
            .OrderBy(x => x.CompanyName)
            .ThenBy(x => x.DisplayName)
            .ToListAsync();

        AllUsers = rawUsers
            .Select(x => new UserListItem(x.Id, x.DisplayName, x.Email, x.CompanyName))
            .ToList();

        return Page();
    }

    // ── POST: /Owner/Hub/ExportUserData?handler=ExportBatch ──────────────
    public async Task<IActionResult> OnPostExportBatchAsync()
    {
        if (SelectedUserIds == null || SelectedUserIds.Count == 0)
        {
            ModelState.AddModelError(string.Empty, _localizer["ExportUserData_SelectAtLeastOne"].Value);
            // Reload user list so the page can re-render
            await LoadUserListAsync();
            return Page();
        }

        try
        {
            _logger.LogInformation(
                "Batch export requested for {Count} users by Owner",
                SelectedUserIds.Count);

            const int batchSize = 200;
            var results = new List<object>();
            var exportedIds = new List<int>();

            for (int i = 0; i < SelectedUserIds.Count; i += batchSize)
            {
                var batch = SelectedUserIds.Skip(i).Take(batchSize).ToList();
                foreach (var uid in batch)
                {
                    var data = await _exportService.ExportUserDataAsync(uid);
                    if (data != null)
                    {
                        results.Add(data);
                        exportedIds.Add(uid);
                    }
                    else
                    {
                        _logger.LogWarning("User {UserId} not found during batch export — skipped", uid);
                    }
                }
            }

            var json = JsonSerializer.Serialize(new
            {
                ExportedAt = DateTime.UtcNow,
                ExportVersion = "1.0",
                TotalUsers = results.Count,
                Users = results
            }, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });

            var fileName = $"BatchUserData_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json";
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);

            _logger.LogInformation(
                "Batch export completed: {Count} users exported",
                results.Count);

            // PT-25b: who exported whose personal data - one row per person exported, the person as the structured subject, filed
            // under that person's own desk (review M-7), not the desk the Owner happens to be viewing.
            var people = await AuditNameLookup.PeopleAsync(_db, exportedIds, _logger);
            var homeDesks = await HomeDesksAsync(exportedIds);
            foreach (var uid in exportedIds)
            {
                await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry("UserDataExported", "User", uid,
                    $"Exported the personal data of {people[uid]} as part of a batch of {exportedIds.Count} people", SubjectUserId: uid,
                    CompanyId: homeDesks.TryGetValue(uid, out var deskId) ? deskId : null));
            }

            return File(bytes, "application/json", fileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during batch user data export");
            ModelState.AddModelError(string.Empty, _localizer["ExportUserData_ErrorDuringExport"].Value);
            await LoadUserListAsync();
            return Page();
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    /// <summary>The home desk of each exported person (id to desk id), for the audit rows: ONE query. A person with no desk (id 0) or a
    /// failed lookup is simply absent, and the row then falls back to the viewed desk as before - the export is never held up.</summary>
    private async Task<Dictionary<int, int>> HomeDesksAsync(IEnumerable<int> userIds)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<int, int>();
        try
        {
            // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here - ONE batched read of Id and CompanyId by primary key, for the people
            // the Owner (AdminAccess page) has just exported; the desk id only decides which desk's audit page lists the row, and
            // nothing read is returned to the caller. The tenant filter would hide a person of another desk.
            return await _db.Users.IgnoreQueryFilters().AsNoTracking()
                .Where(u => ids.Contains(u.Id) && u.CompanyId > 0)
                .Select(u => new { u.Id, u.CompanyId })
                .ToDictionaryAsync(u => u.Id, u => u.CompanyId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Audit desk lookup failed for {Count} exported users", ids.Count);
            return new Dictionary<int, int>();
        }
    }

    private async Task<IActionResult> DownloadSingleUserAsync(int userId)
    {
        try
        {
            var data = await _exportService.ExportUserDataAsync(userId);

            if (data == null)
            {
                return NotFound($"User {userId} not found");
            }

            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });

            var fileName = $"UserData_{userId}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json";
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);

            _logger.LogInformation("User data exported for UserId={UserId} by Owner", userId);

            // PT-25b: who exported whose personal data; the person is the structured subject, and the row is filed under the
            // person's own desk (review M-7).
            var homeDesks = await HomeDesksAsync(new[] { userId });
            await _auditLogService.TryLogCurrentUserAsync(User, new AuditEntry("UserDataExported", "User", userId,
                $"Exported the personal data of {await AuditNameLookup.PersonAsync(_db, userId, _logger)}", SubjectUserId: userId,
                CompanyId: homeDesks.TryGetValue(userId, out var deskId) ? deskId : null));

            return File(bytes, "application/json", fileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting data for user {UserId}", userId);
            return StatusCode(500, "Error exporting user data");
        }
    }

    private async Task LoadUserListAsync()
    {
        // SECURITY-AUDITED: IgnoreQueryFilters is SAFE — Owner has cross-tenant read access via Grant:AdminAccess
        var rawUsers = await _db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.IsActive)
            .Join(
                _db.Companies.IgnoreQueryFilters().AsNoTracking(),
                u => u.CompanyId,
                c => c.Id,
                (u, c) => new { u.Id, u.DisplayName, u.Email, CompanyName = c.Name })
            .OrderBy(x => x.CompanyName)
            .ThenBy(x => x.DisplayName)
            .ToListAsync();

        AllUsers = rawUsers
            .Select(x => new UserListItem(x.Id, x.DisplayName, x.Email, x.CompanyName))
            .ToList();
    }
}
