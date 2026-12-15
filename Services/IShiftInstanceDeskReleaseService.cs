namespace ShiftManager.Services;

/// <summary>
/// PT-16 (sweep N1, S1 data loss): what happens to a desk's shift data when the desk is deleted or moved to another
/// molecule. The C19-1 rule, shared with the per-desk purge.
///
/// Shifts are molecule-wide: one <see cref="Models.ShiftInstance"/> stamped with desk X (provenance only, the desk whose user
/// first touched the cell) can carry <see cref="Models.ShiftAssignment"/> rows of desks Y and Z.
/// ShiftAssignment.ShiftInstanceId is ON DELETE CASCADE, so deleting "the desk's instances" destroyed every other desk's rows
/// on them. This service removes only what belongs to the leaving desk: its own assignments, and the instances that carry
/// nobody else's assignment. An instance that carries another desk's assignment is KEPT and re-stamped to a desk that stays.
///
/// It never opens a transaction and never saves through the change tracker: it runs set-based statements on the caller's
/// connection, so it takes part in the caller's transaction (delete desk, move desk) and rolls back with it.
/// </summary>
public interface IShiftInstanceDeskReleaseService
{
    /// <summary>
    /// Read-only: what <see cref="ReleaseDeskShiftsAsync"/> would do for <paramref name="companyId"/> right now
    /// (the confirmation preview of a desk move). Nothing is changed.
    /// </summary>
    Task<DeskShiftRelease> PreviewDeskShiftReleaseAsync(int companyId);

    /// <summary>
    /// Deletes the leaving desk's own assignments (everywhere), re-stamps its instances that carry another desk's assignment to a
    /// desk that stays, and deletes the rest of the instances stamped with it. Call it inside the caller's transaction, before
    /// the desk row is removed or moved.
    /// </summary>
    Task<DeskShiftRelease> ReleaseDeskShiftsAsync(int companyId);

    /// <summary>
    /// D3 (PT-16 follow-up): how many shift instances of the desk's OWN shift types (<c>ShiftType.CompanyId == companyId</c>) carry an
    /// assignment of another desk. Deleting or moving the desk deletes those shift types, and ShiftInstance.ShiftTypeId is ON DELETE
    /// CASCADE, so the release above cannot spare them: the delete and the move must refuse while this is above zero.
    /// </summary>
    Task<int> CountOtherDesksShiftsOnOwnShiftTypesAsync(int companyId);
}

/// <summary>What a desk release deletes and keeps. <paramref name="InstancesKept"/> are re-stamped, not deleted.</summary>
public sealed record DeskShiftRelease(int InstancesDeleted, int InstancesKept, int AssignmentsDeleted);
