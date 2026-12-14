namespace ShiftManager.Services.Annotations;

/// <summary>
/// Reads and writes Free Text and Cell Notes with their history (05 §5, §8). Optimistic concurrency on
/// <c>Version</c>; every timestamp from the injected <see cref="TimeProvider"/>; text normalized by
/// <see cref="AnnotationTextNormalizer"/>.
/// <para><b>Authorization is the caller's job</b> (<see cref="ICalendarScopeResolver"/>,
/// <see cref="ICalendarAnnotationAuthorizer"/>, in the order its remarks prescribe): this service asserts data rules
/// only — anchor shape, date window, length, versions, existence. A row-id endpoint calls
/// <see cref="GetNoteFactsAsync"/> first and authorizes against the anchor derived from the row.</para>
/// </summary>
public interface ICalendarAnnotationService
{
    /// <summary>The viewed level's non-empty Free Text previews and live note counts over [<paramref name="from"/>,
    /// <paramref name="to"/>], with the other level(s) of a Shifts calendar (PDR-01): on a tab the calendar level, on
    /// All every tab level including inactive and deleted tabs. Two queries, one per table, keyed on
    /// <c>(CalendarKey, Date)</c>. The span limit (62 days) is the endpoint's.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="to"/> is before <paramref name="from"/>.</exception>
    Task<AnnotationRange> GetRangeAsync(CalendarRef cal, DateOnly from, DateOnly to);

    /// <summary>One cell: the viewed level's Free Text (also when cleared) and its notes in creation order — deleted
    /// ones included, flagged with their text withheld (R106) — and the other level(s) read-only, live notes only.</summary>
    Task<CellAnnotationDetail> GetCellAsync(CellAnchor a);

    /// <summary>Saves the Free Text of <paramref name="a"/>'s level: no row ∧ base 0 → v1; base = stored version → +1;
    /// otherwise <see cref="SaveResult.Conflict"/> with the server state. Identical text → NoChange; empty text →
    /// a Cleared revision, the row kept. <paramref name="viaDraftSessionId"/> is set only by a draft commit (FND-07):
    /// it is stored on the new revision.</summary>
    Task<SaveResult> SaveFreeTextAsync(CellAnchor a, string text, int baseVersion, int editorUserId,
        int? viaDraftSessionId = null);

    /// <summary>The Free Text history of <paramref name="a"/>'s level, newest first; empty when it never had one.</summary>
    Task<IReadOnlyList<FreeTextRevisionView>> GetFreeTextHistoryAsync(CellAnchor a);

    /// <summary>Writes <paramref name="version"/>'s text as a NEW revision (Restored, RestoredFromVersion).
    /// Requires <paramref name="baseVersion"/> = the stored version.</summary>
    Task<SaveResult> RestoreFreeTextAsync(CellAnchor a, int version, int baseVersion, int userId);

    /// <summary>Adds a Cell Note (v1). Creating never conflicts. <paramref name="viaDraftSessionId"/>: as for
    /// <see cref="SaveFreeTextAsync"/>.</summary>
    Task<NoteResult> CreateNoteAsync(CellAnchor a, string text, int authorId, int? viaDraftSessionId = null);

    /// <summary>Edits a live note's text; <paramref name="baseVersion"/> must be its stored version.
    /// <paramref name="viaDraftSessionId"/>: as for <see cref="SaveFreeTextAsync"/>.</summary>
    Task<NoteResult> EditNoteAsync(int noteId, string text, int baseVersion, int userId, int? viaDraftSessionId = null);

    /// <summary>Soft-deletes a live note (DeletedAt, DeletionKind Author or Moderator); the text is never altered
    /// (D11). An already-deleted note → NoChange. <paramref name="viaDraftSessionId"/>: as for
    /// <see cref="SaveFreeTextAsync"/>.</summary>
    Task<NoteResult> DeleteNoteAsync(int noteId, int userId, bool asModerator, int? viaDraftSessionId = null);

    /// <summary>Restores <paramref name="version"/>'s text as a new revision and, for a deleted note, undeletes it.
    /// For a deleted note, a caller other than its author may restore only the current version (R110): that undeletes
    /// the note with exactly the deleted text; any other version → <see cref="AnnotationErrorKeys.VersionNotFound"/>,
    /// nothing written. <paramref name="baseVersion"/> is the note version the caller's history panel was showing (as
    /// <see cref="EditNoteAsync"/>'s base): when the stored version differs the restore is refused with
    /// <see cref="NoteResult.Conflict"/> and nothing is written; null skips the check (a caller without a panel).</summary>
    Task<NoteResult> RestoreNoteAsync(int noteId, int version, int userId, int? baseVersion = null);

    /// <summary>A note's revisions, newest first; null when the note does not exist. For a deleted note every
    /// revision's text is null unless <paramref name="includeDeletedText"/>.</summary>
    Task<IReadOnlyList<NoteRevisionView>?> GetNoteHistoryAsync(int noteId, bool includeDeletedText);

    /// <summary>The facts the note rules need, with the anchor derived from the stored row (row-id invariant); null
    /// when the note does not exist.</summary>
    Task<NoteFacts?> GetNoteFactsAsync(int noteId);
}
