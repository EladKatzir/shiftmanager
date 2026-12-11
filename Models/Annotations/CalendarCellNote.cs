using System.ComponentModel.DataAnnotations;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Models.Annotations;

/// <summary>
/// One Cell Note: one person's contribution to a calendar cell. Several notes may share an anchor (the index on the anchor
/// is deliberately not unique), and a note is soft-deleted (<see cref="DeletedAt"/>, <see cref="DeletionKind"/>), never
/// rewritten by someone else.
///
/// <para>Anchor columns, the "no company filter" rule and the SetNull / Cascade reasoning are the same as on
/// <see cref="CalendarFreeText"/>; read its remarks. What differs is authorship: <see cref="AuthorUserId"/> and
/// <see cref="DeletedByUserId"/> are SetNull, and authorship is also a permission (edit, delete, restore), so a deleted
/// author becomes NULL and is never reassigned to whoever ran the delete (the rationale of
/// <see cref="CalendarDayNote.CreatedByUserId"/>).</para>
/// </summary>
public class CalendarCellNote
{
    public int Id { get; set; }

    // ----- anchor (same columns as CalendarFreeText) -----

    [MaxLength(48)]
    public string ScopeKey { get; set; } = string.Empty;

    [MaxLength(40)]
    public string CalendarKey { get; set; } = string.Empty;

    public int? TabId { get; set; }

    [MaxLength(100)]
    public string? TabNameEn { get; set; }

    [MaxLength(100)]
    public string? TabNameHe { get; set; }

    public AnnotationCalendarKind CalendarKind { get; set; }
    public int? MoleculeId { get; set; }
    public int? JobTypeId { get; set; }
    public int? AreaId { get; set; }
    public int? DeskCompanyId { get; set; }
    public AnnotationAnchorKind AnchorKind { get; set; }
    public DateOnly Date { get; set; }
    public int TargetId { get; set; }
    public int? SubjectUserId { get; set; }
    public int? ShiftTypeId { get; set; }

    // ----- value -----

    /// <summary>NULL once the author is deleted: nobody owns an orphaned note.</summary>
    public int? AuthorUserId { get; set; }

    [MaxLength(2000)]
    public string Text { get; set; } = string.Empty;

    /// <summary>1 on create, +1 per saved change. The optimistic-concurrency token of an edit or delete.</summary>
    [ConcurrencyCheck]
    public int Version { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }
    public int? DeletedByUserId { get; set; }

    /// <summary>Author or Moderator; null while the note is live.</summary>
    public NoteDeletionKind? DeletionKind { get; set; }

    public ShiftTab? Tab { get; set; }
    public Molecule? Molecule { get; set; }
    public JobType? JobType { get; set; }
    public Area? Area { get; set; }
    public Company? DeskCompany { get; set; }
    public AppUser? SubjectUser { get; set; }
    public ShiftType? ShiftType { get; set; }
    public AppUser? AuthorUser { get; set; }
    public AppUser? DeletedByUser { get; set; }
    public List<CalendarCellNoteRevision> Revisions { get; set; } = new();
}
