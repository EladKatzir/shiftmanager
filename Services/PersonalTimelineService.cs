using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Schedule;
using ShiftManager.Models.Support;
using ShiftManager.Resources;

namespace ShiftManager.Services;

/// <inheritdoc />
/// <remarks>
/// Query logic moved verbatim from <c>Pages/My/IndexModel.OnGetAsync</c> (Phase 6 Home-spine merge)
/// so the rich /My timeline and the Home spine share one pipeline. PT-12b: every title, metadata and literal is now in the
/// viewer's language (<c>Timeline_*</c> resx keys, and the shift type named by the company-localization chain for the VIEWED
/// desk); item types, sub-types, ordering and statistics are unchanged.
/// </remarks>
public class PersonalTimelineService : IPersonalTimelineService
{
    private readonly AppDbContext _db;
    private readonly ICompanyLocalizationService _names;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly ITenantResolver _tenantResolver;

    public PersonalTimelineService(AppDbContext db, ICompanyLocalizationService names, IStringLocalizer<SharedResources> localizer, ITenantResolver tenantResolver)
    {
        _db = db;
        _names = names;
        _localizer = localizer;
        _tenantResolver = tenantResolver;
    }

    public async Task<PersonalTimeline> GetTimelineAsync(int userId, DateOnly rangeStart, DateOnly rangeEnd)
    {
        var emptyStats = new StatsData(0, 0, 0, 0, 0, 0, 0, 0);

        // PT-13a: the person being asked about may live on another desk than the one being viewed (a multi-desk member
        // viewing a second desk). A tenant-filtered lookup answers "no such user" and the whole timeline came back empty.
        // SECURITY-AUDITED: IgnoreQueryFilters SAFE - bounded by the caller-supplied person id (the callers pass the
        // signed-in user's own id); the user row only decides whether trainee shadowing applies, nothing of it is returned.
        var currentUser = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == userId);
        if (currentUser == null)
            return new PersonalTimeline(new List<TimelineItem>(), emptyStats);

        var items = new List<TimelineItem>();

        // 1. Shifts (the user's own assignments). PT-13a (PD-1): read by the PERSON (any desk's instance), never through the
        // viewed desk's tenant filter on the instance - ShiftInstance.CompanyId is provenance, not ownership. The
        // IgnoreQueryFilters of PersonShiftQueries is query-wide, so the joins below are unfiltered too.
        var shifts = await (from a in PersonShiftQueries.AssignmentsOf(_db, userId)
                            join si in _db.ShiftInstances on a.ShiftInstanceId equals si.Id
                            join st in _db.ShiftTypes on si.ShiftTypeId equals st.Id
                            join t in _db.Users on a.TraineeUserId equals t.Id into traineeJoin
                            from trainee in traineeJoin.DefaultIfEmpty()
                            where si.WorkDate >= rangeStart && si.WorkDate <= rangeEnd
                            select new
                            {
                                si.Id,
                                si.WorkDate,
                                ShiftType = st,
                                TraineeName = trainee != null ? trainee.DisplayName : null,
                                InstanceName = si.Name
                            }).ToListAsync();

        // PT-12b: each distinct shift type is named once, for the VIEWED desk (an override a desk set is read under that desk's
        // tenant; the instance's stamp is provenance) and in the viewer's language.
        var viewerDesk = _tenantResolver.GetCurrentTenantId();
        var culture = CultureInfo.CurrentUICulture.Name;
        var typeNames = new Dictionary<int, string>();

        foreach (var shift in shifts)
        {
            var type = shift.ShiftType;
            var hours = TimeHelpers.Hours(type);
            var title = string.IsNullOrEmpty(shift.InstanceName)
                ? await NameOfAsync(typeNames, type, viewerDesk, culture)
                : shift.InstanceName;
            var timeRange = $"{type.Start:HH:mm} - {type.End:HH:mm}";
            var metadata = shift.TraineeName != null
                ? Localized("Timeline_Training", shift.TraineeName)
                : Localized("Timeline_Hours", hours);

            items.Add(new TimelineItem(
                shift.Id, ItemType.Shift, shift.WorkDate, null,
                Localized("Timeline_ShiftTitle", title), timeRange, metadata, false, hours));
        }

        // Trainees also see the shifts they shadow.
        if (currentUser.Role == UserRole.Trainee)
        {
            var shadowingShifts = await (from a in PersonShiftQueries.ShadowingOf(_db, userId)
                                         join si in _db.ShiftInstances on a.ShiftInstanceId equals si.Id
                                         join st in _db.ShiftTypes on si.ShiftTypeId equals st.Id
                                         join u in _db.Users on a.UserId equals u.Id
                                         where si.WorkDate >= rangeStart && si.WorkDate <= rangeEnd
                                         select new
                                         {
                                             si.Id,
                                             si.WorkDate,
                                             ShiftType = st,
                                             EmployeeName = u.DisplayName,
                                             InstanceName = si.Name
                                         }).ToListAsync();

            foreach (var shadow in shadowingShifts)
            {
                var type = shadow.ShiftType;
                var hours = TimeHelpers.Hours(type);
                var title = string.IsNullOrEmpty(shadow.InstanceName)
                    ? await NameOfAsync(typeNames, type, viewerDesk, culture)
                    : shadow.InstanceName;
                var timeRange = $"{type.Start:HH:mm} - {type.End:HH:mm}";

                items.Add(new TimelineItem(
                    shadow.Id, ItemType.Shift, shadow.WorkDate, null,
                    Localized("Timeline_ShiftTitleShadowing", title), timeRange, Localized("Timeline_Shadowing", shadow.EmployeeName),
                    false, hours, "shadowing"));
            }
        }

        // 2. Vacations (approved only).
        var vacations = await _db.TimeOffRequests
            .Where(r => r.UserId == userId &&
                        r.Status == RequestStatus.Approved &&
                        r.EndDate >= rangeStart &&
                        r.StartDate <= rangeEnd)
            .ToListAsync();

        foreach (var vacation in vacations)
        {
            var days = (vacation.EndDate.DayNumber - vacation.StartDate.DayNumber) + 1;
            var typeLabel = vacation.Type switch
            {
                TimeOffType.Vacation => Localized("Timeline_Vacation"),
                TimeOffType.DayAt => string.IsNullOrWhiteSpace(vacation.Label) ? Localized("Timeline_Day") : Localized("Timeline_DayLabel", vacation.Label.Trim()),
                _ => Localized("Timeline_After")
            };
            var metadata = days == 1 ? Localized("Timeline_OneDay") : Localized("Timeline_Days", days);

            items.Add(new TimelineItem(
                vacation.Id, ItemType.Vacation, vacation.StartDate, vacation.EndDate,
                typeLabel, null, metadata, false, 0, vacation.Type.ToString()));
        }

        // 3. On-Duty (active only).
        var onDuties = await _db.OnDuties
            .Where(od => od.UserId == userId &&
                         od.CanceledAt == null &&
                         od.Date >= rangeStart &&
                         od.Date <= rangeEnd)
            .ToListAsync();

        foreach (var onDuty in onDuties)
        {
            var typeLabel = onDuty.Type == OnDutyType.Hakam ? Localized("Timeline_OnDutyHakam") : Localized("Timeline_OnDutyLead");
            var metadata = !string.IsNullOrEmpty(onDuty.Notes) ? onDuty.Notes : null;

            items.Add(new TimelineItem(
                onDuty.Id, ItemType.OnDuty, onDuty.Date, null,
                typeLabel, null, metadata, false, 0, onDuty.Type.ToString()));
        }

        // 4. Chores (active only).
        var chores = await _db.Chores
            .Where(c => c.UserId == userId &&
                        c.CanceledAt == null &&
                        c.Date >= rangeStart &&
                        c.Date <= rangeEnd)
            .ToListAsync();

        foreach (var chore in chores)
        {
            items.Add(new TimelineItem(
                chore.Id, ItemType.Chore, chore.Date, null,
                Localized("Timeline_Chore", chore.Title), null, chore.Notes, false, 0, null));
        }

        // Conflict detection — items sharing a date.
        var itemsByDate = items.GroupBy(i => i.Date).Where(g => g.Count() > 1).ToList();
        if (itemsByDate.Any())
        {
            var conflictDates = itemsByDate.Select(g => g.Key).ToHashSet();
            items = items.Select(item => item with { HasConflict = conflictDates.Contains(item.Date) }).ToList();
        }

        var ordered = items.OrderBy(i => i.Date).ToList();

        var vacationItems = ordered.Where(i => i.Type == ItemType.Vacation).ToList();
        var onDutyItems = ordered.Where(i => i.Type == ItemType.OnDuty).ToList();
        var shiftItems = ordered.Where(i => i.Type == ItemType.Shift).ToList();
        var choreItems = ordered.Where(i => i.Type == ItemType.Chore).ToList();

        var stats = new StatsData(
            vacationItems.Count, vacationItems.Sum(i => i.Hours),
            onDutyItems.Count, onDutyItems.Sum(i => i.Hours),
            shiftItems.Count, shiftItems.Sum(i => i.Hours),
            choreItems.Count, choreItems.Sum(i => i.Hours));

        return new PersonalTimeline(ordered, stats);
    }

    /// <summary>One resolution per distinct shift type per request (the resolver may read overrides from the database).</summary>
    private async Task<string> NameOfAsync(Dictionary<int, string> cache, ShiftType type, int viewerDesk, string culture)
    {
        if (!cache.TryGetValue(type.Id, out var name))
            cache[type.Id] = name = await _names.ResolveShiftTypeNameAsync(type, viewerDesk, culture);
        return name;
    }

    /// <summary>A <c>Timeline_*</c> resx string in the viewer's culture, with its format arguments.</summary>
    private string Localized(string key, params object[] args)
        => args.Length == 0 ? _localizer[key].Value : string.Format(CultureInfo.CurrentCulture, _localizer[key].Value, args);
}
