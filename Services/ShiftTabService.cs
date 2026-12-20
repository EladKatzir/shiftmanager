using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

// SECURITY-AUDITED: IgnoreQueryFilters() here is SAFE — ShiftTab/ShiftTabCompany/ShiftTabShiftType/ShiftType
// are molecule-scoped (no tenant filter); writes are scoped by explicit ids and every membership set enforces
// a same-molecule invariant for desks and, for shift types, membership of the tab's calendar: the molecule's own
// types plus the area-wide types of its area, of the tab's job type or of none. The admin page re-verifies the
// ManageCalendarTabs grant against the molecule before every call.
public class ShiftTabService : IShiftTabService
{
    private readonly AppDbContext _db;
    private readonly IShiftBroadcaster? _shiftBroadcaster;

    public ShiftTabService(AppDbContext db, IShiftBroadcaster? shiftBroadcaster = null)
    {
        _db = db;
        _shiftBroadcaster = shiftBroadcaster;
    }

    /// <summary>FX-2 round 2: tells the peers that have this tab's Shifts calendar open (that calendar's own group, never another) that
    /// its tab strip changed. After the commit, best effort (the broadcaster never throws); a service built without one stays silent.
    /// FX-2 round 3 (review C-1): while a transaction is open on the context (the Tabs admin page wraps Create / Update in one, which
    /// can still roll back) it stays silent as well - the caller announces ONCE after its commit
    /// (<see cref="AnnounceTabChangedAsync"/>), exactly like TraineeService / HomeTypeService.</summary>
    private Task AnnounceAsync(int moleculeId, int? jobTypeId, int tabId, string changeType)
        => _shiftBroadcaster is null || _db.Database.CurrentTransaction is not null
            ? Task.CompletedTask
            : _shiftBroadcaster.NotifyTabsAsync(moleculeId, jobTypeId, tabId, changeType);

    /// <inheritdoc/>
    public Task AnnounceTabChangedAsync(int tabId, string changeType)
        => _shiftBroadcaster is null ? Task.CompletedTask : _shiftBroadcaster.NotifyTabChangedAsync(tabId, changeType);

    // ---- Tab queries ----

    public async Task<List<ShiftTab>> GetTabsForMoleculeAsync(int moleculeId, int? jobTypeId, bool includeInactive = false)
    {
        var q = _db.ShiftTabs.Where(t => t.MoleculeId == moleculeId && t.JobTypeId == jobTypeId);
        if (!includeInactive)
            q = q.Where(t => t.IsActive);
        return await q.OrderBy(t => t.SortOrder).ThenBy(t => t.NameEn).ToListAsync();
    }

    public Task<ShiftTab?> GetTabAsync(int tabId)
        => _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);

    // ---- Tab CRUD ----

    public async Task<ShiftTab?> CreateAsync(int moleculeId, int? jobTypeId, string nameEn, string nameHe,
        string? color = null, int? createdByUserId = null)
    {
        nameEn = (nameEn ?? string.Empty).Trim();
        nameHe = (nameHe ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(nameEn) || string.IsNullOrWhiteSpace(nameHe))
            return null;

        // Dual-name uniqueness within (molecule, jobtype), before hitting the DB index → clean null.
        var clash = await _db.ShiftTabs.AnyAsync(t => t.MoleculeId == moleculeId && t.JobTypeId == jobTypeId
            && (t.NameEn == nameEn || t.NameHe == nameHe));
        if (clash)
            return null;

        var nextSort = await _db.ShiftTabs.Where(t => t.MoleculeId == moleculeId && t.JobTypeId == jobTypeId)
            .Select(t => (int?)t.SortOrder).MaxAsync() ?? -1;

        var tab = new ShiftTab
        {
            MoleculeId = moleculeId,
            JobTypeId = jobTypeId,
            NameEn = nameEn,
            NameHe = nameHe,
            // Strict #RRGGBB or no colour: the colour is rendered into an inline style (P0-01 / SEC-09), so the service
            // applies the same sanitizer as the Tabs admin page rather than trusting every caller to.
            Color = ColorUtilities.SanitizeHexColor(color),
            PrioritizeCompanyUsers = true,   // UD3
            SortOrder = nextSort + 1,
            IsActive = true,
            CreatedByUserId = createdByUserId
        };
        _db.ShiftTabs.Add(tab);
        await _db.SaveChangesAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tab.Id, ShiftChange.Created);
        return tab;
    }

    public async Task<bool> RenameAsync(int tabId, string nameEn, string nameHe, string? color, bool prioritizeCompanyUsers)
    {
        var tab = await _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);
        if (tab == null)
            return false;

        nameEn = (nameEn ?? string.Empty).Trim();
        nameHe = (nameHe ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(nameEn) || string.IsNullOrWhiteSpace(nameHe))
            return false;

        var clash = await _db.ShiftTabs.AnyAsync(t => t.MoleculeId == tab.MoleculeId && t.JobTypeId == tab.JobTypeId
            && t.Id != tabId && (t.NameEn == nameEn || t.NameHe == nameHe));
        if (clash)
            return false;

        tab.NameEn = nameEn;
        tab.NameHe = nameHe;
        tab.Color = ColorUtilities.SanitizeHexColor(color);   // same rule as CreateAsync: strict #RRGGBB or no colour
        tab.PrioritizeCompanyUsers = prioritizeCompanyUsers;
        tab.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tabId, ShiftChange.Updated);
        return true;
    }

    public async Task<bool> DeleteAsync(int tabId)
    {
        var tab = await _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);
        if (tab == null)
            return false;

        // FK behavior handles the rest: ShiftTabCompany + ShiftTabShiftType → Cascade,
        // UserShiftTabPreference.TabId → SetNull, CalendarDayNote.TabId → SetNull. Shift
        // instances/assignments are untouched.
        //
        // The day-note SetNull is user-visible: those notes are not deleted, they REAPPEAR on the
        // calendar's "All" view. GetUsageAsync counts them so the delete confirmation can say so
        // rather than moving user-written text silently.
        _db.ShiftTabs.Remove(tab);
        await _db.SaveChangesAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tabId, ShiftChange.Deleted);
        return true;
    }

    public async Task<(int ShiftTypeCount, int CompanyCount, int DayNoteCount)> GetUsageAsync(int tabId)
    {
        var shiftTypeCount = await _db.ShiftTabShiftTypes.CountAsync(x => x.ShiftTabId == tabId);
        var companyCount = await _db.ShiftTabCompanies.CountAsync(tc => tc.ShiftTabId == tabId);
        // Deleting a tab does not delete its day notes — the FK is SetNull, so they reappear on the
        // calendar's "All" view. Counting them lets the confirmation say that out loud instead of
        // moving user-written text without warning.
        // SECURITY-AUDITED: SAFE — CalendarDayNote carries an inherited company filter, but a tab's
        // notes legitimately span every desk in the molecule; the caller has already authorised the
        // tab's molecule.
        var dayNoteCount = await _db.CalendarDayNotes.IgnoreQueryFilters().CountAsync(n => n.TabId == tabId);
        return (shiftTypeCount, companyCount, dayNoteCount);
    }

    /// <inheritdoc/>
    public async Task<int> GetAnnotationCountAsync(int tabId)
    {
        // The two annotation tables carry no tenant query filter (a tab's notes span every desk of the molecule; the caller has
        // authorised the tab's molecule), so no IgnoreQueryFilters is needed. Their tab FK is SetNull: deleting the tab
        // leaves these rows, read-only, on the calendar level. An emptied Free Text (the author cleared it) and a soft-deleted
        // Cell Note are nothing a person wrote, so neither counts.
        var freeTexts = await _db.CalendarFreeTexts.CountAsync(f => f.TabId == tabId && f.Text != "");
        var cellNotes = await _db.CalendarCellNotes.CountAsync(n => n.TabId == tabId && n.DeletedAt == null);
        return freeTexts + cellNotes;
    }

    // ---- Order and visibility (C1 gap 4) ----

    /// <inheritdoc/>
    public async Task<bool> MoveAsync(int tabId, int delta)
    {
        if (delta != -1 && delta != 1)
            return false;

        var tab = await _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);
        if (tab == null)
            return false;

        // The whole group of the same calendar (hidden tabs included, so a hidden tab keeps its slot), in the strip's own
        // order. A null JobTypeId is the Tech calendar's group.
        var group = await _db.ShiftTabs
            .Where(t => t.MoleculeId == tab.MoleculeId && t.JobTypeId == tab.JobTypeId)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.NameEn).ThenBy(t => t.Id)
            .ToListAsync();

        var from = group.FindIndex(t => t.Id == tabId);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= group.Count)
            return false;   // already first / last: nothing to write, nothing to announce

        (group[from], group[to]) = (group[to], group[from]);
        var now = DateTime.UtcNow;
        for (var i = 0; i < group.Count; i++)
        {
            if (group[i].SortOrder == i)
                continue;
            group[i].SortOrder = i;     // normalised to 0..n-1, so tied or gappy values never block a swap
            group[i].UpdatedAt = now;
        }

        await _db.SaveChangesAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tabId, ShiftChange.Updated);
        return true;
    }

    /// <inheritdoc/>
    public async Task<bool> SetActiveAsync(int tabId, bool active)
    {
        var tab = await _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);
        if (tab == null || tab.IsActive == active)
            return false;

        // Hiding keeps everything but the flag: the tab's slot, its shift types and desks, its notes (read-only while hidden)
        // and every person's remembered choice - showing it again restores all of them.
        tab.IsActive = active;
        tab.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tabId, ShiftChange.Updated);
        return true;
    }

    // ---- Membership (replace-set) ----

    public async Task<bool> SetCompaniesForTabAsync(int tabId, IReadOnlyCollection<int> companyIds)
    {
        var tab = await _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);
        if (tab == null)
            return false;

        var ids = companyIds.Distinct().ToList();
        if (ids.Count > 0)
        {
            // C1 guard: every company must belong to the tab's molecule.
            var validCount = await _db.Companies.IgnoreQueryFilters()
                .CountAsync(c => ids.Contains(c.Id) && c.MoleculeId == tab.MoleculeId);
            if (validCount != ids.Count)
                return false;
        }

        var existing = await _db.ShiftTabCompanies.Where(tc => tc.ShiftTabId == tabId).ToListAsync();
        _db.ShiftTabCompanies.RemoveRange(existing.Where(e => !ids.Contains(e.CompanyId)));
        var have = existing.Select(e => e.CompanyId).ToHashSet();
        foreach (var cid in ids.Where(cid => !have.Contains(cid)))
            _db.ShiftTabCompanies.Add(new ShiftTabCompany { ShiftTabId = tabId, CompanyId = cid });

        await _db.SaveChangesAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tabId, ShiftChange.Updated);
        return true;
    }

    public async Task<bool> SetShiftTypesForTabAsync(int tabId, IReadOnlyCollection<int> shiftTypeIds)
    {
        var tab = await _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);
        if (tab == null)
            return false;

        var ids = shiftTypeIds.Distinct().ToList();
        if (ids.Count > 0)
        {
            // Every shift type must be a row of the tab's calendar: the molecule's own types plus the area-wide types of the
            // molecule's area (C1 gap 1, so a type created in a sibling molecule can be put on the tab), within the tab's job
            // type scope (job type match or none). The same rule the Shifts page renders and the Tabs editor lists.
            // SECURITY-AUDITED: SAFE - Molecule has no tenant filter and the area id is read for the tab's own molecule.
            var areaId = await _db.Molecules.IgnoreQueryFilters()
                .Where(m => m.Id == tab.MoleculeId).Select(m => (int?)m.AreaId).FirstOrDefaultAsync();
            var validCount = await ShiftCalendarQueries.ShiftTypesForCalendar(
                    _db.ShiftTypes.IgnoreQueryFilters(), tab.MoleculeId, areaId, tab.JobTypeId)
                .CountAsync(st => ids.Contains(st.Id));
            if (validCount != ids.Count)
                return false;
        }

        var existing = await _db.ShiftTabShiftTypes.Where(x => x.ShiftTabId == tabId).ToListAsync();
        _db.ShiftTabShiftTypes.RemoveRange(existing.Where(e => !ids.Contains(e.ShiftTypeId)));
        var have = existing.Select(e => e.ShiftTypeId).ToHashSet();
        foreach (var sid in ids.Where(sid => !have.Contains(sid)))
            _db.ShiftTabShiftTypes.Add(new ShiftTabShiftType { ShiftTabId = tabId, ShiftTypeId = sid });

        await _db.SaveChangesAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tabId, ShiftChange.Updated);
        return true;
    }

    // SECURITY-AUDITED: SAFE - the category ids are checked against the tab's own molecule (ShiftCategory has no tenant filter; isolation is MoleculeId).
    public async Task<bool> SetCategoriesForTabAsync(int tabId, IReadOnlyCollection<int> categoryIds)
    {
        var tab = await _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);
        if (tab == null)
            return false;

        var ids = categoryIds.Distinct().ToList();
        if (ids.Count > 0)
        {
            var validCount = await _db.ShiftCategories
                .CountAsync(c => ids.Contains(c.Id) && c.MoleculeId == tab.MoleculeId && c.IsActive);
            if (validCount != ids.Count)
                return false;
        }

        var existing = await _db.ShiftTabCategories.Where(x => x.ShiftTabId == tabId).ToListAsync();
        _db.ShiftTabCategories.RemoveRange(existing.Where(e => !ids.Contains(e.ShiftCategoryId)));
        var have = existing.Select(e => e.ShiftCategoryId).ToHashSet();
        foreach (var cid in ids.Where(cid => !have.Contains(cid)))
            _db.ShiftTabCategories.Add(new ShiftTabCategory { ShiftTabId = tabId, ShiftCategoryId = cid });

        await _db.SaveChangesAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tabId, ShiftChange.Updated);
        return true;
    }

    public async Task<HashSet<int>> GetCategoryIdsForTabAsync(int tabId)
        => (await _db.ShiftTabCategories.Where(x => x.ShiftTabId == tabId)
            .Select(x => x.ShiftCategoryId).ToListAsync()).ToHashSet();

    public async Task<List<TabOwnCategory>> GetOwnCategoriesForTabAsync(int tabId)
    {
        var groups = await _db.ShiftTabGroups.Where(g => g.ShiftTabId == tabId)
            .OrderBy(g => g.SortOrder).ThenBy(g => g.Id).ToListAsync();
        if (groups.Count == 0)
            return new List<TabOwnCategory>();
        var members = await _db.ShiftTabShiftTypes
            .Where(x => x.ShiftTabId == tabId && x.TabGroupId != null)
            .Select(x => new { x.TabGroupId, x.ShiftTypeId })
            .ToListAsync();
        return groups
            .Select(g => new TabOwnCategory(g.Id, g.Name, g.Color, g.SortOrder,
                members.Where(m => m.TabGroupId == g.Id).Select(m => m.ShiftTypeId).OrderBy(id => id).ToList()))
            .ToList();
    }

    // SECURITY-AUDITED: SAFE - every group id is checked against THIS tab (ShiftTabGroup is tab-owned, no tenant filter) and every member against the
    // tab's own explicit picks, which SetShiftTypesForTabAsync already validated against the tab's calendar.
    public async Task<bool> SetOwnCategoriesAsync(int tabId, IReadOnlyList<TabOwnCategoryInput> categories)
    {
        var tab = await _db.ShiftTabs.FirstOrDefaultAsync(t => t.Id == tabId);
        if (tab == null)
            return false;
        if (categories.Count > ShiftTabGroup.MaxPerTab)
            return false;

        var existingGroups = await _db.ShiftTabGroups.Where(g => g.ShiftTabId == tabId).ToListAsync();
        var rows = await _db.ShiftTabShiftTypes.Where(x => x.ShiftTabId == tabId).ToListAsync();
        var pickIds = rows.Select(r => r.ShiftTypeId).ToHashSet();

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<int>();
        var seenMembers = new HashSet<int>();
        var cleaned = new List<(TabOwnCategoryInput Input, string Name, string? Color)>();
        foreach (var c in categories)
        {
            var name = (c.Name ?? string.Empty).Trim();
            if (name.Length == 0 || name.Length > ShiftTabGroup.MaxNameLength || !names.Add(name))
                return false;
            if (c.Id != 0 && (!seenIds.Add(c.Id) || existingGroups.All(g => g.Id != c.Id)))
                return false;
            foreach (var sid in c.ShiftTypeIds.Distinct())
                if (!pickIds.Contains(sid) || !seenMembers.Add(sid))
                    return false;   // not a pick of this tab, or already in another own category
            cleaned.Add((c, name, ColorUtilities.SanitizeHexColor(c.Color)));
        }

        // Two saves in one transaction (the caller's, or a private one): the categories first, so a new one has its REAL id when the rows point at it
        // (the audit trail records the id that was stored, never EF's temporary key), then the rows and the removals.
        await using var ownTx = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync() : null;

        // Upsert in the posted order (SortOrder = position), delete what is no longer posted.
        var groupOf = new Dictionary<int, ShiftTabGroup>();      // input index -> entity
        for (var i = 0; i < cleaned.Count; i++)
        {
            var (input, name, color) = cleaned[i];
            var group = input.Id == 0 ? null : existingGroups.First(g => g.Id == input.Id);
            if (group == null)
            {
                group = new ShiftTabGroup { ShiftTabId = tabId };
                _db.ShiftTabGroups.Add(group);
            }
            group.Name = name;
            group.Color = color;
            group.SortOrder = i;
            groupOf[i] = group;
        }
        var keptIds = cleaned.Where(c => c.Input.Id != 0).Select(c => c.Input.Id).ToHashSet();
        var removed = existingGroups.Where(g => !keptIds.Contains(g.Id)).ToList();
        await _db.SaveChangesAsync();   // new categories get their ids

        // Members point at their group; every other row of the tab is ungrouped. The rows are cleared here, before the removed categories go, so the
        // result does not depend on the database enforcing SET NULL.
        foreach (var row in rows)
        {
            var index = cleaned.FindIndex(c => c.Input.ShiftTypeIds.Contains(row.ShiftTypeId));
            row.TabGroupId = index >= 0 ? groupOf[index].Id : null;
        }
        _db.ShiftTabGroups.RemoveRange(removed);

        await _db.SaveChangesAsync();
        if (ownTx is not null)
            await ownTx.CommitAsync();
        await AnnounceAsync(tab.MoleculeId, tab.JobTypeId, tabId, ShiftChange.Updated);
        return true;
    }

    public async Task<HashSet<int>> GetCompanyIdsForTabAsync(int tabId)
        => (await _db.ShiftTabCompanies.Where(tc => tc.ShiftTabId == tabId)
            .Select(tc => tc.CompanyId).ToListAsync()).ToHashSet();

    public async Task<HashSet<int>> GetShiftTypeIdsForTabAsync(int tabId)
        => (await _db.ShiftTabShiftTypes.Where(x => x.ShiftTabId == tabId)
            .Select(x => x.ShiftTypeId).ToListAsync()).ToHashSet();

    // ---- Phase E: calendar-integration projections ----

    // SECURITY-AUDITED: SAFE — molecule-scoped read; callers gate molecule access before this runs.
    public async Task<Dictionary<int, HashSet<int>>> GetShiftTypeTabMapAsync(int moleculeId, int? jobTypeId)
    {
        var areaId = await _db.Molecules.IgnoreQueryFilters()
            .Where(m => m.Id == moleculeId).Select(m => m.AreaId).FirstOrDefaultAsync();

        // The shift-type universe the "All" grid shows for this (molecule, jobtype) — the Shifts page's own rule.
        var universe = ShiftCalendarQueries.ShiftTypesForCalendar(
            _db.ShiftTypes.IgnoreQueryFilters(), moleculeId, areaId, jobTypeId);
        // S1: IsHome/IsOffline are [NotMapped] — project the mapped Key column and evaluate the presence-
        // status predicate in memory (an IsHome/IsOffline IQueryable projection would fail to translate).
        var allTypes = await universe
            .Select(st => new { st.Id, st.JobTypeId, st.Key, st.CategoryId })
            .ToListAsync();

        var tabs = await GetTabsForMoleculeAsync(moleculeId, jobTypeId);
        // One query each for the explicit picks and the ticked categories of every tab of the calendar.
        var tabIds = tabs.Select(t => t.Id).ToList();
        var explicitRows = await _db.ShiftTabShiftTypes.Where(x => tabIds.Contains(x.ShiftTabId))
            .Select(x => new { x.ShiftTabId, x.ShiftTypeId }).ToListAsync();
        var categoryRows = await _db.ShiftTabCategories.Where(x => tabIds.Contains(x.ShiftTabId))
            .Select(x => new { x.ShiftTabId, x.ShiftCategoryId }).ToListAsync();
        var explicitByTab = tabs.ToDictionary(t => t.Id,
            t => explicitRows.Where(r => r.ShiftTabId == t.Id).Select(r => r.ShiftTypeId).ToHashSet());
        var categoriesByTab = tabs.ToDictionary(t => t.Id,
            t => categoryRows.Where(r => r.ShiftTabId == t.Id).Select(r => r.ShiftCategoryId).ToHashSet());

        var map = new Dictionary<int, HashSet<int>>();
        foreach (var st in allTypes)
        {
            var set = new HashSet<int>();
            // PF7: HOME/OFFLINE always show on every tab. A null-JobTypeId shift counts as "shared" ONLY on a
            // job-typed (workforce) calendar; on a Tech calendar (jobTypeId == null) every shift is null-jobtype,
            // so gate that clause on jobTypeId or the tab's explicit set would be swallowed (matches Shifts render).
            var alwaysEverywhere = ShiftCalendarQueries.IsOnEveryTab(jobTypeId, st.JobTypeId, st.Key);
            foreach (var t in tabs)
            {
                if (ShiftCalendarQueries.TabShowsShiftType(alwaysEverywhere, explicitByTab[t.Id], categoriesByTab[t.Id], st.Id, st.CategoryId))
                    set.Add(t.Id);
            }
            map[st.Id] = set;
        }
        return map;
    }

    // SECURITY-AUDITED: SAFE — membership read scoped to the tab's companies + the supplied candidate ids;
    // the calling page/endpoint gates molecule access before this runs.
    public async Task<HashSet<int>> GetInTabUserIdsAsync(int? tabId, IReadOnlyCollection<int> userIds)
    {
        if (tabId is null || userIds.Count == 0) return new HashSet<int>();
        var tabCompanies = await GetCompanyIdsForTabAsync(tabId.Value);
        if (tabCompanies.Count == 0) return new HashSet<int>();
        var ids = userIds.ToList();
        // A user is "in tab" if their PRIMARY company (AppUser.CompanyId — how the candidate list and its
        // companyName are keyed) is a tab company, OR a non-deleted CompanyMembership sits in a tab company
        // (multi-company users assignable via a secondary company). Membership-only would miss the ~common
        // case where a user has no explicit membership row and is placed by primary CompanyId alone.
        var byPrimary = await _db.Users.IgnoreQueryFilters()
            .Where(u => ids.Contains(u.Id) && tabCompanies.Contains(u.CompanyId))
            .Select(u => u.Id)
            .ToListAsync();
        // The membership half is ShiftCalendarQueries.LiveMembershipsInDesks, the one rule the By Person roster and the anchor
        // validator use too (plan 11 C2, gap 5).
        var byMembership = await ShiftCalendarQueries
            .LiveMembershipsInDesks(_db.CompanyMemberships.IgnoreQueryFilters(), ids, tabCompanies)
            .Select(m => m.UserId)
            .ToListAsync();
        return byPrimary.Concat(byMembership).ToHashSet();
    }

    // ---- Per-user last-tab memory ----

    public async Task<int?> GetLastTabAsync(int userId, int moleculeId, int? jobTypeId)
        => (await _db.UserShiftTabPreferences
            .FirstOrDefaultAsync(p => p.UserId == userId && p.MoleculeId == moleculeId && p.JobTypeId == jobTypeId))?.TabId;

    public async Task SetLastTabAsync(int userId, int moleculeId, int? jobTypeId, int? tabId)
    {
        var pref = await _db.UserShiftTabPreferences
            .FirstOrDefaultAsync(p => p.UserId == userId && p.MoleculeId == moleculeId && p.JobTypeId == jobTypeId);
        if (pref == null)
        {
            _db.UserShiftTabPreferences.Add(new UserShiftTabPreference
            {
                UserId = userId,
                MoleculeId = moleculeId,
                JobTypeId = jobTypeId,
                TabId = tabId,
                UpdatedAt = DateTime.UtcNow
            });
        }
        else
        {
            pref.TabId = tabId;
            pref.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
    }
}
