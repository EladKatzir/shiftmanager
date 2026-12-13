using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// SEC-1: the ONE gate that narrows an Overview "Team projection" to the people the Team page lists.
///
/// <para>A Team projection is an Overview desk the viewer reaches only through the Team page (the resolver's
/// <see cref="CalendarReadOnlyReason.TeamProjection"/>). The Team page lists the ACTIVE Standard accounts of the desk that hold
/// a job type of the desk's molecule (<see cref="CalendarRosterQueries.UsersForTeam"/>); the Overview roster the anchor validator
/// uses is wider (inactive people, people without a job type). A viewer who only has the Team page must therefore not read
/// anything ABOUT a person the page does not list: no name, no Free Text, no note, no legacy note. For such a person every
/// annotation endpoint answers exactly as it answers for an id that does not exist.</para>
///
/// <para>The rule applies to a Team projection only: the desk's own Overview viewers (and every other calendar) are not narrowed.
/// The predicate is <see cref="CalendarRosterQueries.UsersForTeam"/> over EVERY job type of the desk's molecule (the Team page
/// offers one job type at a time, the union of its tabs is the molecule's job types) — one copy, used by the cell labels, the
/// cell reads, the history reads, the legacy note and the note writes alike.</para>
/// </summary>
public interface ITeamProjectionRoster
{
    /// <summary>True when <paramref name="calendar"/> as seen through <paramref name="context"/> is a Team projection: the
    /// resolver marked the level <see cref="CalendarReadOnlyReason.TeamProjection"/>, it is an Overview desk, and it is the desk
    /// the context was resolved for (a context says nothing about another desk's roster). Pure.</summary>
    bool IsTeamProjection(CalendarContext context, CalendarRef calendar);

    /// <summary>True when the cell is the cell of a person (<see cref="AnnotationAnchorKind.PersonDay"/>) of a Team projection that
    /// the Team page does not list: the caller must answer as for an unknown id. False for every other context and anchor.</summary>
    Task<bool> HidesAsync(CalendarContext context, CellAnchor anchor);

    /// <summary>True when <paramref name="userId"/> is a person of a Team projection that the Team page does not list (false when
    /// <paramref name="context"/> is no Team projection). For a note or legacy note, whose person comes from the stored row.
    /// Fails closed: a Team projection context asked about a calendar that is not the one it was resolved for hides everybody.</summary>
    Task<bool> HidesPersonAsync(CalendarContext context, CalendarRef calendar, int userId);

    /// <summary>The ids of the people the Team page lists for the desk of <paramref name="calendar"/>, or null when
    /// <paramref name="context"/> is no Team projection (no narrowing); empty (nobody) for a Team projection context asked about
    /// a calendar that is not the one it was resolved for. For a read that returns many cells at once.</summary>
    Task<IReadOnlySet<int>?> ListedPeopleAsync(CalendarContext context, CalendarRef calendar);
}

/// <inheritdoc cref="ITeamProjectionRoster"/>
public sealed class TeamProjectionRoster : ITeamProjectionRoster
{
    private readonly AppDbContext _db;
    private readonly IJobTypeService _jobTypes;

    public TeamProjectionRoster(AppDbContext db, IJobTypeService jobTypes)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _jobTypes = jobTypes ?? throw new ArgumentNullException(nameof(jobTypes));
    }

    /// <inheritdoc/>
    public bool IsTeamProjection(CalendarContext context, CalendarRef calendar)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(calendar);
        return context.ReadOnlyReason == CalendarReadOnlyReason.TeamProjection
               && calendar.Kind == AnnotationCalendarKind.Overview
               && calendar.DeskCompanyId is not null
               && context.Ref is { Kind: AnnotationCalendarKind.Overview } resolved
               && resolved.DeskCompanyId == calendar.DeskCompanyId;
    }

    /// <inheritdoc/>
    public Task<bool> HidesAsync(CalendarContext context, CellAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        return anchor.Kind == AnnotationAnchorKind.PersonDay
            ? HidesPersonAsync(context, anchor.Calendar, anchor.TargetId)
            : Task.FromResult(false);
    }

    /// <inheritdoc/>
    public async Task<bool> HidesPersonAsync(CalendarContext context, CalendarRef calendar, int userId)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(calendar);
        if (context.ReadOnlyReason != CalendarReadOnlyReason.TeamProjection)
            return false;
        // A Team projection context for a calendar that is not its own (or no Overview desk at all): fail closed.
        return !IsTeamProjection(context, calendar) || !await IsListedAsync(calendar.DeskCompanyId!.Value, userId);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlySet<int>?> ListedPeopleAsync(CalendarContext context, CalendarRef calendar)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(calendar);
        if (context.ReadOnlyReason != CalendarReadOnlyReason.TeamProjection)
            return null;
        if (!IsTeamProjection(context, calendar))
            return new HashSet<int>();
        var jobTypeIds = await JobTypeIdsOfDeskAsync(calendar.DeskCompanyId!.Value);
        if (jobTypeIds.Count == 0)
            return new HashSet<int>();
        // SECURITY-AUDITED: SAFE — only the ids of the people the Team page itself lists for this desk; the request's desk
        // filter would hide a desk other than its own, which is the very case (a Team projection).
        var ids = await CalendarRosterQueries.UsersForTeam(_db.Users.IgnoreQueryFilters(), calendar.DeskCompanyId.Value, jobTypeIds)
            .Select(u => u.Id).ToListAsync();
        return ids.ToHashSet();
    }

    /// <summary>True when the Team page of <paramref name="deskId"/> would list the user under one of the job types it offers
    /// (<see cref="CalendarRosterQueries.UsersForTeam"/>, over the job types of the desk's molecule — the page's own list).</summary>
    private async Task<bool> IsListedAsync(int deskId, int userId)
    {
        var jobTypeIds = await JobTypeIdsOfDeskAsync(deskId);
        if (jobTypeIds.Count == 0)
            return false;
        // SECURITY-AUDITED: SAFE — one explicit user id, re-scoped to the desk and the molecule's job types by the Team roster
        // predicate; the request's desk filter would hide a desk other than its own, which is the very case (a Team projection).
        return await CalendarRosterQueries.UsersForTeam(_db.Users.IgnoreQueryFilters(), deskId, jobTypeIds).AnyAsync(u => u.Id == userId);
    }

    /// <summary>The job types the Team page offers for the desk: those of the desk's molecule (none when the desk has no molecule).</summary>
    private async Task<List<int>> JobTypeIdsOfDeskAsync(int deskId)
    {
        // Company has no tenant query filter (see CalendarLookup).
        var moleculeId = await _db.Companies.AsNoTracking().Where(c => c.Id == deskId).Select(c => c.MoleculeId).FirstOrDefaultAsync();
        if (moleculeId is not int molecule)
            return new List<int>();
        return (await _jobTypes.GetJobTypesForMoleculeAsync(molecule)).Select(j => j.Id).ToList();
    }
}
