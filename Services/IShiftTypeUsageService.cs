namespace ShiftManager.Services;

/// <summary>
/// PT-06: how much of the organisation hangs on one shift type, counted across EVERY desk (the tenant query filters would
/// show the viewer's desk only, while deleting a shift type cascades through all of them).
/// </summary>
/// <param name="Instances">Shift instances of the type, any desk.</param>
/// <param name="Assignments">Assignments (slots holding a person or a trainee) on those instances, any desk. Empty slots do not count.</param>
/// <param name="Desks">Distinct desks that hold an instance, an assignment or a program of the type.</param>
/// <param name="Programs">Shift programs of the type, any desk.</param>
/// <param name="CapacityOverrides">Capacity overrides that refer to the type (their foreign key is RESTRICT).</param>
/// <param name="IsSystem">True for the built-in status types (HOME, HOME_AM, HOME_PM, OFFLINE), which are never deletable.</param>
/// <param name="DraftCells">Cells of an ACTIVE draft session that stage this type (no foreign key points at the type, so the delete
/// would leave them dangling and the assigner's uncommitted work would be refused at commit). Committed and discarded sessions do not count.</param>
/// <param name="Notes">Live cell notes and non-empty free-text entries anchored on this type: their foreign key is SET NULL, so a
/// delete keeps the text but cuts its link to the shift (they stop showing on the calendar). Informs the confirmation, never refuses.</param>
public sealed record ShiftTypeUsage(int Instances, int Assignments, int Desks, int Programs, int CapacityOverrides, bool IsSystem,
    int DraftCells = 0, int Notes = 0);

public interface IShiftTypeUsageService
{
    /// <summary>Counts for the shift type <paramref name="shiftTypeId"/>; all zero (not system) for an id that does not exist.</summary>
    Task<ShiftTypeUsage> GetUsageAsync(int shiftTypeId);
}
