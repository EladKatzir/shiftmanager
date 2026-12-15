using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// PD-1 (playtest O4c class): the one rule for "a person's shifts".
///
/// <para><see cref="ShiftInstance.CompanyId"/> is PROVENANCE: the desk whose user created a molecule-wide row (see
/// <c>ShiftAssignScope.ResolveInstanceCompanyIdAsync</c>). It is never an ownership scope. A person's shifts are the
/// <see cref="ShiftAssignment"/> rows that name the person (<c>UserId</c>, or <c>TraineeUserId</c> for shadowing),
/// whatever desk stamped the instance or the row.</para>
///
/// <para>Reading through the plain <c>DbSet</c> applies the tenant query filter to the REQUIRED
/// <c>ShiftInstance</c> navigation (an INNER JOIN on the instance's CompanyId), so every shift on an instance stamped
/// with another desk silently drops out (talia, desk 3, on instances stamped with the HQ desk). These helpers read
/// with <c>IgnoreQueryFilters()</c> on the root query; EF then also drops the tenant filter on the navigations reached
/// from these rows (<c>ShiftInstance</c>, <c>User</c>, <c>Trainee</c>), so callers keep their
/// <c>.Include(sa =&gt; sa.ShiftInstance).ThenInclude(si =&gt; si.ShiftType)</c>.</para>
///
/// <para>The bound that replaces the tenant filter is the person: callers pass the caller's own id, a person they have
/// already been authorized to act on, or a roster they are already authorized to see. Nothing here widens who may ask.</para>
/// </summary>
public static class PersonShiftQueries
{
    /// <summary>
    /// Every assignment of <paramref name="userId"/> (as the assigned person), on any desk's instance.
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by UserId (the person's own rows); the ShiftInstance/ShiftType
    // navigations reached from these rows are molecule-wide by design (PD-1); callers pass the caller's own id or a
    // roster they are already authorized to see.
    public static IQueryable<ShiftAssignment> AssignmentsOf(AppDbContext db, int userId)
        => db.ShiftAssignments.IgnoreQueryFilters().Where(sa => sa.UserId == userId);

    /// <summary>
    /// Every assignment <paramref name="traineeUserId"/> shadows (the trainee field of the row), on any desk's instance.
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by TraineeUserId (the trainee's own rows); the
    // ShiftInstance/ShiftType navigations reached from these rows are molecule-wide by design (PD-1); callers pass the
    // caller's own id or a person they are already authorized to act on.
    public static IQueryable<ShiftAssignment> ShadowingOf(AppDbContext db, int traineeUserId)
        => db.ShiftAssignments.IgnoreQueryFilters().Where(sa => sa.TraineeUserId == traineeUserId);

    /// <summary>
    /// Every assignment row that names <paramref name="userId"/> as the assigned person OR as the shadowing trainee, on any
    /// desk's instance (the "is this person already busy in that window" probe).
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by UserId/TraineeUserId (the person's own rows); the
    // ShiftInstance/ShiftType navigations reached from these rows are molecule-wide by design (PD-1); callers pass a person
    // they are already authorized to act on.
    public static IQueryable<ShiftAssignment> AssignmentsOrShadowingOf(AppDbContext db, int userId)
        => db.ShiftAssignments.IgnoreQueryFilters().Where(sa => sa.UserId == userId || sa.TraineeUserId == userId);

    /// <summary>
    /// Every assignment of any of <paramref name="userIds"/> (as the assigned person), on any desk's instance.
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by the caller-supplied UserId roster (the persons' own rows);
    // the ShiftInstance/ShiftType navigations reached from these rows are molecule-wide by design (PD-1); callers pass a
    // roster they are already authorized to see (an authorized eligible-candidate list, a company roster, a team
    // calendar's same-company members).
    public static IQueryable<ShiftAssignment> AssignmentsOfUsers(AppDbContext db, IReadOnlyCollection<int> userIds)
    {
        var ids = userIds as List<int> ?? userIds.ToList();
        return db.ShiftAssignments.IgnoreQueryFilters()
            .Where(sa => sa.UserId != null && ids.Contains(sa.UserId.Value));
    }

    // ---- Desk readers (PT-15, ruling D10): a desk's shifts ----
    //
    // A desk view shows an assignment row when the row's STAMP is one of the viewed desks OR the row's PERSON is a member of
    // one of them (a live CompanyMembership, not deleted). The live assign service (and, since PT-18, the Table and the Draft
    // commit) stamps a row with the assignee's HOME desk, so a multi-desk member's row on an instance a second desk created
    // carries the home desk's stamp; the membership arm keeps that person on the second desk's views. A person who is not a
    // member of a viewed desk never shows there through a row stamped with another desk. Empty slots (no person) are matched by
    // their stamp only.

    /// <summary>
    /// The rows a desk list sees: stamped with one of <paramref name="ids"/>, or held by a member of one of them.
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by sa.CompanyId IN the desk list or by a live membership of the
    // assigned person in that same desk list; the membership read is only an existence probe (no membership row leaves the query).
    private static IQueryable<ShiftAssignment> DeskRows(AppDbContext db, List<int> ids)
        => db.ShiftAssignments.IgnoreQueryFilters()
            .Where(sa => ids.Contains(sa.CompanyId)
                || (sa.UserId != null
                    && db.CompanyMemberships.IgnoreQueryFilters()
                        .Any(m => m.UserId == sa.UserId.Value && !m.IsDeleted && ids.Contains(m.CompanyId))));

    /// <summary>
    /// Every assignment row a desk view of <paramref name="deskId"/> shows (filled or an empty slot): stamped with the desk, or
    /// held by a member of the desk (D10), on any desk's instance.
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by sa.CompanyId == desk or a live membership of the assigned person
    // in that desk (the audited precedent for the stamp bound is OverviewCalendarBuilder); the instance's own tenant filter must
    // not drop a desk's rows (ShiftInstance.CompanyId is provenance - PD-1); callers pass the viewed desk
    // (_tenantResolver.GetCurrentTenantId()).
    public static IQueryable<ShiftAssignment> AssignmentsOfDesk(AppDbContext db, int deskId)
        => DeskRows(db, new List<int> { deskId });

    /// <summary>
    /// Every assignment row a desk view of <paramref name="deskIds"/> shows (filled or an empty slot): stamped with one of the
    /// desks, or held by a member of one of them (D10), on any desk's instance.
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by sa.CompanyId IN the caller-supplied desk list or by a live
    // membership of the assigned person in that list; the callers pass the viewed desk or a ScopeFilterService-validated list
    // (ValidateScopeAccessAsync / ResolveCompanyIdsForScopeAsync), never a client-supplied one; the instance's tenant filter must
    // not drop a desk's rows (PD-1).
    public static IQueryable<ShiftAssignment> AssignmentsOfDesks(AppDbContext db, IReadOnlyCollection<int> deskIds)
        => DeskRows(db, deskIds as List<int> ?? deskIds.ToList());

    /// <summary>
    /// The instances a desk view shows in <paramref name="from"/>..<paramref name="to"/> (inclusive): the distinct
    /// instances of the desks' assignment rows (stamped with a desk, or held by a member of a desk - D10), plus - so that
    /// nothing the old reader showed disappears - an instance stamped with one of the desks that has NO assignment rows at all
    /// (a never-staffed shift of the desk).
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by the same desk list as AssignmentsOfDesks (rows stamped with the
    // desks or held by their members) plus rowless instances stamped with the desks; the tenant filter on the instance must
    // not drop a desk's shifts (PD-1). The instance and its ShiftType are molecule-wide by design.
    public static IQueryable<ShiftInstance> InstancesOfDesks(AppDbContext db, IReadOnlyCollection<int> deskIds, DateOnly from, DateOnly to)
    {
        var ids = deskIds as List<int> ?? deskIds.ToList();
        return db.ShiftInstances.IgnoreQueryFilters()
            .Where(si => si.WorkDate >= from && si.WorkDate <= to
                && (DeskRows(db, ids).Any(sa => sa.ShiftInstanceId == si.Id)
                    || (ids.Contains(si.CompanyId)
                        && !db.ShiftAssignments.IgnoreQueryFilters().Any(sa => sa.ShiftInstanceId == si.Id))));
    }

    /// <summary>
    /// Per instance, how many slots are FILLED (a row with an existing user) across ALL desks. Counts only: used as the
    /// numerator of "x/StaffingRequired" so a shared molecule-wide instance is not shown as understaffed just because the
    /// other desks' slots are not the viewed desk's rows.
    /// </summary>
    // SECURITY-AUDITED: IgnoreQueryFilters SAFE — bounded by the instance ids the caller already listed for an authorized
    // desk; only per-instance COUNTS leave this method (no names, ids of people or rows of other desks).
    public static async Task<Dictionary<int, int>> FilledSlotCountsAsync(AppDbContext db, IReadOnlyCollection<int> instanceIds,
        CancellationToken cancellationToken = default)
    {
        var ids = instanceIds as List<int> ?? instanceIds.ToList();
        if (ids.Count == 0)
            return new Dictionary<int, int>();

        var rows = await (from a in db.ShiftAssignments.IgnoreQueryFilters()
                          join u in db.Users.IgnoreQueryFilters() on a.UserId equals u.Id
                          where ids.Contains(a.ShiftInstanceId)
                          group a by a.ShiftInstanceId into g
                          select new { InstanceId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.InstanceId, r => r.Count);
    }
}
