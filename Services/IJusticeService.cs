
namespace ShiftManager.Services;

/// <summary>
/// Decision-support analytics for the Justice page and the calendar drawers (plan 10): one query in, one view out for each of the
/// three tabs, plus the helper that ranks who could fill an unfilled hole. Read-only; nothing here writes.
/// </summary>
public interface IJusticeService
{
    /// <summary>
    /// The helper of the calendar drawer: the people who could fill one unfilled hole, with their figures in the group their own work
    /// counts in (plan 4.9). Each candidate is validated by the service that owns the write: shifts by
    /// <see cref="IShiftAssignmentService.ValidateShiftAssignmentAsync"/>, chores and on-call duty by their own validators, so the
    /// warnings are the ones "Make it real" will show. Candidates are ranked people-the-average-is-about first, then the fewest
    /// against that average; the hard-blocked ones come back in a separate list.
    /// </summary>
    Task<EligibleCandidatesViewModel> GetEligibleCandidatesAsync(HoleSelector hole, CancellationToken ct = default);

    /// <summary>
    /// In-memory what-if: the candidate's total, the group's average and the tag before and after the hole were theirs. Does NOT
    /// write to the database. The drawer's "Make it real" CTA performs the actual write through the existing calendar POST handler.
    /// </summary>
    Task<ImpactPreviewViewModel> PreviewImpactAsync(SimulatedAssignment sim, CancellationToken ct = default);

    /// <summary>
    /// Whether <paramref name="userId"/> is one of the people the helper would list for <paramref name="hole"/> (the same reach as
    /// <see cref="GetEligibleCandidatesAsync"/>, hard-blocked people included). The host pages ask it before a preview, because the preview
    /// takes the candidate's id from the query string and must not become a way to read the figures of anyone else.
    /// </summary>
    Task<bool> IsWithinReachAsync(HoleSelector hole, int userId, CancellationToken ct = default);

    // ===============================================================================
    // Justice redesign (B1): one query in, one view out, for all three tabs.
    // ===============================================================================

    /// <summary>
    /// Builds one tab of the redesigned Justice page (Shifts, Chores or On-call, by <see cref="FairnessQuery.Tab"/>). With
    /// <see cref="FairnessQuery.Compare"/> set the same builder runs a second time for the comparison period, one build
    /// after the other (they share one DbContext), under the same <paramref name="access"/>, and the two views are merged:
    /// every row and table then carries its "then" figures. The caller has already gated the scope; <paramref name="access"/>
    /// decides which rows are links (its drillable sets) and, on On-call, whether every pool member may be named
    /// (<see cref="FairnessAccess.AllPeopleVisible"/>).
    /// </summary>
    Task<FairnessView> GetFairnessViewAsync(FairnessQuery query, FairnessAccess access, CancellationToken ct = default);

    /// <summary>
    /// The "where to focus" items for the scope of <paramref name="query"/> (at most five), in the tab's own order (plan 4.8):
    /// Shifts by date, then the larger deficit first; Chores by difference from the group average, the most below first;
    /// On-call by date, then duty-type value. <paramref name="hostMoleculeId"/> is the molecule the drawer helper ranks
    /// candidates in: the calendar's molecule on Shifts and Chores, the caller's active-desk molecule on On-call (null when
    /// there is none, and then the On-call list is empty).
    /// </summary>
    Task<IReadOnlyList<FocusItem>> GetWhereToFocusAsync(FairnessQuery query, int? hostMoleculeId, CancellationToken ct = default);
}
