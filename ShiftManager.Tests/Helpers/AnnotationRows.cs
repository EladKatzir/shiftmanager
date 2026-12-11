using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// FND-02: builds annotation rows whose anchor columns are filled from a <see cref="CellAnchor"/> the way the service
/// will fill them (05 §4): the typed scope columns come from the <see cref="CalendarRef"/>, the subject from a
/// PersonDay anchor's target and the shift type from a ShiftSlot anchor's target. Version defaults to 1, as on create.
/// </summary>
internal static class AnnotationRows
{
    public static readonly DateOnly D = new(2026, 12, 13);
    public static readonly DateTime At = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    public static CalendarFreeText FreeText(CellAnchor a, string text = "text", int version = 1,
        int? createdBy = null, int? updatedBy = null) => new()
    {
        ScopeKey = a.Calendar.ScopeKey,
        CalendarKey = a.Calendar.CalendarKey,
        TabId = a.Calendar.TabId,
        TabNameEn = a.Calendar.TabId.HasValue ? "Geo" : null,
        TabNameHe = a.Calendar.TabId.HasValue ? "גאו" : null,
        CalendarKind = a.Calendar.Kind,
        MoleculeId = a.Calendar.MoleculeId,
        JobTypeId = a.Calendar.JobTypeId,
        AreaId = a.Calendar.AreaId,
        DeskCompanyId = a.Calendar.DeskCompanyId,
        AnchorKind = a.Kind,
        Date = a.Date,
        TargetId = a.TargetId,
        SubjectUserId = a.Kind == AnnotationAnchorKind.PersonDay ? a.TargetId : null,
        ShiftTypeId = a.Kind == AnnotationAnchorKind.ShiftSlot ? a.TargetId : null,
        Text = text,
        Version = version,
        CreatedAt = At,
        CreatedByUserId = createdBy,
        UpdatedAt = At,
        UpdatedByUserId = updatedBy
    };

    public static CalendarCellNote Note(CellAnchor a, string text = "note", int version = 1, int? author = null) => new()
    {
        ScopeKey = a.Calendar.ScopeKey,
        CalendarKey = a.Calendar.CalendarKey,
        TabId = a.Calendar.TabId,
        TabNameEn = a.Calendar.TabId.HasValue ? "Geo" : null,
        TabNameHe = a.Calendar.TabId.HasValue ? "גאו" : null,
        CalendarKind = a.Calendar.Kind,
        MoleculeId = a.Calendar.MoleculeId,
        JobTypeId = a.Calendar.JobTypeId,
        AreaId = a.Calendar.AreaId,
        DeskCompanyId = a.Calendar.DeskCompanyId,
        AnchorKind = a.Kind,
        Date = a.Date,
        TargetId = a.TargetId,
        SubjectUserId = a.Kind == AnnotationAnchorKind.PersonDay ? a.TargetId : null,
        ShiftTypeId = a.Kind == AnnotationAnchorKind.ShiftSlot ? a.TargetId : null,
        AuthorUserId = author,
        Text = text,
        Version = version,
        CreatedAt = At,
        UpdatedAt = At
    };

    // A revision points at its parent by navigation while the parent is still new (both go into one save) and by key once the
    // parent has been saved: handing an already-saved, detached parent to a fresh context through the navigation would make
    // EF insert it a second time (a primary-key violation instead of the constraint the test is about).
    public static CalendarFreeTextRevision FreeTextRevision(CalendarFreeText row, int version, string text,
        AnnotationChangeKind kind = AnnotationChangeKind.Created, int? editor = null, int? viaDraftSessionId = null)
    {
        var revision = new CalendarFreeTextRevision
        {
            Version = version,
            Text = text,
            ChangeKind = kind,
            EditorUserId = editor,
            ViaDraftSessionId = viaDraftSessionId,
            EditedAt = At
        };
        if (row.Id != 0) revision.FreeTextId = row.Id; else revision.FreeText = row;
        return revision;
    }

    public static CalendarCellNoteRevision NoteRevision(CalendarCellNote row, int version, string text,
        AnnotationChangeKind kind = AnnotationChangeKind.Created, int? editor = null, int? viaDraftSessionId = null)
    {
        var revision = new CalendarCellNoteRevision
        {
            Version = version,
            Text = text,
            ChangeKind = kind,
            EditorUserId = editor,
            ViaDraftSessionId = viaDraftSessionId,
            EditedAt = At
        };
        if (row.Id != 0) revision.CellNoteId = row.Id; else revision.CellNote = row;
        return revision;
    }

    /// <summary>A staged change: the same anchor block as a live row (05 §4, R103), filled the same way.</summary>
    public static DraftAnnotationChange Staged(int draftSessionId, DraftAnnotationOp op, CellAnchor a, string? text = "staged",
        int? cellNoteId = null, Guid? stagedNoteKey = null, int baseVersion = 0) => new()
    {
        DraftSessionId = draftSessionId,
        Op = op,
        ScopeKey = a.Calendar.ScopeKey,
        CalendarKey = a.Calendar.CalendarKey,
        TabId = a.Calendar.TabId,
        TabNameEn = a.Calendar.TabId.HasValue ? "Geo" : null,
        TabNameHe = a.Calendar.TabId.HasValue ? "גאו" : null,
        CalendarKind = a.Calendar.Kind,
        MoleculeId = a.Calendar.MoleculeId,
        JobTypeId = a.Calendar.JobTypeId,
        AreaId = a.Calendar.AreaId,
        DeskCompanyId = a.Calendar.DeskCompanyId,
        AnchorKind = a.Kind,
        Date = a.Date,
        TargetId = a.TargetId,
        SubjectUserId = a.Kind == AnnotationAnchorKind.PersonDay ? a.TargetId : null,
        ShiftTypeId = a.Kind == AnnotationAnchorKind.ShiftSlot ? a.TargetId : null,
        CellNoteId = cellNoteId,
        StagedNoteKey = stagedNoteKey,
        Text = text,
        BaseVersion = baseVersion,
        UpdatedAt = At
    };
}
