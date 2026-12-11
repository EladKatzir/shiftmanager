using ShiftManager.Models.Annotations;
namespace ShiftManager.Services.Annotations;

/// <summary>
/// One caller's annotation permissions on one calendar level, as <see cref="ICalendarAnnotationAuthorizer"/> computed
/// them — immutable, and every member is PURE (no I/O), so endpoints and view models ask the same questions of the same
/// object (05 §7). Legend of §7: V = can view (the resolver's verdict); N = the note permission
/// (<see cref="HasNotePermission"/>); A_cal = the calendar's assigner rule; Mod_cal = its moderator rule.
/// <list type="table">
/// <item>R101: N gates EVERY write — Free Text of every kind, Cell Notes, the author's and the moderator's delete.</item>
/// <item>Shifts DateHeader, ShiftSlot · Chores DateHeader · On-Duty DateHeader, DutySlot: Free Text = N ∧ A_cal.</item>
/// <item>Shifts / Chores PersonDay: Free Text = N ∧ (Self ∨ A_cal).</item>
/// <item>Overview (active desk) DateHeader, PersonDay: Free Text = N holder of that desk, subject in the desk (D21).</item>
/// <item>R102: a Trainee writes Free Text only on their own person-day, on every kind (§7's Trainee bullet narrows
/// D21 and A_cal).</item>
/// <item>Every anchor: Cell Note = V ∧ N; edit / restore note = author ∧ N; delete = N ∧ (author ∨ Mod_cal)
/// (moderators delete, never edit or restore); a deleted note's text = author ∨ Mod_cal (PDR-15, a read rule — no N);
/// Notify = Cell Note.</item>
/// <item>A read-only level (<see cref="CalendarReadOnlyReason.TeamProjection"/>, PDR-04 / RD-06;
/// <see cref="CalendarReadOnlyReason.InactiveTab"/>, PDR-12): read only — every write is false.</item>
/// </list>
/// Writes target exactly the viewed level (<see cref="CalendarRef.ScopeKey"/>); reads cover both levels of the calendar
/// (<see cref="CalendarRef.CalendarKey"/>, PDR-01). An anchor of another calendar, or of a kind the calendar has not,
/// is refused by every member.
/// </summary>
public sealed class CalendarAnnotationPermissions
{
    private static readonly IReadOnlySet<int> NoShiftTypes = new HashSet<int>();

    internal CalendarAnnotationPermissions(
        int userId,
        CalendarRef calendar,
        int projectId,
        int? areaId,
        CalendarReadOnlyReason? readOnlyReason,
        bool hasNotePermission,
        bool isCalendarAssigner,
        IReadOnlySet<int>? assignableShiftTypeIds,
        bool isCalendarModerator,
        bool canWriteDeskFreeText,
        bool isTrainee)
    {
        UserId = userId;
        Calendar = calendar ?? throw new ArgumentNullException(nameof(calendar));
        CanView = true;
        ProjectId = projectId;
        AreaId = areaId;
        ReadOnlyReason = readOnlyReason;
        HasNotePermission = hasNotePermission;
        IsCalendarAssigner = isCalendarAssigner;
        AssignableShiftTypeIds = assignableShiftTypeIds ?? NoShiftTypes;
        IsCalendarModerator = isCalendarModerator;
        CanWriteDeskFreeText = canWriteDeskFreeText;
        IsTrainee = isTrainee;
    }

    private CalendarAnnotationPermissions(int userId)
    {
        UserId = userId;
        AssignableShiftTypeIds = NoShiftTypes;
    }

    /// <summary>Permissions on which every member answers false: not viewable (404) or no caller.</summary>
    internal static CalendarAnnotationPermissions None(int userId) => new(userId);

    /// <summary>The caller.</summary>
    public int UserId { get; }

    /// <summary>V: the resolver found the level viewable. False ⇒ <see cref="Calendar"/> is null and nothing is allowed.</summary>
    public bool CanView { get; }

    /// <summary>The calendar level these permissions are for; null when not viewable.</summary>
    public CalendarRef? Calendar { get; }

    /// <summary>The calendar's Project (the caller's active desk's Project); 0 when not viewable.</summary>
    public int ProjectId { get; }

    /// <summary>Shifts / Chores: the molecule's area; On-Duty: the area; Overview: null.</summary>
    public int? AreaId { get; }

    /// <summary>Shifts / Chores: the molecule.</summary>
    public int? MoleculeId => Calendar?.MoleculeId;

    /// <summary>Overview: the desk.</summary>
    public int? DeskCompanyId => Calendar?.DeskCompanyId;

    /// <summary>Null = writable level.</summary>
    public CalendarReadOnlyReason? ReadOnlyReason { get; }

    /// <summary>A read-only level (Team projection, inactive tab): every write is false.</summary>
    public bool IsReadOnly => ReadOnlyReason.HasValue;

    /// <summary>N: a usable WriteOverviewNotes grant inside the calendar's Project (auto-granted to everyone;
    /// revoking it makes the person read-only for every annotation write — R101).</summary>
    public bool HasNotePermission { get; }

    /// <summary>A_cal for the calendar-wide cells: Shifts DateHeader / PersonDay
    /// (<see cref="IShiftAssignScope.CanAssignForCalendarAsync"/>), Chores (AssignChores covering the molecule),
    /// On-Duty (<see cref="IOnDutyService.CanEditOnCallAreaAsync"/>). Always false on Overview.</summary>
    public bool IsCalendarAssigner { get; }

    /// <summary>Shifts: the shift types of the calendar the caller may assign
    /// (<see cref="IShiftAssignScope.CanAssignAsync"/> — company, molecule or area-wide, RD-03); A_cal and Mod_cal of a
    /// ShiftSlot. Empty elsewhere.</summary>
    public IReadOnlySet<int> AssignableShiftTypeIds { get; }

    /// <summary>Mod_cal for Chores (AdminAccess ∨ AssignChores covering the molecule), On-Duty (AdminAccess ∨
    /// ManageOnDuty covering the area) and Overview (<see cref="IGrantService.HasCalendarAssignPermissionForCompanyAsync"/>
    /// for the desk). Shifts moderators are its assigners in the target scope (header/person-day:
    /// <see cref="IsCalendarAssigner"/>; slot: <see cref="AssignableShiftTypeIds"/>).</summary>
    public bool IsCalendarModerator { get; }

    /// <summary>Overview: WriteOverviewNotes covering the desk (D21). False elsewhere.</summary>
    public bool CanWriteDeskFreeText { get; }

    /// <summary>R102: the caller is a Trainee — Free Text only on their own person-day.</summary>
    public bool IsTrainee { get; }

    // ---- pure rules ------------------------------------------------------------------------------------------------

    /// <summary>Read the cell (either level of the calendar).</summary>
    public bool CanRead(CellAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        return CanView
            && anchor.Calendar.Kind == Calendar!.Kind
            && anchor.Calendar.CalendarKey == Calendar.CalendarKey
            && IsAnchorKindOf(Calendar.Kind, anchor.Kind);
    }

    /// <summary>Write or clear the cell's Free Text. <paramref name="subject"/> = the validator's facts for the anchor
    /// (<see cref="AnnotationWriteAccess.SubjectFacts"/>); a PersonDay write needs the facts of exactly that subject,
    /// on the roster — so the validator must have run.</summary>
    public bool CanWriteFreeText(CellAnchor anchor, SubjectFacts subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        // R101: N gates every write, A_cal Free Text included.
        if (!IsWritable(anchor) || !HasNotePermission)
            return false;

        if (anchor.Kind == AnnotationAnchorKind.PersonDay
            && (subject.SubjectUserId != anchor.TargetId || !subject.InRoster))
            return false;

        var ownPersonDay = anchor.Kind == AnnotationAnchorKind.PersonDay && anchor.TargetId == UserId;
        // R102: a Trainee writes Free Text only on their own person-day, on every kind.
        if (IsTrainee && !ownPersonDay)
            return false;

        switch (Calendar!.Kind)
        {
            case AnnotationCalendarKind.Overview:
                // D21: WriteOverviewNotes holders of the desk — the subject must belong to the desk.
                return CanWriteDeskFreeText
                    && (anchor.Kind == AnnotationAnchorKind.DateHeader || subject.SubjectHomeDeskId == DeskCompanyId);

            case AnnotationCalendarKind.Shifts:
            case AnnotationCalendarKind.Chores:
                if (ownPersonDay)
                    return true; // Self (N checked above) — PDR-03
                return IsAssigner(anchor);

            case AnnotationCalendarKind.OnDuty:
                return IsAssigner(anchor);

            default:
                return false;
        }
    }

    /// <summary>Restore an earlier Free Text version: the write rule (05 §7, one column).</summary>
    public bool CanRestoreFreeText(CellAnchor anchor, SubjectFacts subject) => CanWriteFreeText(anchor, subject);

    /// <summary>Add a Cell Note: V ∧ N on a writable level (PDR-02/03).</summary>
    public bool CanCreateNote(CellAnchor anchor) => IsWritable(anchor) && HasNotePermission;

    /// <summary>Edit a live note: its author only (with N, on its own writable level).</summary>
    public bool CanEditNote(NoteFacts note)
    {
        ArgumentNullException.ThrowIfNull(note);
        return !note.IsDeleted && IsAuthorActing(note);
    }

    /// <summary>Delete a live note: its author (as author) or a moderator (as moderator — DeletionKind Moderator); both
    /// need N (R101).</summary>
    public (bool Allowed, bool AsModerator) CanDeleteNote(NoteFacts note)
    {
        ArgumentNullException.ThrowIfNull(note);
        if (note.IsDeleted || !IsWritable(note.Anchor) || !HasNotePermission)
            return (false, false);
        if (IsAuthorActing(note))
            return (true, false);
        return IsModerator(note.Anchor) ? (true, true) : (false, false);
    }

    /// <summary>Restore a note — an earlier revision of a live note, or undelete a deleted one (R107, owner decision
    /// C20: only moderators undo a moderator deletion):
    /// <list type="bullet">
    /// <item>a live note, or one its author deleted: its author only — never a moderator (AC 18, D11);</item>
    /// <item>a note a moderator deleted (or a deleted note whose deletion kind is not known — fail closed): a moderator
    /// of the note's anchor only, with N on its own writable level, the same conditions as the moderator delete
    /// (R101).</item>
    /// </list></summary>
    public bool CanRestoreNote(NoteFacts note)
    {
        ArgumentNullException.ThrowIfNull(note);
        if (note.IsDeleted && note.DeletionKind != NoteDeletionKind.Author)
            return IsWritable(note.Anchor) && HasNotePermission && IsModerator(note.Anchor);
        return IsAuthorActing(note);
    }

    /// <summary>See a note's text in every revision: a live note — every reader; a deleted note — its author and the
    /// moderators only (PDR-15). A read rule: it also holds on a read-only level.</summary>
    public bool CanSeeDeletedNoteText(NoteFacts note)
    {
        ArgumentNullException.ThrowIfNull(note);
        if (!CanRead(note.Anchor))
            return false;
        return !note.IsDeleted || IsAuthor(note) || IsModerator(note.Anchor);
    }

    /// <summary>Notify people about the cell: exactly <see cref="CanCreateNote"/> (05 §7).</summary>
    public bool CanNotify(CellAnchor anchor) => CanCreateNote(anchor);

    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>A write target: viewable, not read-only, exactly this level, a kind the calendar has.</summary>
    private bool IsWritable(CellAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        return CanView
            && !IsReadOnly
            && anchor.Calendar.ScopeKey == Calendar!.ScopeKey
            && anchor.Calendar.Kind == Calendar.Kind
            && IsAnchorKindOf(Calendar.Kind, anchor.Kind);
    }

    private bool IsAuthor(NoteFacts note) => note.AuthorUserId is int author && author == UserId && UserId > 0;

    private bool IsAuthorActing(NoteFacts note) => IsAuthor(note) && HasNotePermission && IsWritable(note.Anchor);

    /// <summary>A_cal of the anchor's own scope.</summary>
    private bool IsAssigner(CellAnchor anchor) => anchor.Kind == AnnotationAnchorKind.ShiftSlot
        ? AssignableShiftTypeIds.Contains(anchor.TargetId)
        : IsCalendarAssigner;

    /// <summary>Mod_cal (PDR-11): Shifts — AdminAccess ∨ AssignShifts in the target scope, which is exactly the
    /// anchor's A_cal; elsewhere the calendar's moderator rule.</summary>
    private bool IsModerator(CellAnchor anchor) => CanView && Calendar!.Kind == AnnotationCalendarKind.Shifts
        ? IsAssigner(anchor)
        : IsCalendarModerator;

    /// <summary>05 §3 "Allowed anchors" (the validator's own table).</summary>
    private static bool IsAnchorKindOf(AnnotationCalendarKind calendarKind, AnnotationAnchorKind anchorKind) =>
        anchorKind switch
        {
            AnnotationAnchorKind.DateHeader => true,
            AnnotationAnchorKind.PersonDay => calendarKind is AnnotationCalendarKind.Shifts
                or AnnotationCalendarKind.Chores or AnnotationCalendarKind.Overview,
            AnnotationAnchorKind.ShiftSlot => calendarKind == AnnotationCalendarKind.Shifts,
            AnnotationAnchorKind.DutySlot => calendarKind == AnnotationCalendarKind.OnDuty,
            _ => false
        };
}
