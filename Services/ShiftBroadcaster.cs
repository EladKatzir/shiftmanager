using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Hubs;

namespace ShiftManager.Services;

/// <inheritdoc cref="IShiftBroadcaster"/>
/// <remarks>
/// <para><b>Always on.</b> These announcements fix a pre-existing bug (a shift, trainee or leave write that never reached the other
/// open Shifts calendars), so they do not wait for FF_CALENDAR_ANNOTATIONS: every Shifts page already refreshes on
/// <c>AssignmentChanged</c> with the switch off, as it does with it on.</para>
/// <para><b>Which groups.</b> See <see cref="IShiftBroadcaster"/>: a typed shift type goes to its own calendar, a shared one to the
/// job-type-less calendar and to every job-type calendar of the molecule that has people, a person to the calendars of their home
/// molecule. Always inside one molecule, one event per distinct group.</para>
/// <para><b>Best effort.</b> The rows are stored before this runs; a throwing hub (or a failed lookup) is logged and swallowed. The
/// event carries ids, the date and the change type; the names are left empty (every Shifts page refreshes the grid whatever the
/// payload says).</para>
/// </remarks>
public sealed partial class ShiftBroadcaster : IShiftBroadcaster
{
    private readonly ICalendarNotificationService _notifications;
    private readonly AppDbContext _db;
    private readonly ILogger<ShiftBroadcaster> _logger;

    public ShiftBroadcaster(ICalendarNotificationService notifications, AppDbContext db, ILogger<ShiftBroadcaster> logger)
    {
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private sealed record InstanceRow(int Id, DateOnly WorkDate, int ShiftTypeId, int MoleculeId, int? JobTypeId);

    /// <inheritdoc/>
    public async Task NotifyInstancesAsync(IReadOnlyCollection<int> shiftInstanceIds, int? userId, string changeType)
    {
        ArgumentNullException.ThrowIfNull(shiftInstanceIds);
        if (shiftInstanceIds.Count == 0)
            return;
        try
        {
            var ids = shiftInstanceIds.Distinct().ToList();
            // SECURITY-AUDITED: SAFE - instances by explicit id (the writer's desk filter must not hide an instance of a sibling
            // desk of the molecule); only ids, the date and the shift type's molecule / job type are selected.
            var rows = new List<InstanceRow>();
            // In chunks: a hard-deleted person can have thousands of assignments behind them.
            foreach (var chunk in ids.Chunk(500))
            {
                rows.AddRange(await (from i in _db.ShiftInstances.IgnoreQueryFilters().AsNoTracking()
                                     where chunk.Contains(i.Id)
                                     join t in _db.ShiftTypes.IgnoreQueryFilters().AsNoTracking() on i.ShiftTypeId equals t.Id
                                     where t.MoleculeId != null
                                     select new InstanceRow(i.Id, i.WorkDate, i.ShiftTypeId, t.MoleculeId!.Value, t.JobTypeId)).ToListAsync());
            }
            if (rows.Count == 0)
                return;

            var byGroup = new Dictionary<string, List<InstanceRow>>();
            foreach (var row in rows)
                foreach (var group in await GroupsForShiftTypeAsync(row.MoleculeId, row.JobTypeId))
                {
                    if (!byGroup.TryGetValue(group, out var list))
                        byGroup[group] = list = new List<InstanceRow>();
                    list.Add(row);
                }

            foreach (var (group, inGroup) in byGroup)
            {
                var first = inGroup.OrderBy(r => r.WorkDate).ThenBy(r => r.Id).First();
                var single = inGroup.Count == 1;
                await SendAsync(group, new CalendarAssignmentChangedEvent(
                    single ? first.Id : 0, userId, null, first.WorkDate, single ? first.ShiftTypeId : 0, string.Empty, changeType));
            }
        }
        catch (Exception ex)
        {
            LogInstancesFailed(_logger, ex);
        }
    }

    /// <inheritdoc/>
    public async Task NotifyShiftTypeAsync(int shiftTypeId, string changeType)
    {
        if (shiftTypeId <= 0)
            return;
        try
        {
            var type = await _db.ShiftTypes.IgnoreQueryFilters().AsNoTracking()
                .Where(t => t.Id == shiftTypeId && t.MoleculeId != null)
                .Select(t => new { MoleculeId = t.MoleculeId!.Value, t.JobTypeId })
                .FirstOrDefaultAsync();
            if (type is null)
                return;
            foreach (var group in await GroupsForShiftTypeAsync(type.MoleculeId, type.JobTypeId))
                await SendAsync(group, new CalendarAssignmentChangedEvent(0, null, null, default, shiftTypeId, string.Empty, changeType));
        }
        catch (Exception ex)
        {
            LogShiftTypeFailed(_logger, ex, shiftTypeId);
        }
    }

    /// <inheritdoc/>
    public async Task NotifyPersonAsync(int userId, DateOnly date, string changeType)
    {
        if (userId <= 0)
            return;
        try
        {
            // SECURITY-AUDITED: SAFE - one user by explicit id; only the molecule id of their HOME desk and their job type are
            // selected, nothing about the person. Company carries no tenant filter.
            var home = await (from u in _db.Users.IgnoreQueryFilters().AsNoTracking()
                              where u.Id == userId
                              join c in _db.Companies.AsNoTracking() on u.CompanyId equals c.Id
                              where c.MoleculeId != null
                              select new { MoleculeId = c.MoleculeId!.Value, u.JobTypeId }).FirstOrDefaultAsync();
            if (home is null)
                return;
            await SendPersonAsync(userId, home.MoleculeId, home.JobTypeId, date, changeType);
        }
        catch (Exception ex)
        {
            LogPersonFailed(_logger, ex, userId);
        }
    }

    /// <inheritdoc/>
    public async Task NotifyPersonAtAsync(int userId, int moleculeId, int? jobTypeId, DateOnly date, string changeType)
    {
        if (userId <= 0 || moleculeId <= 0)
            return;
        try
        {
            await SendPersonAsync(userId, moleculeId, jobTypeId, date, changeType);
        }
        catch (Exception ex)
        {
            LogPersonFailed(_logger, ex, userId);
        }
    }

    /// <inheritdoc/>
    public async Task NotifyTabsAsync(int moleculeId, int? jobTypeId, int? tabId, string changeType)
    {
        if (moleculeId <= 0)
            return;
        var group = CalendarGroups.Shifts(moleculeId, jobTypeId);
        try
        {
            await _notifications.NotifyTabsChangedAsync(group, new CalendarTabsChangedEvent(moleculeId, jobTypeId, tabId, changeType));
        }
        catch (Exception ex)
        {
            LogTabsFailed(_logger, ex, group);
        }
    }

    /// <inheritdoc/>
    public Task NotifyOtherCalendarsOfInstancesAsync(IReadOnlyCollection<int> shiftInstanceIds, int? userId, string changeType)
        => Task.CompletedTask;   // FX-2 round 2 scaffold (RED): wired in the GREEN commit

    /// <inheritdoc/>
    public Task NotifyDeskAsync(int companyId, DateOnly date, string changeType)
        => Task.CompletedTask;   // FX-2 round 2 scaffold (RED): wired in the GREEN commit

    private async Task SendPersonAsync(int userId, int moleculeId, int? jobTypeId, DateOnly date, string changeType)
    {
        // The person is a row of their job type's calendar and of the molecule's Tech (job-type-less) calendar.
        var groups = new List<string>();
        if (jobTypeId.HasValue)
            groups.Add(CalendarGroups.Shifts(moleculeId, jobTypeId));
        groups.Add(CalendarGroups.Shifts(moleculeId, null));
        foreach (var group in groups.Distinct())
            await SendAsync(group, new CalendarAssignmentChangedEvent(0, userId, null, date, 0, string.Empty, changeType));
    }

    /// <summary>The Shifts groups that render a shift type of <paramref name="moleculeId"/>: its own calendar when it has a job type;
    /// otherwise the job-type-less calendar plus every job-type calendar of the molecule that has people.</summary>
    private async Task<List<string>> GroupsForShiftTypeAsync(int moleculeId, int? jobTypeId)
    {
        if (jobTypeId.HasValue)
            return new List<string> { CalendarGroups.Shifts(moleculeId, jobTypeId) };

        // SECURITY-AUDITED: SAFE - the people of ONE molecule's desks (the same roster rule the Shifts page uses); only their
        // distinct job type ids are selected.
        var jobTypes = await ShiftCalendarQueries
            .UsersForCalendar(_db.Users.IgnoreQueryFilters().AsNoTracking(), _db.Companies.AsNoTracking(), moleculeId, null)
            .Where(u => u.JobTypeId != null)
            .Select(u => u.JobTypeId!.Value)
            .Distinct()
            .ToListAsync();

        var groups = new List<string> { CalendarGroups.Shifts(moleculeId, null) };
        groups.AddRange(jobTypes.OrderBy(j => j).Select(j => CalendarGroups.Shifts(moleculeId, j)));
        return groups;
    }

    private async Task SendAsync(string group, CalendarAssignmentChangedEvent evt)
    {
        try
        {
            await _notifications.NotifyAssignmentChangedAsync(group, evt);
        }
        catch (Exception ex)
        {
            // One dead send must not stop the other groups of the same write.
            LogSendFailed(_logger, ex, group);
        }
    }

    [LoggerMessage(EventId = 19420, Level = LogLevel.Warning,
        Message = "AssignmentChanged broadcast to {Group} failed; the write is stored and peers recover through the page refresh")]
    private static partial void LogSendFailed(ILogger logger, Exception ex, string group);

    [LoggerMessage(EventId = 19421, Level = LogLevel.Warning,
        Message = "Resolving the Shifts groups of changed shift instances failed; no event is sent for them")]
    private static partial void LogInstancesFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 19422, Level = LogLevel.Warning,
        Message = "Resolving the Shifts groups of shift type {ShiftTypeId} failed; no event is sent for it")]
    private static partial void LogShiftTypeFailed(ILogger logger, Exception ex, int shiftTypeId);

    [LoggerMessage(EventId = 19424, Level = LogLevel.Warning,
        Message = "TabsChanged broadcast to {Group} failed; the write is stored and peers recover through the page refresh")]
    private static partial void LogTabsFailed(ILogger logger, Exception ex, string group);

    [LoggerMessage(EventId = 19423, Level = LogLevel.Warning,
        Message = "Resolving the Shifts groups of user {UserId} failed; no event is sent for it")]
    private static partial void LogPersonFailed(ILogger logger, Exception ex, int userId);
}
