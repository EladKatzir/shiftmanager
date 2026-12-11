namespace ShiftManager.Services.Annotations;

/// <summary>
/// Write-time check that a cell exists on its calendar level (05 §3): the calendar exists (a two-sided Tech ⇔ no job
/// type rule, a job type the molecule resolves, a tab of the same calendar that is active), the anchor kind belongs to
/// the calendar kind, the date is in the window, and the target is a row the grid renders — through the SAME shared
/// predicates as the grid (<see cref="ShiftCalendarQueries"/>, <see cref="IShiftTabService.GetShiftTypeTabMapAsync"/>),
/// so grid and validator cannot drift.
/// <para>Who may see the calendar is <see cref="ICalendarScopeResolver"/>'s question, asked first; who may write is
/// the authorizer's, which reads <see cref="AnchorValidationResult.SubjectFacts"/>.</para>
/// </summary>
public interface ICalendarAnchorValidator
{
    Task<AnchorValidationResult> ValidateAsync(CellAnchor anchor);
}

/// <summary>How an anchor is refused, as the API maps it: 404, 403 or 400.</summary>
public enum AnchorValidationError
{
    /// <summary>The calendar does not exist (404).</summary>
    NotFound = 1,

    /// <summary>The cell exists but belongs to someone the calendar does not own — an Overview subject of another
    /// desk (403).</summary>
    Forbidden = 2,

    /// <summary>The anchor is malformed for this calendar or not in its view (400).</summary>
    Invalid = 3
}

/// <summary>The precise reason behind an <see cref="AnchorValidationError"/>, for logs and tests.</summary>
public enum AnchorRejection
{
    None = 0,

    /// <summary>No such active molecule / area / desk, or a job type the molecule does not resolve.</summary>
    CalendarNotFound,

    /// <summary>A Tech calendar names a job type, or a non-Tech calendar names none.</summary>
    JobTypeMismatch,

    /// <summary>The tab does not exist or belongs to another (molecule, job type).</summary>
    TabNotOnCalendar,

    /// <summary>The tab is inactive: readable, never written.</summary>
    TabInactive,

    /// <summary>The calendar kind has no such anchor kind.</summary>
    AnchorKindNotAllowed,

    /// <summary>A DateHeader anchor with a TargetId other than 0.</summary>
    HeaderTargetNotZero,

    /// <summary>Outside 2000-01-01 … today + 2 years.</summary>
    DateOutOfRange,

    /// <summary>The calendar does not render that shift type.</summary>
    ShiftTypeNotOnCalendar,

    /// <summary>The calendar renders that shift type, but the tab's view does not.</summary>
    ShiftTypeNotOnTab,

    /// <summary>The subject does not exist or is not on the calendar's (or the tab's) roster.</summary>
    SubjectNotInRoster,

    /// <summary>An Overview subject whose home desk is another desk.</summary>
    SubjectOtherDesk,

    /// <summary>Neither a built-in duty type nor an active <c>OnDutyTypeConfig</c>.</summary>
    DutyTypeUnknown
}

/// <summary>
/// What the validator learned about a PersonDay subject: their id and home desk when they exist, and whether they are
/// on the calendar level's roster. Anchors without a subject carry <see cref="None"/>.
/// </summary>
public sealed record SubjectFacts(int? SubjectUserId, int? SubjectHomeDeskId, bool InRoster)
{
    /// <summary>No subject (not a PersonDay anchor, or no such user).</summary>
    public static SubjectFacts None { get; } = new(null, null, false);
}

/// <summary>The outcome of <see cref="ICalendarAnchorValidator.ValidateAsync"/>.</summary>
public sealed record AnchorValidationResult
{
    private AnchorValidationResult(bool ok, AnchorValidationError? error, AnchorRejection reason, SubjectFacts subjectFacts)
    {
        Ok = ok;
        Error = error;
        Reason = reason;
        SubjectFacts = subjectFacts;
    }

    public bool Ok { get; }

    /// <summary>Null when <see cref="Ok"/>.</summary>
    public AnchorValidationError? Error { get; }

    /// <summary><see cref="AnchorRejection.None"/> when <see cref="Ok"/>.</summary>
    public AnchorRejection Reason { get; }

    /// <summary>Filled for PersonDay anchors (also when refused); <see cref="SubjectFacts.None"/> otherwise.</summary>
    public SubjectFacts SubjectFacts { get; }

    public static AnchorValidationResult Valid(SubjectFacts? subjectFacts = null) =>
        new(true, null, AnchorRejection.None, subjectFacts ?? SubjectFacts.None);

    public static AnchorValidationResult Refused(AnchorValidationError error, AnchorRejection reason,
        SubjectFacts? subjectFacts = null) =>
        reason == AnchorRejection.None
            ? throw new ArgumentOutOfRangeException(nameof(reason), reason, "A refusal needs a reason.")
            : new(false, error, reason, subjectFacts ?? SubjectFacts.None);
}
