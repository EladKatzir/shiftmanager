namespace ShiftManager.Services;

/// <summary>
/// PT-07 (R164, PD-4): which shift types the CURRENT desk hides from its own Shifts calendars ("Hide from my calendar").
/// The desk is the request's tenant (<see cref="ITenantResolver.GetCurrentTenantId"/>, switcher-aware): another desk of the same
/// molecule is never affected. Hiding is cosmetic: it removes a row from the desk's Shifts grid and suggestion lists and nothing
/// else - the annotation validators, the tab map, the assignment rules and the other pages keep reading every shift type.
/// </summary>
public interface IDeskShiftVisibilityService
{
    /// <summary>The ids of the shift types the current desk hides (one query; empty when it hides none).</summary>
    Task<IReadOnlySet<int>> GetHiddenShiftTypeIdsAsync();

    /// <summary>
    /// Hides (<paramref name="hidden"/> true) or shows the shift type for the current desk. Idempotent: hiding a hidden type or
    /// showing a visible one changes nothing. Returns true when the stored state changed (so the caller audits only a real change).
    /// </summary>
    /// <param name="shiftTypeId">An existing shift type (the caller checks the edit right).</param>
    /// <param name="hidden">The wanted state.</param>
    /// <param name="hiddenByUserId">Who asked (stamped on a new hide row).</param>
    Task<bool> SetHiddenAsync(int shiftTypeId, bool hidden, int hiddenByUserId);
}
