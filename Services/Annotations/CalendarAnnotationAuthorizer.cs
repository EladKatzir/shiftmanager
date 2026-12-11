using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// <see cref="ICalendarAnnotationAuthorizer"/>: 05 §7 over the existing scoped checks — never a new grant, never a
/// change to <see cref="IGrantService"/> semantics, never the unscoped <c>HasGrantAsync</c>:
/// <list type="bullet">
/// <item>N (every calendar): a usable <c>WriteOverviewNotes</c> row (CanOwn, not self-scoped) whose scope lies inside
/// the calendar's Project (PDR-09: tenant = Project). The template grant is molecule-wide or broader, and V (the
/// resolver) bounds where it is used.</item>
/// <item>Shifts: A_cal header/person-day = <see cref="IShiftAssignScope.CanAssignForCalendarAsync"/>(m, jt); A_cal of a
/// slot = <see cref="IShiftAssignScope.CanAssignAsync"/>(shift type) for every type the calendar renders
/// (<see cref="ShiftCalendarQueries.ShiftTypesForCalendar"/>, incl. area-wide types — RD-03). Mod_cal = the anchor's
/// A_cal (AdminAccess ∨ AssignShifts in the target scope, PDR-11).</item>
/// <item>Chores: A_cal = AssignChores covering the molecule (<see cref="IGrantService.HasGrantWithScopeAsync"/> with
/// the molecule, plus a desk-scoped row whose desk is in the molecule — the DepartmentLead template's SameAsRole
/// grant); Mod_cal = AdminAccess (same coverage) ∨ A_cal.</item>
/// <item>On-Duty: A_cal = <see cref="IOnDutyService.CanEditOnCallAreaAsync"/>(area) (P0-07, PDR-14); Mod_cal =
/// AdminAccess ∨ ManageOnDuty whose scope covers the area or a molecule/desk inside it (the rule of
/// CanEditOnCallAreaAsync, one grant).</item>
/// <item>Overview (active desk): Free Text = WriteOverviewNotes for the desk
/// (<see cref="IGrantService.HasGrantWithScopeAsync"/> with the desk — today's SaveNote rule made desk-scoped, D21);
/// Mod_cal = <see cref="IGrantService.HasCalendarAssignPermissionForCompanyAsync"/>(desk). A Team-visible desk comes
/// back from the resolver read-only (PDR-04).</item>
/// </list>
/// </summary>
public sealed class CalendarAnnotationAuthorizer : ICalendarAnnotationAuthorizer
{
    private const string NoteGrant = "WriteOverviewNotes";

    private readonly AppDbContext _db;
    private readonly IGrantService _grantService;
    private readonly IJobTypeService _jobTypeService;
    private readonly ICalendarScopeResolver _resolver;
    private readonly ICalendarAnchorValidator _validator;
    private readonly IShiftAssignScope _shiftAssignScope;
    private readonly IOnDutyService _onDutyService;

    public CalendarAnnotationAuthorizer(AppDbContext db, IGrantService grantService, IJobTypeService jobTypeService,
        ICalendarScopeResolver resolver, ICalendarAnchorValidator validator, IShiftAssignScope shiftAssignScope,
        IOnDutyService onDutyService)
    {
        _db = db;
        _grantService = grantService;
        _jobTypeService = jobTypeService;
        _resolver = resolver;
        _validator = validator;
        _shiftAssignScope = shiftAssignScope;
        _onDutyService = onDutyService;
    }

    /// <inheritdoc/>
    public async Task<CalendarAnnotationPermissions> GetPermissionsAsync(CalendarContext context, int userId)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.CanView || userId <= 0 || context.ProjectId is not int projectId)
            return CalendarAnnotationPermissions.None(userId);

        var calendar = context.Ref;
        var hasNote = await HoldsInProjectAsync(userId, NoteGrant, projectId);

        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
            {
                // Null scope is refused before any grant lookup (never pass an all-null scope).
                if (calendar.MoleculeId is not int moleculeId)
                    return CalendarAnnotationPermissions.None(userId);
                var areaId = await MoleculeAreaAsync(moleculeId);
                var boardAssigner = await _shiftAssignScope.CanAssignForCalendarAsync(userId, moleculeId, calendar.JobTypeId);
                var slots = await AssignableShiftTypesAsync(userId, moleculeId, areaId, calendar.JobTypeId);
                return new CalendarAnnotationPermissions(userId, calendar, projectId, areaId, context.ReadOnlyReason,
                    hasNote, boardAssigner, slots, isCalendarModerator: boardAssigner, canWriteDeskFreeText: false);
            }

            case AnnotationCalendarKind.Chores:
            {
                if (calendar.MoleculeId is not int moleculeId)
                    return CalendarAnnotationPermissions.None(userId);
                var areaId = await MoleculeAreaAsync(moleculeId);
                var assigner = await CoversMoleculeAsync(userId, "AssignChores", moleculeId);
                var moderator = assigner || await CoversMoleculeAsync(userId, "AdminAccess", moleculeId);
                return new CalendarAnnotationPermissions(userId, calendar, projectId, areaId, context.ReadOnlyReason,
                    hasNote, assigner, assignableShiftTypeIds: null, moderator, canWriteDeskFreeText: false);
            }

            case AnnotationCalendarKind.OnDuty:
            {
                // No area → annotations disabled (05 §3); CanEditOnCallAreaAsync(null) would be AdminAccess-only.
                if (calendar.AreaId is not int areaId)
                    return CalendarAnnotationPermissions.None(userId);
                var editor = await _onDutyService.CanEditOnCallAreaAsync(userId, areaId);
                var moderator = await CoversAreaAsync(userId, "AdminAccess", areaId)
                    || await CoversAreaAsync(userId, "ManageOnDuty", areaId);
                return new CalendarAnnotationPermissions(userId, calendar, projectId, areaId, context.ReadOnlyReason,
                    hasNote, editor, assignableShiftTypeIds: null, moderator, canWriteDeskFreeText: false);
            }

            case AnnotationCalendarKind.Overview:
            {
                if (calendar.DeskCompanyId is not int deskId)
                    return CalendarAnnotationPermissions.None(userId);
                var deskWriter = await _grantService.HasGrantWithScopeAsync(userId, NoteGrant, companyId: deskId);
                var moderator = await _grantService.HasCalendarAssignPermissionForCompanyAsync(userId, deskId);
                return new CalendarAnnotationPermissions(userId, calendar, projectId, areaId: null,
                    context.ReadOnlyReason, hasNote, isCalendarAssigner: false, assignableShiftTypeIds: null,
                    moderator, deskWriter);
            }

            default:
                return CalendarAnnotationPermissions.None(userId);
        }
    }

    /// <inheritdoc/>
    public async Task<AnnotationWriteAccess> AuthorizeWriteAsync(CellAnchor anchor, int userId)
    {
        ArgumentNullException.ThrowIfNull(anchor);

        // 1. Resolver first: a calendar the caller cannot view is 404 and nothing else is consulted (no oracle).
        var context = await _resolver.ResolveAsync(anchor.Calendar.ScopeKey, userId);
        if (!context.CanView)
            return new AnnotationWriteAccess(AnnotationAccessStatus.NotFound, context,
                CalendarAnnotationPermissions.None(userId), SubjectFacts.None, AnchorRejection.None);

        var permissions = await GetPermissionsAsync(context, userId);

        // 2. Readable but not writable (Team projection, inactive tab): 403 before the anchor is looked at.
        if (context.ReadOnlyReason.HasValue)
            return new AnnotationWriteAccess(AnnotationAccessStatus.Forbidden, context, permissions,
                SubjectFacts.None, context.ReadOnlyReason == CalendarReadOnlyReason.InactiveTab
                    ? AnchorRejection.TabInactive
                    : AnchorRejection.None);

        // 3. Only now the validator (it alone would answer Ok for another Project's calendar — FND-01 review M5).
        var validation = await _validator.ValidateAsync(anchor);
        var status = validation.Ok
            ? AnnotationAccessStatus.Ok
            : validation.Error switch
            {
                AnchorValidationError.NotFound => AnnotationAccessStatus.NotFound,
                AnchorValidationError.Forbidden => AnnotationAccessStatus.Forbidden,
                _ => AnnotationAccessStatus.Invalid
            };
        return new AnnotationWriteAccess(status, context, permissions, validation.SubjectFacts, validation.Reason);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<int>> FilterRecipientsAsync(CellAnchor anchor, IEnumerable<int> userIds)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(userIds);

        var candidates = userIds.Where(id => id > 0).Distinct().ToList();
        if (candidates.Count == 0)
            return Array.Empty<int>();

        // SECURITY-AUDITED: SAFE — reads only (Id, CompanyId) of the explicit candidate ids, active users only, to learn
        // each recipient's HOME desk across desks (recipients are on other desks than the request's tenant). It
        // authorizes nothing by itself: each recipient then goes through the Project-bounded resolver and CanRead.
        var homeDesks = await _db.Users.IgnoreQueryFilters()
            .Where(u => candidates.Contains(u.Id) && u.IsActive)
            .Select(u => new { u.Id, u.CompanyId })
            .ToDictionaryAsync(u => u.Id, u => u.CompanyId);

        var readers = new List<int>();
        foreach (var userId in candidates)
        {
            if (!homeDesks.TryGetValue(userId, out var homeDesk) || homeDesk <= 0)
                continue;

            // The recipient's own view: their home desk is the active desk (never the sender's switched desk).
            var resolver = new CalendarScopeResolver(_db, new HomeDeskTenant(homeDesk), _grantService, _jobTypeService);
            var context = await resolver.ResolveAsync(anchor.Calendar.ScopeKey, userId);
            if (!context.CanView)
                continue;
            if ((await GetPermissionsAsync(context, userId)).CanRead(anchor))
                readers.Add(userId);
        }
        return readers;
    }

    // ---------------------------------------------------------------------------------------------------------------

    private Task<int?> MoleculeAreaAsync(int moleculeId) =>
        // Molecule has no tenant query filter.
        _db.Molecules.Where(m => m.Id == moleculeId).Select(m => (int?)m.AreaId).FirstOrDefaultAsync();

    /// <summary>The shift types the calendar renders (both levels: a tab shows a subset) that the caller may assign —
    /// one <see cref="IShiftAssignScope.CanAssignAsync"/> per distinct scope.</summary>
    private async Task<IReadOnlySet<int>> AssignableShiftTypesAsync(int userId, int moleculeId, int? areaId, int? jobTypeId)
    {
        // ShiftType has no tenant query filter.
        var types = await ShiftCalendarQueries.ShiftTypesForCalendar(_db.ShiftTypes, moleculeId, areaId, jobTypeId)
            .AsNoTracking()
            .ToListAsync();

        var verdicts = new Dictionary<(int?, ShiftScope, int?, int?, int?), bool>();
        var assignable = new HashSet<int>();
        foreach (var type in types)
        {
            var key = (type.CompanyId, type.Scope, type.AreaId, type.MoleculeId, type.JobTypeId);
            if (!verdicts.TryGetValue(key, out var verdict))
            {
                verdict = await _shiftAssignScope.CanAssignAsync(userId, type);
                verdicts[key] = verdict;
            }
            if (verdict)
                assignable.Add(type.Id);
        }
        return assignable;
    }

    /// <summary>The caller's usable rows of a grant: CanOwn, never a self-scoped (all-null) row.</summary>
    private async Task<List<Grant>> UsableRowsAsync(int userId, string grantKey)
    {
        var grantType = await _grantService.GetGrantTypeByKeyAsync(grantKey);
        if (grantType == null)
            return new List<Grant>();
        var rows = await _grantService.GetUserGrantsByTypeAsync(userId, grantType.Id);
        return rows.Where(r => r.CanOwn && !IsSelfScoped(r)).ToList();
    }

    private static bool IsSelfScoped(Grant g)
        => !g.ProjectId.HasValue && !g.AreaId.HasValue && !g.MoleculeId.HasValue
           && !g.DepartmentId.HasValue && !g.CompanyId.HasValue && !g.JobTypeId.HasValue;

    /// <summary>N: a usable row whose (broadest) scope lies inside <paramref name="projectId"/> — Project, Area,
    /// Molecule, Department (its molecule), Company (its molecule) or a job-type-only row (the job type's area).</summary>
    private async Task<bool> HoldsInProjectAsync(int userId, string grantKey, int projectId)
    {
        var rows = await UsableRowsAsync(userId, grantKey);
        if (rows.Count == 0)
            return false;
        if (rows.Any(r => r.ProjectId == projectId))
            return true;

        var rest = rows.Where(r => !r.ProjectId.HasValue).ToList();
        var areaIds = rest.Where(r => r.AreaId.HasValue).Select(r => r.AreaId!.Value).ToList();
        var narrower = rest.Where(r => !r.AreaId.HasValue).ToList();
        var moleculeIds = narrower.Where(r => r.MoleculeId.HasValue).Select(r => r.MoleculeId!.Value).ToList();
        var narrowest = narrower.Where(r => !r.MoleculeId.HasValue).ToList();
        var departmentIds = narrowest.Where(r => r.DepartmentId.HasValue).Select(r => r.DepartmentId!.Value).ToList();
        var deskRows = narrowest.Where(r => !r.DepartmentId.HasValue).ToList();
        var companyIds = deskRows.Where(r => r.CompanyId.HasValue).Select(r => r.CompanyId!.Value).ToList();
        var jobTypeIds = deskRows.Where(r => !r.CompanyId.HasValue && r.JobTypeId.HasValue)
            .Select(r => r.JobTypeId!.Value).ToList();

        // Area, Molecule, Department, Company and JobType have no tenant query filter; each query tests only the
        // caller's own grant scopes against the calendar's Project.
        if (areaIds.Count > 0 && await _db.Areas.AnyAsync(a => areaIds.Contains(a.Id) && a.ProjectId == projectId))
            return true;
        if (moleculeIds.Count > 0
            && await _db.Molecules.AnyAsync(m => moleculeIds.Contains(m.Id) && m.Area.ProjectId == projectId))
            return true;
        if (departmentIds.Count > 0
            && await _db.Departments.AnyAsync(d => departmentIds.Contains(d.Id) && d.Molecule.Area.ProjectId == projectId))
            return true;
        if (companyIds.Count > 0
            && await _db.Companies.AnyAsync(c => companyIds.Contains(c.Id) && c.Molecule != null
                && c.Molecule.Area.ProjectId == projectId))
            return true;
        return jobTypeIds.Count > 0
            && await _db.JobTypes.AnyAsync(j => jobTypeIds.Contains(j.Id) && j.Area.ProjectId == projectId);
    }

    /// <summary>The grant covers the molecule: <see cref="IGrantService.HasGrantWithScopeAsync"/> with the molecule
    /// (Project / Area / Molecule rows; self-scoped rows are skipped there), or a desk-scoped row whose desk belongs to
    /// the molecule (HasGrantWithScopeAsync has no desk → molecule cascade).</summary>
    private async Task<bool> CoversMoleculeAsync(int userId, string grantKey, int moleculeId)
    {
        if (await _grantService.HasGrantWithScopeAsync(userId, grantKey, moleculeId: moleculeId))
            return true;

        var deskIds = (await UsableRowsAsync(userId, grantKey))
            .Where(r => r.CompanyId.HasValue)
            .Select(r => r.CompanyId!.Value)
            .Distinct()
            .ToList();
        // Company has no tenant query filter; tests whether one of the caller's OWN grant desks is in the molecule.
        return deskIds.Count > 0
            && await _db.Companies.AnyAsync(c => deskIds.Contains(c.Id) && c.MoleculeId == moleculeId);
    }

    /// <summary>The grant covers the area: a usable row of the area's Project, the area, a molecule inside it, or a
    /// desk inside it without a job-type restriction — the coverage rule of
    /// <see cref="IOnDutyService.CanEditOnCallAreaAsync"/> for one grant. (HasGrantWithScopeAsync with only an area
    /// would also accept a molecule row at the caller's OWN molecule in any area, so it is not used here.)</summary>
    private async Task<bool> CoversAreaAsync(int userId, string grantKey, int areaId)
    {
        var rows = await UsableRowsAsync(userId, grantKey);
        if (rows.Count == 0)
            return false;

        // Area, Molecule and Company have no tenant query filter.
        var projectId = await _db.Areas.Where(a => a.Id == areaId).Select(a => (int?)a.ProjectId).FirstOrDefaultAsync();
        if (projectId is null)
            return false;
        if (rows.Any(r => r.ProjectId == projectId || r.AreaId == areaId))
            return true;

        var moleculeIds = await _db.Molecules.Where(m => m.AreaId == areaId).Select(m => m.Id).ToListAsync();
        if (rows.Any(r => r.MoleculeId.HasValue && moleculeIds.Contains(r.MoleculeId.Value)))
            return true;

        var deskIds = rows.Where(r => r.CompanyId.HasValue && !r.JobTypeId.HasValue)
            .Select(r => r.CompanyId!.Value).Distinct().ToList();
        return deskIds.Count > 0
            && await _db.Companies.AnyAsync(c => deskIds.Contains(c.Id) && c.MoleculeId.HasValue
                && moleculeIds.Contains(c.MoleculeId.Value));
    }

    /// <summary>A recipient's own active desk for <see cref="FilterRecipientsAsync"/>: their home desk.</summary>
    private sealed class HomeDeskTenant : ITenantResolver
    {
        private readonly int _deskId;

        public HomeDeskTenant(int deskId) => _deskId = deskId;

        public int GetCurrentTenantId() => _deskId;

        public void SetCurrentTenantId(int companyId) =>
            throw new NotSupportedException("A recipient's desk is fixed.");

        public bool HasTenant() => _deskId > 0;

        public int? GetDirectorSelectedMoleculeId() => null;
    }
}
