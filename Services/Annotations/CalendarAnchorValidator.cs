using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Support;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// <see cref="ICalendarAnchorValidator"/>. Order: the calendar exists (<see cref="CalendarLookup"/>; an inactive tab
/// takes no writes) → the anchor kind belongs to the calendar kind → the date window → the target is a row of the
/// level's view:
/// <list type="bullet">
/// <item>ShiftSlot: a shift type of <see cref="ShiftCalendarQueries.ShiftTypesForCalendar"/> (the Shifts page's own
/// predicate); on a tab also one of <see cref="ShiftCalendarQueries.ShiftTypeIdsOnTab"/> over
/// <see cref="IShiftTabService.GetShiftTypeTabMapAsync"/> (the page's tab view).</item>
/// <item>PersonDay on Shifts: <see cref="ShiftCalendarQueries.UsersForCalendar"/> (the By Person roster); on a tab
/// also <see cref="ShiftCalendarQueries.IsOnTabRoster"/> with a cross-over row from
/// <see cref="ShiftCalendarQueries.AssignmentsForCalendar"/> within <see cref="CrossOverWindowDays"/> (R90).</item>
/// <item>PersonDay on Chores: the Chores roster (mirrors Chores.cshtml.cs:472-496). On Overview: the subject's home
/// desk is the calendar's desk (else Forbidden) and a Standard account (mirrors Overview.cshtml.cs:203-229; inactive
/// people count, as the page lists them under its "inactive" filter).</item>
/// <item>DutySlot: <see cref="IOnDutyService.IsValidDutyTypeAsync"/> (built-in or an active OnDutyTypeConfig).</item>
/// </list>
/// </summary>
public sealed class CalendarAnchorValidator : ICalendarAnchorValidator
{
    /// <summary>The first date an annotation may sit on.</summary>
    public static readonly DateOnly MinDate = new(2000, 1, 1);

    /// <summary>The last date an annotation may sit on is today plus this many years (today from the injected
    /// <see cref="TimeProvider"/>).</summary>
    public const int MaxYearsAhead = 2;

    /// <summary>
    /// R90: a person outside a tab's desks is on the tab's roster on day D when they have a live assignment within
    /// D ± this many days on a shift type the tab shows. That is exactly the union of the Shifts views that can show
    /// (person, D): week and next-7 span 7 days, 2-weeks 14, month the days of StartDate's month (at most 31), and
    /// StartDate is free (Shifts.cshtml.cs:424-469, CalculateDateRange) — every such view starts in D-30..D and ends
    /// by D+30.
    /// </summary>
    public const int CrossOverWindowDays = 30;

    private readonly AppDbContext _db;
    private readonly IJobTypeService _jobTypeService;
    private readonly IShiftTabService _tabService;
    private readonly IOnDutyService _onDutyService;
    private readonly TimeProvider _timeProvider;

    public CalendarAnchorValidator(AppDbContext db, IJobTypeService jobTypeService, IShiftTabService tabService,
        IOnDutyService onDutyService, TimeProvider timeProvider)
    {
        _db = db;
        _jobTypeService = jobTypeService;
        _tabService = tabService;
        _onDutyService = onDutyService;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc/>
    public async Task<AnchorValidationResult> ValidateAsync(CellAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        var calendar = anchor.Calendar;

        var facts = await CalendarLookup.FindAsync(_db, _jobTypeService, calendar);
        switch (facts.Status)
        {
            case CalendarLookupStatus.Found:
                break;
            case CalendarLookupStatus.JobTypeMismatch:
                return Invalid(AnchorRejection.JobTypeMismatch);
            case CalendarLookupStatus.TabNotOnCalendar:
                return Invalid(AnchorRejection.TabNotOnCalendar);
            default:
                return AnchorValidationResult.Refused(AnchorValidationError.NotFound, AnchorRejection.CalendarNotFound);
        }
        if (calendar.TabId.HasValue && !facts.TabActive)
            return Invalid(AnchorRejection.TabInactive);

        if (!IsAnchorKindOf(calendar.Kind, anchor.Kind))
            return Invalid(AnchorRejection.AnchorKindNotAllowed);
        if (anchor.Kind == AnnotationAnchorKind.DateHeader && anchor.TargetId != 0)
            return Invalid(AnchorRejection.HeaderTargetNotZero);

        var today = DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);
        if (anchor.Date < MinDate || anchor.Date > today.AddYears(MaxYearsAhead))
            return Invalid(AnchorRejection.DateOutOfRange);

        return anchor.Kind switch
        {
            AnnotationAnchorKind.ShiftSlot => await ValidateShiftSlotAsync(calendar, facts, anchor.TargetId),
            AnnotationAnchorKind.PersonDay => await ValidatePersonDayAsync(calendar, anchor),
            AnnotationAnchorKind.DutySlot => await _onDutyService.IsValidDutyTypeAsync(anchor.TargetId)
                ? AnchorValidationResult.Valid()
                : Invalid(AnchorRejection.DutyTypeUnknown),
            _ => AnchorValidationResult.Valid() // DateHeader
        };
    }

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

    private async Task<AnchorValidationResult> ValidateShiftSlotAsync(CalendarRef calendar, CalendarFacts facts,
        int shiftTypeId)
    {
        var moleculeId = calendar.MoleculeId!.Value;
        // ShiftType has no tenant query filter.
        var onCalendar = await ShiftCalendarQueries
            .ShiftTypesForCalendar(_db.ShiftTypes, moleculeId, facts.AreaId, calendar.JobTypeId)
            .AnyAsync(st => st.Id == shiftTypeId);
        if (!onCalendar)
            return Invalid(AnchorRejection.ShiftTypeNotOnCalendar);

        if (calendar.TabId is int tabId && !(await ShiftTypeIdsOnTabAsync(calendar, tabId)).Contains(shiftTypeId))
            return Invalid(AnchorRejection.ShiftTypeNotOnTab);

        return AnchorValidationResult.Valid();
    }

    private async Task<AnchorValidationResult> ValidatePersonDayAsync(CalendarRef calendar, CellAnchor anchor)
    {
        // SECURITY-AUDITED: SAFE — reads (Id, CompanyId, AccountType) of the one user the anchor names. Every roster
        // spans desks (the molecule's, or the Overview desk that may not be the request's), so the tenant filter of
        // the request's desk must not hide the subject; each roster below re-scopes by molecule or desk.
        var subject = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.Id == anchor.TargetId)
            .Select(u => new { u.Id, u.CompanyId, u.AccountType })
            .FirstOrDefaultAsync();
        if (subject is null)
            return Invalid(AnchorRejection.SubjectNotInRoster);

        bool inRoster;
        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
                inRoster = await IsOnShiftsRosterAsync(calendar, anchor.Date, subject.Id, subject.CompanyId);
                break;

            case AnnotationCalendarKind.Chores:
            {
                var moleculeId = calendar.MoleculeId!.Value;
                // Chores.cshtml.cs:472-496 (GetUsersForMoleculeAsync): active Standard accounts of a desk of the
                // molecule who do chores (DoesChores or at least one chore category).
                // SECURITY-AUDITED: SAFE — one explicit user id, re-scoped to the calendar's molecule.
                inRoster = await _db.Users
                    .IgnoreQueryFilters()
                    .AnyAsync(u => u.Id == subject.Id
                        && u.IsActive
                        && u.AccountType == AccountType.Standard
                        && (u.DoesChores || u.ChoreCategories.Count > 0)
                        && _db.Companies.Any(c => c.Id == u.CompanyId && c.MoleculeId == moleculeId));
                break;
            }

            default: // Overview
                if (subject.CompanyId != calendar.DeskCompanyId)
                {
                    return AnchorValidationResult.Refused(AnchorValidationError.Forbidden,
                        AnchorRejection.SubjectOtherDesk, new SubjectFacts(subject.Id, subject.CompanyId, false));
                }
                inRoster = subject.AccountType == AccountType.Standard;
                break;
        }

        var subjectFacts = new SubjectFacts(subject.Id, subject.CompanyId, inRoster);
        return inRoster
            ? AnchorValidationResult.Valid(subjectFacts)
            : Invalid(AnchorRejection.SubjectNotInRoster, subjectFacts);
    }

    private async Task<bool> IsOnShiftsRosterAsync(CalendarRef calendar, DateOnly date, int subjectId, int homeDeskId)
    {
        var moleculeId = calendar.MoleculeId!.Value;
        // The By Person roster; a tab's roster is a subset of it and nothing else.
        // SECURITY-AUDITED: SAFE — one explicit user id, re-scoped by the roster predicate (molecule + job type).
        var onCalendarRoster = await ShiftCalendarQueries
            .UsersForCalendar(_db.Users.IgnoreQueryFilters(), _db.Companies, moleculeId, calendar.JobTypeId)
            .AnyAsync(u => u.Id == subjectId);
        if (!onCalendarRoster || calendar.TabId is not int tabId)
            return onCalendarRoster;

        // Cross-over rows (R90): LIVE assignments only. The page also counts the viewer's staged Draft assignments,
        // but a write has no viewer whose draft could count; a Draft-aware check is FND-07's extension point.
        var shiftTypesOnTab = await ShiftTypeIdsOnTabAsync(calendar, tabId);
        var from = date.AddDays(-CrossOverWindowDays);
        var to = date.AddDays(CrossOverWindowDays);
        // SECURITY-AUDITED: SAFE — one explicit user id, re-scoped to the calendar's assignments (molecule + job type).
        var hasCrossOverRow = await ShiftCalendarQueries
            .AssignmentsForCalendar(_db.ShiftAssignments.IgnoreQueryFilters(), moleculeId, calendar.JobTypeId)
            .AnyAsync(sa => sa.UserId == subjectId
                && shiftTypesOnTab.Contains(sa.ShiftInstance.ShiftTypeId)
                && sa.ShiftInstance.WorkDate >= from
                && sa.ShiftInstance.WorkDate <= to);

        return ShiftCalendarQueries.IsOnTabRoster(
            await _tabService.GetCompanyIdsForTabAsync(tabId), homeDeskId, hasCrossOverRow);
    }

    private async Task<HashSet<int>> ShiftTypeIdsOnTabAsync(CalendarRef calendar, int tabId) =>
        ShiftCalendarQueries.ShiftTypeIdsOnTab(
            await _tabService.GetShiftTypeTabMapAsync(calendar.MoleculeId!.Value, calendar.JobTypeId), tabId);

    private static AnchorValidationResult Invalid(AnchorRejection reason, SubjectFacts? subjectFacts = null) =>
        AnchorValidationResult.Refused(AnchorValidationError.Invalid, reason, subjectFacts);
}
