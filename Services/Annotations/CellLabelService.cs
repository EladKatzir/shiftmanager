using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models.Support;
using ShiftManager.Resources;

namespace ShiftManager.Services.Annotations;

/// <summary>What the Cell Notes panel (and the full-screen Notes page) says about a cell, in the viewer's UI language:
/// the owning calendar, the level, the date and the row (person / shift / duty / "Day").</summary>
public sealed record CellLabels(string Calendar, string Level, string Date, string Row);

/// <summary>
/// UI-04: the labels of a cell, derived on the server from the same scope the cell is read in — never supplied by the
/// client (a spoofed title would be a leak or a lie). <b>The caller has already proven the viewer may read the cell</b>
/// (<c>ICalendarScopeResolver</c> then <c>CalendarAnnotationPermissions.CanRead</c>); this service only names what it
/// finds and names NOTHING it could not validate: a person is named only when the anchor validator confirms the person is
/// on that calendar's roster, a shift or duty only when the validator accepts the target, so an arbitrary target id never
/// turns this into a name lookup.
/// </summary>
public interface ICellLabelService
{
    /// <param name="anchor">The cell, already proven readable by the caller.</param>
    /// <param name="context">The context <see cref="ICalendarScopeResolver"/> returned for the caller's own id — never one built
    /// from client data. A Team projection (<see cref="CalendarReadOnlyReason.TeamProjection"/>) names a person only when the Team
    /// page itself would show that person to the viewer.</param>
    Task<CellLabels> GetLabelsAsync(CellAnchor anchor, CalendarContext context);
}

/// <inheritdoc cref="ICellLabelService"/>
public sealed class CellLabelService : ICellLabelService
{
    private readonly AppDbContext _db;
    private readonly ICalendarAnchorValidator _validator;
    private readonly IJobTypeService _jobTypes;
    private readonly ICompanyLocalizationService _names;
    private readonly ITenantResolver _tenant;
    private readonly IStringLocalizer<SharedResources> _localizer;

    public CellLabelService(AppDbContext db, ICalendarAnchorValidator validator, IJobTypeService jobTypes,
        ICompanyLocalizationService names, ITenantResolver tenant, IStringLocalizer<SharedResources> localizer)
    {
        _db = db;
        _validator = validator;
        _jobTypes = jobTypes;
        _names = names;
        _tenant = tenant;
        _localizer = localizer;
    }

    public async Task<CellLabels> GetLabelsAsync(CellAnchor anchor, CalendarContext context)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(context);
        return new CellLabels(
            await CalendarLabelAsync(anchor.Calendar),
            await LevelLabelAsync(anchor.Calendar),
            anchor.Date.ToString("D", CultureInfo.CurrentCulture),
            await RowLabelAsync(anchor, context));
    }

    private static bool IsHebrew() =>
        string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "he", StringComparison.OrdinalIgnoreCase);

    private static string First(params string?[] names) =>
        names.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))?.Trim() ?? string.Empty;

    private static string Join(string kind, string name) => string.IsNullOrEmpty(name) ? kind : kind + " - " + name;

    // Molecule, Area, Company and ShiftTab have no tenant query filter (see CalendarLookup), so no IgnoreQueryFilters here.
    private async Task<string> CalendarLabelAsync(CalendarRef calendar)
    {
        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
            {
                var moleculeId = calendar.MoleculeId!.Value;
                var molecule = await _db.Molecules.AsNoTracking().Where(m => m.Id == moleculeId)
                    .Select(m => new { m.DisplayName, m.Name }).FirstOrDefaultAsync();
                var name = First(molecule?.DisplayName, molecule?.Name);
                if (calendar.JobTypeId is int jobTypeId)
                {
                    var jobType = (await _jobTypes.GetJobTypesForMoleculeAsync(moleculeId)).FirstOrDefault(j => j.Id == jobTypeId);
                    var jobTypeName = First(jobType?.DisplayName, jobType?.Name);
                    if (jobTypeName.Length > 0)
                        name = name.Length > 0 ? name + " / " + jobTypeName : jobTypeName;
                }
                return Join(_localizer["ShiftsCalendar"].Value, name);
            }
            case AnnotationCalendarKind.Chores:
            {
                var moleculeId = calendar.MoleculeId!.Value;
                var molecule = await _db.Molecules.AsNoTracking().Where(m => m.Id == moleculeId)
                    .Select(m => new { m.DisplayName, m.Name }).FirstOrDefaultAsync();
                return Join(_localizer["ChoresCalendar"].Value, First(molecule?.DisplayName, molecule?.Name));
            }
            case AnnotationCalendarKind.OnDuty:
            {
                var areaId = calendar.AreaId!.Value;
                var area = await _db.Areas.AsNoTracking().Where(a => a.Id == areaId)
                    .Select(a => new { a.DisplayName, a.Name }).FirstOrDefaultAsync();
                return Join(_localizer["OnCallCalendar"].Value, First(area?.DisplayName, area?.Name));
            }
            default: // Overview: the desk
            {
                var deskId = calendar.DeskCompanyId!.Value;
                var desk = await _db.Companies.AsNoTracking().Where(c => c.Id == deskId)
                    .Select(c => new { c.Name, c.DisplayName, c.NameHe }).FirstOrDefaultAsync();
                var name = desk is null ? string.Empty : Models.Company.ResolveLocalizedName(desk.Name, desk.DisplayName, desk.NameHe);
                return Join(_localizer["OverviewCalendar"].Value, name);
            }
        }
    }

    /// <summary>True when the Team page of <paramref name="deskId"/> would list the user under one of the job types it offers
    /// (<see cref="CalendarRosterQueries.UsersForTeam"/>, over the job types of the desk's molecule — the page's own list).</summary>
    private async Task<bool> IsListedOnTeamAsync(int deskId, int userId)
    {
        // Company has no tenant query filter (see CalendarLookup).
        var moleculeId = await _db.Companies.AsNoTracking().Where(c => c.Id == deskId).Select(c => c.MoleculeId).FirstOrDefaultAsync();
        if (moleculeId is not int molecule)
            return false;
        var jobTypeIds = (await _jobTypes.GetJobTypesForMoleculeAsync(molecule)).Select(j => j.Id).ToList();
        if (jobTypeIds.Count == 0)
            return false;
        // SECURITY-AUDITED: SAFE — one explicit user id, re-scoped to the desk and the molecule's job types by the Team roster
        // predicate; the request's desk filter would hide a desk other than its own, which is the very case (a Team projection).
        return await CalendarRosterQueries.UsersForTeam(_db.Users.IgnoreQueryFilters(), deskId, jobTypeIds).AnyAsync(u => u.Id == userId);
    }

    private async Task<string> LevelLabelAsync(CalendarRef calendar)
    {
        if (calendar.TabId is not int tabId)
            return _localizer["Calendar_Tab_All"].Value;
        var tab = await _db.ShiftTabs.AsNoTracking().Where(t => t.Id == tabId).Select(t => new { t.NameEn, t.NameHe }).FirstOrDefaultAsync();
        return tab is null ? string.Empty : IsHebrew() ? First(tab.NameHe, tab.NameEn) : First(tab.NameEn, tab.NameHe);
    }

    private async Task<string> RowLabelAsync(CellAnchor anchor, CalendarContext context)
    {
        if (anchor.Kind == AnnotationAnchorKind.DateHeader)
            return _localizer["Day"].Value;

        // A row that cannot be named says so, in the same words whatever the reason (a stale target, an inactive tab, a date outside
        // the window, a person the viewer's calendar does not show): the fallback depends on nothing but the request, so it can
        // never tell one reason from another.
        var name = await NamedRowAsync(anchor, context);
        return string.IsNullOrWhiteSpace(name) ? _localizer["CellNotes_RowUnavailable"].Value : name;
    }

    private async Task<string> NamedRowAsync(CellAnchor anchor, CalendarContext context)
    {
        // Name nothing the validator does not accept: this is the one gate between a target id in a query string and a name.
        var validation = await _validator.ValidateAsync(anchor);
        if (!validation.Ok)
            return string.Empty;

        switch (anchor.Kind)
        {
            case AnnotationAnchorKind.PersonDay:
            {
                // A Team projection (an Overview of another desk, opened from Team) shows the viewer only what the Team page lists:
                // the Overview roster also holds inactive people and people without a job type, and naming them here would let a
                // Team-only viewer walk the ids of a desk and read the names of people they cannot see anywhere.
                if (context.ReadOnlyReason == CalendarReadOnlyReason.TeamProjection
                    && anchor.Calendar.Kind == AnnotationCalendarKind.Overview
                    && !await IsListedOnTeamAsync(anchor.Calendar.DeskCompanyId!.Value, anchor.TargetId))
                    return string.Empty;

                // SECURITY-AUDITED: SAFE — the validator has just confirmed this user is on the calendar's roster (a roster
                // spans desks, so the request's desk filter must not hide the subject); one explicit id, DisplayName only.
                var name = await _db.Users.IgnoreQueryFilters().AsNoTracking()
                    .Where(u => u.Id == anchor.TargetId).Select(u => u.DisplayName).FirstOrDefaultAsync();
                return name ?? string.Empty;
            }
            case AnnotationAnchorKind.ShiftSlot:
            {
                // ShiftType has no tenant query filter; the validator confirmed it is a type of this calendar.
                var shiftType = await _db.ShiftTypes.AsNoTracking().FirstOrDefaultAsync(st => st.Id == anchor.TargetId);
                return shiftType is null
                    ? string.Empty
                    : await _names.ResolveShiftTypeNameAsync(shiftType, _tenant.GetCurrentTenantId(), CultureInfo.CurrentUICulture.Name);
            }
            default: // DutySlot
            {
                if (anchor.TargetId == (int)OnDutyType.Hakam)
                    return _localizer["Hakam"].Value;
                if (anchor.TargetId == (int)OnDutyType.Lead)
                    return _localizer["Lead"].Value;
                var config = await _db.OnDutyTypeConfigs.AsNoTracking().Where(c => c.TypeValue == anchor.TargetId)
                    .Select(c => new { c.NameEn, c.NameHe }).FirstOrDefaultAsync();
                var name = config is null ? string.Empty : IsHebrew() ? First(config.NameHe, config.NameEn) : First(config.NameEn, config.NameHe);
                return name.Length > 0 ? name : _localizer["OnDuty"].Value;
            }
        }
    }
}
