using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <inheritdoc cref="IShiftInstanceDeskReleaseService"/>
/// <remarks>
/// The C19-1 rule has ONE definition: <see cref="OtherDesksAssignments"/> (an assignment whose CompanyId is not the leaving desk).
/// The per-desk purge asks it about the instances it is about to delete
/// (<see cref="FindInstanceIdsCarryingOtherDesksAssignmentsAsync"/>); the desk delete and the desk move ask it about every instance
/// stamped with the desk (this service). The purge keeps its own delete mechanics (tracked entities, swap-request bookkeeping, the
/// instance stays stamped with the desk that still exists); a desk that is going away needs the re-stamp as well, which is why the
/// rest of the algorithm lives here and not in the purge.
/// </remarks>
public sealed class ShiftInstanceDeskReleaseService : IShiftInstanceDeskReleaseService
{
    private readonly AppDbContext _db;
    private readonly ILogger<ShiftInstanceDeskReleaseService> _logger;

    public ShiftInstanceDeskReleaseService(AppDbContext db, ILogger<ShiftInstanceDeskReleaseService>? logger = null)
    {
        _db = db;
        _logger = logger ?? NullLogger<ShiftInstanceDeskReleaseService>.Instance;
    }

    // ---------------------------------------------------------------------------------------------
    // The C19-1 rule
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// THE rule (C19-1): the assignments of every desk but <paramref name="companyId"/>. An instance stamped with
    /// <paramref name="companyId"/> that carries one of them must not be deleted with the desk's data, because the database cascade
    /// would take that row with the instance and it is in nobody's archive.
    /// </summary>
    private static IQueryable<ShiftAssignment> OtherDesksAssignments(AppDbContext db, int companyId)
    {
        // SECURITY-AUDITED: SAFE — read-only; the tenant filter would hide exactly the rows this rule is about (other desks'
        // assignments). Callers bound it by explicit instance ids or by instances stamped with the leaving desk, and use it only to
        // decide which of THAT desk's instances to keep: no other desk's data is read out, changed or deleted through it.
        return db.ShiftAssignments.IgnoreQueryFilters().Where(sa => sa.CompanyId != companyId);
    }

    /// <summary>
    /// Which of <paramref name="instanceIds"/> (all stamped with <paramref name="companyId"/>) carry an assignment of another desk.
    /// The per-desk purge's question (it already has the instances loaded); the answer is exactly what the purge asked before PT-16.
    /// </summary>
    public static async Task<List<int>> FindInstanceIdsCarryingOtherDesksAssignmentsAsync(AppDbContext db, List<int> instanceIds, int companyId)
    {
        return await OtherDesksAssignments(db, companyId)
            .Where(sa => instanceIds.Contains(sa.ShiftInstanceId))
            .Select(sa => sa.ShiftInstanceId)
            .Distinct()
            .ToListAsync();
    }

    // ---------------------------------------------------------------------------------------------
    // Desk delete / desk move
    // ---------------------------------------------------------------------------------------------

    /// <summary>The instances stamped with the leaving desk. SECURITY-AUDITED: SAFE — bounded by the explicit CompanyId of the desk being released, which the calling admin flow has already authorized.</summary>
    private IQueryable<ShiftInstance> InstancesStampedWith(int companyId) =>
        _db.ShiftInstances.IgnoreQueryFilters().Where(si => si.CompanyId == companyId);

    /// <summary>The leaving desk's own assignments, wherever the instance sits. SECURITY-AUDITED: SAFE — bounded by the explicit CompanyId of the desk being released.</summary>
    private IQueryable<ShiftAssignment> OwnAssignments(int companyId) =>
        _db.ShiftAssignments.IgnoreQueryFilters().Where(sa => sa.CompanyId == companyId);

    /// <summary>The C19-1 question for a whole desk, as a query over its own instances (no id list: a desk can hold tens of thousands).</summary>
    private IQueryable<int> InstancesToKeep(int companyId) =>
        OtherDesksAssignments(_db, companyId)
            .Where(sa => sa.ShiftInstance.CompanyId == companyId)
            .Select(sa => sa.ShiftInstanceId)
            .Distinct();

    /// <inheritdoc/>
    public async Task<DeskShiftRelease> PreviewDeskShiftReleaseAsync(int companyId)
    {
        var stamped = await InstancesStampedWith(companyId).CountAsync();
        var kept = await InstancesToKeep(companyId).CountAsync();
        var assignments = await OwnAssignments(companyId).CountAsync();
        return new DeskShiftRelease(stamped - kept, kept, assignments);
    }

    /// <inheritdoc/>
    public async Task<DeskShiftRelease> ReleaseDeskShiftsAsync(int companyId)
    {
        // 1. Which instances carry another desk's assignment, and where each of them goes. Decided BEFORE anything is deleted.
        var keptIds = await InstancesToKeep(companyId).ToListAsync();
        var homes = keptIds.Count == 0 ? new Dictionary<int, int>() : await ChooseHomeDesksAsync(companyId, keptIds);

        // 2. The leaving desk's own assignments, everywhere (as before).
        var ownAssignments = await OwnAssignments(companyId).ExecuteDeleteAsync();

        // 3. Re-stamp the kept instances to the desk that takes them over; their other-desk assignments are not touched.
        foreach (var group in homes.GroupBy(h => h.Value, h => h.Key))
        {
            var home = group.Key;
            var ids = group.ToList();
            await InstancesStampedWith(companyId)
                .Where(si => ids.Contains(si.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(si => si.CompanyId, home));
        }

        // 4. Delete the rest of the instances stamped with the desk. The delete re-asks the rule in the same statement, so an instance
        //    that gained another desk's assignment after step 1 cannot be deleted by it, whatever the interleaving.
        var others = OtherDesksAssignments(_db, companyId);
        var deleted = await InstancesStampedWith(companyId)
            .Where(si => !others.Any(sa => sa.ShiftInstanceId == si.Id))
            .ExecuteDeleteAsync();

        // 5. Nothing may stay stamped with a desk that is about to go (or to leave the molecule). If something does, it is an instance that
        //    gained another desk's assignment between steps 1 and 4: the caller's transaction must roll back rather than leave it behind.
        if (await InstancesStampedWith(companyId).AnyAsync())
        {
            throw new InvalidOperationException(
                $"Desk {companyId} still has shift instances stamped with it after its release: another desk's assignment appeared on one of them while the release ran. Roll the transaction back and retry.");
        }

        _logger.LogInformation(
            "Released the shift data of desk {CompanyId}: deleted {Deleted} instance(s) and {Assignments} own assignment(s); kept {Kept} instance(s) that carry other desks' assignments, re-stamped to other desks",
            companyId, deleted, ownAssignments, keptIds.Count);

        return new DeskShiftRelease(deleted, keptIds.Count, ownAssignments);
    }

    /// <inheritdoc/>
    public async Task<int> CountOtherDesksShiftsOnOwnShiftTypesAsync(int companyId)
    {
        // The same C19-1 question (an assignment of another desk), asked about the instances of the desk's OWN shift types: those
        // types are deleted with the desk, and the database cascade then takes every instance of the type with them.
        return await OtherDesksAssignments(_db, companyId)
            .Where(sa => sa.ShiftInstance.ShiftType.CompanyId == companyId)
            .Select(sa => sa.ShiftInstanceId)
            .Distinct()
            .CountAsync();
    }

    // ---------------------------------------------------------------------------------------------
    // Which desk takes a kept instance over (R78: the rule ShiftAssignScope stamps a new instance with)
    // ---------------------------------------------------------------------------------------------

    private readonly record struct Desk(int Id, int MoleculeId, bool IsHeadquarters);

    /// <summary>Non-headquarters desks first (headquarters desks are excluded from Justice), the lowest id of the preferred group.</summary>
    private static int? PickDesk(IEnumerable<(int Id, bool IsHeadquarters)> desks)
    {
        var list = desks.ToList();
        if (list.Count == 0)
            return null;

        var nonHeadquarters = list.Where(d => !d.IsHeadquarters).Select(d => d.Id).ToList();
        return nonHeadquarters.Count > 0 ? nonHeadquarters.Min() : list.Min(d => d.Id);
    }

    /// <summary>
    /// The desk each kept instance is stamped with afterwards, never the leaving desk: the lowest-id non-headquarters desk inside the
    /// scope of the instance's shift type (an Area type: every desk of the area's molecules; otherwise its molecule), else the lowest-id
    /// desk inside it; and when the scope holds no other desk at all (the leaving desk was alone in its molecule), the desk that holds
    /// an assignment on the instance, so the instance is never left without a home or deleted.
    /// </summary>
    private async Task<Dictionary<int, int>> ChooseHomeDesksAsync(int leavingDesk, List<int> keptIds)
    {
        // ShiftType has no tenant filter; IgnoreQueryFilters is only for the instance.
        var kept = await _db.ShiftInstances.IgnoreQueryFilters() // SECURITY-AUDITED: SAFE — read-only; bounded by the kept ids of the leaving desk's own instances
            .Where(si => keptIds.Contains(si.Id))
            .Select(si => new { si.Id, si.ShiftType.Scope, si.ShiftType.AreaId, si.ShiftType.MoleculeId })
            .ToListAsync();

        static bool IsAreaWide(ShiftScope scope, int? areaId) => scope == ShiftScope.Area && areaId.HasValue;

        var areaIds = kept.Where(k => IsAreaWide(k.Scope, k.AreaId)).Select(k => k.AreaId!.Value).Distinct().ToList();
        // SECURITY-AUDITED: SAFE — Molecule has no tenant filter; the molecule ids of the areas the kept instances' shift types are scoped to.
        var areaMolecules = areaIds.Count == 0
            ? new List<(int Id, int AreaId)>()
            : (await _db.Molecules.IgnoreQueryFilters().Where(m => areaIds.Contains(m.AreaId)).Select(m => new { m.Id, m.AreaId }).ToListAsync())
                .Select(m => (m.Id, m.AreaId)).ToList();

        var moleculeIds = kept.Where(k => !IsAreaWide(k.Scope, k.AreaId) && k.MoleculeId.HasValue).Select(k => k.MoleculeId!.Value)
            .Concat(areaMolecules.Select(m => m.Id)).Distinct().ToList();

        // SECURITY-AUDITED: SAFE — Company has no tenant filter; id, molecule and the headquarters flag of the desks inside those scopes, to pick one.
        var desks = (await _db.Companies.IgnoreQueryFilters()
                .Where(c => c.Id != leavingDesk && c.MoleculeId.HasValue && moleculeIds.Contains(c.MoleculeId.Value))
                .Select(c => new { c.Id, MoleculeId = c.MoleculeId!.Value, c.IsHeadquarters })
                .ToListAsync())
            .Select(c => new Desk(c.Id, c.MoleculeId, c.IsHeadquarters)).ToList();

        // The desks that hold an assignment on each kept instance (the last resort).
        var holders = await OtherDesksAssignments(_db, leavingDesk)
            .Where(sa => keptIds.Contains(sa.ShiftInstanceId))
            .Select(sa => new { sa.ShiftInstanceId, sa.CompanyId })
            .Distinct()
            .ToListAsync();
        var holderDeskIds = holders.Select(h => h.CompanyId).Distinct().ToList();
        // SECURITY-AUDITED: SAFE — Company has no tenant filter; only the headquarters flag of the desks that hold the kept instances' assignments.
        var holderIsHeadquarters = await _db.Companies.IgnoreQueryFilters()
            .Where(c => holderDeskIds.Contains(c.Id))
            .Select(c => new { c.Id, c.IsHeadquarters })
            .ToDictionaryAsync(c => c.Id, c => c.IsHeadquarters);

        var homes = new Dictionary<int, int>();
        foreach (var instance in kept)
        {
            IEnumerable<int> scopeMolecules = IsAreaWide(instance.Scope, instance.AreaId)
                ? areaMolecules.Where(m => m.AreaId == instance.AreaId).Select(m => m.Id)
                : instance.MoleculeId.HasValue ? new[] { instance.MoleculeId.Value } : Array.Empty<int>();
            var inScope = scopeMolecules.ToHashSet();

            var home = PickDesk(desks.Where(d => inScope.Contains(d.MoleculeId)).Select(d => (d.Id, d.IsHeadquarters)))
                ?? PickDesk(holders.Where(h => h.ShiftInstanceId == instance.Id)
                    .Select(h => (h.CompanyId, holderIsHeadquarters.GetValueOrDefault(h.CompanyId))));

            // A kept instance has at least one holder, so a home always exists.
            homes[instance.Id] = home ?? throw new InvalidOperationException($"No desk can take over shift instance {instance.Id} of desk {leavingDesk}.");
        }

        return homes;
    }
}
