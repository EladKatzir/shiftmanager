using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// <see cref="ICalendarScopeResolver"/>: parse → exists (<see cref="CalendarLookup"/>) → the Project bound → the
/// per-kind viewability of the page that renders the calendar (05 §3):
/// <list type="bullet">
/// <item>Shifts: <see cref="ShiftCalendarAccess.GetViewableMoleculeIdsAsync"/> with the active desk's molecule — the
/// Shifts page's own rule (Shifts.cshtml.cs:477-489) and the day-note endpoint's (QuickAddDayNote.cshtml.cs:135-150).
/// An inactive tab of the calendar is readable and read-only.</item>
/// <item>Chores: ViewChores ∪ AssignChores molecules ∪ the active desk's molecule — mirrors
/// Chores.cshtml.cs:264-282, except that the own molecule is the ACTIVE (switcher-aware) desk's, per 05 §3, where the
/// page reads the login claim's desk.</item>
/// <item>On-Duty (R91): ViewAllAreas → every active area of the caller's Project; otherwise the HOME desk's area
/// (mirrors OnCall.cshtml.cs:276-286) ∪ the areas an on-call grant reaches
/// (<see cref="IGrantService.GetAccessibleAreaIdsForGrantAsync"/> for EditOnCallCalendar, ManageOnDuty,
/// AssignHakamDuties, AssignKatzinDuties) — deliberately narrower than the page, which offers the area of ANY grant
/// row with an AreaId (OnCall.cshtml.cs:288-311, DEF-OCAREA).</item>
/// <item>Overview: the active desk is readable and writable; a desk the caller can open on Team
/// (<see cref="IGrantService.GetShiftVisibleCompanyIdsAsync"/>, as Team.cshtml.cs:159-161) is readable and read-only
/// (<see cref="CalendarReadOnlyReason.TeamProjection"/>).</item>
/// </list>
/// </summary>
public sealed class CalendarScopeResolver : ICalendarScopeResolver
{
    private readonly AppDbContext _db;
    private readonly ITenantResolver _tenantResolver;
    private readonly IGrantService _grantService;
    private readonly IJobTypeService _jobTypeService;

    public CalendarScopeResolver(AppDbContext db, ITenantResolver tenantResolver, IGrantService grantService,
        IJobTypeService jobTypeService)
    {
        _db = db;
        _tenantResolver = tenantResolver;
        _grantService = grantService;
        _jobTypeService = jobTypeService;
    }

    /// <inheritdoc/>
    public async Task<CalendarContext> ResolveAsync(string scopeKey, int userId)
    {
        if (userId <= 0 || !CalendarRef.TryParse(scopeKey, out var calendar))
            return CalendarContext.NotFound;

        // The active desk is switcher-aware (Owner selector, member cookie, else the login claim).
        var activeDeskId = _tenantResolver.GetCurrentTenantId();
        if (activeDeskId <= 0)
            return CalendarContext.NotFound;
        // Company, Molecule and Area have no tenant query filter.
        var activeDesk = await _db.Companies
            .Where(c => c.Id == activeDeskId && c.Molecule != null)
            .Select(c => new { MoleculeId = c.MoleculeId!.Value, c.Molecule!.Area.ProjectId })
            .FirstOrDefaultAsync();
        if (activeDesk is null)
            return CalendarContext.NotFound;

        var facts = await CalendarLookup.FindAsync(_db, _jobTypeService, calendar);
        // The Project bound comes before any grant: a Project-scoped grant (or an Owner) in another Project opens
        // nothing here (PDR-09, DEF-PRJ).
        if (facts.Status != CalendarLookupStatus.Found || facts.ProjectId != activeDesk.ProjectId)
            return CalendarContext.NotFound;

        var projectId = activeDesk.ProjectId;
        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
            {
                var viewable = await ShiftCalendarAccess.GetViewableMoleculeIdsAsync(
                    _db, _grantService, userId, activeDesk.MoleculeId);
                if (!viewable.Contains(calendar.MoleculeId!.Value))
                    return CalendarContext.NotFound;
                return calendar.TabId.HasValue && !facts.TabActive
                    ? CalendarContext.Viewable(calendar, projectId, CalendarReadOnlyReason.InactiveTab)
                    : CalendarContext.Viewable(calendar, projectId);
            }

            case AnnotationCalendarKind.Chores:
                return await CanViewChoresAsync(userId, calendar.MoleculeId!.Value, activeDesk.MoleculeId)
                    ? CalendarContext.Viewable(calendar, projectId)
                    : CalendarContext.NotFound;

            case AnnotationCalendarKind.OnDuty:
                return await CanViewOnDutyAreaAsync(userId, calendar.AreaId!.Value)
                    ? CalendarContext.Viewable(calendar, projectId)
                    : CalendarContext.NotFound;

            case AnnotationCalendarKind.Overview:
            {
                var deskId = calendar.DeskCompanyId!.Value;
                if (deskId == activeDeskId)
                    return CalendarContext.Viewable(calendar, projectId);
                return (await _grantService.GetShiftVisibleCompanyIdsAsync(userId)).Contains(deskId)
                    ? CalendarContext.Viewable(calendar, projectId, CalendarReadOnlyReason.TeamProjection)
                    : CalendarContext.NotFound;
            }

            default:
                return CalendarContext.NotFound;
        }
    }

    // Chores.cshtml.cs:264-282. The molecule's existence and activity were checked by CalendarLookup.
    private async Task<bool> CanViewChoresAsync(int userId, int moleculeId, int activeDeskMoleculeId)
    {
        if (moleculeId == activeDeskMoleculeId)
            return true;
        return (await _grantService.GetAccessibleMoleculeIdsForGrantAsync(userId, "ViewChores")).Contains(moleculeId)
            || (await _grantService.GetAccessibleMoleculeIdsForGrantAsync(userId, "AssignChores")).Contains(moleculeId);
    }

    // R91. The area's existence, activity and Project (= the active desk's) were checked before this runs, so
    // "every active area of the caller's Project" is simply "yes" for a ViewAllAreas holder.
    private async Task<bool> CanViewOnDutyAreaAsync(int userId, int areaId)
    {
        // Unscoped, as on the page (OnCall.cshtml.cs:263): the Project bound already confines it.
        if (await _grantService.HasGrantAsync(userId, "ViewAllAreas"))
            return true;

        // The HOME desk's area (AppUser.CompanyId → Company.Molecule.AreaId), not the switched desk's.
        // SECURITY-AUDITED: SAFE — reads only the caller's own row (explicit userId) for their home desk id; the home
        // desk may differ from the active desk the tenant filter follows, so the filter must be bypassed.
        var homeDeskId = await _db.Users
            .IgnoreQueryFilters()
            .Where(u => u.Id == userId)
            .Select(u => (int?)u.CompanyId)
            .FirstOrDefaultAsync();
        if (homeDeskId is int homeDesk)
        {
            var homeAreaId = await _db.Companies
                .Where(c => c.Id == homeDesk && c.Molecule != null)
                .Select(c => (int?)c.Molecule!.AreaId)
                .FirstOrDefaultAsync();
            if (homeAreaId == areaId)
                return true;
        }

        foreach (var key in OnDutyService.OnCallEditGrantKeys)
        {
            if ((await _grantService.GetAccessibleAreaIdsForGrantAsync(userId, key)).Contains(areaId))
                return true;
        }
        return false;
    }
}
