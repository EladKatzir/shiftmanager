using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;

namespace ShiftManager.Data.SeedData;

/// <summary>
/// Boot-time reconcile of the shipped (system) role templates against <see cref="RoleTemplateSeed"/>.
///
/// Inserting missing seed rows never updates a row whose identity (template, grant type, target job type) already
/// exists, so a seed edit (a new scope for a grant) would never reach the database. This pass copies ScopeMode /
/// UseOwnJobType / CanOwn / CanGive from the seed onto those rows.
///
/// A row the Owner changed in the UI carries <see cref="RoleTemplateGrant.IsOverride"/> = true and is NOT touched:
/// the Owner's choice outranks the seed. Before this check the flag was written in four places and read nowhere, so
/// every Owner edit of a shipped template reverted at the next restart (finding H7). Custom (non-system) templates
/// are never reconciled.
///
/// A shipped row the Owner REMOVED is remembered in <see cref="RoleTemplateGrantExclusion"/>, so the "insert what is missing"
/// pass (which is how a release delivers a new grant to an existing deployment) does not put it back at the next restart.
/// </summary>
public static class RoleTemplateGrantReconciler
{
    public static string KeyOf(int roleTemplateId, int grantTypeId, int? targetJobTypeId) =>
        $"{roleTemplateId}:{grantTypeId}:{targetJobTypeId?.ToString() ?? "null"}";

    /// <summary>Returns how many rows were changed (saved).</summary>
    public static async Task<int> ReconcileAsync(AppDbContext db, IEnumerable<RoleTemplateGrant> seed)
    {
        var seedLookup = seed.ToDictionary(g => KeyOf(g.RoleTemplateId, g.GrantTypeId, g.TargetJobTypeId), g => g);

        var systemRows = await db.RoleTemplateGrants
            .Include(g => g.RoleTemplate)
            .Where(g => g.RoleTemplate != null && g.RoleTemplate.IsSystem)
            .ToListAsync();

        var reconciled = 0;
        foreach (var row in systemRows)
        {
            if (row.IsOverride) continue; // the Owner changed this row on purpose
            if (!seedLookup.TryGetValue(KeyOf(row.RoleTemplateId, row.GrantTypeId, row.TargetJobTypeId), out var s)) continue;

            var changed = false;
            if (row.ScopeMode != s.ScopeMode) { row.ScopeMode = s.ScopeMode; changed = true; }
            if (row.UseOwnJobType != s.UseOwnJobType) { row.UseOwnJobType = s.UseOwnJobType; changed = true; }
            if (row.CanOwn != s.CanOwn) { row.CanOwn = s.CanOwn; changed = true; }
            if (row.CanGive != s.CanGive) { row.CanGive = s.CanGive; changed = true; }
            if (changed) reconciled++;
        }

        if (reconciled > 0) await db.SaveChangesAsync();
        return reconciled;
    }

    // ---- the "insert what is missing" pass ---------------------------------------------------------------------

    /// <summary>
    /// The seed rows this database does not have yet and the Owner has not removed. A row counts as present (or removed) under its
    /// own job type id AND under the sentinel the seed uses for the same job type (a seeded "BR" grant is stored with the resolved
    /// job type id, but the seed still says -1), otherwise every restart would insert the sentinel twin again.
    /// </summary>
    public static async Task<List<RoleTemplateGrant>> MissingSeedRowsAsync(
        AppDbContext db, IEnumerable<RoleTemplateGrant> seed, IReadOnlyDictionary<int, string> sentinelMap)
    {
        var present = await db.RoleTemplateGrants
            .Select(g => new { g.RoleTemplateId, g.GrantTypeId, g.TargetJobTypeId }).ToListAsync();
        var removed = await db.RoleTemplateGrantExclusions
            .Select(e => new { e.RoleTemplateId, e.GrantTypeId, e.TargetJobTypeId }).ToListAsync();

        var taken = new HashSet<string>();
        foreach (var m in present) taken.Add(KeyOf(m.RoleTemplateId, m.GrantTypeId, m.TargetJobTypeId));
        foreach (var m in removed) taken.Add(KeyOf(m.RoleTemplateId, m.GrantTypeId, m.TargetJobTypeId));

        if (sentinelMap.Count > 0)
        {
            var names = sentinelMap.Values.ToHashSet();
            var resolvedIds = await db.JobTypes
                .Where(jt => names.Contains(jt.Name) && jt.MoleculeId == null)
                .ToDictionaryAsync(jt => jt.Name, jt => jt.Id);

            var sentinelOf = new Dictionary<int, int>();
            foreach (var (sentinel, name) in sentinelMap)
                if (resolvedIds.TryGetValue(name, out var actualId))
                    sentinelOf[actualId] = sentinel;

            foreach (var m in present.Concat(removed))
                if (m.TargetJobTypeId.HasValue && sentinelOf.TryGetValue(m.TargetJobTypeId.Value, out var sentinelId))
                    taken.Add(KeyOf(m.RoleTemplateId, m.GrantTypeId, sentinelId));
        }

        return seed.Where(g => !taken.Contains(KeyOf(g.RoleTemplateId, g.GrantTypeId, g.TargetJobTypeId))).ToList();
    }

    // ---- remembering what the Owner removed ----------------------------------------------------------------------

    /// <summary>
    /// Call BEFORE deleting <paramref name="row"/> (or before changing its target job type, with the old identity): records that the
    /// Owner took this shipped grant away, in the same save as the delete. Custom (non-system) templates have no seed, so nothing is
    /// recorded for them. Does not save.
    /// </summary>
    public static async Task NoteRemovedAsync(AppDbContext db, int roleTemplateId, int grantTypeId, int? targetJobTypeId, int? removedByUserId)
    {
        var isSystem = await db.RoleTemplates.Where(t => t.Id == roleTemplateId).Select(t => (bool?)t.IsSystem).FirstOrDefaultAsync();
        if (isSystem != true) return;

        var already = (await db.RoleTemplateGrantExclusions
            .Where(e => e.RoleTemplateId == roleTemplateId && e.GrantTypeId == grantTypeId).ToListAsync())
            .Any(e => e.TargetJobTypeId == targetJobTypeId);
        if (already) return;

        db.RoleTemplateGrantExclusions.Add(new RoleTemplateGrantExclusion
        {
            RoleTemplateId = roleTemplateId, GrantTypeId = grantTypeId, TargetJobTypeId = targetJobTypeId,
            RemovedAt = DateTime.UtcNow, RemovedByUserId = removedByUserId
        });
    }

    /// <summary>Call when the Owner adds (or moves a grant to) this identity: it is wanted again. Does not save.</summary>
    public static async Task ClearRemovedAsync(AppDbContext db, int roleTemplateId, int grantTypeId, int? targetJobTypeId)
    {
        var rows = (await db.RoleTemplateGrantExclusions
            .Where(e => e.RoleTemplateId == roleTemplateId && e.GrantTypeId == grantTypeId).ToListAsync())
            .Where(e => e.TargetJobTypeId == targetJobTypeId).ToList();
        if (rows.Count > 0) db.RoleTemplateGrantExclusions.RemoveRange(rows);
    }

    // ---- restore defaults -------------------------------------------------------------------------------------

    public sealed record RestoreResult(int ValuesReset, int RowsRestored, int RemovalsForgotten);

    /// <summary>
    /// "Restore the shipped defaults" for ONE system template: every shipped row goes back to the seed's scope and flags and loses its
    /// IsOverride mark, a shipped row the Owner removed is inserted again, and the removal memory is cleared. Rows the Owner ADDED
    /// that are not in the seed are left alone (that is a different decision). A seed row that targets a job type by sentinel
    /// (resolved at the next start) is not inserted here, only forgotten, so the next start inserts and resolves it. Saves.
    /// Existing users keep the grants they hold until the next login or an Apply (Back-fill); this only restores the template.
    /// </summary>
    public static async Task<RestoreResult> RestoreDefaultsAsync(
        AppDbContext db, int roleTemplateId, IEnumerable<RoleTemplateGrant> seed, IReadOnlyDictionary<int, string> sentinelMap)
    {
        var isSystem = await db.RoleTemplates.Where(t => t.Id == roleTemplateId).Select(t => (bool?)t.IsSystem).FirstOrDefaultAsync();
        if (isSystem != true) return new RestoreResult(0, 0, 0);

        var seedRows = seed.Where(g => g.RoleTemplateId == roleTemplateId).ToList();
        var seedByKey = seedRows.ToDictionary(g => KeyOf(g.RoleTemplateId, g.GrantTypeId, g.TargetJobTypeId));

        // The template's rows, matched to the seed under their own id or the sentinel the seed uses for the same job type.
        var sentinelOf = new Dictionary<int, int>();
        if (sentinelMap.Count > 0)
        {
            var names = sentinelMap.Values.ToHashSet();
            var resolvedIds = await db.JobTypes
                .Where(jt => names.Contains(jt.Name) && jt.MoleculeId == null)
                .ToDictionaryAsync(jt => jt.Name, jt => jt.Id);
            foreach (var (sentinel, name) in sentinelMap)
                if (resolvedIds.TryGetValue(name, out var actualId))
                    sentinelOf[actualId] = sentinel;
        }

        var valuesReset = 0;
        var rows = await db.RoleTemplateGrants.Where(g => g.RoleTemplateId == roleTemplateId).ToListAsync();
        foreach (var row in rows)
        {
            if (!seedByKey.TryGetValue(KeyOf(row.RoleTemplateId, row.GrantTypeId, row.TargetJobTypeId), out var s)
                && !(row.TargetJobTypeId.HasValue && sentinelOf.TryGetValue(row.TargetJobTypeId.Value, out var sentinelId)
                     && seedByKey.TryGetValue(KeyOf(row.RoleTemplateId, row.GrantTypeId, sentinelId), out s)))
                continue;

            if (row.ScopeMode != s.ScopeMode || row.UseOwnJobType != s.UseOwnJobType || row.CanOwn != s.CanOwn || row.CanGive != s.CanGive || row.IsOverride)
                valuesReset++;
            row.ScopeMode = s.ScopeMode; row.UseOwnJobType = s.UseOwnJobType; row.CanOwn = s.CanOwn; row.CanGive = s.CanGive;
            row.IsOverride = false;
        }

        var forgotten = await db.RoleTemplateGrantExclusions.Where(e => e.RoleTemplateId == roleTemplateId).ToListAsync();
        db.RoleTemplateGrantExclusions.RemoveRange(forgotten);
        await db.SaveChangesAsync();

        var missing = (await MissingSeedRowsAsync(db, seedRows, sentinelMap)).Where(g => !(g.TargetJobTypeId < 0)).ToList();
        foreach (var m in missing) m.Id = 0;
        if (missing.Count > 0)
        {
            db.RoleTemplateGrants.AddRange(missing);
            await db.SaveChangesAsync();
        }

        return new RestoreResult(valuesReset, missing.Count, forgotten.Count);
    }
}
