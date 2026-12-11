using System.ComponentModel.DataAnnotations;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Models.Annotations;

/// <summary>
/// An annotation edit staged inside a Draft Mode session (PDR-05). The rows are private to the draft until it is
/// committed; they are deleted inside the commit transaction, and Discard (which removes the session) cascades to them.
///
/// <para><b>Foreign keys (05 §4), chosen so that no delete of a user, shift type or tab can fail on a staged row:</b>
/// the session Cascade; <see cref="CellNoteId"/> SetNull — a staged edit or delete whose note vanished is not lost, it is
/// a clash with only "keep live" as an answer; <see cref="SubjectUserId"/> Cascade — a hard-deleted user's staged rows go
/// with them, even when one of them points at their own person-day note (both paths end in "deleted");
/// <see cref="ShiftTypeId"/> and <see cref="TabId"/> SetNull.</para>
///
/// <para><b>Anchor columns.</b> The identity (<see cref="ScopeKey"/>, <see cref="CalendarKey"/>, <see cref="AnchorKind"/>,
/// <see cref="Date"/>, <see cref="TargetId"/>) and the columns that carry a foreign key above. The live tables' typed
/// molecule / job type / area / desk columns and tab-name snapshots are not repeated: a staged row lives inside one
/// session of one calendar and is rebuilt from the ScopeKey when applied, so such a copy would only be able to drift.</para>
///
/// <para>Uniqueness (partial indexes, one per kind of staged change): one <see cref="DraftAnnotationOp.FreeTextSet"/> per
/// anchor and draft; one <see cref="DraftAnnotationOp.NoteEdit"/> or <see cref="DraftAnnotationOp.NoteDelete"/> per live
/// note and draft. Added notes are not limited.</para>
/// </summary>
public class DraftAnnotationChange
{
    public int Id { get; set; }

    public int DraftSessionId { get; set; }

    public DraftAnnotationOp Op { get; set; }

    // ----- anchor -----

    [MaxLength(48)]
    public string ScopeKey { get; set; } = string.Empty;

    [MaxLength(40)]
    public string CalendarKey { get; set; } = string.Empty;

    public int? TabId { get; set; }
    public AnnotationCalendarKind CalendarKind { get; set; }
    public AnnotationAnchorKind AnchorKind { get; set; }
    public DateOnly Date { get; set; }
    public int TargetId { get; set; }
    public int? SubjectUserId { get; set; }
    public int? ShiftTypeId { get; set; }

    // ----- change -----

    /// <summary>The live note a NoteEdit / NoteDelete targets. NULL for the other ops, and for a staged change whose note
    /// has vanished.</summary>
    public int? CellNoteId { get; set; }

    /// <summary>The identity of a NoteAdd inside the draft.</summary>
    public Guid? StagedNoteKey { get; set; }

    /// <summary>Normalized and validated at staging time. Null for NoteDelete.</summary>
    [MaxLength(2000)]
    public string? Text { get; set; }

    /// <summary>The live Version when the change was first staged (0 = no live row). A later live Version is a clash.</summary>
    public int BaseVersion { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DraftSession DraftSession { get; set; } = null!;
    public CalendarCellNote? CellNote { get; set; }
    public AppUser? SubjectUser { get; set; }
    public ShiftType? ShiftType { get; set; }
    public ShiftTab? Tab { get; set; }
}
