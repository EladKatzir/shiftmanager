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
/// <para><b>Anchor columns: the whole anchor block of <see cref="CalendarFreeText"/>, as 05 §4 says ("same anchor
/// columns as CalendarFreeText"; ruling R103).</b> Besides the identity (<see cref="ScopeKey"/>, <see cref="CalendarKey"/>,
/// <see cref="AnchorKind"/>, <see cref="Date"/>, <see cref="TargetId"/>) and the three columns with a foreign key above
/// (<see cref="SubjectUserId"/>, <see cref="ShiftTypeId"/>, <see cref="TabId"/>), the row carries the typed scope ids
/// (<see cref="MoleculeId"/>, <see cref="JobTypeId"/>, <see cref="AreaId"/>, <see cref="DeskCompanyId"/>) and the tab-name
/// snapshots (<see cref="TabNameEn"/>, <see cref="TabNameHe"/>) as plain nullable columns <b>without a foreign key</b> (05 §4
/// lists none for this table). They are written from the calendar the change was staged on, exactly as on the live rows,
/// and the identity stays the ScopeKey: a staged row whose molecule, job type, area or desk has since been deleted keeps the
/// stale id (it is not nulled), and the commit must not trust these ids over the ScopeKey.</para>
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

    /// <summary>The tab's English name when staged (same snapshot as on the live rows). No foreign key.</summary>
    [MaxLength(100)]
    public string? TabNameEn { get; set; }

    [MaxLength(100)]
    public string? TabNameHe { get; set; }

    public AnnotationCalendarKind CalendarKind { get; set; }

    /// <summary>The typed scope ids below carry NO foreign key on this table (05 §4 lists none): plain columns.</summary>
    public int? MoleculeId { get; set; }
    public int? JobTypeId { get; set; }
    public int? AreaId { get; set; }
    public int? DeskCompanyId { get; set; }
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
