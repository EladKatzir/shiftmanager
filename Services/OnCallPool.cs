using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// Whether a person is in the on-call pool of one duty type, and how that was decided (plan 4.6).
/// <see cref="ExplicitOff"/> is true only for a person who is OUT because of an explicit Off switch (<see cref="Mode"/> is Off and
/// <see cref="InPool"/> is false): the people of the "switched off" section. A person switched off and later assigned again is back
/// in the pool, so <see cref="ExplicitOff"/> is false for them although <see cref="Mode"/> still reads Off.
/// </summary>
public sealed record PoolState(bool InPool, bool ExplicitOff, OnCallPoolMode? Mode, DateTime? SetAt, DateTime? LastAssignedAt);

/// <summary>
/// One duty type the pool is kept for. <see cref="Name"/> is a resource key for the built-ins and the English / Hebrew text of the
/// config row for a custom type; <see cref="OfficerOnly"/> types (Lead, and a custom type that requires an officer rank) may only be
/// added to officers.
/// </summary>
public sealed record DutyTypeRef(int TypeValue, FairnessName Name, bool OfficerOnly);

/// <summary>
/// The on-call pool rule: the person list behind the Justice on-call tab and the Admin/Users "On-call pool" column.
/// <list type="bullet">
/// <item>Explicit <see cref="OnCallPoolMode.On"/>: in the pool.</item>
/// <item>Explicit <see cref="OnCallPoolMode.Off"/>: in the pool only when the last assignment was CREATED after the switch.</item>
/// <item>No row: in the pool from the first uncancelled assignment of this type, of any date.</item>
/// </list>
/// "Last assignment" is <c>MAX(OnDuty.CreatedAt)</c> over the person's uncancelled rows of the type, future dates included. It is
/// <c>CreatedAt</c>, never <c>Date</c>: a duty dated after an Off switch but created before it must not bring the person back.
/// Drafts are separate tables and never count. Known limitation: an imported duty keeps its original <c>CreatedAt</c>, so it does not
/// override a newer Off.
/// </summary>
public static class OnCallPool
{
    private const int HakamValue = (int)OnDutyType.Hakam;
    private const int LeadValue = (int)OnDutyType.Lead;

    /// <summary>
    /// The state of every (user, type) pair asked for, in two reads: one grouped <c>MAX(CreatedAt)</c> over <c>OnDuties</c> and one
    /// read of <c>UserOnDutyPools</c>, whatever the number of people or types. Every requested pair has an entry.
    /// </summary>
    public static async Task<Dictionary<(int UserId, int TypeValue), PoolState>> GetStatesAsync(
        AppDbContext db, IReadOnlyCollection<int> userIds, IReadOnlyCollection<int> typeValues, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(userIds);
        ArgumentNullException.ThrowIfNull(typeValues);

        var states = new Dictionary<(int UserId, int TypeValue), PoolState>();
        var ids = userIds.Distinct().ToArray();
        var types = typeValues.Distinct().ToArray();
        if (ids.Length == 0 || types.Length == 0) return states;

        // SECURITY-AUDITED: SAFE — OnDuties and UserOnDutyPools are global tables with no query filter (same as OnDuty everywhere);
        // both reads are bounded by an authorized roster (the caller's own user ids), never by a client-supplied scope.
        var lastAssigned = await db.OnDuties.AsNoTracking()
            .Where(d => d.CanceledAt == null && ids.Contains(d.UserId) && types.Contains((int)d.Type))
            .GroupBy(d => new { d.UserId, Type = (int)d.Type })
            .Select(g => new { g.Key.UserId, g.Key.Type, Last = g.Max(d => d.CreatedAt) })
            .ToListAsync(ct);
        var switches = await db.UserOnDutyPools.AsNoTracking()
            .Where(p => ids.Contains(p.UserId) && types.Contains(p.TypeValue))
            .ToListAsync(ct);

        var lastByKey = lastAssigned.ToDictionary(x => (x.UserId, x.Type), x => (DateTime?)x.Last);
        var switchByKey = switches.ToDictionary(p => (p.UserId, p.TypeValue));
        foreach (var userId in ids)
        {
            foreach (var type in types)
            {
                lastByKey.TryGetValue((userId, type), out var last);
                switchByKey.TryGetValue((userId, type), out var row);
                states[(userId, type)] = Derive(row, last);
            }
        }
        return states;
    }

    /// <summary>
    /// Every duty type the pool is kept for: the two built-ins (Hakam, Lead; Lead is officer-only) then every ACTIVE custom
    /// <see cref="OnDutyTypeConfig"/>, ordered by type value. A config row that reuses a built-in value is ignored.
    /// </summary>
    public static async Task<IReadOnlyList<DutyTypeRef>> KnownTypesAsync(AppDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        // SECURITY-AUDITED: SAFE — OnDutyTypeConfigs is a global configuration table with no query filter; nothing here is tenant data.
        var custom = await db.OnDutyTypeConfigs.AsNoTracking()
            .Where(c => c.IsActive && c.TypeValue != HakamValue && c.TypeValue != LeadValue)
            .OrderBy(c => c.TypeValue).ThenBy(c => c.Id)
            .ToListAsync(ct);

        var types = new List<DutyTypeRef>
        {
            new(HakamValue, new FairnessName("Hakam", null, null), OfficerOnly: false),
            new(LeadValue, new FairnessName("Lead", null, null), OfficerOnly: true),
        };
        foreach (var config in custom)
        {
            if (types.Exists(t => t.TypeValue == config.TypeValue)) continue; // two active rows for one value: the first wins
            types.Add(new DutyTypeRef(config.TypeValue, new FairnessName(null, config.NameEn, config.NameHe), config.RequiresOfficerRank));
        }
        return types;
    }

    /// <summary>
    /// Applies the wished-for membership of one person. A row is written ONLY where the wish differs from the current derived state:
    /// wished in and out of the pool becomes an explicit On, wished out and in the pool becomes an explicit Off, stamped
    /// <paramref name="nowUtc"/> and <paramref name="actorId"/>. A type that already matches is left alone, even when it has no row.
    /// One row per (user, type): an existing row is updated, never duplicated. Saves, and returns the changed types in ascending order.
    /// </summary>
    public static async Task<IReadOnlyList<int>> SetAsync(
        AppDbContext db, int userId, IReadOnlyDictionary<int, bool> desired, int actorId, DateTime nowUtc, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(desired);
        if (desired.Count == 0) return [];

        var stamp = nowUtc.Kind switch
        {
            DateTimeKind.Local => nowUtc.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
            _ => nowUtc,
        };
        var types = desired.Keys.ToArray();
        var states = await GetStatesAsync(db, [userId], types, ct);
        // SECURITY-AUDITED: SAFE — scoped by the single target userId the caller already authorized (AuthorizeUserEditAsync).
        var existing = await db.UserOnDutyPools
            .Where(p => p.UserId == userId && types.Contains(p.TypeValue))
            .ToDictionaryAsync(p => p.TypeValue, ct);

        var changed = new List<int>();
        foreach (var (type, wanted) in desired.OrderBy(kv => kv.Key))
        {
            if (states[(userId, type)].InPool == wanted) continue;

            var mode = wanted ? OnCallPoolMode.On : OnCallPoolMode.Off;
            if (existing.TryGetValue(type, out var row))
            {
                row.Mode = mode;
                row.SetAt = stamp;
                row.SetByUserId = actorId;
            }
            else
            {
                db.UserOnDutyPools.Add(new UserOnDutyPool { UserId = userId, TypeValue = type, Mode = mode, SetAt = stamp, SetByUserId = actorId });
            }
            changed.Add(type);
        }

        if (changed.Count > 0) await db.SaveChangesAsync(ct);
        return changed;
    }

    private static PoolState Derive(UserOnDutyPool? row, DateTime? lastAssignedAt)
    {
        var inPool = row == null
            ? lastAssignedAt != null
            : row.Mode == OnCallPoolMode.On || (lastAssignedAt != null && lastAssignedAt > row.SetAt);
        var explicitOff = row is { Mode: OnCallPoolMode.Off } && !inPool;
        return new PoolState(inPool, explicitOff, row?.Mode, row?.SetAt, lastAssignedAt);
    }
}
