namespace ShiftManager.Services;

// ===================================================================================
// What the calendar drawer's helper and the "where to focus" lists use. The view models of the tabs themselves are the
// Fairness* records (Services/Justice/FairnessModels.cs); the pre-redesign views were retired in B6 of the Justice redesign.
// ===================================================================================

/// <summary>
/// One unfilled cell on the calendar that the assigner could fix.
/// Renders in the "Where to focus" list and feeds the eligibility-ranking flow.
/// </summary>
public sealed record UnfilledHole(
    string Kind,                        // "shift" | "chore" | "onduty"
    int? ShiftInstanceId,               // populated for Kind="shift"
    DateOnly Date,
    string Label,                       // e.g., "Sat 18 — Night Shift"
    int Deficit,                        // StaffingRequired - FilledCount (or 1 for unassigned chore/onduty)
    int? CompanyId,                     // narrows the eligibility query
    int? JobTypeId,                     // narrows the eligibility query for shifts
    int? DutyTypeValue,                 // narrows for on-duty kinds
    int? UserId);                       // populated for Kind="chore"; lets the frontend build rowId="user-{UserId}"

// ===================================================================================
// Phase 2b: eligibility ranking + Phase 2c: what-if preview.
// ===================================================================================

/// <summary>
/// Identifies which hole the user wants to fill (plan 10, section 4.9). The host handler fills it, the service reads WHO may be
/// offered from the reach fields and WHICH average each candidate is measured against from the group fields.
/// </summary>
/// <param name="Kind">"shift" | "chore" | "onduty".</param>
/// <param name="ShiftInstanceId">Shift holes: the instance that is short.</param>
/// <param name="Date">The hole's day.</param>
/// <param name="CompanyId">The REACH desk: shift = the instance's desk; chore = the target's desk; null on-call.</param>
/// <param name="JobTypeId">The REACH filter (shift only): <c>ShiftType.JobTypeId</c>; a candidate with no job type always passes.</param>
/// <param name="GroupJobTypeId">The COMPARISON-GROUP job type (shift only): the shift type's own, else the calendar's validated one, else null.</param>
/// <param name="DutyTypeValue">On-call holes: the duty type.</param>
/// <param name="MoleculeId">The host molecule (chore / on-call validation and the shift group); the molecule the page is on.</param>
/// <param name="AreaId">The molecule's area (the on-call pool is area-wide).</param>
/// <param name="TargetUserId">Chore holes: the person whose row the hole is.</param>
/// <param name="Period">The period the numbers are measured over (the drawer's, capped at 92 days).</param>
public sealed record HoleSelector(
    string Kind,
    int? ShiftInstanceId,
    DateOnly Date,
    int? CompanyId,
    int? JobTypeId,
    int? GroupJobTypeId,
    int? DutyTypeValue,
    int? MoleculeId,
    int? AreaId,
    int? TargetUserId,
    FairnessPeriod Period);

/// <summary>
/// Ranked candidate list returned by GetEligibleCandidatesAsync.
/// Candidates are ordered in-group first, then fewest-vs-the-average first (plan 10, section 4.9).
/// HardBlocked candidates are returned in a separate list so the drawer can collapse them.
/// </summary>
public sealed record EligibleCandidatesViewModel(
    HoleSelector Hole,
    List<RankedCandidate> Candidates,           // visible, ranked best-fit first
    List<RankedCandidate> HardBlocked);         // collapsed at bottom; included for transparency

/// <summary>
/// One person the helper may offer, with their figures in the group they are measured against. <see cref="Total"/>,
/// <see cref="Average"/> and <see cref="Difference"/> are RAW base units (shifts, chore minutes, days); <see cref="InPool"/> = the
/// person counts in that group (a non-member is listed after the divider).
/// </summary>
public sealed record RankedCandidate(
    int UserId,
    string DisplayName,
    string? AvatarUrl,
    decimal Total,
    decimal Average,
    decimal Difference,
    FlagDirection Flag,
    FairnessUnit Unit,
    bool InPool,
    CandidateEligibility Eligibility);

/// <summary>
/// Per-candidate validation result, from the service that owns the write. For shifts it comes from
/// <see cref="IShiftAssignmentService.ValidateShiftAssignmentAsync"/>; for chores and on-call duty from their own validators
/// (<c>IChoreService.ValidateChoreAssignmentAsync</c>, <c>IOnDutyService.ValidateOnDutyAssignmentAsync</c>), which route through
/// BusyService like the real POST handlers, so the warnings are the ones "Make it real" will show.
/// </summary>
public sealed record CandidateEligibility(
    bool IsHardBlocked,
    string? HardBlockReason,            // localization key OR a raw token already in the resx
    List<string> WarningKeys);          // localization keys for soft warnings (vacation overlap, etc.)

/// <summary>
/// Predicted impact of a hypothetical assignment, computed in-memory without writing.
/// </summary>
public sealed record SimulatedAssignment(
    int UserId,
    HoleSelector Hole,
    int? ChoreTypeId);

/// <summary>
/// The candidate's figures in their own comparison group before and after the hypothetical assignment (plan 10, section 4.9).
/// Raw base units, like <see cref="RankedCandidate"/>; the host handler formats them.
/// </summary>
public sealed record ImpactPreviewViewModel(
    decimal TotalBefore,
    decimal TotalAfter,
    decimal AverageBefore,
    decimal AverageAfter,
    FlagDirection FlagBefore,
    FlagDirection FlagAfter,
    decimal DifferenceAfter,
    FairnessUnit Unit,
    bool InPool);
