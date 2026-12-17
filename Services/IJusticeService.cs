using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// Decision-support analytics for the Justice page. Read-only in Phase 1; settings upserts
/// land in Phase 2 along with the simulator endpoints.
/// </summary>
public interface IJusticeService
{
    /// <summary>
    /// Build the full Justice view: rows at the requested level, spread index, most-over/most-under.
    /// Equivalent to calling the comparison-tier overload with <c>drillableChildIds: null</c>
    /// (every row drillable — backward compatible).
    /// </summary>
    Task<JusticeViewModel> GetJusticeViewAsync(JusticeQuery query, CancellationToken ct = default);

    /// <summary>
    /// A5 comparison-tier overload. Builds the same view as <see cref="GetJusticeViewAsync(JusticeQuery, CancellationToken)"/>
    /// but marks each row's <see cref="JusticeRow.IsDrillable"/> based on <paramref name="drillableChildIds"/>:
    /// a row is drillable iff <paramref name="drillableChildIds"/> is null OR contains the row's Id.
    /// ALL rows are still returned (the comparison tier is intact — capped users can READ siblings
    /// to rank them, but may only DRILL into their own subtree). Passing null reproduces the legacy
    /// behavior exactly (every row drillable).
    /// </summary>
    Task<JusticeViewModel> GetJusticeViewAsync(JusticeQuery query, IReadOnlyCollection<int>? drillableChildIds, CancellationToken ct = default);

    /// <summary>
    /// A6 sparkline overload. Same as the A5 overload but also populates <see cref="JusticeRow.Sparkline"/>
    /// on each row when <paramref name="includeSparklines"/> is <c>true</c>.
    /// When false the sparkline is omitted (null), incurring no extra DB cost — use this in
    /// the fast-path callers (calendar drawer, eligibility ranking, what-if preview).
    /// </summary>
    Task<JusticeViewModel> GetJusticeViewAsync(JusticeQuery query, IReadOnlyCollection<int>? drillableChildIds, bool includeSparklines, CancellationToken ct = default);

    /// <summary>
    /// A7: A/B period comparison. Runs BOTH views sequentially (never concurrently — the
    /// underlying <see cref="AppDbContext"/> is not thread-safe), then computes per-row deltas.
    ///
    /// The returned <see cref="JusticeComparisonViewModel.Primary"/> carries sparklines
    /// (<c>includeSparklines: true</c>) and has every row's
    /// <see cref="JusticeRow.DeltaVsCompare"/> populated.
    /// The <see cref="JusticeComparisonViewModel.Compare"/> view is returned as-is
    /// (no sparklines, DeltaVsCompare == null on every row).
    ///
    /// <paramref name="drillableChildIds"/> is forwarded to BOTH calls so drill-capping
    /// is consistent across the comparison.
    /// </summary>
    Task<JusticeComparisonViewModel> GetComparisonViewAsync(
        JusticeQuery periodA,
        JusticeQuery periodB,
        IReadOnlyCollection<int>? drillableChildIds,
        CancellationToken ct = default);

    /// <summary>
    /// A6: Computes <paramref name="buckets"/> consecutive calendar-month work-item counts,
    /// ending at the month that contains <paramref name="baseQuery"/>.PeriodEnd.
    /// Honoring the same work-type filter and exclusions as <see cref="GetJusticeViewAsync"/>.
    ///
    /// Return value: rowId → List&lt;decimal&gt; of length <paramref name="buckets"/>, ordered
    /// oldest → newest. Rows that had zero work in the entire span are included with all-zeros
    /// only if they appear in the scope; rows outside the scope are absent.
    ///
    /// IMPORTANT: does NOT issue per-month DB round-trips. Pulls the full (rowKey, Date) set
    /// for the span in one query per work-type and buckets in memory.
    /// </summary>
    Task<Dictionary<int, List<decimal>>> GetSparklineSeriesAsync(JusticeQuery baseQuery, int buckets, CancellationToken ct = default);

    /// <summary>
    /// Returns all configured targets (defaults + overrides) visible to the current tenant.
    /// Phase 1 callers use this only to display the read-only "current targets" summary;
    /// the editable settings modal lands in Phase 2.
    /// </summary>
    Task<List<JusticeTarget>> GetTargetsAsync(CancellationToken ct = default);

    // ===============================================================================
    // Phase 2 — in-context Justice for calendar pages.
    // ===============================================================================

    /// <summary>
    /// Builds the calendar-drawer payload: same Justice math as <see cref="GetJusticeViewAsync"/>
    /// plus a top-N "where to focus" list of upcoming unfilled holes in scope. Caller is
    /// responsible for scope-gating (ensuring the user has ViewJusticeTable for the requested scope).
    /// </summary>
    Task<InContextJusticeViewModel> GetInContextViewAsync(JusticeQuery query, CancellationToken ct = default);

    /// <summary>
    /// Phase 2b: eligibility ranking for one unfilled hole.
    /// Shifts use the existing <see cref="IShiftAssignmentService.ValidateShiftAssignmentAsync"/>.
    /// Chore + OnDuty use a degraded check (vacation overlap + scope membership only — Path C from the plan).
    /// Candidates are returned least-loaded-first based on the current Justice deviation %.
    /// </summary>
    Task<EligibleCandidatesViewModel> GetEligibleCandidatesAsync(HoleSelector hole, CancellationToken ct = default);

    /// <summary>
    /// Phase 2c: in-memory what-if. Recomputes the spread index assuming the candidate were
    /// assigned to the hole. Does NOT write to the database. The drawer's "Make it real" CTA
    /// performs the actual write by deep-linking into the existing calendar POST handler.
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
