using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// <see cref="IAssignmentDetailsService"/>. Per calendar kind it answers exactly the chips that kind draws — through
/// the SAME shared predicates the grids and the anchor validator use, so a chip that renders resolves and a row that
/// does not render never does:
/// <list type="bullet">
/// <item><b>Shifts</b> (a level of a calendar, incl. a tab): a shift assignment by id when its slot is on the level —
/// <see cref="ShiftCalendarQueries.AssignmentsForCalendar"/> (what the page reads) and a ShiftSlot the
/// <see cref="ICalendarAnchorValidator"/> accepts (the page's shift types, and the tab's own); by (user, date) for a
/// person on the level's roster (PersonDay accepted: roster, tab cross-over rows). A chore or a duty by (user, date)
/// for such a person — the overlay chips of By Person: chores through <see cref="ShiftCalendarQueries.ChoresOfMolecule"/>
/// (the molecule's, legacy desk-stamped ones included), duties of the person. Never a chore or duty by id here.</item>
/// <item><b>Chores</b>: a chore by id with the page's own rule (its molecule, not canceled); a shift or a duty by
/// (user, date) for a person on the Chores roster — a commitment of the molecule
/// (<see cref="ShiftCalendarQueries.ShiftTypesOfMolecule"/>) or a HOME row, which the page lists whatever its type's
/// molecule. Never a shift or duty by id, never a chore by (user, date): a chore chip has its own id.</item>
/// <item><b>On-Duty</b>: a duty by id when it is not canceled, its type is valid
/// (<see cref="AnnotationAnchorKind.DutySlot"/> accepted) and its assignee's desk belongs to the area (the page's own
/// filter). Nothing by (user, date): a duty chip there has its own id.</item>
/// <item><b>Overview</b> and the <b>Team</b> projection of it: a person's shift, chore or duty on the day, by (user, date), only what the
/// cell already draws (see <c>ForOverviewAsync</c>). On a Team projection (TM-01) the person must also be one the Team page lists
/// (<see cref="ITeamProjectionRoster.HidesPersonAsync"/>): a hidden or unknown person is the same not-found, and a service built
/// without the roster answers nothing for a projection.</item>
/// </list>
/// Reads never write; every <c>IgnoreQueryFilters()</c> is re-scoped by the calendar's own predicate or by one
/// explicit id, because a molecule's assignments, chores and people span desks the request's tenant filter would hide.
/// </summary>
public sealed class AssignmentDetailsService : IAssignmentDetailsService
{
    private readonly AppDbContext _db;
    private readonly ICalendarAnchorValidator _validator;
    private readonly ITenantResolver _tenant;
    private readonly ICompanyLocalizationService _names;
    private readonly IStringLocalizer<SharedResources> _localizer;

    private readonly ITeamProjectionRoster? _teamRoster;

    public AssignmentDetailsService(AppDbContext db, ICalendarAnchorValidator validator, ITenantResolver tenant,
        ICompanyLocalizationService names, IStringLocalizer<SharedResources> localizer, ITeamProjectionRoster? teamRoster = null)
    {
        _db = db;
        _validator = validator;
        _tenant = tenant;
        _names = names;
        _localizer = localizer;
        _teamRoster = teamRoster;
    }

    /// <inheritdoc/>
    public async Task<AssignmentDetailsResult> GetAsync(string type, int? id, int? userId, DateOnly? date,
        CalendarContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        // The request's own shape comes first and looks at no data.
        if (!AssignmentDetailsTypes.IsKnown(type))
            return AssignmentDetailsResult.BadRequest;
        var byId = id.HasValue;
        var byCell = userId.HasValue || date.HasValue;
        if (byId == byCell)
            return AssignmentDetailsResult.BadRequest; // neither selector, or both
        if (byId && id!.Value <= 0)
            return AssignmentDetailsResult.BadRequest;
        if (byCell && !(userId is > 0 && date.HasValue))
            return AssignmentDetailsResult.BadRequest;

        if (!ctx.CanView)
            return AssignmentDetailsResult.NotFound;

        var calendar = ctx.Ref;
        return calendar.Kind switch
        {
            AnnotationCalendarKind.Shifts => await ForShiftsAsync(calendar, type, id, userId, date),
            AnnotationCalendarKind.Chores => await ForChoresAsync(calendar, type, id, userId, date),
            AnnotationCalendarKind.OnDuty => await ForOnDutyAsync(calendar, type, id),
            AnnotationCalendarKind.Overview => await ForOverviewAsync(ctx, calendar, type, id, userId, date),
            _ => AssignmentDetailsResult.NotFound
        };
    }

    // ---- Overview (OV-01) ------------------------------------------------------------------------------------------

    /// <summary>
    /// The chips of an Overview cell. An Overview chip has no id of its own (the page builder draws it with id 0), so
    /// only the cell selector answers. The person must be a person of the desk's Overview (the validator's PersonDay
    /// rule: a Standard account whose home desk is the calendar's desk), and what is answered is what
    /// <see cref="OverviewCalendarBuilder"/> draws in that cell: the desk-stamped shift assignments the person holds
    /// (as assignee or trainee), their chores and their duties of that day.
    /// A Team projection (another desk's Overview seen through the Team page, TM-01) answers the same minimal details, but only
    /// for a person the Team page lists (the SEC-1 roster gate); a hidden or unknown person is the same not-found.
    /// <para>Fix round 1 (Important 1): an Overview answer carries ONLY what the cell already draws — the chip's name
    /// (the shift type's name, the chore type's name or else the chore's title, the duty type's name), the day, the
    /// person of the cell, and the hours of a HOME chip. Never the note, the chore's own title beside a type, the chore
    /// or shift hours, or the other person of a trainee pairing: those belong to the source calendar (a chore another
    /// molecule stamped, a shift of a job-type calendar), which the Overview viewer may not be able to open. This
    /// service is handed a resolved context, not a viewer, so it has no check of the source calendar to reuse; the rule
    /// is therefore the same for everybody.</para>
    /// </summary>
    private async Task<AssignmentDetailsResult> ForOverviewAsync(CalendarContext ctx, CalendarRef calendar, string type,
        int? id, int? userId, DateOnly? date)
    {
        if (id.HasValue || calendar.DeskCompanyId is not int deskId)
            return AssignmentDetailsResult.NotFound;
        if (ctx.ReadOnlyReason == CalendarReadOnlyReason.TeamProjection)
        {
            // TM-01 (SEC-1): the chips of a Team projection open for the people the Team page lists, and for nobody else (a hidden
            // person is answered as an unknown id). Without the roster gate there is nothing to decide with: nothing opens.
            if (_teamRoster is null || userId is not int viewed || await _teamRoster.HidesPersonAsync(ctx, calendar, viewed))
                return AssignmentDetailsResult.NotFound;
        }
        var person = userId!.Value;
        var day = date!.Value;
        if (!await IsPersonOfTheLevelAsync(calendar, person, day))
            return AssignmentDetailsResult.NotFound;

        switch (type)
        {
            case AssignmentDetailsTypes.Shift:
                // SECURITY-AUDITED: SAFE — one person of the desk (checked above) and one day, re-scoped to the
                // assignments stamped with the calendar's desk: the Overview page's own read
                // (OverviewCalendarBuilder.LoadShiftsAsync). The tenant filter is lifted only because a shared HOME
                // instance may carry another desk's stamp, which the filtered join would drop.
                var assignments = await _db.ShiftAssignments.IgnoreQueryFilters()
                    .Where(sa => sa.CompanyId == deskId
                        && (sa.UserId == person || sa.TraineeUserId == person)
                        && sa.ShiftInstance.WorkDate == day)
                    .Include(sa => sa.User)
                    .Include(sa => sa.Trainee)
                    .Include(sa => sa.ShiftInstance).ThenInclude(si => si.ShiftType)
                    .AsNoTracking()
                    .ToListAsync();
                var cell = PersonDayOf(calendar, person, day);
                var items = new List<AssignmentDetailsItem>();
                foreach (var assignment in assignments.OrderBy(a => a.ShiftInstance.ShiftType.Start).ThenBy(a => a.Id))
                {
                    var full = await ShiftItemAsync(assignment, cell);
                    // ShiftType.IsHome is [NotMapped]: evaluated on the loaded entity, as the page builder does.
                    var isHome = assignment.ShiftInstance.ShiftType.IsHome;
                    // The chip sits in the cell's person's row: as the assignee, or as the trainee ("… (Trainee)").
                    var asTrainee = assignment.UserId != person;
                    items.Add(full with
                    {
                        Id = 0,
                        Title = asTrainee ? $"{full.Title} ({_localizer["Trainee"].Value})" : full.Title,
                        StartTime = isHome ? full.StartTime : null,
                        EndTime = isHome ? full.EndTime : null,
                        AssigneeName = asTrainee ? NameOf(assignment.Trainee) : full.AssigneeName,
                        TraineeName = null,
                        Note = null
                    });
                }
                return AssignmentDetailsResult.Found(items);

            case AssignmentDetailsTypes.Chore:
                // SECURITY-AUDITED: SAFE — one person of the desk (checked above) and one day; the Overview page shows
                // this person's chores whatever desk stamped them (OverviewCalendarBuilder.LoadChoresAsync, EVT-03).
                var chores = await _db.Chores.IgnoreQueryFilters()
                    .Where(c => c.UserId == person && c.Date == day && c.CanceledAt == null)
                    .Include(c => c.User)
                    .Include(c => c.ChoreType)
                    .AsNoTracking()
                    .ToListAsync();
                // The chip draws the chore type's name, or the chore's title when it has no type.
                return AssignmentDetailsResult.Found(ChoreItems(chores, calendar)
                    .Select(i => i with { Id = 0, Title = i.TypeName ?? i.Title, TypeName = null, StartTime = null, EndTime = null, Note = null })
                    .ToList());

            default:
                var duties = await DutiesOfThePersonAsync(calendar, person, day);
                return duties.Status != AssignmentDetailsStatus.Ok
                    ? duties
                    : AssignmentDetailsResult.Found(duties.Items.Select(i => i with { Id = 0, Note = null }).ToList());
        }
    }

    // ---- Shifts ----------------------------------------------------------------------------------------------------

    private async Task<AssignmentDetailsResult> ForShiftsAsync(CalendarRef calendar, string type, int? id, int? userId,
        DateOnly? date)
    {
        switch (type)
        {
            case AssignmentDetailsTypes.Shift:
                return id.HasValue
                    ? await ShiftOfTheLevelByIdAsync(calendar, id.Value)
                    : await ShiftsOfThePersonAsync(calendar, userId!.Value, date!.Value, onlyMoleculeCommitments: false);

            case AssignmentDetailsTypes.Chore when !id.HasValue:
                if (!await IsPersonOfTheLevelAsync(calendar, userId!.Value, date!.Value))
                    return AssignmentDetailsResult.NotFound;
                // The molecule's chores, a legacy chore stamped with a desk of the molecule included: the rule of
                // the overlay badges on this calendar (EVT-01).
                // SECURITY-AUDITED: SAFE — one person and one day, re-scoped to the calendar's molecule by
                // ShiftCalendarQueries.ChoresOfMolecule; chores span the molecule's desks, which the request's desk
                // filter would hide.
                var chores = await ShiftCalendarQueries
                    .ChoresOfMolecule(_db.Chores.IgnoreQueryFilters(), _db.Companies, calendar.MoleculeId!.Value)
                    .Where(c => c.UserId == userId!.Value && c.Date == date!.Value && c.CanceledAt == null)
                    .Include(c => c.User)
                    .Include(c => c.ChoreType)
                    .AsNoTracking()
                    .ToListAsync();
                return AssignmentDetailsResult.Found(ChoreItems(chores, calendar));

            case AssignmentDetailsTypes.Duty when !id.HasValue:
                return await DutiesOfThePersonAsync(calendar, userId!.Value, date!.Value);

            default:
                return AssignmentDetailsResult.NotFound; // a chore or duty chip on Shifts has no id of its own
        }
    }

    private async Task<AssignmentDetailsResult> ShiftOfTheLevelByIdAsync(CalendarRef calendar, int id)
    {
        // SECURITY-AUDITED: SAFE — one explicit assignment id, re-scoped to the calendar's assignments (molecule +
        // job type) by ShiftCalendarQueries.AssignmentsForCalendar, the page's own read; the request's desk filter
        // must not hide a colleague's assignment of the molecule.
        var assignment = await ShiftCalendarQueries
            .AssignmentsForCalendar(_db.ShiftAssignments.IgnoreQueryFilters(), calendar.MoleculeId!.Value, calendar.JobTypeId)
            .Where(sa => sa.Id == id && sa.UserId != null)
            .Include(sa => sa.User)
            .Include(sa => sa.Trainee)
            .Include(sa => sa.ShiftInstance).ThenInclude(si => si.ShiftType)
            .AsNoTracking()
            .FirstOrDefaultAsync();
        if (assignment is null)
            return AssignmentDetailsResult.NotFound;

        var instance = assignment.ShiftInstance;
        var slot = new CellAnchor(calendar, AnnotationAnchorKind.ShiftSlot, instance.WorkDate, instance.ShiftTypeId);
        if (!(await _validator.ValidateAsync(slot)).Ok)
            return AssignmentDetailsResult.NotFound; // not a row of this level (job type, tab, inactive tab)

        return AssignmentDetailsResult.Found(new[] { await ShiftItemAsync(assignment, slot) });
    }

    /// <summary>The person's shift assignments of one day on the level (<paramref name="onlyMoleculeCommitments"/>
    /// false: By Person's own rows) or, on Chores, the commitments and HOME rows the grid shows.</summary>
    private async Task<AssignmentDetailsResult> ShiftsOfThePersonAsync(CalendarRef calendar, int userId, DateOnly date,
        bool onlyMoleculeCommitments)
    {
        if (!await IsPersonOfTheLevelAsync(calendar, userId, date))
            return AssignmentDetailsResult.NotFound;

        var moleculeId = calendar.MoleculeId!.Value;
        List<ShiftAssignment> assignments;
        if (onlyMoleculeCommitments)
        {
            var areaId = await AreaOfMoleculeAsync(moleculeId);
            var typesOfMolecule = ShiftCalendarQueries.ShiftTypesOfMolecule(_db.ShiftTypes, moleculeId, areaId)
                .Select(st => st.Id);
            // SECURITY-AUDITED: SAFE — one person and one day, a roster member of the calendar's molecule (checked
            // above); their other shifts of that day are what the Chores grid shows as commitments (the molecule's
            // own shift types, the area overlay) and as HOME rows (Chores.LoadHomeShiftsAsync lists every HOME-keyed
            // assignment of its roster whatever the type's molecule).
            assignments = await _db.ShiftAssignments.IgnoreQueryFilters()
                .Where(sa => sa.UserId == userId && sa.ShiftInstance.WorkDate == date
                    && (typesOfMolecule.Contains(sa.ShiftInstance.ShiftTypeId)
                        || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME
                        || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_PM
                        || sa.ShiftInstance.ShiftType.Key == ShiftType.KEY_HOME_AM))
                .Include(sa => sa.User)
                .Include(sa => sa.Trainee)
                .Include(sa => sa.ShiftInstance).ThenInclude(si => si.ShiftType)
                .AsNoTracking()
                .ToListAsync();
        }
        else
        {
            // SECURITY-AUDITED: SAFE — one person and one day, re-scoped to the calendar's assignments by
            // ShiftCalendarQueries.AssignmentsForCalendar; the person may sit on another desk of the molecule.
            assignments = await ShiftCalendarQueries
                .AssignmentsForCalendar(_db.ShiftAssignments.IgnoreQueryFilters(), moleculeId, calendar.JobTypeId)
                .Where(sa => sa.UserId != null && (sa.UserId == userId || sa.TraineeUserId == userId)
                    && sa.ShiftInstance.WorkDate == date)
                .Include(sa => sa.User)
                .Include(sa => sa.Trainee)
                .Include(sa => sa.ShiftInstance).ThenInclude(si => si.ShiftType)
                .AsNoTracking()
                .ToListAsync();

            // Only the rows the level displays (job type, and the tab's own rows): the validator's ShiftSlot rule.
            var shown = new List<ShiftAssignment>();
            var verdicts = new Dictionary<int, bool>();
            foreach (var assignment in assignments)
            {
                var shiftTypeId = assignment.ShiftInstance.ShiftTypeId;
                if (!verdicts.TryGetValue(shiftTypeId, out var onLevel))
                {
                    onLevel = (await _validator.ValidateAsync(
                        new CellAnchor(calendar, AnnotationAnchorKind.ShiftSlot, date, shiftTypeId))).Ok;
                    verdicts[shiftTypeId] = onLevel;
                }
                if (onLevel)
                    shown.Add(assignment);
            }
            assignments = shown;
        }

        var cell = PersonDayOf(calendar, userId, date);
        var items = new List<AssignmentDetailsItem>();
        foreach (var assignment in assignments
                     .OrderBy(a => a.ShiftInstance.ShiftType.Start)
                     .ThenBy(a => a.Id))
        {
            items.Add(await ShiftItemAsync(assignment, cell));
        }
        return AssignmentDetailsResult.Found(items);
    }

    // ---- Chores ----------------------------------------------------------------------------------------------------

    private async Task<AssignmentDetailsResult> ForChoresAsync(CalendarRef calendar, string type, int? id, int? userId,
        DateOnly? date)
    {
        switch (type)
        {
            case AssignmentDetailsTypes.Chore when id.HasValue:
                // The Chores page lists the chores stamped for its molecule (IChoreService.GetChoresForMoleculeAsync:
                // MoleculeId and not canceled); a legacy chore without a molecule is not one of its chips.
                // SECURITY-AUDITED: SAFE — one explicit chore id, re-scoped to the calendar's molecule; chores of the
                // molecule span desks the request's desk filter would hide.
                var chore = await _db.Chores.IgnoreQueryFilters()
                    .Where(c => c.Id == id.Value && c.MoleculeId == calendar.MoleculeId && c.CanceledAt == null)
                    .Include(c => c.User)
                    .Include(c => c.ChoreType)
                    .AsNoTracking()
                    .FirstOrDefaultAsync();
                return chore is null
                    ? AssignmentDetailsResult.NotFound
                    : AssignmentDetailsResult.Found(ChoreItems(new[] { chore }, calendar));

            case AssignmentDetailsTypes.Shift when !id.HasValue:
                return await ShiftsOfThePersonAsync(calendar, userId!.Value, date!.Value, onlyMoleculeCommitments: true);

            case AssignmentDetailsTypes.Duty when !id.HasValue:
                return await DutiesOfThePersonAsync(calendar, userId!.Value, date!.Value);

            default:
                return AssignmentDetailsResult.NotFound;
        }
    }

    // ---- On-Duty ---------------------------------------------------------------------------------------------------

    private async Task<AssignmentDetailsResult> ForOnDutyAsync(CalendarRef calendar, string type, int? id)
    {
        if (type != AssignmentDetailsTypes.Duty || !id.HasValue)
            return AssignmentDetailsResult.NotFound; // a shift or chore never has a chip here; no overlays on On-Duty

        var areaId = calendar.AreaId!.Value;
        // The On-Call page's own filter: duties whose assignee's desk belongs to a molecule of the area.
        var deskIdsOfTheArea = _db.Companies
            .Where(c => c.MoleculeId != null && _db.Molecules.Any(m => m.Id == c.MoleculeId && m.AreaId == areaId))
            .Select(c => c.Id);
        // SECURITY-AUDITED: SAFE — one explicit duty id, re-scoped to the calendar's area through the assignee's home
        // desk (the On-Call page's own rule); a duty is global and its assignee may be on any desk.
        var duty = await _db.OnDuties.IgnoreQueryFilters()
            .Where(o => o.Id == id.Value && o.CanceledAt == null
                && _db.Users.IgnoreQueryFilters().Any(u => u.Id == o.UserId && deskIdsOfTheArea.Contains(u.CompanyId)))
            .Include(o => o.User)
            .AsNoTracking()
            .FirstOrDefaultAsync();
        if (duty is null)
            return AssignmentDetailsResult.NotFound;

        var typeValue = (int)duty.Type;
        var slot = new CellAnchor(calendar, AnnotationAnchorKind.DutySlot, duty.Date, typeValue);
        if (!(await _validator.ValidateAsync(slot)).Ok)
            return AssignmentDetailsResult.NotFound; // a retired or unknown duty type is not a row of the page

        return AssignmentDetailsResult.Found(await DutyItemsAsync(new[] { duty }, _ => slot));
    }

    // ---- shared ----------------------------------------------------------------------------------------------------

    /// <summary>The duties a person has on one day, shown as overlay chips on Shifts (By Person) and Chores.</summary>
    private async Task<AssignmentDetailsResult> DutiesOfThePersonAsync(CalendarRef calendar, int userId, DateOnly date)
    {
        if (!await IsPersonOfTheLevelAsync(calendar, userId, date))
            return AssignmentDetailsResult.NotFound;

        // SECURITY-AUDITED: SAFE — one person and one day, a roster member of the calendar (checked above); an
        // on-duty assignment is global (no tenant filter), so there is nothing a desk filter could add.
        var duties = await _db.OnDuties.IgnoreQueryFilters()
            .Where(o => o.UserId == userId && o.Date == date && o.CanceledAt == null)
            .Include(o => o.User)
            .AsNoTracking()
            .ToListAsync();
        return AssignmentDetailsResult.Found(await DutyItemsAsync(duties, o => PersonDayOf(calendar, o.UserId, o.Date)));
    }

    /// <summary>The person is on the calendar level's roster on that day (the validator's PersonDay rule: the By
    /// Person roster and a tab's cross-over rows on Shifts, the Chores roster on Chores).</summary>
    private async Task<bool> IsPersonOfTheLevelAsync(CalendarRef calendar, int userId, DateOnly date) =>
        (await _validator.ValidateAsync(PersonDayOf(calendar, userId, date))).Ok;

    private static CellAnchor PersonDayOf(CalendarRef calendar, int userId, DateOnly date) =>
        new(calendar, AnnotationAnchorKind.PersonDay, date, userId);

    // Molecule has no tenant query filter.
    private Task<int?> AreaOfMoleculeAsync(int moleculeId) =>
        _db.Molecules.Where(m => m.Id == moleculeId).Select(m => (int?)m.AreaId).FirstOrDefaultAsync();

    private async Task<AssignmentDetailsItem> ShiftItemAsync(ShiftAssignment assignment, CellAnchor anchor)
    {
        var instance = assignment.ShiftInstance;
        var shiftType = instance.ShiftType;
        var title = await _names.ResolveShiftTypeNameAsync(
            shiftType, _tenant.GetCurrentTenantId(), CultureInfo.CurrentUICulture.Name);
        return new AssignmentDetailsItem(
            AssignmentDetailsTypes.Shift,
            assignment.Id,
            title,
            TypeName: null,
            instance.WorkDate,
            shiftType.Start,
            shiftType.End,
            NameOf(assignment.User),
            assignment.Trainee?.DisplayName,
            assignment.Note,
            anchor);
    }

    private List<AssignmentDetailsItem> ChoreItems(IEnumerable<Chore> chores, CalendarRef calendar)
    {
        var isHebrew = IsHebrew();
        return chores
            .OrderBy(c => c.StartTime is null)
            .ThenBy(c => c.StartTime)
            .ThenBy(c => c.Id)
            .Select(c => new AssignmentDetailsItem(
                AssignmentDetailsTypes.Chore,
                c.Id,
                c.Title,
                ChoreTypeName(c.ChoreType, isHebrew),
                c.Date,
                c.StartTime,
                c.EndTime,
                NameOf(c.User),
                TraineeName: null,
                c.Notes,
                PersonDayOf(calendar, c.UserId, c.Date)))
            .ToList();
    }

    private async Task<List<AssignmentDetailsItem>> DutyItemsAsync(IEnumerable<OnDuty> duties,
        Func<OnDuty, CellAnchor> anchorOf)
    {
        var list = duties.OrderBy(o => o.Id).ToList();
        var typeValues = list.Select(o => (int)o.Type).Distinct().ToList();
        // Custom duty types (a retired one still names an overlay chip it once produced).
        var configs = await _db.OnDutyTypeConfigs.AsNoTracking()
            .Where(c => typeValues.Contains(c.TypeValue))
            .ToListAsync();
        var isHebrew = IsHebrew();

        return list.Select(o => new AssignmentDetailsItem(
                AssignmentDetailsTypes.Duty,
                o.Id,
                DutyTypeName((int)o.Type, configs, isHebrew),
                TypeName: null,
                o.Date,
                StartTime: null,
                EndTime: null,
                NameOf(o.User),
                TraineeName: null,
                o.Notes,
                anchorOf(o)))
            .ToList();
    }

    private string DutyTypeName(int typeValue, IReadOnlyCollection<OnDutyTypeConfig> configs, bool isHebrew)
    {
        // The two built-in types are named by the localizer, as the On-Call page's rows are.
        if (typeValue == (int)OnDutyType.Hakam)
            return _localizer["Hakam"].Value;
        if (typeValue == (int)OnDutyType.Lead)
            return _localizer["Lead"].Value;

        var config = configs.FirstOrDefault(c => c.TypeValue == typeValue);
        var name = config is null ? null : isHebrew ? config.NameHe : config.NameEn;
        return string.IsNullOrWhiteSpace(name) ? _localizer["OnDuty"].Value : name;
    }

    private static string? ChoreTypeName(ChoreType? type, bool isHebrew)
    {
        if (type is null)
            return null;
        var name = isHebrew && !string.IsNullOrWhiteSpace(type.NameHe) ? type.NameHe
            : !string.IsNullOrWhiteSpace(type.NameEn) ? type.NameEn
            : type.DisplayName;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private string NameOf(AppUser? user) => user?.DisplayName ?? _localizer["Unknown"].Value;

    private static bool IsHebrew() =>
        string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "he", StringComparison.OrdinalIgnoreCase);
}
