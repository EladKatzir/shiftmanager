using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Globalization;
using System.Security.Claims;

namespace ShiftManager.Pages.Calendar;

/// <summary>
/// AJAX-only endpoint backing the distribution-list manager modal embedded in the Shifts calendar.
/// Not navigated to directly — all handlers return JSON. Authenticated; mutation handlers are gated by the
/// ManageDistributionLists grant (re-checked inside the service against the LIST's stored molecule — IDOR guard).
/// Reads (molecule users / list detail) require the manage grant too, since they only feed the manage modal.
/// </summary>
// SECURITY-AUDITED: IgnoreQueryFilters() here is SAFE — molecule-scoped user lookup (cross-company within the
// molecule), gated by an explicit ManageDistributionLists grant check before any data is returned.
[Authorize]
public class ManageDistributionListsModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IGrantService _grantService;
    private readonly IDistributionListService _distributionListService;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly ILogger<ManageDistributionListsModel> _logger;
    private readonly IAuditLogService? _auditLog;

    public ManageDistributionListsModel(
        AppDbContext db,
        IGrantService grantService,
        IDistributionListService distributionListService,
        IStringLocalizer<SharedResources> localizer,
        ILogger<ManageDistributionListsModel> logger,
        IAuditLogService? auditLog = null)
    {
        _db = db;
        _grantService = grantService;
        _distributionListService = distributionListService;
        _localizer = localizer;
        _logger = logger;
        _auditLog = auditLog;
    }

    /// <summary>
    /// D27: a list as stored before an update or delete (its name and its members' ids), read untracked and without the tenant filter.
    /// Used ONLY to describe the audit row of a change the service has already accepted: the service re-checks the manage grant against the
    /// list's own molecule, so a caller outside the molecule is refused there and nothing read here is ever written or returned.
    /// </summary>
    private async Task<(string Name, List<int> MemberIds)?> StoredListAsync(int listId)
    {
        // SECURITY-AUDITED: SAFE - read-only, untracked, scoped by the list's id; the result only feeds the audit row of a change the
        // service accepted after its own grant check against the list's molecule.
        var stored = await _db.DistributionLists
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l => l.Id == listId)
            .Select(l => new { l.Name, MemberIds = l.Members.Select(m => m.UserId).ToList() })
            .FirstOrDefaultAsync();
        return stored is null ? null : (stored.Name, stored.MemberIds);
    }

    private int CurrentUserId =>
        int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

    private Task<bool> CanManageAsync(int moleculeId) =>
        _grantService.HasGrantWithScopeAsync(CurrentUserId, "ManageDistributionLists", moleculeId: moleculeId);

    /// <summary>GET: active users in the molecule (cross-company) for the member picker. Managers only.</summary>
    public async Task<IActionResult> OnGetMoleculeUsersAsync(int moleculeId, string? search)
    {
        if (!await CanManageAsync(moleculeId))
            return new JsonResult(new { ok = false }) { StatusCode = 403 };

        // SECURITY-AUDITED: SAFE — scoped to companies within the requested molecule; gated above.
        var query = _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.IsActive
                && _db.Companies.Any(c => c.Id == u.CompanyId && c.MoleculeId == moleculeId));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLowerInvariant();
            query = query.Where(u => u.DisplayName.ToLower().Contains(s)
                                  || (u.Email != null && u.Email.ToLower().Contains(s)));
        }

        var users = await query
            .OrderBy(u => u.DisplayName)
            .Select(u => new { u.Id, u.DisplayName, u.CompanyId, u.AvatarFileName })
            .Take(500)
            .ToListAsync();

        // Company names for display (molecule-scoped).
        var companyIds = users.Select(u => u.CompanyId).Distinct().ToList();
        var companyNames = await _db.Companies
            .IgnoreQueryFilters()
            .Where(c => companyIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.LocalizedName);

        // Existing list membership per user, so the editor can clearly flag people already in a list.
        var membershipNames = await _distributionListService.GetMembershipNamesAsync(moleculeId);

        var result = users.Select(u => new
        {
            id = u.Id,
            displayName = u.DisplayName,
            companyName = companyNames.GetValueOrDefault(u.CompanyId, ""),
            // Cross-company avatar: use the user's OWN CompanyId path, never the caller's tenant.
            avatarUrl = string.IsNullOrWhiteSpace(u.AvatarFileName) ? "" : $"/avatars/{u.CompanyId}/{u.Id}_thumb.jpg",
            // Names of lists this user already belongs to (empty when none) — drives the "already in a list" tag.
            lists = membershipNames.GetValueOrDefault(u.Id) ?? new List<string>()
        });

        return new JsonResult(new { ok = true, users = result });
    }

    /// <summary>GET: one list's detail (name + member IDs) for the edit modal. Managers only.</summary>
    public async Task<IActionResult> OnGetListAsync(int listId, int moleculeId)
    {
        if (!await CanManageAsync(moleculeId))
            return new JsonResult(new { ok = false }) { StatusCode = 403 };

        var detail = await _distributionListService.GetListDetailAsync(listId, moleculeId);
        if (detail == null)
            return new JsonResult(new { ok = false }) { StatusCode = 404 };

        return new JsonResult(new { ok = true, id = detail.Id, name = detail.Name, memberUserIds = detail.MemberUserIds });
    }

    public class CreateListRequest
    {
        public int MoleculeId { get; set; }
        public string Name { get; set; } = string.Empty;
        public List<int> UserIds { get; set; } = new();
    }

    public class UpdateListRequest
    {
        public int ListId { get; set; }
        public string Name { get; set; } = string.Empty;
        public List<int> UserIds { get; set; } = new();
    }

    public class DeleteListRequest
    {
        public int ListId { get; set; }
    }

    public async Task<IActionResult> OnPostCreateAsync([FromBody] CreateListRequest req)
    {
        var result = await _distributionListService.CreateAsync(CurrentUserId, req.MoleculeId, req.Name, req.UserIds);

        // D27: one row naming the list and how many people it holds, only when the service created it.
        if (result.Ok)
        {
            var memberCount = req.UserIds.Distinct().Count();
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                "DistributionListCreated", "DistributionList", result.ListId,
                string.Create(CultureInfo.InvariantCulture,
                    $"Created distribution list {AuditText.Entity(result.ListId, req.Name.Trim())} with {memberCount} {(memberCount == 1 ? "member" : "members")}")));
        }

        return MapResult(result, _localizer["DistributionList_Created"]);
    }

    public async Task<IActionResult> OnPostUpdateAsync([FromBody] UpdateListRequest req)
    {
        // D27: the list as it was, read before the service changes it, so the row can say how many people joined and left.
        var before = await StoredListAsync(req.ListId);

        var result = await _distributionListService.UpdateAsync(CurrentUserId, req.ListId, req.Name, req.UserIds);

        // D27: one row naming the list: "+N / -M members" (never the people), only when the service saved the change.
        if (result.Ok)
        {
            var nowIds = req.UserIds.Distinct().ToList();
            var text = $"Updated distribution list {AuditText.Entity(req.ListId, req.Name.Trim())}";
            if (before is { } stored)
            {
                var added = nowIds.Except(stored.MemberIds).Count();
                var removed = stored.MemberIds.Except(nowIds).Count();
                text = string.Create(CultureInfo.InvariantCulture, $"{text}: +{added} / -{removed} members");
            }
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry("DistributionListUpdated", "DistributionList", req.ListId, text));
        }

        return MapResult(result, _localizer["DistributionList_Updated"]);
    }

    public async Task<IActionResult> OnPostDeleteAsync([FromBody] DeleteListRequest req)
    {
        // D27: the name is read before the delete (the list is gone afterwards).
        var before = await StoredListAsync(req.ListId);

        var result = await _distributionListService.DeleteAsync(CurrentUserId, req.ListId);

        // D27: one row naming the list, only when the service deleted it.
        if (result.Ok)
        {
            await _auditLog.TryLogCurrentUserAsync(User, new AuditEntry(
                "DistributionListDeleted", "DistributionList", req.ListId,
                $"Deleted distribution list {AuditText.Entity(req.ListId, before?.Name)}"));
        }

        return MapResult(result, _localizer["DistributionList_Deleted"]);
    }

    /// <summary>Maps a service outcome to a JSON response with the right HTTP status + localized message.</summary>
    private IActionResult MapResult(DistributionListResult result, string successMessage)
    {
        return result.Outcome switch
        {
            DistributionListOutcome.Ok =>
                new JsonResult(new { ok = true, listId = result.ListId, message = successMessage }),
            DistributionListOutcome.Forbidden =>
                new JsonResult(new { ok = false }) { StatusCode = 403 },
            DistributionListOutcome.NotFound =>
                new JsonResult(new { ok = false }) { StatusCode = 404 },
            DistributionListOutcome.NameRequired =>
                new JsonResult(new { ok = false, error = _localizer["DistributionList_NameRequired"].Value }) { StatusCode = 400 },
            DistributionListOutcome.NameTaken =>
                new JsonResult(new { ok = false, error = _localizer["DistributionList_NameTaken"].Value }) { StatusCode = 409 },
            DistributionListOutcome.NoMembers =>
                new JsonResult(new { ok = false, error = _localizer["DistributionList_SelectAtLeastOne"].Value }) { StatusCode = 400 },
            DistributionListOutcome.InvalidMembers =>
                new JsonResult(new { ok = false, error = _localizer["DistributionList_SaveFailed"].Value }) { StatusCode = 400 },
            _ =>
                new JsonResult(new { ok = false, error = _localizer["DistributionList_SaveFailed"].Value }) { StatusCode = 500 }
        };
    }
}
