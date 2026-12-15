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

    public async Task<IReadOnlyList<int>> CountCoveredUsersForRulesAsync(IReadOnlyList<SidebarHideRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count == 0) return Array.Empty<int>();

        // SECURITY-AUDITED: IgnoreQueryFilters is SAFE here - same bound as CountCoveredUsersAsync: a rule covers people of EVERY
        // desk, so the viewed-desk tenant filter must not apply; only four ids per ACTIVE person leave the query (no name, email or
        // id), the callers are the Owner-only rules page (Grant:AdminAccess) and the result is counts only.
        var people = await (
            from u in _db.Users.IgnoreQueryFilters().Where(x => x.IsActive)
            let homeMolecule = _db.Companies.Where(c => c.Id == u.CompanyId).Select(c => c.MoleculeId).FirstOrDefault()
            select new { u.RoleTemplateId, u.JobTypeId, Molecule = homeMolecule, u.CompanyId })
            .ToListAsync();

        // One query for every rule; the matching is the single in-memory rule (SidebarRuleMatcher) over the distinct tuples.
        var tuples = people
            .GroupBy(p => new SidebarTuple(p.RoleTemplateId, p.JobTypeId, p.Molecule, p.CompanyId))
            .Select(g => (Tuple: g.Key, Count: g.Count()))
            .ToList();
        var counts = new List<int>(rules.Count);
        foreach (var rule in rules)
        {
            counts.Add(tuples.Where(t => SidebarRuleMatcher.Matches(rule, t.Tuple)).Sum(t => t.Count));
        }
        return counts;
    }

    /// <summary>Longest rule name (the column is <c>[MaxLength(120)]</c>).</summary>
    public const int MaxNameLength = 120;

    /// <summary>Longest item key (the column is <c>[MaxLength(128)]</c>).</summary>
    public const int MaxKeyLength = 128;

    /// <summary>How many offending keys a refusal names (a forged post of thousands of keys must not become a thousand-key message).</summary>
    public const int MaxRefusedKeysShown = 10;

    /// <summary>Every navigation key of the registry (hubs, subgroups and pages), exact case: the only keys a save may add (M-1).</summary>
    private static readonly HashSet<string> RegistryKeys = BuildRegistryKeys();

    /// <summary>True when <paramref name="key"/> is a navigation key of the registry (exact, ordinal).</summary>
    public static bool IsRegistryKey(string key) => RegistryKeys.Contains(key);

    private static HashSet<string> BuildRegistryKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        void Walk(IEnumerable<NavNode> nodes)
        {
            foreach (var n in nodes)
            {
                keys.Add(n.LocKey);
                Walk(n.ChildNodes);
            }
        }
        Walk(NavRegistry.Root);
        return keys;
    }

    public async Task<IReadOnlyList<SidebarHideRule>> ListRulesAsync()
    {
        // The rule tables are global (no tenant filter), so there is nothing to bypass.
        return await _db.SidebarHideRules.AsNoTracking()
            .Include(r => r.Items)
            .OrderBy(r => r.Name).ThenBy(r => r.Id)
            .ToListAsync();
    }

    public async Task<SidebarHideRule?> GetRuleAsync(int ruleId)
    {
        return await _db.SidebarHideRules.AsNoTracking()
            .Include(r => r.Items)
            .FirstOrDefaultAsync(r => r.Id == ruleId);
    }

    public async Task<SidebarRuleSaveResult> SaveRuleAsync(SidebarRuleInput input, int? actingUserId)
    {
        ArgumentNullException.ThrowIfNull(input);

        var name = (input.Name ?? string.Empty).Trim();
        if (name.Length == 0) return new SidebarRuleSaveResult(SidebarRuleSaveStatus.NameRequired);
        if (name.Length > MaxNameLength) return new SidebarRuleSaveResult(SidebarRuleSaveStatus.NameTooLong);

        if (!IsValidFilter(input.RoleTemplateId) || !IsValidFilter(input.JobTypeId)
            || !IsValidFilter(input.MoleculeId) || !IsValidFilter(input.DeskCompanyId))
        {
            return new SidebarRuleSaveResult(SidebarRuleSaveStatus.BadFilter);
        }

        // Keys: trimmed, blanks and duplicates dropped, ordinal like the filter that reads them.
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in input.NavKeys ?? Array.Empty<string>())
        {
            var key = raw?.Trim();
            if (string.IsNullOrEmpty(key)) continue;
            if (key.Length > MaxKeyLength) return new SidebarRuleSaveResult(SidebarRuleSaveStatus.KeyTooLong);
            if (seen.Add(key)) keys.Add(key);
        }

        // The lockout guard, enforced on the way IN as well as on the way out (NavTreeFilter): exactly the never-hide pages are
        // refused; a hub that merely contains one is fine (the filter keeps the protected pages inside it).
        var refused = keys.Where(k => NavTreeFilter.NeverHideKeys.Contains(k)).ToList();
        if (refused.Count > 0) return new SidebarRuleSaveResult(SidebarRuleSaveStatus.NeverHideKey, RefusedKeys: refused);
        if (keys.Count == 0) return new SidebarRuleSaveResult(SidebarRuleSaveStatus.NoItems);

        SidebarHideRule? rule = null;
        if (input.Id is int id)
        {
            rule = await _db.SidebarHideRules.Include(r => r.Items).FirstOrDefaultAsync(r => r.Id == id);
            if (rule is null) return new SidebarRuleSaveResult(SidebarRuleSaveStatus.NotFound);
        }

        // M-1: a key is accepted only when it is a navigation key of the registry, or is already stored on THIS rule (a page that
        // left the registry stays on the rule and can be unticked). That also bounds a save to the registry's size plus the rule's
        // own leftovers. The refusal names only the first few offenders.
        var storedKeys = rule is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : rule.Items.Select(i => i.NavKey).ToHashSet(StringComparer.Ordinal);
        var unknown = keys.Where(k => !RegistryKeys.Contains(k) && !storedKeys.Contains(k)).ToList();
        if (unknown.Count > 0)
        {
            return new SidebarRuleSaveResult(SidebarRuleSaveStatus.UnknownKey, RefusedKeys: unknown.Take(MaxRefusedKeysShown).ToList());
        }

        // M-2: a filter id must exist; the id the rule already stores in that same filter is tolerated, so a rule whose target was
        // deleted can still be renamed or have its items changed (it just cannot be moved to another missing id).
        if (!await FilterExistsAsync(input.RoleTemplateId, rule?.RoleTemplateId, id => _db.RoleTemplates.AnyAsync(r => r.Id == id))
            || !await FilterExistsAsync(input.JobTypeId, rule?.JobTypeId, id => _db.JobTypes.AnyAsync(j => j.Id == id))
            || !await FilterExistsAsync(input.MoleculeId, rule?.MoleculeId, id => _db.Molecules.AnyAsync(m => m.Id == id))
            || !await FilterExistsAsync(input.DeskCompanyId, rule?.DeskCompanyId, id => _db.Companies.AnyAsync(c => c.Id == id)))
        {
            return new SidebarRuleSaveResult(SidebarRuleSaveStatus.BadFilter);
        }

        var now = DateTime.UtcNow;
        if (rule is not null)
        {
            var before = Snapshot(rule);
            rule.Name = name;
            rule.RoleTemplateId = input.RoleTemplateId;
            rule.JobTypeId = input.JobTypeId;
            rule.MoleculeId = input.MoleculeId;
            rule.DeskCompanyId = input.DeskCompanyId;
            rule.UpdatedAt = now;

            var wanted = new HashSet<string>(keys, StringComparer.Ordinal);
            foreach (var gone in rule.Items.Where(i => !wanted.Contains(i.NavKey)).ToList())
            {
                _db.SidebarHideRuleItems.Remove(gone);
            }
            var kept = rule.Items.Where(i => wanted.Contains(i.NavKey)).Select(i => i.NavKey).ToHashSet(StringComparer.Ordinal);
            foreach (var key in keys.Where(k => !kept.Contains(k)))
            {
                rule.Items.Add(new SidebarHideRuleItem { NavKey = key });
            }

            await _db.SaveChangesAsync();
            return new SidebarRuleSaveResult(SidebarRuleSaveStatus.Saved, before, Snapshot(rule.Id, name, input, keys));
        }

        var created = new SidebarHideRule
        {
            Name = name,
            RoleTemplateId = input.RoleTemplateId,
            JobTypeId = input.JobTypeId,
            MoleculeId = input.MoleculeId,
            DeskCompanyId = input.DeskCompanyId,
            CreatedByUserId = actingUserId,
            CreatedAt = now,
            UpdatedAt = now,
            Items = keys.Select(k => new SidebarHideRuleItem { NavKey = k }).ToList(),
        };
        _db.SidebarHideRules.Add(created);
        await _db.SaveChangesAsync();
        return new SidebarRuleSaveResult(SidebarRuleSaveStatus.Saved, null, Snapshot(created.Id, name, input, keys));
    }

    public async Task<SidebarRuleSnapshot?> DeleteRuleAsync(int ruleId)
    {
        var rule = await _db.SidebarHideRules.Include(r => r.Items).FirstOrDefaultAsync(r => r.Id == ruleId);
        if (rule is null) return null;

        var snapshot = Snapshot(rule);
        _db.SidebarHideRules.Remove(rule); // the items go with it (cascade; EF removes the loaded ones itself)
        await _db.SaveChangesAsync();
        return snapshot;
    }

    private static bool IsValidFilter(int? id) => id is null or > 0;

    /// <summary>A null filter ("all") and the id the rule already stores pass; any other id must be a row. Role templates, job
    /// types, molecules and desks are global tables (no tenant filter), and the Owner pages are system-wide.</summary>
    private static async Task<bool> FilterExistsAsync(int? id, int? storedId, Func<int, Task<bool>> exists) =>
        id is null || id == storedId || await exists(id.Value);

    private static SidebarRuleSnapshot Snapshot(SidebarHideRule rule) => new(
        rule.Id, rule.Name, rule.RoleTemplateId, rule.JobTypeId, rule.MoleculeId, rule.DeskCompanyId,
        rule.Items.Select(i => i.NavKey).OrderBy(k => k, StringComparer.Ordinal).ToList());

    private static SidebarRuleSnapshot Snapshot(int id, string name, SidebarRuleInput input, IReadOnlyList<string> keys) => new(
        id, name, input.RoleTemplateId, input.JobTypeId, input.MoleculeId, input.DeskCompanyId,
        keys.OrderBy(k => k, StringComparer.Ordinal).ToList());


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
