using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Support;

namespace ShiftManager.Services.Annotations;

/// <summary>Whether a <see cref="CalendarRef"/> names a calendar that exists, as both the scope resolver and the
/// anchor validator need to know before anything else.</summary>
internal enum CalendarLookupStatus
{
    Found,

    /// <summary>No such active molecule / area / desk, or a job type the molecule does not resolve.</summary>
    NotFound,

    /// <summary>A Tech calendar names a job type, or a non-Tech calendar names none.</summary>
    JobTypeMismatch,

    /// <summary>The tab does not exist or belongs to another (molecule, job type).</summary>
    TabNotOnCalendar
}

/// <summary>The facts of an existing calendar: its Project (null only for a desk outside the hierarchy), the
/// molecule's area (Shifts/Chores) and whether its tab (if any) is active.</summary>
internal sealed record CalendarFacts(CalendarLookupStatus Status, int? ProjectId = null, int? AreaId = null,
    bool TabActive = false)
{
    public static CalendarFacts Missing { get; } = new(CalendarLookupStatus.NotFound);
}

/// <summary>
/// The one existence check of a calendar, shared by <see cref="CalendarScopeResolver"/> and
/// <see cref="CalendarAnchorValidator"/>:
/// <list type="bullet">
/// <item>Shifts (m, jt [, tab]): an active molecule; the two-sided job-type rule (a Tech molecule names no job type,
/// any other names one); a job type the molecule resolves (<see cref="IJobTypeService.GetJobTypesForMoleculeAsync"/>);
/// a tab of exactly (m, jt) — active or not, reported in <see cref="CalendarFacts.TabActive"/>. Mirrors
/// QuickAddDayNote.cshtml.cs:152-229 (the day-note write endpoint's calendar check).</item>
/// <item>Chores (m): an active molecule. On-Duty (a): an active area. Overview (c): a desk (Company has no active
/// flag) — its Project comes through its molecule.</item>
/// </list>
/// Molecule, Area, Company and ShiftTab have no tenant query filter, so no <c>IgnoreQueryFilters()</c> is needed.
/// </summary>
internal static class CalendarLookup
{
    public static async Task<CalendarFacts> FindAsync(AppDbContext db, IJobTypeService jobTypes, CalendarRef calendar)
    {
        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
            {
                var moleculeId = calendar.MoleculeId!.Value;
                var molecule = await ActiveMoleculeAsync(db, moleculeId);
                if (molecule is null)
                    return CalendarFacts.Missing;

                var isTech = molecule.Type == MoleculeType.Tech;
                if (isTech == calendar.JobTypeId.HasValue)
                    return new CalendarFacts(CalendarLookupStatus.JobTypeMismatch);

                if (calendar.JobTypeId is int jobTypeId
                    && (await jobTypes.GetJobTypesForMoleculeAsync(moleculeId)).All(jt => jt.Id != jobTypeId))
                    return CalendarFacts.Missing;

                var tabActive = false;
                if (calendar.TabId is int tabId)
                {
                    var tab = await db.ShiftTabs
                        .Where(t => t.Id == tabId && t.MoleculeId == moleculeId && t.JobTypeId == calendar.JobTypeId)
                        .Select(t => new { t.IsActive })
                        .FirstOrDefaultAsync();
                    if (tab is null)
                        return new CalendarFacts(CalendarLookupStatus.TabNotOnCalendar);
                    tabActive = tab.IsActive;
                }

                return new CalendarFacts(CalendarLookupStatus.Found, molecule.ProjectId, molecule.AreaId, tabActive);
            }

            case AnnotationCalendarKind.Chores:
            {
                var molecule = await ActiveMoleculeAsync(db, calendar.MoleculeId!.Value);
                return molecule is null
                    ? CalendarFacts.Missing
                    : new CalendarFacts(CalendarLookupStatus.Found, molecule.ProjectId, molecule.AreaId);
            }

            case AnnotationCalendarKind.OnDuty:
            {
                var areaId = calendar.AreaId!.Value;
                var projectId = await db.Areas
                    .Where(a => a.Id == areaId && a.IsActive)
                    .Select(a => (int?)a.ProjectId)
                    .FirstOrDefaultAsync();
                return projectId is int project
                    ? new CalendarFacts(CalendarLookupStatus.Found, project, areaId)
                    : CalendarFacts.Missing;
            }

            case AnnotationCalendarKind.Overview:
            {
                var deskId = calendar.DeskCompanyId!.Value;
                var desk = await db.Companies
                    .Where(c => c.Id == deskId)
                    .Select(c => new { ProjectId = c.Molecule == null ? (int?)null : c.Molecule.Area.ProjectId })
                    .FirstOrDefaultAsync();
                // A desk outside the hierarchy exists but has no Project: it never passes the resolver's Project bound.
                return desk is null
                    ? CalendarFacts.Missing
                    : new CalendarFacts(CalendarLookupStatus.Found, desk.ProjectId);
            }

            default:
                return CalendarFacts.Missing;
        }
    }

    private static Task<ActiveMolecule?> ActiveMoleculeAsync(AppDbContext db, int moleculeId) =>
        db.Molecules
            .Where(m => m.Id == moleculeId && m.IsActive)
            .Select(m => new ActiveMolecule(m.Type, m.AreaId, m.Area.ProjectId))
            .FirstOrDefaultAsync();

    private sealed record ActiveMolecule(MoleculeType Type, int AreaId, int ProjectId);
}
