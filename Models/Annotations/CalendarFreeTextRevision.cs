using System.ComponentModel.DataAnnotations;

namespace ShiftManager.Models.Annotations;

/// <summary>
/// One entry of a Free Text's history, unique on (<see cref="FreeTextId"/>, <see cref="Version"/>). Deleted with its Free
/// Text. A revision outlives its editor (SetNull — the history is not rewritten) and the draft session that published it
/// (<see cref="ViaDraftSessionId"/> is provenance only, SetNull; the existing Discard semantics are not changed).
/// </summary>
public class CalendarFreeTextRevision
{
    public int Id { get; set; }

    public int FreeTextId { get; set; }

    public int Version { get; set; }

    [MaxLength(1000)]
    public string Text { get; set; } = string.Empty;

    /// <summary>Created, Edited, Cleared or Restored.</summary>
    public AnnotationChangeKind ChangeKind { get; set; }

    /// <summary>For a Restored revision: the version whose text was restored.</summary>
    public int? RestoredFromVersion { get; set; }

    /// <summary>Set when a draft commit applied the revision (PDR-05).</summary>
    public int? ViaDraftSessionId { get; set; }

    public int? EditorUserId { get; set; }

    public DateTime EditedAt { get; set; }

    public CalendarFreeText FreeText { get; set; } = null!;
    public AppUser? EditorUser { get; set; }
    public DraftSession? ViaDraftSession { get; set; }
}
