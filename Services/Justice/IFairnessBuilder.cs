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

    /// <summary>The unfilled holes of the query's scope worth showing in the drawer, biggest first.</summary>
    Task<IReadOnlyList<FocusItem>> FocusAsync(FairnessQuery query, int? hostMoleculeId, CancellationToken ct);
}
