namespace ShiftManager.Services.Annotations;

/// <summary>
/// EVT-04 (D14, D43; AC 22): the read-only details of ONE calendar chip — a shift assignment, a chore or an on-duty
/// assignment — and the assignment-specific note it carries (<c>ShiftAssignment.Note</c>, <c>Chore.Notes</c>,
/// <c>OnDuty.Notes</c>), shown as plain text in a popover. Nothing here writes, and nothing here is a Cell Note.
///
/// <para><b>Row-id invariant (05 §6):</b> the assignment must be DISPLAYED on the calendar level the request names —
/// the page's own predicates, taken from the shared queries (<see cref="ShiftCalendarQueries"/>,
/// <see cref="CalendarRosterQueries"/>) and the anchor validator, never a parallel copy — and the caller must be able
/// to view that level (<see cref="CalendarContext.CanView"/>, decided by <see cref="ICalendarScopeResolver"/> first).
/// Anything else is <see cref="AssignmentDetailsStatus.NotFound"/>, the same answer as for a row that does not exist:
/// there is no existence oracle.</para>
/// </summary>
public interface IAssignmentDetailsService
{
    /// <summary>
    /// Resolves one chip. A chip that has an id of its own is looked up by <paramref name="id"/>; an overlay chip (Id 0:
    /// another calendar's assignment shown on a person's day) by <paramref name="userId"/> and <paramref name="date"/> —
    /// the cell it sits in — and may resolve to several items (every assignment of that kind on that day).
    /// Exactly one of the two selectors must be given (<see cref="AssignmentDetailsStatus.BadRequest"/> otherwise).
    /// </summary>
    /// <param name="type"><c>"shift"</c>, <c>"chore"</c> or <c>"duty"</c> (<see cref="AssignmentDetailsTypes"/>).</param>
    /// <param name="id">The assignment's id, positive.</param>
    /// <param name="userId">The cell's person (overlay form), positive; needs <paramref name="date"/>.</param>
    /// <param name="date">The cell's day (overlay form).</param>
    /// <param name="ctx">The calendar level, from <see cref="ICalendarScopeResolver.ResolveAsync"/> for the same caller;
    /// not viewable → <see cref="AssignmentDetailsStatus.NotFound"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> is null.</exception>
    Task<AssignmentDetailsResult> GetAsync(string type, int? id, int? userId, DateOnly? date, CalendarContext ctx);
}

/// <summary>The chip kinds that have details; the wire values of <c>type</c> and of a chip's
/// <c>data-details-type</c>.</summary>
public static class AssignmentDetailsTypes
{
    public const string Shift = "shift";
    public const string Chore = "chore";
    public const string Duty = "duty";

    /// <summary>True for exactly the three wire values (ordinal, lower case).</summary>
    public static bool IsKnown(string? type) => type is Shift or Chore or Duty;
}

/// <summary>How a lookup ended, as the endpoint maps it.</summary>
public enum AssignmentDetailsStatus
{
    /// <summary>One or more items.</summary>
    Ok = 0,

    /// <summary>Not displayed on that level, not viewable, canceled, or nonexistent (404).</summary>
    NotFound = 1,

    /// <summary>The request has no valid shape: an unknown type, or not exactly one selector (400).</summary>
    BadRequest = 2
}

/// <summary>
/// One chip's details. <see cref="Note"/> is the stored text, untouched (a client must render it as text).
/// <see cref="Anchor"/> is the cell the chip belongs to on the requested level — what the authorizer's read rule is
/// asked about; it is not part of the wire response.
/// </summary>
/// <param name="Type"><c>"shift"</c> | <c>"chore"</c> | <c>"duty"</c>.</param>
/// <param name="Id">The assignment's id.</param>
/// <param name="Title">A shift's type name (resolved for the viewer's desk and language), a chore's title, a duty's
/// type name.</param>
/// <param name="TypeName">A chore's type name; null elsewhere or when it has none.</param>
/// <param name="Date">The day.</param>
/// <param name="StartTime">A shift type's or a chore's start; null for a duty.</param>
/// <param name="EndTime">A shift type's or a chore's end; null for a duty.</param>
/// <param name="AssigneeName">The assigned person's display name.</param>
/// <param name="TraineeName">A shift's shadowing trainee; null elsewhere.</param>
/// <param name="Note">The assignment-specific note; null when it has none.</param>
/// <param name="Anchor">The cell on the requested calendar level.</param>
public sealed record AssignmentDetailsItem(
    string Type,
    int Id,
    string Title,
    string? TypeName,
    DateOnly Date,
    TimeOnly? StartTime,
    TimeOnly? EndTime,
    string AssigneeName,
    string? TraineeName,
    string? Note,
    CellAnchor Anchor);

/// <summary>The outcome of <see cref="IAssignmentDetailsService.GetAsync"/>; <see cref="Items"/> is empty unless the
/// status is <see cref="AssignmentDetailsStatus.Ok"/>.</summary>
public sealed class AssignmentDetailsResult
{
    private static readonly AssignmentDetailsResult NotFoundInstance = new(AssignmentDetailsStatus.NotFound, Array.Empty<AssignmentDetailsItem>());
    private static readonly AssignmentDetailsResult BadRequestInstance = new(AssignmentDetailsStatus.BadRequest, Array.Empty<AssignmentDetailsItem>());

    private AssignmentDetailsResult(AssignmentDetailsStatus status, IReadOnlyList<AssignmentDetailsItem> items)
    {
        Status = status;
        Items = items;
    }

    public AssignmentDetailsStatus Status { get; }

    public IReadOnlyList<AssignmentDetailsItem> Items { get; }

    public static AssignmentDetailsResult NotFound => NotFoundInstance;

    public static AssignmentDetailsResult BadRequest => BadRequestInstance;

    /// <summary>One or more items; none at all is <see cref="NotFound"/>.</summary>
    public static AssignmentDetailsResult Found(IReadOnlyList<AssignmentDetailsItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Count == 0 ? NotFoundInstance : new AssignmentDetailsResult(AssignmentDetailsStatus.Ok, items);
    }
}
