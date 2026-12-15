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
}
