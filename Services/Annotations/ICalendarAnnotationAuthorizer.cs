namespace ShiftManager.Services.Annotations;

/// <summary>
/// The annotation permission rules of 05 §7 (decided — PDR-02, 03, 04, 09, 11, 14, 15; RD-03, RD-06) as ONE rule set
/// for endpoints and view models: <see cref="GetPermissionsAsync"/> does every grant lookup of one calendar level, and
/// the pure members of <see cref="CalendarAnnotationPermissions"/> answer per anchor afterwards.
/// <para><b>Order (FND-01 review M5; 05 §6 row-id invariant):</b> resolver → authorizer → validator for writes, never
/// the validator first — the validator alone answers Ok for a calendar of another Project, and a 400 for a calendar
/// the caller cannot see would be an existence oracle. Endpoints therefore call <see cref="AuthorizeWriteAsync"/>,
/// which runs <see cref="ICalendarScopeResolver"/> (not viewable → 404, the validator is never consulted), then the
/// read-only check (403), then <see cref="ICalendarAnchorValidator"/> (404/403/400), and hands back the permissions
/// and the validator's <see cref="SubjectFacts"/> the pure members need. A row-id endpoint (note, draft, legacy note)
/// loads the row first and passes the anchor derived FROM THE ROW.</para>
/// <para>No grant check here is unscoped: every lookup names the calendar's own scope (molecule, area, desk, shift
/// type) or, for the note permission, the calendar's Project — never the caller's desk, never an all-null scope.</para>
/// </summary>
public interface ICalendarAnnotationAuthorizer
{
    /// <summary>
    /// Every grant lookup for one calendar level, in one call (one round trip per render). <paramref name="context"/>
    /// MUST come from <see cref="ICalendarScopeResolver.ResolveAsync"/> for the same <paramref name="userId"/>; the
    /// resolver's verdict (viewable, read-only reason, Project) is trusted as given. A non-viewable context or a
    /// non-positive user id yields permissions on which every member answers false.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    Task<CalendarAnnotationPermissions> GetPermissionsAsync(CalendarContext context, int userId);

    /// <summary>
    /// The write gate, in the only allowed order: resolve <paramref name="anchor"/>'s calendar level for
    /// <paramref name="userId"/> (not viewable → <see cref="AnnotationAccessStatus.NotFound"/>, nothing else runs) →
    /// the caller's permissions → a read-only level (Team projection, inactive tab) →
    /// <see cref="AnnotationAccessStatus.Forbidden"/> → the anchor validator (refusals mapped to NotFound / Forbidden /
    /// Invalid). <see cref="AnnotationAccessStatus.Ok"/> means the cell exists and is writable in principle; the
    /// action itself is then decided by the pure member (false → 403).
    /// </summary>
    Task<AnnotationWriteAccess> AuthorizeWriteAsync(CellAnchor anchor, int userId);

    /// <summary>
    /// LEG-04: the distinct, active recipients among <paramref name="userIds"/> who can read <paramref name="anchor"/>
    /// with their OWN permissions — each resolved against their own home desk (a recipient opens the link in a session
    /// of their own, not the sender's switched desk), in input order. SEC-1: a recipient for whom the cell is a person
    /// the Team page does not list (<see cref="ITeamProjectionRoster.HidesAsync"/> in the recipient's own context) is not a
    /// reader. It fails closed: an unknown, inactive or desk-less id, a calendar the recipient cannot view and a cell
    /// they cannot read are all dropped. Known limit (FND-04 D-3 / R-e): one resolve per candidate (not batched), and only
    /// against the recipient's HOME desk, so a member of several desks who could read the cell only through another desk
    /// is dropped (under-notified, never over-notified).
    /// </summary>
    Task<IReadOnlyList<int>> FilterRecipientsAsync(CellAnchor anchor, IEnumerable<int> userIds);
}

/// <summary>The facts of an existing Cell Note the note rules need. <paramref name="AuthorUserId"/> null = the
/// author no longer exists (only a moderator may still delete it). <paramref name="Anchor"/> is the note's own cell,
/// derived from the stored row. <paramref name="DeletionKind"/> is who deleted a deleted note (R107: only a moderator
/// undoes a moderator deletion); null for a live note. A deleted note whose kind is not known is treated as a moderator
/// deletion (fail closed). <see cref="IsDeleted"/> stays the deletion state (the stored <c>DeletedAt</c> is not null),
/// so no separate DeletedAt is carried.</summary>
public sealed record NoteFacts(int NoteId, int? AuthorUserId, bool IsDeleted, CellAnchor Anchor,
    ShiftManager.Models.Annotations.NoteDeletionKind? DeletionKind = null)
{
    public CellAnchor Anchor { get; } = Anchor ?? throw new ArgumentNullException(nameof(Anchor));
}

/// <summary>How the write gate answers, as the API maps it.</summary>
public enum AnnotationAccessStatus
{
    /// <summary>The cell exists on a writable level the caller can view; the pure member decides the action.</summary>
    Ok = 0,

    /// <summary>404: not viewable (no existence oracle), or no such calendar.</summary>
    NotFound = 1,

    /// <summary>403: readable but not writable — a read-only level, or an Overview subject of another desk.</summary>
    Forbidden = 2,

    /// <summary>400: the anchor is malformed for the calendar or not in its view.</summary>
    Invalid = 3
}

/// <summary>The outcome of <see cref="ICalendarAnnotationAuthorizer.AuthorizeWriteAsync"/>.</summary>
public sealed record AnnotationWriteAccess(
    AnnotationAccessStatus Status,
    CalendarContext Context,
    CalendarAnnotationPermissions Permissions,
    SubjectFacts SubjectFacts,
    AnchorRejection Rejection);
