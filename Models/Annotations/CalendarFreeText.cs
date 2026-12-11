using System.ComponentModel.DataAnnotations;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Models.Annotations;

/// <summary>
/// The Free Text of one calendar cell: one row per anchor (05 §3, §4), unique on
/// (<see cref="ScopeKey"/>, <see cref="AnchorKind"/>, <see cref="Date"/>, <see cref="TargetId"/>). Cleared text is an empty
/// <see cref="Text"/> — the row and its history are kept.
///
/// <para><b>NOT <see cref="IBelongsToCompany"/> and no query filter, by design.</b> An annotation belongs to a
/// CALENDAR, and everyone who can open that calendar sees it, from whichever desk; a desk filter would hide a note
/// from a colleague looking at the very same calendar (the invisibility bug <see cref="CalendarDayNote"/> went through
/// twice). Isolation is the Project bound of the scope resolver, applied before any read.</para>
///
/// <para><b>Identity lives in the non-null <see cref="ScopeKey"/> and <see cref="TargetId"/>.</b> The typed scope
/// columns (<see cref="MoleculeId"/>, <see cref="JobTypeId"/>, <see cref="AreaId"/>, <see cref="DeskCompanyId"/>,
/// <see cref="ShiftTypeId"/>, <see cref="TabId"/>) are integrity and clean-up aids only. Their foreign keys are SetNull:
/// deleting a molecule, job type, area, desk, shift type or tab keeps the text and adds no new reason for that delete to
/// fail, and nulling a column relocates nothing, because reads key on the ScopeKey — unlike
/// <see cref="CalendarDayNote.JobTypeId"/>, where NULL means "Tech calendar". The subject's rows are person data and
/// go with the person (<see cref="SubjectUserId"/> cascades, PDR-12); a person who only moves desk keeps them.</para>
///
/// <para>Written only through the annotation service, which owns normalization, the length limit
/// (<see cref="Text"/> ≤ 1000 after normalization, PDR-08), revisions and the audit.</para>
/// </summary>
public class CalendarFreeText
{
    public int Id { get; set; }

    // ----- anchor (the same columns on CalendarCellNote) -----

    /// <summary>The calendar level the text is on; includes ":tab{id}" on a tab level.</summary>
    [MaxLength(48)]
    public string ScopeKey { get; set; } = string.Empty;

    /// <summary>The <see cref="ScopeKey"/> without the tab part, so one indexed range read returns the calendar level
    /// and every tab level.</summary>
    [MaxLength(40)]
    public string CalendarKey { get; set; } = string.Empty;

    /// <summary>The tab of a tab-level row. SetNull when the tab is deleted; the ScopeKey keeps the identity.</summary>
    public int? TabId { get; set; }

    /// <summary>The tab's English name when written — labels the row "(removed tab)" after the tab is gone.</summary>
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

    /// <summary>DateHeader → 0, PersonDay → the subject's user id, ShiftSlot → the shift type id, DutySlot → the duty
    /// TypeValue.</summary>
    public int TargetId { get; set; }

    /// <summary>The person of a PersonDay anchor. Cascade.</summary>
    public int? SubjectUserId { get; set; }

    /// <summary>The shift type of a ShiftSlot anchor. SetNull.</summary>
    public int? ShiftTypeId { get; set; }

    // ----- value -----

    /// <summary>"" = cleared (row and history kept).</summary>
    [MaxLength(1000)]
    public string Text { get; set; } = string.Empty;

    /// <summary>1 on create, +1 per saved change. The optimistic-concurrency token of the save.</summary>
    [ConcurrencyCheck]
    public int Version { get; set; }

    public DateTime CreatedAt { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime UpdatedAt { get; set; }
    public int? UpdatedByUserId { get; set; }

    // Navigation. Each name matches its FK property minus "Id" on purpose: this project has shipped a shadow-FK bug where
    // a navigation named differently from its FK produced a silent second column.
    public ShiftTab? Tab { get; set; }
    public Molecule? Molecule { get; set; }
    public JobType? JobType { get; set; }
    public Area? Area { get; set; }
    public Company? DeskCompany { get; set; }
    public AppUser? SubjectUser { get; set; }
    public ShiftType? ShiftType { get; set; }
    public AppUser? CreatedByUser { get; set; }
    public AppUser? UpdatedByUser { get; set; }
    public List<CalendarFreeTextRevision> Revisions { get; set; } = new();
}
