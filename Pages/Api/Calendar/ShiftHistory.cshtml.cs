using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Housekeeping;

namespace ShiftManager.Pages.Api.Calendar;

/// <summary>
/// Returns shift assignment history for a specific user or shift instance.
/// Pulls data from AuditLog entries related to shift assignments (QA Item 63 / I-02).
/// Used by calendar UI to show "what happened to my shifts" for support triage.
/// </summary>
// SECURITY-AUDITED: IgnoreQueryFilters() is SAFE — requires [Authorize]; re-scoped by caller's CompanyId to prevent cross-tenant access
[Authorize]
[IgnoreAntiforgeryToken]
public class ShiftHistoryModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IGrantService _grantService;
    private readonly IDirectorService _directorService;

    // PT-27: optional so that a caller that has no archiver (the existing tests) keeps the old behaviour.
    private readonly IMonthlyArchiver? _archiver;

    // M-5: the archive hint is only true once the Apply mode has really moved rows into the archive (DryRun and Off leave them in the database).
    private readonly HousekeepingSettings? _settings;

    public ShiftHistoryModel(AppDbContext db, IGrantService grantService, IDirectorService directorService, IMonthlyArchiver? archiver = null, HousekeepingSettings? settings = null)
    {
        _settings = settings;
        _db = db;
        _grantService = grantService;
        _directorService = directorService;
        _archiver = archiver;
    }

    public async Task<IActionResult> OnGetAsync(int? userId, int? instanceId, int limit = 50)
    {
        if (!userId.HasValue && !instanceId.HasValue)
        {
            return new JsonResult(new { error = "userId or instanceId is required" })
            {
                StatusCode = 400
            };
        }

        // Enforce tenant isolation: get the current user's company
        var currentUserIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(currentUserIdStr) || !int.TryParse(currentUserIdStr, out var currentUserId))
        {
            return new JsonResult(new { error = "Unauthorized" }) { StatusCode = 401 };
        }

        var currentUser = await _db.Users.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.Id == currentUserId)
            .Select(u => new { u.CompanyId, u.Role })
            .FirstOrDefaultAsync();

        if (currentUser == null)
        {
            return new JsonResult(new { error = "Unauthorized" }) { StatusCode = 401 };
        }

        var query = _db.AuditLogs
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(al => al.EntityType == "ShiftAssignment"
                || al.EntityType == "ShiftInstance"
                || al.EntityType == "Chore"
                || al.EntityType == "OnDuty");

        // PT-26 (B3): the automatic change capture writes an "Auto:{Entity}:{Operation}" row for the same change as the hand-written row (same entity
        // type, same id). Both listed would double every line of a person's history; the automatic rows stay on the audit pages.
        query = query.Where(al => !al.Action.StartsWith("Auto:"));

        // Tenant scoping: scope audit logs based on user's access level
        var isAdmin = await _grantService.HasGrantAsync(currentUserId, "AdminAccess");
        if (!isAdmin)
        {
            var isDirector = await _grantService.HasGrantAsync(currentUserId, "DirectorHubAccess");
            if (isDirector)
            {
                // Directors see only their managed companies' logs (not all companies)
                var directorCompanyIds = await _directorService.GetDirectorCompanyIdsAsync(currentUserId);
                // Include their own company too
                if (!directorCompanyIds.Contains(currentUser.CompanyId))
                    directorCompanyIds.Add(currentUser.CompanyId);
                query = query.Where(al => directorCompanyIds.Contains(al.CompanyId));
            }
            else
            {
                // Regular users see only their own company's logs
                query = query.Where(al => al.CompanyId == currentUser.CompanyId);
            }
        }

        if (userId.HasValue)
        {
            // Show history for a specific user — actions performed on entities involving this user.
            // PT-22 (PD-8): the structured subject column is the lookup for new rows; the description text match stays so
            // that old rows (no subject, never rewritten) are still found, and it needs the id to END at a boundary
            // (the old "user 1" also matched "user 12").
            var id = userId.Value;
            var userThenSpace = $"user {id} ";
            var userThenParen = $"user {id}(";
            var userThenComma = $"user {id},";
            var userThenClose = $"user {id})";
            var userThenSemicolon = $"user {id};";
            var userAtEnd = $"user {id}";
            var idThenSpace = $"UserId={id} ";
            var idThenParen = $"UserId={id}(";
            var idThenComma = $"UserId={id},";
            var idThenClose = $"UserId={id})";
            var idThenSemicolon = $"UserId={id};";
            var idAtEnd = $"UserId={id}";
            query = query.Where(al =>
                al.UserId == id
                || al.SubjectUserId == id
                || al.Description.Contains(userThenSpace) || al.Description.Contains(userThenParen)
                || al.Description.Contains(userThenComma) || al.Description.Contains(userThenClose)
                || al.Description.Contains(userThenSemicolon) || al.Description.EndsWith(userAtEnd)
                || al.Description.Contains(idThenSpace) || al.Description.Contains(idThenParen)
                || al.Description.Contains(idThenComma) || al.Description.Contains(idThenClose)
                || al.Description.Contains(idThenSemicolon) || al.Description.EndsWith(idAtEnd));
        }

        if (instanceId.HasValue)
        {
            // Show history for a specific shift instance
            query = query.Where(al => al.EntityId == instanceId.Value);
        }

        var history = await query
            .OrderByDescending(al => al.Timestamp)
            .Take(limit)
            .Select(al => new
            {
                al.Id,
                al.Action,
                al.EntityType,
                al.EntityId,
                al.Description,
                al.Timestamp,
                al.UserDisplayName,
                ChangedBy = al.UserDisplayName
            })
            .ToListAsync();

        // PT-27 (Q25): a list shorter than the limit holds everything the database has for this scope; if monthly audit archives exist
        // and the mode is Apply, older rows may be in them. The body stays a bare array (every consumer reads it as one): the hint is a
        // response header. In DryRun the zips are copies and the rows are still here, and with Off nothing is archived: no hint then.
        if (history.Count < limit && OlderHistoryMayBeArchived())
            Response.Headers["X-Older-History-Archived"] = "true";

        return new JsonResult(history);
    }

    private bool OlderHistoryMayBeArchived()
    {
        try
        {
            return _settings?.Current.Mode == HousekeepingMode.Apply && _archiver?.HasArchives(HousekeepingTable.AuditLogs) == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;   // an archive folder that cannot be read never breaks the history list
        }
    }
}
