namespace ShiftManager.Models.Annotations;

// Calendar annotations (FND-02, 05 §4). Every enum here is stored as its integer, so a number is part of the schema:
// never renumber, only append. CalendarAnnotationSchemaTests pins them. The calendar and anchor kinds
// (AnnotationCalendarKind, AnnotationAnchorKind) are FND-01's and live in ShiftManager.Services.Annotations.

/// <summary>What one revision of a Free Text or a Cell Note records. A Free Text revision is Created, Edited, Cleared
/// or Restored; a Cell Note revision is Created, Edited, Deleted, ModeratorDeleted or Restored.</summary>
public enum AnnotationChangeKind
{
    Created = 1,
    Edited = 2,
    /// <summary>Free Text saved as empty: the row and its history are kept.</summary>
    Cleared = 3,
    /// <summary>A Cell Note soft-deleted by its author.</summary>
    Deleted = 4,
    /// <summary>A Cell Note soft-deleted by a moderator. The text is never altered.</summary>
    ModeratorDeleted = 5,
    Restored = 6
}

/// <summary>Who soft-deleted a Cell Note (<see cref="CalendarCellNote.DeletionKind"/>).</summary>
public enum NoteDeletionKind
{
    Author = 1,
    Moderator = 2
}

/// <summary>The interaction mode a user last chose on a calendar. Wire names: "regular" | "quickEntry" | "freeText".</summary>
public enum CalendarInteractionMode
{
    Regular = 0,
    QuickEntry = 1,
    FreeText = 2
}

/// <summary>What a staged annotation change does when its Draft Mode session is committed (PDR-05). The numbers are
/// written into the partial-index filters of <c>DraftAnnotationChanges</c>.</summary>
public enum DraftAnnotationOp
{
    /// <summary>Set the Free Text of an anchor (one per anchor and draft).</summary>
    FreeTextSet = 1,

    /// <summary>Add a new Cell Note (identified inside the draft by its <c>StagedNoteKey</c>).</summary>
    NoteAdd = 2,

    /// <summary>Edit a live Cell Note (one staged edit or delete per live note and draft).</summary>
    NoteEdit = 3,

    /// <summary>Delete a live Cell Note.</summary>
    NoteDelete = 4
}
