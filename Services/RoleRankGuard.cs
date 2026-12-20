using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Helpers;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// "You may act at your own rank or below, never above."
///
/// Rank is <see cref="RoleTemplate.SortOrder"/>, where a LOWER number is MORE senior
/// (Owner 1 &lt; AreaAdmin 2 &lt; MoleculeAdmin 3 &lt; Director 5 &lt; BRDirector 10 &lt; Lead 20 &lt; … &lt; Trainee 101).
/// Acting at the SAME rank is allowed.
///
/// Why this exists: Lead/Kabar now hold EditCompanyUsers across their whole molecule, which also
/// covers reset-password, deactivate and delete. Without a rank rule a Lead could reset their
/// MoleculeAdmin's password in another desk and log in as them. The same rule stops anyone assigning
/// a role more senior than their own.
///
/// It is deliberately a RANK rule only — it says nothing about WHERE the actor may act. The existing
/// scope checks (EditCompanyUsers for a company, AssignRoles, …) still decide that, so no legitimate
/// in-scope action is affected; this only removes acting on someone more senior.
/// </summary>
public static class RoleRankGuard
{
    /// <summary>Least senior possible rank. Used when a rank cannot be resolved, so an unknown
    /// actor fails closed rather than being treated as senior.</summary>
    public const int LeastSeniorRank = int.MaxValue;

    /// <summary>True when the actor may act on <paramref name="targetUserId"/>.</summary>
    public static async Task<bool> CanActOnUserAsync(AppDbContext db, IGrantService grantService, int actorUserId, int targetUserId)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(grantService);

        if (actorUserId == targetUserId)
            return true;

        if (await grantService.HasGrantAsync(actorUserId, "AdminAccess"))
            return true;

        var actorRank = await GetUserRankAsync(db, actorUserId);
        var targetRank = await GetUserRankAsync(db, targetUserId);
        return actorRank <= targetRank;
    }

    /// <summary>True when the actor may assign the role template <paramref name="roleTemplateId"/>.</summary>
    public static async Task<bool> CanAssignTemplateAsync(AppDbContext db, IGrantService grantService, int actorUserId, int roleTemplateId)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(grantService);

        if (await grantService.HasGrantAsync(actorUserId, "AdminAccess"))
            return true;

        var actorRank = await GetUserRankAsync(db, actorUserId);

        // SECURITY-AUDITED: SAFE — reads only the ordering of a role template, which is reference data.
        var targetRank = await db.RoleTemplates
            .IgnoreQueryFilters()
            .Where(rt => rt.Id == roleTemplateId)
            .Select(rt => (int?)rt.SortOrder)
            .FirstOrDefaultAsync() ?? LeastSeniorRank;

        return actorRank <= targetRank;
    }

    /// <summary>
    /// The complete "may I hand this role template to someone?" rule: the actor's role-TYPE authority
    /// (<see cref="IDirectorService.CanAssignRoleAsync(Models.Support.UserRole)"/> on the template's derived role) AND the rank rule
    /// (<see cref="CanAssignTemplateAsync"/>: never more senior than yourself).
    ///
    /// This is the exact pair the role-change handler, Edit Profile and Roles/Assign already enforce. Every other path that
    /// hands out a template (create user, join approval, membership add/update, bulk import) calls THIS, so there is one rule,
    /// not a new one: it removes nothing a role-change would not already refuse.
    /// <paramref name="directorService"/> answers for the signed-in user, so <paramref name="actorUserId"/> must be that user.
    /// </summary>
    public static async Task<bool> CanAssignRoleTemplateAsync(
        AppDbContext db, IGrantService grantService, IDirectorService directorService, int actorUserId, RoleTemplate template)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(grantService);
        ArgumentNullException.ThrowIfNull(directorService);
        ArgumentNullException.ThrowIfNull(template);

        if (template.DerivedUserRole.HasValue && !await directorService.CanAssignRoleAsync(template.DerivedUserRole.Value))
            return false;

        return await CanAssignTemplateAsync(db, grantService, actorUserId, template.Id);
    }

    /// <summary>
    /// The templates of <paramref name="templates"/> that <see cref="CanAssignRoleTemplateAsync"/> would accept for this actor,
    /// with the actor's AdminAccess and rank resolved ONCE (for the dropdowns, so a user is only offered what the server will
    /// accept). Same decision as calling <see cref="CanAssignRoleTemplateAsync"/> per template; a test pins that.
    /// </summary>
    public static async Task<List<RoleTemplate>> FilterAssignableAsync(
        AppDbContext db, IGrantService grantService, IDirectorService directorService, int actorUserId, IEnumerable<RoleTemplate> templates)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(grantService);
        ArgumentNullException.ThrowIfNull(directorService);
        ArgumentNullException.ThrowIfNull(templates);

        var isAdmin = await grantService.HasGrantAsync(actorUserId, "AdminAccess");
        var actorRank = isAdmin ? int.MinValue : await GetUserRankAsync(db, actorUserId);

        var result = new List<RoleTemplate>();
        foreach (var template in templates)
        {
            if (template.DerivedUserRole.HasValue && !await directorService.CanAssignRoleAsync(template.DerivedUserRole.Value))
                continue;
            if (actorRank > template.SortOrder)
                continue;
            result.Add(template);
        }
        return result;
    }

    /// <summary>
    /// The user's rank. Falls back to the template their <see cref="AppUser.Role"/> maps to when
    /// RoleTemplateId is unset — several active accounts have no template, and without the fallback
    /// they would be treated as the least senior user in the system.
    /// </summary>
    public static async Task<int> GetUserRankAsync(AppDbContext db, int userId)
    {
        ArgumentNullException.ThrowIfNull(db);

        // SECURITY-AUDITED: SAFE — resolves one user's role ordering by explicit id; no tenant data.
        var user = await db.Users
            .IgnoreQueryFilters()
            .Include(u => u.JobType)
            .Where(u => u.Id == userId)
            .Select(u => new { u.RoleTemplateId, u.Role, JobTypeName = u.JobType != null ? u.JobType.Name : null })
            .FirstOrDefaultAsync();

        if (user == null)
            return LeastSeniorRank;

        if (user.RoleTemplateId.HasValue)
        {
            var byTemplate = await db.RoleTemplates
                .IgnoreQueryFilters()
                .Where(rt => rt.Id == user.RoleTemplateId.Value)
                .Select(rt => (int?)rt.SortOrder)
                .FirstOrDefaultAsync();
            if (byTemplate.HasValue)
                return byTemplate.Value;
        }

        var key = RoleTemplateMapper.MapUserRoleToRoleTemplateKey(user.Role, user.JobTypeName);
        var byKey = await db.RoleTemplates
            .IgnoreQueryFilters()
            .Where(rt => rt.Key == key)
            .Select(rt => (int?)rt.SortOrder)
            .FirstOrDefaultAsync();

        return byKey ?? LeastSeniorRank;
    }

    /// <summary>
    /// <see cref="GetUserRankAsync"/> for many users in three queries (a user list that filters hundreds of people must not
    /// loop one query per person). Same rules: the template's rank, else the template their role maps to, else the least senior
    /// rank; an id that is not a user is the least senior rank.
    /// </summary>
    public static async Task<Dictionary<int, int>> GetUserRanksAsync(AppDbContext db, IReadOnlyCollection<int> userIds)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(userIds);

        var ids = userIds.Distinct().ToList();
        var ranks = ids.ToDictionary(id => id, _ => LeastSeniorRank);
        if (ids.Count == 0)
            return ranks;

        // SECURITY-AUDITED: SAFE - resolves the role ordering of explicit user ids; no tenant data is returned.
        var users = await db.Users
            .IgnoreQueryFilters()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.RoleTemplateId, u.Role, JobTypeName = u.JobType != null ? u.JobType.Name : null })
            .ToListAsync();

        var templateIds = users.Where(u => u.RoleTemplateId.HasValue).Select(u => u.RoleTemplateId!.Value).Distinct().ToList();
        var byId = templateIds.Count == 0
            ? new Dictionary<int, int>()
            : await db.RoleTemplates.IgnoreQueryFilters()
                .Where(rt => templateIds.Contains(rt.Id))
                .ToDictionaryAsync(rt => rt.Id, rt => rt.SortOrder);

        var keyOf = users.ToDictionary(u => u.Id, u => RoleTemplateMapper.MapUserRoleToRoleTemplateKey(u.Role, u.JobTypeName));
        var needKeys = users
            .Where(u => !(u.RoleTemplateId.HasValue && byId.ContainsKey(u.RoleTemplateId.Value)))
            .Select(u => keyOf[u.Id]).Distinct().ToList();
        var byKey = new Dictionary<string, int>();
        if (needKeys.Count > 0)
        {
            var templates = await db.RoleTemplates.IgnoreQueryFilters()
                .Where(rt => needKeys.Contains(rt.Key))
                .Select(rt => new { rt.Id, rt.Key, rt.SortOrder })
                .ToListAsync();
            byKey = templates.GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Id).First().SortOrder);
        }

        foreach (var user in users)
        {
            if (user.RoleTemplateId.HasValue && byId.TryGetValue(user.RoleTemplateId.Value, out var templateRank))
                ranks[user.Id] = templateRank;
            else if (byKey.TryGetValue(keyOf[user.Id], out var keyRank))
                ranks[user.Id] = keyRank;
        }

        return ranks;
    }
}
