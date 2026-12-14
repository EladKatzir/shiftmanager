using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Services;

/// <inheritdoc cref="IShiftBroadcaster"/>
/// <remarks>
/// <para><b>Always on - for the calendar the write changes.</b> These announcements fix a pre-existing bug (a shift, trainee or leave
/// write that never reached the other open Shifts calendars), so the Shifts calendars they concern (the shift type's own, the
/// job-type calendars a shared type renders on, a person's rows) do not wait for FF_CALENDAR_ANNOTATIONS: every Shifts page already
/// refreshes on <c>AssignmentChanged</c> with the switch off, as it does with it on.</para>
/// <para><b>Overlays: switch on only (FX-2 round 3, ruling R159).</b> The calendars that merely DRAW the data - the Chores calendar,
/// the desk's Overview (and Team) - are told only while FF_CALENDAR_ANNOTATIONS is on: with it off those pages answer any event with an
/// unguarded full reload (a typed note would be lost), with it on they swap in place through <c>CalendarEditGuard</c>.</para>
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
    private readonly IAnnotationFeature _feature;
    private readonly AppDbContext _db;
    private readonly ILogger<ShiftBroadcaster> _logger;

    public ShiftBroadcaster(ICalendarNotificationService notifications, IAnnotationFeature feature, AppDbContext db, ILogger<ShiftBroadcaster> logger)
    {
        _feature = feature ?? throw new ArgumentNullException(nameof(feature));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>R159: the overlay sends (Chores / Overview / Team) wait for the calendar annotations switch.</summary>
    private Task<bool> OverlaysOnAsync() => _feature.IsEnabledAsync();

    private sealed record InstanceRow(int Id, DateOnly WorkDate, int ShiftTypeId, int MoleculeId, int? JobTypeId);

    /// <inheritdoc/>
    public Task NotifyInstancesAsync(IReadOnlyCollection<int> shiftInstanceIds, int? userId, string changeType)
        => NotifyInstancesCoreAsync(shiftInstanceIds, userId, changeType, excludeOwnCalendar: false);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> CaptureMoleculeCalendarsAsync(int moleculeId)
    {
        if (moleculeId <= 0)
            return Array.Empty<string>();
        try
        {
            return await GroupsForShiftTypeAsync(moleculeId, null);
        }
        catch (Exception ex)
        {
            LogMoleculeCaptureFailed(_logger, ex, moleculeId);
            return Array.Empty<string>();
        }
    }

    /// <inheritdoc/>
    public async Task NotifyCalendarGroupsAsync(IReadOnlyCollection<string> groups, string changeType)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var today = DateOnly.FromDateTime(DateTime.Today);
        foreach (var group in groups.Distinct())
            await SendAsync(group, new CalendarAssignmentChangedEvent(0, null, null, today, 0, string.Empty, changeType));
    }

    /// <inheritdoc/>
    public Task NotifyInstancesAndPeopleAsync(IReadOnlyCollection<int> shiftInstanceIds, int? userId, IReadOnlyCollection<int> people, string changeType)
    {
        ArgumentNullException.ThrowIfNull(people);
        return NotifyInstancesCoreAsync(shiftInstanceIds, userId, changeType, excludeOwnCalendar: false, people.Where(p => p > 0).Distinct().ToList());
    }

    /// <inheritdoc/>
    public async Task NotifyPersonRosterAsync(int userId, int? previousJobTypeId, DateOnly date, string changeType)
    {
        if (userId <= 0)
            return;
        try
        {
            var home = (await CalendarHomes.ResolveAsync(_db, new[] { userId })).FirstOrDefault();
            if (home is null)
                return;
            // The person's row of their job type's calendar and of the molecule's job-type-less one ...
            await SendPersonAsync(userId, home.MoleculeId, home.JobTypeId, date, changeType);
            // ... the calendar of the job type they just left (their row is gone from it) ...
            if (previousJobTypeId.HasValue && previousJobTypeId != home.JobTypeId)
                await SendAsync(CalendarGroups.Shifts(home.MoleculeId, previousJobTypeId),
                    new CalendarAssignmentChangedEvent(0, userId, null, date, 0, string.Empty, changeType));
            // ... and the calendars that overlay them (Chores, the desk's Overview / Team).
            await SendOverlaysAsync(new[] { home }, date, changeType);
        }
        catch (Exception ex)
        {
            LogPersonFailed(_logger, ex, userId);
        }
    }

    /// <inheritdoc/>
    public Task NotifyOtherCalendarsOfInstancesAsync(IReadOnlyCollection<int> shiftInstanceIds, IReadOnlyCollection<int> people, string changeType)
    {
        ArgumentNullException.ThrowIfNull(people);
        var distinct = people.Where(p => p > 0).Distinct().ToList();
        return NotifyInstancesCoreAsync(shiftInstanceIds, distinct.Count == 1 ? distinct[0] : null, changeType, excludeOwnCalendar: true, distinct);
    }

    /// <inheritdoc/>
    public async Task NotifyOtherCalendarsOfShiftTypeAsync(int shiftTypeId, DateOnly date, IReadOnlyCollection<int> people, string changeType)
    {
        ArgumentNullException.ThrowIfNull(people);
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
            var own = CalendarGroups.Shifts(type.MoleculeId, type.JobTypeId);
            foreach (var group in (await GroupsForShiftTypeAsync(type.MoleculeId, type.JobTypeId)).Where(g => g != own))
                await SendAsync(group, new CalendarAssignmentChangedEvent(0, null, null, date, shiftTypeId, string.Empty, changeType));
            await SendOverlaysAsync(await CalendarHomes.ResolveAsync(_db, people), date, changeType);
        }
        catch (Exception ex)
        {
            LogShiftTypeFailed(_logger, ex, shiftTypeId);
        }
    }

    private async Task NotifyInstancesCoreAsync(IReadOnlyCollection<int> shiftInstanceIds, int? userId, string changeType, bool excludeOwnCalendar,
        IReadOnlyCollection<int>? extraPeople = null)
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

            // The groups of one (molecule, job type) are looked up once, however many instances share them.
            var groupsOfType = new Dictionary<(int Molecule, int? JobType), List<string>>();
            var byGroup = new Dictionary<string, List<InstanceRow>>();
            foreach (var row in rows)
            {
                if (!groupsOfType.TryGetValue((row.MoleculeId, row.JobTypeId), out var groups))
                    groupsOfType[(row.MoleculeId, row.JobTypeId)] = groups = await GroupsForShiftTypeAsync(row.MoleculeId, row.JobTypeId);
                // The writer already sent the shift type's own calendar itself: the others only.
                var own = CalendarGroups.Shifts(row.MoleculeId, row.JobTypeId);
                foreach (var group in groups)
                {
                    if (excludeOwnCalendar && group == own)
                        continue;
                    if (!byGroup.TryGetValue(group, out var list))
                        byGroup[group] = list = new List<InstanceRow>();
                    list.Add(row);
                }
            }

            foreach (var (group, inGroup) in byGroup)
            {
                var first = inGroup.OrderBy(r => r.WorkDate).ThenBy(r => r.Id).First();
                var single = inGroup.Count == 1;
                await SendAsync(group, new CalendarAssignmentChangedEvent(
                    single ? first.Id : 0, userId, null, first.WorkDate, single ? first.ShiftTypeId : 0, string.Empty, changeType));
            }

            // F1: the calendars that overlay the people of these instances (Chores of their molecule, Overview of their desk) -
            // only while the switch is on (R159); with it off nothing below is read either.
            if (!await OverlaysOnAsync())
                return;
            var people = new HashSet<int>();
            if (userId is > 0)
                people.Add(userId.Value);
            if (extraPeople is not null)
                people.UnionWith(extraPeople.Where(p => p > 0));
            foreach (var chunk in rows.Select(r => r.Id).Chunk(500))
            {
                // SECURITY-AUDITED: SAFE - assignments of explicit instance ids; only the person ids are selected.
                var assigned = await _db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => chunk.Contains(a.ShiftInstanceId))
                    .Select(a => new { a.UserId, a.TraineeUserId }).ToListAsync();
                foreach (var a in assigned)
                {
                    if (a.UserId is > 0) people.Add(a.UserId.Value);
                    if (a.TraineeUserId is > 0) people.Add(a.TraineeUserId.Value);
                }
            }
            await SendOverlaysAsync(await CalendarHomes.ResolveAsync(_db, people), rows.Min(r => r.WorkDate), changeType);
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
                await SendAsync(group, new CalendarAssignmentChangedEvent(0, null, null, DateOnly.FromDateTime(DateTime.Today), shiftTypeId, string.Empty, changeType));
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
            var home = (await CalendarHomes.ResolveAsync(_db, new[] { userId })).FirstOrDefault();
            if (home is null)
                return;
            await SendPersonAsync(userId, home.MoleculeId, home.JobTypeId, date, changeType);
            await SendOverlaysAsync(new[] { home }, date, changeType);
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
            // F1: the person was a row of that molecule's Chores calendar too (their desk's Overview: see NotifyDeskAsync) - an
            // overlay, so only while the switch is on (R159).
            if (await OverlaysOnAsync())
                await SendAsync(CalendarGroups.Chores(moleculeId), new CalendarAssignmentChangedEvent(0, userId, null, date, 0, string.Empty, changeType));
        }
        catch (Exception ex)
        {
            LogPersonFailed(_logger, ex, userId);
        }
    }

    /// <inheritdoc/>
    public async Task NotifyTabChangedAsync(int tabId, string changeType)
    {
        if (tabId <= 0)
            return;
        try
        {
            var tab = await _db.ShiftTabs.AsNoTracking()
                .Where(t => t.Id == tabId)
                .Select(t => new { t.MoleculeId, t.JobTypeId })
                .FirstOrDefaultAsync();
            if (tab is not null)
                await NotifyTabsAsync(tab.MoleculeId, tab.JobTypeId, tabId, changeType);
        }
        catch (Exception ex)
        {
            LogTabReadFailed(_logger, ex, tabId);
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
    public async Task NotifyDeskAsync(int companyId, DateOnly date, string changeType)
    {
        if (companyId <= 0)
            return;
        try
        {
            // The desk's Overview / Team only draws what changed elsewhere: an overlay, switch on only (R159).
            if (await OverlaysOnAsync())
                await SendAsync(CalendarGroups.Overview(companyId), new CalendarAssignmentChangedEvent(0, null, null, date, 0, string.Empty, changeType));
        }
        catch (Exception ex)
        {
            LogCompanyFailed(_logger, ex, companyId);
        }
    }

    /// <inheritdoc/>
    public Task NotifyCompanyCalendarsAsync(int companyId, string changeType) =>
        NotifyCompanyCalendarsAsync(companyId, changeType, choresRosterChanged: false);

    /// <inheritdoc/>
    public async Task NotifyCompanyCalendarsAsync(int companyId, string changeType, bool choresRosterChanged)
    {
        if (companyId <= 0)
            return;
        try
        {
            var moleculeId = await _db.Companies.AsNoTracking()
                .Where(c => c.Id == companyId && c.MoleculeId != null)
                .Select(c => c.MoleculeId)
                .FirstOrDefaultAsync();
            if (moleculeId is null)
                return;
            // The calendars that render a desk's data: the molecule's Shifts calendars (the job-type-less one and every job-type
            // calendar that has people), its Chores calendar and the desk's own Overview / Team. One event each.
            var groups = await GroupsForShiftTypeAsync(moleculeId.Value, null);
            var overlays = await OverlaysOnAsync();   // the Chores calendar and the desk's Overview only draw it: switch on only (R159)
            if (overlays || choresRosterChanged)      // ... unless the desk's people joined the Chores roster (its own data)
                groups.Add(CalendarGroups.Chores(moleculeId.Value));
            if (overlays)
                groups.Add(CalendarGroups.Overview(companyId));
            foreach (var group in groups)
                await SendAsync(group, new CalendarAssignmentChangedEvent(0, null, null, DateOnly.FromDateTime(DateTime.Today), 0, string.Empty, changeType));
        }
        catch (Exception ex)
        {
            LogCompanyFailed(_logger, ex, companyId);
        }
    }

    /// <summary>
    /// F1: what these people's rows render changed, so the calendars that OVERLAY it refresh: the Chores calendar of each home molecule
    /// (leave, shifts and HOME chips on a person's row) and the Overview / Team of each home desk. One <c>AssignmentChanged</c> per
    /// distinct group - the pages answer it with their normal refresh - and never a group outside the people's own molecule and desk.
    /// </summary>
    private async Task SendOverlaysAsync(IReadOnlyCollection<PersonHome> homes, DateOnly date, string changeType)
    {
        if (homes.Count == 0 || !await OverlaysOnAsync())
            return;
        foreach (var inGroup in homes.GroupBy(h => CalendarGroups.Chores(h.MoleculeId)))
            await SendAsync(inGroup.Key, OverlayEvent(inGroup, date, changeType));
        foreach (var inGroup in homes.GroupBy(h => CalendarGroups.Overview(h.CompanyId)))
            await SendAsync(inGroup.Key, OverlayEvent(inGroup, date, changeType));
    }

    private static CalendarAssignmentChangedEvent OverlayEvent(IEnumerable<PersonHome> inGroup, DateOnly date, string changeType)
    {
        var people = inGroup.Select(h => h.UserId).Distinct().ToList();
        return new CalendarAssignmentChangedEvent(0, people.Count == 1 ? people[0] : null, null, date, 0, string.Empty, changeType);
    }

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

    [LoggerMessage(EventId = 19427, Level = LogLevel.Warning,
        Message = "FX-2: reading the calendars of molecule {MoleculeId} before a desk move failed; its Shifts calendars will not be announced.")]
    private static partial void LogMoleculeCaptureFailed(ILogger logger, Exception ex, int moleculeId);

    [LoggerMessage(EventId = 19426, Level = LogLevel.Warning,
        Message = "Reading the calendar of tab {TabId} failed; no TabsChanged is sent for it")]
    private static partial void LogTabReadFailed(ILogger logger, Exception ex, int tabId);

    [LoggerMessage(EventId = 19425, Level = LogLevel.Warning,
        Message = "Resolving the calendars of desk {CompanyId} failed; no event is sent for it")]
    private static partial void LogCompanyFailed(ILogger logger, Exception ex, int companyId);

    [LoggerMessage(EventId = 19424, Level = LogLevel.Warning,
        Message = "TabsChanged broadcast to {Group} failed; the write is stored and peers recover through the page refresh")]
    private static partial void LogTabsFailed(ILogger logger, Exception ex, string group);

    [LoggerMessage(EventId = 19423, Level = LogLevel.Warning,
        Message = "Resolving the Shifts groups of user {UserId} failed; no event is sent for it")]
    private static partial void LogPersonFailed(ILogger logger, Exception ex, int userId);
}
