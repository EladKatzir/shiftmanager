using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Navigation;

namespace ShiftManager.Services.Navigation;

/// <inheritdoc />
public sealed class SidebarRuleService : ISidebarRuleService
{
    private static readonly IReadOnlySet<string> NoKeys = new HashSet<string>(StringComparer.Ordinal);

    private readonly AppDbContext _db;
    private readonly ILogger<SidebarRuleService> _logger;

    private readonly object _gate = new();
    private readonly Dictionary<int, Task<IReadOnlySet<string>>> _perUser = new();

    public SidebarRuleService(AppDbContext db, ILogger<SidebarRuleService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public Task<IReadOnlySet<string>> GetHiddenKeysForUserAsync(int userId)
    {
        lock (_gate)
        {
            if (!_perUser.TryGetValue(userId, out var cached))
            {
                cached = LoadForUserAsync(userId);
                _perUser[userId] = cached;
            }
            return cached;
        }
    }

    private async Task<IReadOnlySet<string>> LoadForUserAsync(int userId)
    {
        try
        {
            // SECURITY-AUDITED: IgnoreQueryFilters on AppUser/Company is SAFE here. The tenant filter shows only the VIEWED desk,
            // which hides the home-desk row of a person who switched desks; the rules match on the HOME desk (Q4 = A), so the
            // query must see that row. It is bounded to ONE user id - the caller's own (NavigationService passes the current
            // user) - and nothing about the person leaves the query: the user and company columns are used only inside the
            // SQL predicate, and the result is the NavKey strings of the rules that apply to them. SidebarHideRules and
            // SidebarHideRuleItems are global tables (no tenant filter by design).
            var keys = await (
                from u in _db.Users.IgnoreQueryFilters().Where(x => x.Id == userId)
                let molecule = _db.Companies.Where(c => c.Id == u.CompanyId).Select(c => c.MoleculeId).FirstOrDefault()
                from i in _db.SidebarHideRuleItems
                let r = i.Rule
                // The predicate of SidebarRuleMatcher.Matches, in SQL: a null filter is "all", a null person value never
                // equals a non-null filter (SidebarRuleServiceTests pins that the two agree on every combination).
                where (r.RoleTemplateId == null || (u.RoleTemplateId != null && r.RoleTemplateId == u.RoleTemplateId))
                   && (r.JobTypeId == null || (u.JobTypeId != null && r.JobTypeId == u.JobTypeId))
                   && (r.MoleculeId == null || (molecule != null && r.MoleculeId == molecule))
                   && (r.DeskCompanyId == null || r.DeskCompanyId == u.CompanyId)
                select i.NavKey)
                .Distinct()
                .ToListAsync();

            return WithoutNeverHide(keys);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Hiding is cosmetic: failing closed would put a 500 on every page that renders the sidebar. Fail open (the full
            // sidebar, which is exactly what the user's permissions allow) and make the failure loud.
            _logger.LogError(ex, "Sidebar hide rules could not be read for user {UserId}; showing the full navigation", userId);
            return NoKeys;
        }
    }

    public async Task<IReadOnlySet<string>> GetHiddenKeysForTupleAsync(int? roleTemplateId, int? jobTypeId, int? moleculeId, int? deskId)
    {
        var person = new SidebarTuple(roleTemplateId, jobTypeId, moleculeId, deskId);

        // One command: every rule item with the four filters of its rule; matched in memory by the same matcher the unit tests
        // use. The rule tables are global (no tenant filter), so there is nothing to bypass.
        var rows = await _db.SidebarHideRuleItems.AsNoTracking()
            .Select(i => new
            {
                i.NavKey,
                i.Rule.RoleTemplateId,
                i.Rule.JobTypeId,
                i.Rule.MoleculeId,
                i.Rule.DeskCompanyId,
            })
            .ToListAsync();

        return WithoutNeverHide(rows
            .Where(r => SidebarRuleMatcher.Matches(new SidebarTuple(r.RoleTemplateId, r.JobTypeId, r.MoleculeId, r.DeskCompanyId), person))
            .Select(r => r.NavKey));
    }

    public async Task<int> CountCoveredUsersAsync(SidebarHideRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var role = rule.RoleTemplateId;
        var job = rule.JobTypeId;
        var molecule = rule.MoleculeId;
        var desk = rule.DeskCompanyId;

        // SECURITY-AUDITED: IgnoreQueryFilters is SAFE here - a rule covers people of EVERY desk, so the viewed-desk tenant
        // filter must not apply. The method returns a COUNT only (no row, id or name leaves it) and its callers are the
        // Owner-only rules page (Grant:AdminAccess); inactive accounts are excluded because they cannot sign in.
        return await (
            from u in _db.Users.IgnoreQueryFilters().Where(x => x.IsActive)
            let homeMolecule = _db.Companies.Where(c => c.Id == u.CompanyId).Select(c => c.MoleculeId).FirstOrDefault()
            where (role == null || (u.RoleTemplateId != null && u.RoleTemplateId == role))
               && (job == null || (u.JobTypeId != null && u.JobTypeId == job))
               && (molecule == null || (homeMolecule != null && homeMolecule == molecule))
               && (desk == null || u.CompanyId == desk)
            select u.Id)
            .CountAsync();
    }

    private static HashSet<string> WithoutNeverHide(IEnumerable<string> keys)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in keys)
        {
            if (!NavTreeFilter.NeverHideKeys.Contains(k)) result.Add(k);
        }
        return result;
    }
}
