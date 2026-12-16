namespace ShiftManager.Services;

/// <summary>
/// One tab's builder (plan 4.2): turns a <see cref="FairnessQuery"/> into a <see cref="FairnessView"/> and finds the
/// where-to-focus items of its scope. There is one builder per tab (Shifts, Chores, On-call); the
/// <see cref="IJusticeService"/> façade picks the builder from <see cref="FairnessQuery.Tab"/>. Internal: the pages talk to
/// the façade only. A builder owns the <c>AppDbContext</c> it was given, which is not thread-safe, so a caller never runs two
/// of its calls at the same time.
/// </summary>
internal interface IFairnessBuilder
{
    /// <summary>Builds one view for the query's own period. The façade handles a comparison by building twice and merging.</summary>
    Task<FairnessView> BuildAsync(FairnessQuery query, FairnessAccess access, CancellationToken ct);

    /// <summary>
    /// The items worth showing in the drawer's "where to focus" list (at most five), in the tab's own order (plan 4.8): Shifts
    /// by date, then the larger deficit first; Chores by difference from the group average, the most below first; On-call by
    /// date, then duty-type value. <paramref name="hostMoleculeId"/> is the molecule the drawer helper ranks candidates in
    /// (see <see cref="IJusticeService.GetWhereToFocusAsync"/>).
    /// </summary>
    Task<IReadOnlyList<FocusItem>> FocusAsync(FairnessQuery query, int? hostMoleculeId, CancellationToken ct);
}
