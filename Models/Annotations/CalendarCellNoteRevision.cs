using System.ComponentModel.DataAnnotations;

namespace ShiftManager.Models.Annotations;

/// <summary>
/// One entry of a Cell Note's history, indexed on (<see cref="CellNoteId"/>, <see cref="Version"/>). Deleted with its note;
/// outlives its editor (SetNull) and the draft session that published it (<see cref="ViaDraftSessionId"/>, SetNull,
/// provenance only). The text of a deleted note stays in every one of its revisions; who may see it is the service's
/// rule (PDR-15).
/// </summary>
public class CalendarCellNoteRevision
{
    public int Id { get; set; }

    public int CellNoteId { get; set; }

    public int Version { get; set; }

    [MaxLength(2000)]
    public string Text { get; set; } = string.Empty;

    /// <summary>Created, Edited, Deleted, ModeratorDeleted or Restored.</summary>
    public AnnotationChangeKind ChangeKind { get; set; }

    public int? EditorUserId { get; set; }

    public DateTime EditedAt { get; set; }

    /// <summary>Set when a draft commit applied the revision (PDR-05).</summary>
    public int? ViaDraftSessionId { get; set; }

    public CalendarCellNote CellNote { get; set; } = null!;
    public AppUser? EditorUser { get; set; }
    public DraftSession? ViaDraftSession { get; set; }
}
