using ShiftManager.Models.Annotations;

namespace ShiftManager.Services.Annotations;

// FND-03: the read models and results of ICalendarAnnotationService (05 §5, §6, §8). Plain records: the endpoints
// (FND-05) map them to the wire format, so nothing here is serialized as is.

/// <summary>The error keys a refused annotation write reports. Each one is also a key of SharedResources.resx and
/// SharedResources.he-IL.resx, so an endpoint can localize it directly.</summary>
public static class AnnotationErrorKeys
{
    /// <summary>Longer than the limit after normalization: Free Text 1000, Cell Note 2000 characters (PDR-08).</summary>
    public const string TooLong = "ANNOTATION_TOO_LONG";

    /// <summary>The anchor kind does not belong to the calendar kind, or its target id is impossible for the kind.</summary>
    public const string InvalidAnchor = "ANNOTATION_INVALID_ANCHOR";

    /// <summary>Outside 2000-01-01 … today + 2 years.</summary>
    public const string DateOutOfRange = "ANNOTATION_DATE_OUT_OF_RANGE";

    /// <summary>No such Cell Note, or one that is deleted where a live note is required.</summary>
    public const string NoteNotFound = "ANNOTATION_NOTE_NOT_FOUND";

    /// <summary>A restore names a version the history does not have.</summary>
    public const string VersionNotFound = "ANNOTATION_VERSION_NOT_FOUND";

    /// <summary>A Cell Note created or edited to empty (or whitespace-only) text after normalization (ruling R104).
    /// Clearing Free Text is not this error: it is a Cleared revision.</summary>
    public const string Empty = "ANNOTATION_EMPTY";
}

/// <summary>The annotations of one calendar level over a date range, keyed by cell. A cell is present only when it has
/// something to show: its own non-empty Free Text, live notes, or content on an inherited level.
/// <para><paramref name="ClearedFreeTextVersions"/> (UI-02 fix round 1, I-4): the stored version of the VIEWED level's
/// cleared Free Text rows (text ""), by cell — also for a cell that is not in <paramref name="Cells"/> because it has
/// nothing to show. A cleared row is kept on purpose (an editor needs its version as a base, and a live clear must read as
/// newer than the text it cleared), so a reader that reports a version (GET CellFragment, the grid's
/// <c>data-annot-v</c>) takes it from here when the cell has no text. Never read for the wire of GET Range (W2).</para></summary>
public sealed record AnnotationRange(
    IReadOnlyDictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), CellAnnotationSummary> Cells,
    IReadOnlyDictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), int>? ClearedFreeTextVersions = null)
{
    /// <summary>A range with nothing in it: what a cell nobody ever wrote to reads as (SEC-1: also what a person a Team projection
    /// does not list reads as).</summary>
    public static AnnotationRange Empty { get; } =
        new(new Dictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), CellAnnotationSummary>());

    /// <summary>The stored version of the viewed level's cleared Free Text of that cell; 0 when there is none.</summary>
    public int ClearedVersion(AnnotationAnchorKind kind, DateOnly date, int target) =>
        ClearedFreeTextVersions is not null && ClearedFreeTextVersions.TryGetValue((kind, date, target), out var version) ? version : 0;
}

/// <summary>One cell on the viewed level. <paramref name="FreeTextPreview"/> is null when the level has no (or cleared)
/// Free Text; <paramref name="FreeTextVersion"/> is the stored version of the level's Free Text row — also when it was
/// cleared (the preview is then null), 0 when the level never had one. <paramref name="NoteCount"/> counts live notes
/// only. <paramref name="Inherited"/> holds the other level(s), read-only (PDR-01).</summary>
public sealed record CellAnnotationSummary(
    string? FreeTextPreview,
    bool FreeTextHasMore,
    int FreeTextVersion,
    int NoteCount,
    IReadOnlyList<InheritedLevelSummary> Inherited);

/// <summary>The other level of a Shifts cell: "calendar" (what All shows, seen from a tab) or "tab" (each tab level,
/// seen from All, including inactive and deleted tabs — <paramref name="Removed"/>). Tab names are the live names while
/// the tab exists, otherwise the snapshot taken when the row was written.</summary>
public sealed record InheritedLevelSummary(
    string Level /* "calendar" | "tab" */,
    int? TabId,
    string? TabNameEn,
    string? TabNameHe,
    bool Removed,
    string? Preview,
    bool HasMore,
    int NoteCount,
    string? TabColor = null);

/// <summary>The stored Free Text of one level of a cell. <paramref name="Text"/> "" = cleared (the row and its version
/// are kept, so an editor still has a base version).</summary>
public sealed record ServerFreeText(
    string Text,
    int Version,
    int? UpdatedByUserId,
    string? UpdatedByName,
    DateTime UpdatedAt);

/// <summary>A Cell Note as read. A deleted note appears in results about that note itself (the result of a delete,
/// restore or conflict) and in the cell read of its own level, flagged <paramref name="Deleted"/> (R106); inherited
/// levels list live notes only. A deleted note's <paramref name="Text"/> is always "" here: who may see it is decided
/// per request (PDR-15) and read through the note history.</summary>
public sealed record CellNoteView(
    int Id,
    int? AuthorUserId,
    string? AuthorName,
    string Text,
    int Version,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    bool Deleted,
    NoteDeletionKind? DeletionKind,
    int? DeletedByUserId);

/// <summary>Another level of the cell, read-only: its Free Text (null when none or cleared) and its live notes.</summary>
public sealed record InheritedLevelDetail(
    string Level /* "calendar" | "tab" */,
    int? TabId,
    string? TabNameEn,
    string? TabNameHe,
    bool Removed,
    ServerFreeText? FreeText,
    IReadOnlyList<CellNoteView> Notes);

/// <summary>One cell in full: the viewed level's Free Text (also when cleared, for its version) and notes — live and
/// deleted (flagged, text withheld; R106) in creation order — plus the other level(s) read-only with live notes only.
/// Note counts elsewhere (range, badges) are live-only.</summary>
public sealed record CellAnnotationDetail(
    CellAnchor Anchor,
    ServerFreeText? FreeText,
    IReadOnlyList<CellNoteView> Notes,
    IReadOnlyList<InheritedLevelDetail> Inherited)
{
    /// <summary>The cell as a cell nobody ever wrote to reads (SEC-1: also what a person a Team projection does not list reads as).</summary>
    public static CellAnnotationDetail Empty(CellAnchor anchor) =>
        new(anchor, null, Array.Empty<CellNoteView>(), Array.Empty<InheritedLevelDetail>());
}

/// <summary>One Free Text revision. Every reader of the cell may see them all (PDR-15).</summary>
public sealed record FreeTextRevisionView(
    int Version,
    string Text,
    AnnotationChangeKind ChangeKind,
    int? EditorUserId,
    string? EditorName,
    DateTime EditedAt,
    int? RestoredFromVersion,
    int? ViaDraftSessionId);

/// <summary>One Cell Note revision. <paramref name="Text"/> is null for every revision of a deleted note unless the
/// caller asked for deleted text (author or moderator — PDR-15, decided by the endpoint through the authorizer).</summary>
public sealed record NoteRevisionView(
    int Version,
    string? Text,
    AnnotationChangeKind ChangeKind,
    int? EditorUserId,
    string? EditorName,
    DateTime EditedAt,
    int? ViaDraftSessionId);

/// <summary>The outcome of a Free Text save or restore (05 §8).</summary>
public abstract record SaveResult
{
    private SaveResult() { }

    /// <summary>Stored as <paramref name="Version"/>.</summary>
    public sealed record Saved(int Version) : SaveResult
    {
        /// <summary>When the change was stored (UTC, from the injected TimeProvider).</summary>
        public DateTime SavedAt { get; init; }
    }

    /// <summary>The text equals the stored text: nothing written, no revision.</summary>
    public sealed record NoChange : SaveResult;

    /// <summary>The base version is not the stored one (or another writer won a race): nothing written.
    /// <paramref name="Server"/> is the current state — Version 0 and "" when no row exists.</summary>
    public sealed record Conflict(ServerFreeText Server) : SaveResult;

    /// <summary>Refused by a data rule; <paramref name="ErrorKey"/> is one of <see cref="AnnotationErrorKeys"/>.</summary>
    public sealed record Invalid(string ErrorKey) : SaveResult;
}

/// <summary>The outcome of a Cell Note create, edit, delete or restore (05 §8).</summary>
public abstract record NoteResult
{
    private NoteResult() { }

    /// <summary>Stored; <paramref name="Note"/> is the note as it now is.</summary>
    public sealed record Saved(CellNoteView Note) : NoteResult;

    /// <summary>Nothing to change (same text, or already in the requested state): nothing written, no revision.</summary>
    public sealed record NoChange(CellNoteView Note) : NoteResult;

    /// <summary>The note changed since the base version (or concurrently): nothing written. A deleted note's text is
    /// withheld (""), as everywhere in <see cref="CellNoteView"/>.</summary>
    public sealed record Conflict(CellNoteView Server) : NoteResult;

    /// <summary>Refused by a data rule; <paramref name="ErrorKey"/> is one of <see cref="AnnotationErrorKeys"/>.</summary>
    public sealed record Invalid(string ErrorKey) : NoteResult;
}
