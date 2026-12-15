using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// PT-37: the one answer to "may this user rename, re-time or change the rules of this shift type?". The Blueprints page asks it
/// for every row and every write; the legacy Calendar Table page asks it before its rename / re-time, so the two pages agree
/// (before, the Table page needed only an assign grant, a weaker right than Blueprints' EditShiftTypes).
/// </summary>
public interface IShiftTypeEditPolicy
{
    /// <summary>
    /// <c>Allowed</c> when the user holds an EditShiftTypes grant that covers the shift type's scope (area / molecule / desk) and,
    /// for a job-type-specific shift type, either every job type or this one. <c>Reason</c> is the localized refusal text (null when
    /// allowed): the generic "insufficient permissions" or, for a job-type mismatch, "This isn't a {job type} shift".
    /// </summary>
    Task<(bool Allowed, string? Reason)> CanEditAsync(int userId, ShiftType shiftType);
}
