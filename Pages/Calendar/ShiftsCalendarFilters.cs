using ShiftManager.Models;

namespace ShiftManager.Pages.Calendar;

/// <summary>
/// PT-04: the viewer-only filters of the Shifts calendar that are about assignments (the by-person view filters its PEOPLE and
/// needs none of this).
/// </summary>
internal static class ShiftsCalendarFilters
{
    /// <summary>
    /// "Just mine" for the by-shift view: the assignments that are the viewer's - the person on them (<c>UserId</c>) or the trainee
    /// shadowing that person (<c>TraineeUserId</c>), the same two roles the by-person view lists under the viewer. Applied after the
    /// Draft overlay, so a staged chip of the viewer's is kept and everybody else's, staged or live, is not.
    /// </summary>
    internal static IReadOnlyList<ShiftAssignment> MineOnly(IEnumerable<ShiftAssignment> assignments, int userId) =>
        assignments.Where(a => a.UserId == userId || a.TraineeUserId == userId).ToList();
}
