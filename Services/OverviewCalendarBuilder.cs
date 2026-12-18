using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services.Annotations;
using ShiftManager.ViewComponents;

namespace ShiftManager.Services;

/// <summary>
/// Implements <see cref="IOverviewCalendarBuilder"/>. Extracted verbatim (Task #9.2) from
/// <c>OverviewModel</c>'s former private <c>BuildOverviewCalendarAsync</c> +
/// <c>LoadVacationsAsync</c>/<c>LoadShiftsAsync</c>/<c>LoadChoresAsync</c>/<c>LoadOnDutiesAsync</c>/
/// <c>BuildCellsForUser</c> pipeline, parameterized by (companyId, users, range, viewMode,
/// canEditNotes) instead of reading page (<c>this.</c>) state. Behavior is byte-for-byte
/// equivalent to the original: same queries, same HOME/vacation/chore/on-duty/notes aggregation,
/// same output shape (CalendarType="overview", RowMode="Shifts", RowOrderContextKey
/// "overview:{companyId}", IsReadOnly=!canEditNotes).
///
/// EVT-03: with the calendar annotations switch ON (<see cref="IAnnotationFeature"/>) the approved-time-off and chores
/// loads read the ROW users the caller passed in across desks (<c>IgnoreQueryFilters</c>, strictly by those users),
/// so an authorized cross-desk Team shows them; with it OFF both loads are the tenant-filtered reads they always were.
/// TM-01 does the same for the legacy "C" notes (the Overview notes of the row users, stamped with the displayed desk).
///
/// One intentional simplification: the original <c>LoadShiftsAsync</c> re-resolved
/// <c>_tenantResolver.GetCurrentTenantId()</c> internally even though the page had already
/// resolved and cached the identical value as <c>CompanyId</c> earlier in the same request (no
/// intervening <c>SetCurrentTenantId</c> call). Since the caller now passes that same value in
/// as the companyId parameter of <see cref="BuildAsync"/>, this service reuses the parameter
/// instead of taking an <c>ITenantResolver</c> dependency and re-deriving it — same value, one
/// fewer dependency.
/// </summary>
public class OverviewCalendarBuilder : IOverviewCalendarBuilder
{
    private readonly AppDbContext _db;
    private readonly ICalendarTextEntryService _textEntryService;
    private readonly ICompanyLocalizationService _companyLocalizationService;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly IAnnotationFeature _annotationFeature;

    public OverviewCalendarBuilder(
        AppDbContext db,
        ICalendarTextEntryService textEntryService,
        ICompanyLocalizationService companyLocalizationService,
        IStringLocalizer<SharedResources> localizer,
        IAnnotationFeature annotationFeature)
    {
        _db = db;
        _textEntryService = textEntryService;
        _companyLocalizationService = companyLocalizationService;
        _localizer = localizer;
        _annotationFeature = annotationFeature;
    }

    public async Task<ExcelCalendarTableViewModel> BuildAsync(
        int companyId,
        IReadOnlyList<AppUser> users,
        DateOnly startDate,
        DateOnly endDate,
        string viewMode,
        bool canEditNotes,
        bool canEnterTimeOff = false)
    {
        // EVT-03 (D5, D28, AC 11, DEF-TEAMX): with the calendar annotations switch ON the approved-time-off and
        // chores loads follow the ROW users (the caller's already-authorized set) instead of the viewer's active
        // desk, so Team for another desk shows that desk's people's leave and chores. Switch OFF: today's loads.
        var crossDeskProjection = await _annotationFeature.IsEnabledAsync();

        // Load all aggregated data for the date range
        var vacations = await LoadVacationsAsync(users, startDate, endDate, crossDeskProjection);
        // Plan 11 (A2, A.3.7): the colour key of the period, filled by the shift load (the coloured custom types the rows draw).
        var typeColorLegend = new List<ShiftTypeLegendEntry>();
        var shifts = await LoadShiftsAsync(users, startDate, endDate, companyId, typeColorLegend);
        var chores = await LoadChoresAsync(users, startDate, endDate, crossDeskProjection);
        var onDuties = await LoadOnDutiesAsync(users, startDate, endDate);
        var (notes, noteIds) = await LoadOverviewNotesAsync(companyId, users, startDate, endDate, crossDeskProjection);

        // Load quick-entry text entries for cross-visibility (📝 badge on Overview)
        var userIds = users.Select(u => u.Id);
        var textEntriesWithType = await _textEntryService.GetForUsersAndDateRangeWithTypeAsync(userIds, startDate, endDate);
        // Filter to QuickEntry only (OverviewNotes are already in 'notes' dict)
        var quickEntries = textEntriesWithType.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value
                .Where(e => e.EntryType == CalendarTextEntryType.QuickEntry)
                .Select(e => (e.Id, e.Text))
                .ToList())
            .Where(kvp => kvp.Value.Count > 0)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        // The hometype sub-label and the qualification chip of every row, in one query for the whole grid.
        var extrasMap = await UserRowExtrasBuilder.BuildAsync(_db, users);

        // Build rows - one per user
        var rows = new List<ExcelCalendarRow>();
        foreach (var user in users)
        {
            var extras = UserRowExtrasBuilder.For(extrasMap, user.Id);
            var row = new ExcelCalendarRow
            {
                Id = $"user-{user.Id}",
                Label = user.DisplayName,
                SubLabel = extras.HomeTypeLabel,
                Qualification = extras.Qualification
            };

            // Build cells for each date
            row.Cells = BuildCellsForUser(user.Id, startDate, endDate, vacations, shifts, chores, onDuties, notes, quickEntries,
                chipIdentity: crossDeskProjection, noteIds: noteIds);
            rows.Add(row);
        }

        var calendarData = new ExcelCalendarTableViewModel
        {
            StartDate = startDate,
            EndDate = endDate,
            ViewMode = viewMode,
            // Issue 7: Overview is no longer hard-locked to view-only. It stays read-only for
            // ASSIGNMENTS (assignment slash-menu is gated by data-can-assign / CanEdit elsewhere and
            // never enabled here), but note / free-text editing is opened to anyone who holds
            // WriteOverviewNotes — Molecule Admins, קב"ר, and (Issue 3) every molecule member. Driving
            // IsReadOnly from the same note-edit grant removes the misleading "view only" banner and
            // makes the cells interactive for those roles instead of inert.
            IsReadOnly = !canEditNotes,
            CanEnterTimeOff = canEnterTimeOff,
            CalendarType = "overview",
            Rows = rows
        };
        calendarData.RowMode = "Shifts";
        calendarData.TypeColorLegend = typeColorLegend.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        // +1 for the <thead> column-header row (ARIA 1.2 §6.6.4).
        calendarData.TotalRows = calendarData.Rows.Count + (calendarData.Groups?.Count ?? 0) + 1;
        calendarData.RowOrderContextKey = $"overview:{companyId}";
        calendarData.ColumnWidthContextKey = $"overview:{companyId}";

        // LEG-03: with the annotations switch on, a person note (the 📝 badge) opens its details under this desk's Overview
        // calendar. Overview and Team (which share this builder) carry no annotation configuration of their own yet
        // (OV-01 / TM-01), so the grid component is told the scope here; the component, not this builder, decides per
        // render whether the notes are enabled. Switch off: no scope, today's model.
        if (crossDeskProjection && companyId > 0)
            calendarData.LegacyNoteScopeKey = CalendarRef.Overview(companyId).ScopeKey;

        return calendarData;
    }

    /// <summary>
    /// The legacy "C" notes (the Overview note of a person's day) of the viewed desk. Switch OFF: the tenant-filtered service read it
    /// always was (empty for any desk but the viewer's active one). Switch ON (TM-01, RD-06): the Team page shows the notes of the
    /// desk it displays read-only, so the read follows the ROW users the caller passed in (the Team page's authorized, listed
    /// people) across desks, exactly like the leave and chores loads above: only notes stamped with the viewed desk, only for those
    /// users, only in the range. The caller's right to open that desk's Team was decided by the page (the picker rule) before it
    /// built the rows; a desk it may not open never reaches this builder with a person in it.
    /// </summary>
    /// <remarks>
    /// LEG-02: with the switch on the read also names the id of the note whose text is shown (so the cell can open its details);
    /// with it off the second dictionary is empty and the read is the one it always was.
    /// </remarks>
    private async Task<(Dictionary<(int UserId, DateOnly Date), string> Texts, Dictionary<(int UserId, DateOnly Date), int> Ids)> LoadOverviewNotesAsync(
        int companyId, IReadOnlyList<AppUser> users, DateOnly startDate, DateOnly endDate, bool crossDeskProjection)
    {
        var noIds = new Dictionary<(int UserId, DateOnly Date), int>();
        if (!crossDeskProjection)
            return (await _textEntryService.GetOverviewNotesForCompanyAsync(companyId, startDate, endDate), noIds);

        var userIds = users.Select(u => u.Id).ToList();
        if (userIds.Count == 0)
            return (new Dictionary<(int UserId, DateOnly Date), string>(), noIds);

        // SECURITY-AUDITED: SAFE — IgnoreQueryFilters lifts only the tenant filter (the viewer's active desk), because a Team page may
        // display another desk. The read is pinned to the DESK THE PAGE DISPLAYS (CompanyId == companyId), to the row users the page
        // already authorized and to the date range, so nothing of another desk, another person or another day is read; only the
        // text and id of OverviewNote rows is selected (no author, no QuickEntry text).
        var notes = await _db.CalendarTextEntries.IgnoreQueryFilters()
            .Where(e => e.CompanyId == companyId
                && e.EntryType == CalendarTextEntryType.OverviewNote
                && e.Date >= startDate && e.Date <= endDate
                && userIds.Contains(e.UserId))
            .Select(e => new { e.Id, e.UserId, e.Date, e.Text })
            .AsNoTracking()
            .ToListAsync();

        // Same defensive grouping as the service: a duplicate OverviewNote row (no DB-level unique constraint) takes the first
        // (and the id is the one of that same row).
        var firsts = notes
            .GroupBy(n => (n.UserId, n.Date))
            .ToDictionary(g => g.Key, g => g.First());
        return (firsts.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Text), firsts.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Id));
    }

    /// <summary>
    /// Keeps one request per LOGICAL leave: the fan-out copies of a multi-company person's leave (rows sharing a
    /// <see cref="TimeOffRequest.LeaveGroupId"/>, one per desk) collapse to the copy with the lowest id, and a request
    /// without a group is its own leave (<c>LeaveGroupId ?? Id</c>, the rule the request lists and analytics use). The
    /// person is part of the key, so a group id can never merge two people's leave. Ordered by id, so which request
    /// names a "Day at" label is deterministic.
    /// </summary>
    internal static List<TimeOffRequest> CollapseFanOutCopies(IEnumerable<TimeOffRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);

        return requests
            .GroupBy(r => (r.UserId, r.LeaveGroupId, SoloId: r.LeaveGroupId.HasValue ? 0 : r.Id))
            .Select(g => g.OrderBy(r => r.Id).First())
            .OrderBy(r => r.Id)
            .ToList();
    }

    private async Task<Dictionary<(int UserId, DateOnly Date), (bool HasVacation, string? DayAtLabel)>> LoadVacationsAsync(
        IReadOnlyList<AppUser> users, DateOnly startDate, DateOnly endDate, bool crossDeskProjection)
    {
        // Get approved time-off requests for users in date range
        var userIds = users.Select(u => u.Id).ToList();

        IQueryable<TimeOffRequest> source = _db.TimeOffRequests;
        if (crossDeskProjection)
        {
            // SECURITY-AUDITED: IgnoreQueryFilters SAFE — re-scoped strictly to `userIds`, the row users the caller
            // passed in: Overview = the viewed desk's own roster (CalendarRosterQueries.UsersForOverview); Team = the
            // Standard accounts of SelectedCompanyId x JobType, where SelectedCompanyId was checked against the
            // viewer's shift-view scope (Forbid otherwise) before any row was loaded. No request of any other person
            // is read, whatever desk stamped it. The tenant filter is dropped because it follows the VIEWER's active
            // desk, which hides the viewed desk's people's leave on a cross-desk Team (DEF-TEAMX, AC 11). The status
            // filter below stays Approved only (never Pending / PendingSecondApproval); fan-out copies collapse after.
            source = source.IgnoreQueryFilters();
        }

        var timeOffRequests = await source
            .Where(t => userIds.Contains(t.UserId) &&
                        t.StartDate <= endDate &&
                        t.EndDate >= startDate &&
                        t.Status == RequestStatus.Approved)
            .ToListAsync();

        // A multi-company person holds one copy of a leave per desk; with the tenant filter gone they all arrive.
        if (crossDeskProjection)
        {
            timeOffRequests = CollapseFanOutCopies(timeOffRequests);
        }

        // Expand time-off requests to per-day records. Vacation/After → HasVacation (palm-tree badge);
        // "Day at [X]" (DayAt) → its own DayAtLabel so it renders as "יום {Label}", never the vacation
        // symbol (Issue: day-X showed as vacation). Independent flags so a day can carry both if needed.
        var result = new Dictionary<(int UserId, DateOnly Date), (bool HasVacation, string? DayAtLabel)>();
        foreach (var timeOff in timeOffRequests)
        {
            for (var date = timeOff.StartDate; date <= timeOff.EndDate; date = date.AddDays(1))
            {
                if (date >= startDate && date <= endDate)
                {
                    result.TryGetValue((timeOff.UserId, date), out var existing);
                    if (timeOff.Type == TimeOffType.DayAt)
                        existing.DayAtLabel = timeOff.Label;
                    else
                        existing.HasVacation = true;
                    result[(timeOff.UserId, date)] = existing;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Per-user-per-date shift item used to render the Overview cell.
    /// Carries HOME-specific fields so the shared _CalendarRow partial can
    /// render HOME chips with source/house icons + time range (Task 23).
    /// </summary>
    private record OverviewShiftItem(
        string Name,
        bool IsHome,
        string? ShiftStart,
        string? ShiftEnd,
        int? SourceTimeOffRequestId,
        int? SourceTimeOffRequestType,
        string? TypeColor = null);

    // typeColorLegend (Plan 11, A2, A.3.7): when given, receives one entry (the shift type's name, its colour) per coloured custom shift type found,
    // once per type; the caller orders it. Null = no key wanted. (A plain comment: an XML <param> for this one parameter alone would leave the four
    // others undocumented, which the compiler reports as CS1573.)
    private async Task<Dictionary<(int UserId, DateOnly Date), List<OverviewShiftItem>>> LoadShiftsAsync(
        IReadOnlyList<AppUser> users, DateOnly startDate, DateOnly endDate, int companyId,
        List<ShiftTypeLegendEntry>? typeColorLegend = null)
    {
        var userIds = users.Select(u => u.Id).ToList();

        // Include SourceTimeOffRequest so the projection can expose its Type for HOME chip
        // source-icon resolution (rotation/vacation/after) — Task 23.
        //
        // HOME/HOME_AM/HOME_PM ShiftTypes are MOLECULE-scoped: one ShiftInstance is shared by every
        // company in the molecule and carries whichever company first materialised it (see
        // HomeMaterialiserService.EnsureInstanceAsync / HomeTypeService.GenerateHomeShiftsAsync). The
        // per-user tenant boundary is therefore the ShiftAssignment's CompanyId, NOT the shared
        // instance's. Referencing the required ShiftInstance nav under the global query filter would
        // INNER-JOIN on the instance's CompanyId and drop a cross-company-same-molecule-same-day HOME
        // row whose shared instance carries a different company's stamp, hiding the HOME busy-chip.
        // SECURITY-AUDITED: IgnoreQueryFilters SAFE — `companyId` is the already-resolved/validated
        // viewed company (Overview: caller's own tenant; Team: SelectedCompanyId, pre-checked against
        // the caller's ViewShifts scope). The explicit `sa.CompanyId == companyId` re-scope preserves
        // tenant isolation and is identical to the old filter for company-scoped shifts (assignment
        // company == instance company there).
        var assignments = await _db.ShiftAssignments
            .IgnoreQueryFilters()
            .Include(sa => sa.ShiftInstance)
                .ThenInclude(si => si.ShiftType)
            .Include(sa => sa.SourceTimeOffRequest)
            .Where(sa => sa.CompanyId == companyId &&
                        ((sa.UserId.HasValue && userIds.Contains(sa.UserId.Value)) ||
                         (sa.TraineeUserId.HasValue && userIds.Contains(sa.TraineeUserId.Value))) &&
                        sa.ShiftInstance.WorkDate >= startDate &&
                        sa.ShiftInstance.WorkDate <= endDate)
            .ToListAsync();

        var culture = System.Globalization.CultureInfo.CurrentUICulture.Name;

        var result = new Dictionary<(int UserId, DateOnly Date), List<OverviewShiftItem>>();
        var legendTypeIds = new HashSet<int>();
        foreach (var assignment in assignments)
        {
            var date = assignment.ShiftInstance.WorkDate;
            var shiftType = assignment.ShiftInstance.ShiftType;
            var shiftName = shiftType != null
                ? await _companyLocalizationService.ResolveShiftTypeNameAsync(
                    shiftType, companyId, culture)
                : _localizer["Shift"].Value;

            // Plan 11 (A2): a CUSTOM type that carries a colour is drawn in it (null for every other type: HOME, the built-in keys, an uncoloured custom type).
            var typeColor = ShiftTypeColors.FillOf(shiftType);
            if (typeColor is not null && typeColorLegend is not null && legendTypeIds.Add(shiftType!.Id))
                typeColorLegend.Add(new ShiftTypeLegendEntry(shiftName, typeColor));

            // ShiftType.IsHome is [NotMapped] — safe here because the projection runs
            // client-side after .ToListAsync(). Same pattern as Calendar/Shifts.
            var isHome = shiftType?.IsHome == true;
            var shiftStart = shiftType?.Start.ToString("HH:mm");
            var shiftEnd = shiftType?.End.ToString("HH:mm");
            var sourceId = assignment.SourceTimeOffRequestId;
            var sourceType = assignment.SourceTimeOffRequest != null
                ? (int?)assignment.SourceTimeOffRequest.Type
                : null;

            // Add for primary user if assigned
            if (assignment.UserId.HasValue && userIds.Contains(assignment.UserId.Value))
            {
                var key = (assignment.UserId.Value, date);
                if (!result.ContainsKey(key))
                {
                    result[key] = new List<OverviewShiftItem>();
                }
                result[key].Add(new OverviewShiftItem(shiftName, isHome, shiftStart, shiftEnd, sourceId, sourceType, typeColor));
            }

            // Also add for trainee if applicable
            if (assignment.TraineeUserId.HasValue && userIds.Contains(assignment.TraineeUserId.Value))
            {
                var traineeKey = (assignment.TraineeUserId.Value, date);
                if (!result.ContainsKey(traineeKey))
                {
                    result[traineeKey] = new List<OverviewShiftItem>();
                }
                result[traineeKey].Add(new OverviewShiftItem(
                    $"{shiftName} ({_localizer["Trainee"].Value})",
                    isHome, shiftStart, shiftEnd, sourceId, sourceType, typeColor));
            }
        }

        return result;
    }

    private async Task<Dictionary<(int UserId, DateOnly Date), List<string>>> LoadChoresAsync(
        IReadOnlyList<AppUser> users, DateOnly startDate, DateOnly endDate, bool crossDeskProjection)
    {
        var userIds = users.Select(u => u.Id).ToList();

        IQueryable<Chore> source = _db.Chores;
        if (crossDeskProjection)
        {
            // SECURITY-AUDITED: IgnoreQueryFilters SAFE — re-scoped strictly to `userIds`, the caller's
            // already-authorized row users (see LoadVacationsAsync): no chore of any other person is read, whatever
            // desk stamped it. The tenant filter follows the VIEWER's active desk, which hides the viewed desk's
            // people's chores on a cross-desk Team (DEF-TEAMX, AC 11). Canceled chores stay excluded below.
            source = source.IgnoreQueryFilters();
        }

        var chores = await source
            .Include(c => c.ChoreType)
            .Where(c => userIds.Contains(c.UserId) &&
                        c.Date >= startDate &&
                        c.Date <= endDate &&
                        c.CanceledAt == null)
            .ToListAsync();

        var isHebrew = System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("he");
        var result = new Dictionary<(int UserId, DateOnly Date), List<string>>();
        foreach (var chore in chores)
        {
            var key = (chore.UserId, chore.Date);
            if (!result.ContainsKey(key))
            {
                result[key] = new List<string>();
            }
            var choreName = chore.ChoreType != null
                ? (isHebrew && !string.IsNullOrWhiteSpace(chore.ChoreType.NameHe) ? chore.ChoreType.NameHe : chore.ChoreType.NameEn ?? chore.ChoreType.DisplayName)
                : chore.Title;
            result[key].Add(choreName);
        }

        return result;
    }

    private async Task<Dictionary<(int UserId, DateOnly Date), List<string>>> LoadOnDutiesAsync(
        IReadOnlyList<AppUser> users, DateOnly startDate, DateOnly endDate)
    {
        var userIds = users.Select(u => u.Id).ToList();

        var onDuties = await _db.OnDuties
            .Where(od => userIds.Contains(od.UserId) &&
                        od.Date >= startDate &&
                        od.Date <= endDate &&
                        od.CanceledAt == null)
            .ToListAsync();

        var result = new Dictionary<(int UserId, DateOnly Date), List<string>>();
        foreach (var onDuty in onDuties)
        {
            var key = (onDuty.UserId, onDuty.Date);
            if (!result.ContainsKey(key))
            {
                result[key] = new List<string>();
            }
            result[key].Add(onDuty.Type.ToString());
        }

        return result;
    }

    private Dictionary<DateOnly, ExcelCalendarCell> BuildCellsForUser(
        int userId,
        DateOnly startDate,
        DateOnly endDate,
        Dictionary<(int UserId, DateOnly Date), (bool HasVacation, string? DayAtLabel)> vacations,
        Dictionary<(int UserId, DateOnly Date), List<OverviewShiftItem>> shifts,
        Dictionary<(int UserId, DateOnly Date), List<string>> chores,
        Dictionary<(int UserId, DateOnly Date), List<string>> onDuties,
        Dictionary<(int UserId, DateOnly Date), string> notes,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> quickEntries,
        bool chipIdentity = false,
        Dictionary<(int UserId, DateOnly Date), int>? noteIds = null)
    {
        // OV-01 (EVT-04): with the annotations switch on a chip says what it IS ("shift" | "chore" | "duty") so its details can
        // open. It has no id of its own (Id stays 0): the details are resolved by its cell (person, day) under the page's
        // scope. The row partial writes the attribute only on a grid whose annotation surface is on (Overview; Team is TM-01).
        string? Identity(string type) => chipIdentity ? type : null;
        var cells = new Dictionary<DateOnly, ExcelCalendarCell>();

        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            var cell = new ExcelCalendarCell();
            var key = (userId, date);
            var assignments = new List<ExcelCalendarAssignment>();

            // Add shifts as assignments. HOME shifts populate IsHome + source/time fields
            // so the shared _CalendarRow partial renders the unified HOME chip (Task 23).
            if (shifts.TryGetValue(key, out var shiftList))
            {
                foreach (var shift in shiftList)
                {
                    assignments.Add(new ExcelCalendarAssignment
                    {
                        Id = 0, // Not editable
                        Name = shift.Name,
                        // Plan 11 (A2): a coloured custom type: its colour is the role (the 3px edge) and the fill, with the text colour on it.
                        Role = shift.TypeColor ?? "shift",
                        TypeFill = shift.TypeColor,
                        TypeText = ShiftTypeColors.TextOn(shift.TypeColor),
                        UserId = userId,
                        IsHome = shift.IsHome,
                        ShiftStart = shift.ShiftStart,
                        ShiftEnd = shift.ShiftEnd,
                        SourceTimeOffRequestId = shift.SourceTimeOffRequestId,
                        SourceTimeOffRequestType = shift.SourceTimeOffRequestType,
                        DetailsType = Identity(AssignmentDetailsTypes.Shift)
                    });
                }
            }

            // Add chores as assignments
            if (chores.TryGetValue(key, out var choreList))
            {
                foreach (var chore in choreList)
                {
                    assignments.Add(new ExcelCalendarAssignment
                    {
                        Id = 0,
                        Name = chore,
                        Role = "chore",
                        UserId = userId,
                        DetailsType = Identity(AssignmentDetailsTypes.Chore)
                    });
                }
            }

            // Add on-duties as assignments
            if (onDuties.TryGetValue(key, out var dutyList))
            {
                foreach (var duty in dutyList)
                {
                    assignments.Add(new ExcelCalendarAssignment
                    {
                        Id = 0,
                        Name = duty,
                        Role = "duty",
                        UserId = userId,
                        DetailsType = Identity(AssignmentDetailsTypes.Duty)
                    });
                }
            }

            cell.Assignments = assignments;

            // Add overlay data
            vacations.TryGetValue(key, out var timeOff);
            var hasVacationFlag = timeOff.HasVacation;
            var dayAtLabel = timeOff.DayAtLabel;
            var hasTextEntries = quickEntries.TryGetValue(key, out var entryTexts) && entryTexts.Count > 0;

            if (hasVacationFlag || dayAtLabel != null || hasTextEntries)
            {
                cell.Overlay = new ExcelCalendarOverlay
                {
                    HasVacation = hasVacationFlag,
                    DayAtLabel = dayAtLabel
                };

                // Cross-visibility: show QuickEntry text entries from Shifts/Chores/OnCall as 📝 badge
                if (hasTextEntries)
                {
                    cell.Overlay.HasTextEntry = true;
                    cell.Overlay.TextEntryTexts = entryTexts!.Select(e => e.Text).ToList();
                    // LEG-03: which entry each badge is (parallel to the texts), so a badge can open its note's details.
                    cell.Overlay.TextEntryIds = entryTexts!.Select(e => e.Id).ToList();
                }
            }

            // Add overview note (renders as plain text in cell)
            if (notes.TryGetValue(key, out var note))
            {
                cell.Note = note;
                // LEG-02: which note it is (switch on only; the loader leaves the ids empty with it off), so a click opens its details.
                if (noteIds != null && noteIds.TryGetValue(key, out var noteId))
                    cell.NoteId = noteId;
            }

            cells[date] = cell;
        }

        return cells;
    }
}
