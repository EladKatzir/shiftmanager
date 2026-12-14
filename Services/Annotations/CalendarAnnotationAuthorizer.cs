using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// <see cref="ICalendarAnnotationAuthorizer"/>: 05 §7 over the existing scoped checks — never a new grant, never a
/// change to <see cref="IGrantService"/>, <see cref="IShiftAssignScope"/> or <see cref="IOnDutyService"/> semantics,
/// never the unscoped <c>HasGrantAsync</c>.
/// <para><b>Project-correct rights (FND-04 fix round 1, I-1; PDR-09 tenant = Project).</b> Some consumed checks accept a
/// grant without asking whether it belongs to the calendar's Project: <see cref="IShiftAssignScope"/> and
/// <see cref="IOnDutyService.CanEditOnCallAreaAsync"/> start with an unscoped AdminAccess test, and
/// <see cref="IGrantService.HasGrantWithScopeAsync"/> lets a Project-scoped row cover any molecule or desk through the
/// caller's HOME Project. Their semantics are protected, so every right conferred here is the consumed verdict (where
/// the brief names one) AND a usable row of a conferring grant that COVERS the target (<see cref="Covers"/>): a row of
/// the target's own Project, its area, a molecule or a desk of the target — compared with the row's own scope, never the
/// caller's home path.</para>
/// <list type="bullet">
/// <item>N (every calendar): a usable <c>WriteOverviewNotes</c> row whose scope lies inside the calendar's Project.
/// R101: N gates EVERY write (Free Text of every kind, notes, the moderator delete).</item>
/// <item>Shifts: A_cal header/person-day = <see cref="IShiftAssignScope.CanAssignForCalendarAsync"/>(m, jt) ∧ AdminAccess
/// or AssignShifts (job-type compatible) covering the molecule; A_cal of a slot =
/// <see cref="IShiftAssignScope.CanAssignAsync"/>(shift type) ∧ the same coverage of the TYPE's scope (its desk, its
/// area for an area-wide type — RD-03 — or its molecule), for every type the calendar renders. Mod_cal = the anchor's
/// A_cal (PDR-11).</item>
/// <item>Chores: A_cal = AssignChores covering the molecule (incl. a desk-scoped row whose desk is in the molecule — the
/// DepartmentLead template's SameAsRole grant); Mod_cal = AdminAccess covering it ∨ A_cal.</item>
/// <item>On-Duty: A_cal = <see cref="IOnDutyService.CanEditOnCallAreaAsync"/>(area) (P0-07, PDR-14) ∧ AdminAccess or an
/// on-call grant covering the area; Mod_cal = AdminAccess ∨ ManageOnDuty covering the area (a desk row only without a
/// job-type restriction, as CanEditOnCallAreaAsync counts it).</item>
/// <item>Overview (active desk): Free Text = WriteOverviewNotes covering the desk (today's SaveNote rule made
/// desk-scoped, D21); Mod_cal = <see cref="IGrantService.HasCalendarAssignPermissionForCompanyAsync"/>(desk) ∧ one of its
/// grants covering the desk. A Team-visible desk comes back from the resolver read-only (PDR-04).</item>
/// <item>R102: a Trainee (<see cref="UserRole.Trainee"/>) writes Free Text only on their own person-day, every kind.</item>
/// </list>
/// </summary>
public sealed class CalendarAnnotationAuthorizer : ICalendarAnnotationAuthorizer
{
    private const string NoteGrant = "WriteOverviewNotes";
    private const string AdminGrant = "AdminAccess";

    private readonly AppDbContext _db;
    private readonly IGrantService _grantService;
    private readonly IJobTypeService _jobTypeService;
    private readonly ICalendarScopeResolver _resolver;
    private readonly ICalendarAnchorValidator _validator;
    private readonly IShiftAssignScope _shiftAssignScope;
    private readonly IOnDutyService _onDutyService;
    private readonly ITeamProjectionRoster _teamRoster;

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
        // LEG-04 / SEC-1: the Team-roster gate of FilterRecipientsAsync. The roster reads through the same database and
        // job-type service and takes the calendar context as an argument (the RECIPIENT's), so it is built here rather
        // than injected: the gate cannot be left out by a registration.
        _teamRoster = new TeamProjectionRoster(db, jobTypeService);
    }

    /// <inheritdoc/>
    public async Task<CalendarAnnotationPermissions> GetPermissionsAsync(CalendarContext context, int userId)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.CanView || userId <= 0 || context.ProjectId is not int projectId)
            return CalendarAnnotationPermissions.None(userId);

        var calendar = context.Ref;
        // A ref without its own scope is refused before any grant lookup (never pass an all-null scope).
        var scopeId = calendar.Kind switch
        {
            AnnotationCalendarKind.Shifts or AnnotationCalendarKind.Chores => calendar.MoleculeId,
            AnnotationCalendarKind.OnDuty => calendar.AreaId,
            AnnotationCalendarKind.Overview => calendar.DeskCompanyId,
            _ => null
        };
        if (scopeId is not int id)
            return CalendarAnnotationPermissions.None(userId);

        // ANN-PERF (R162): the caller's grant rows are read once for this whole evaluation (on the first right that needs
        // them), not once per grant key; every right below filters them by grant type exactly as the per-key read did.
        var rows = new GrantRows(_db, _grantService, userId);
        var hasNote = await HoldsInProjectAsync(rows, NoteGrant, projectId);
        var isTrainee = await IsTraineeAsync(userId);

        switch (calendar.Kind)
        {
            case AnnotationCalendarKind.Shifts:
            {
                var molecule = await MoleculeTargetAsync(id);
                if (molecule is null)
                    return CalendarAnnotationPermissions.None(userId);
                var boardAssigner = await _shiftAssignScope.CanAssignForCalendarAsync(userId, id, calendar.JobTypeId)
                    && await AssignShiftsCoversAsync(rows, molecule, calendar.JobTypeId);
                var slots = await AssignableShiftTypesAsync(userId, rows, id, molecule.AreaId, calendar.JobTypeId);
                return new CalendarAnnotationPermissions(userId, calendar, projectId, molecule.AreaId,
                    context.ReadOnlyReason, hasNote, boardAssigner, slots, isCalendarModerator: boardAssigner,
                    canWriteDeskFreeText: false, isTrainee);
            }

            case AnnotationCalendarKind.Chores:
            {
                var molecule = await MoleculeTargetAsync(id);
                if (molecule is null)
                    return CalendarAnnotationPermissions.None(userId);
                var assigner = await CoversAsync(rows, "AssignChores", molecule);
                var moderator = assigner || await CoversAsync(rows, AdminGrant, molecule);
                return new CalendarAnnotationPermissions(userId, calendar, projectId, molecule.AreaId,
                    context.ReadOnlyReason, hasNote, assigner, assignableShiftTypeIds: null, moderator,
                    canWriteDeskFreeText: false, isTrainee);
            }

            case AnnotationCalendarKind.OnDuty:
            {
                var area = await AreaTargetAsync(id);
                if (area is null)
                    return CalendarAnnotationPermissions.None(userId);
                var adminCovers = await CoversAsync(rows, AdminGrant, area);
                var editor = await _onDutyService.CanEditOnCallAreaAsync(userId, id)
                    && (adminCovers || await AnyOnCallGrantCoversAsync(rows, area));
                var moderator = adminCovers || await CoversAsync(rows, "ManageOnDuty", area, deskRowsWithoutJobTypeOnly: true);
                return new CalendarAnnotationPermissions(userId, calendar, projectId, id, context.ReadOnlyReason,
                    hasNote, editor, assignableShiftTypeIds: null, moderator, canWriteDeskFreeText: false, isTrainee);
            }

            case AnnotationCalendarKind.Overview:
            {
                var desk = await DeskTargetAsync(id);
                if (desk is null)
                    return CalendarAnnotationPermissions.None(userId);
                var deskWriter = await CoversAsync(rows, NoteGrant, desk);
                var moderator = await _grantService.HasCalendarAssignPermissionForCompanyAsync(userId, id)
                    && (await CoversAsync(rows, AdminGrant, desk) || await CoversAsync(rows, "AssignShifts", desk)
                        || await CoversAsync(rows, "AssignChores", desk) || await CoversAsync(rows, "ManageOnDuty", desk));
                return new CalendarAnnotationPermissions(userId, calendar, projectId, areaId: null,
                    context.ReadOnlyReason, hasNote, isCalendarAssigner: false, assignableShiftTypeIds: null,
                    moderator, deskWriter, isTrainee);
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
            if (!(await GetPermissionsAsync(context, userId)).CanRead(anchor))
                continue;
            // SEC-1, in the RECIPIENT's own context: a person the Team page does not list for this recipient is a person
            // they cannot read, so they are not a reader (and get no notification at all, not a redacted one).
            if (await _teamRoster.HidesAsync(context, anchor))
                continue;
            readers.Add(userId);
        }
        return readers;
    }

    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The scope a right is checked against: its Project and the areas, molecules and desks inside it.</summary>
    private sealed record TargetScope(int ProjectId, int? AreaId, IReadOnlySet<int> AreaIds, IReadOnlySet<int> MoleculeIds,
        IReadOnlySet<int> DeskIds);

    // Molecule, Area and Company have no tenant query filter.

    /// <summary>A molecule: its Project, its area, itself and its desks.</summary>
    private async Task<TargetScope?> MoleculeTargetAsync(int moleculeId)
    {
        var molecule = await _db.Molecules.Where(m => m.Id == moleculeId)
            .Select(m => new { m.AreaId, m.Area.ProjectId })
            .FirstOrDefaultAsync();
        if (molecule is null)
            return null;
        var desks = await _db.Companies.Where(c => c.MoleculeId == moleculeId).Select(c => c.Id).ToListAsync();
        return new TargetScope(molecule.ProjectId, molecule.AreaId, new HashSet<int> { molecule.AreaId },
            new HashSet<int> { moleculeId }, desks.ToHashSet());
    }

    /// <summary>An area: its Project, itself, its molecules and their desks.</summary>
    private async Task<TargetScope?> AreaTargetAsync(int areaId)
    {
        var projectId = await _db.Areas.Where(a => a.Id == areaId).Select(a => (int?)a.ProjectId).FirstOrDefaultAsync();
        if (projectId is not int project)
            return null;
        var molecules = await _db.Molecules.Where(m => m.AreaId == areaId).Select(m => m.Id).ToListAsync();
        var desks = await _db.Companies.Where(c => c.MoleculeId.HasValue && molecules.Contains(c.MoleculeId.Value))
            .Select(c => c.Id).ToListAsync();
        return new TargetScope(project, areaId, new HashSet<int> { areaId }, molecules.ToHashSet(), desks.ToHashSet());
    }

    /// <summary>A desk: its Project, its area, its molecule and itself.</summary>
    private async Task<TargetScope?> DeskTargetAsync(int deskId)
    {
        var desk = await _db.Companies.Where(c => c.Id == deskId && c.Molecule != null)
            .Select(c => new { MoleculeId = c.MoleculeId!.Value, c.Molecule!.AreaId, c.Molecule.Area.ProjectId })
            .FirstOrDefaultAsync();
        return desk is null
            ? null
            : new TargetScope(desk.ProjectId, desk.AreaId, new HashSet<int> { desk.AreaId },
                new HashSet<int> { desk.MoleculeId }, new HashSet<int> { deskId });
    }

    /// <summary>
    /// True when one of the rows covers <paramref name="target"/>, judged by the row's OWN broadest scope (the cascade
    /// order of GrantService): a Project row of the target's Project; an Area row of one of its areas; a Molecule row of
    /// one of its molecules; a Company row of one of its desks (only without a job-type restriction when
    /// <paramref name="deskRowsWithoutJobTypeOnly"/>). Department-only and job-type-only rows cover nothing.
    /// With <paramref name="jobTypeId"/> given (<paramref name="matchJobType"/>), the row's job type must be null or equal
    /// (a target without a job type is matched only by rows without one) — ShiftAssignScope's compatibility rule.
    /// </summary>
    private static bool Covers(IEnumerable<Grant> rows, TargetScope target, bool matchJobType = false,
        int? jobTypeId = null, bool deskRowsWithoutJobTypeOnly = false)
    {
        foreach (var row in rows)
        {
            if (matchJobType && row.JobTypeId.HasValue && row.JobTypeId != jobTypeId)
                continue;

            bool covers;
            if (row.ProjectId.HasValue)
                covers = row.ProjectId.Value == target.ProjectId;
            else if (row.AreaId.HasValue)
                covers = target.AreaIds.Contains(row.AreaId.Value);
            else if (row.MoleculeId.HasValue)
                covers = target.MoleculeIds.Contains(row.MoleculeId.Value);
            else if (row.CompanyId.HasValue)
                covers = target.DeskIds.Contains(row.CompanyId.Value) && !(deskRowsWithoutJobTypeOnly && row.JobTypeId.HasValue);
            else
                covers = false;

            if (covers)
                return true;
        }
        return false;
    }

    private static async Task<bool> CoversAsync(GrantRows rows, string grantKey, TargetScope target, bool matchJobType = false,
        int? jobTypeId = null, bool deskRowsWithoutJobTypeOnly = false) =>
        Covers(await rows.UsableAsync(grantKey), target, matchJobType, jobTypeId, deskRowsWithoutJobTypeOnly);

    /// <summary>The Project-correct half of a Shifts right: AdminAccess, or AssignShifts job-type compatible with the
    /// target's job type, covering the target.</summary>
    private static async Task<bool> AssignShiftsCoversAsync(GrantRows rows, TargetScope target, int? jobTypeId) =>
        await CoversAsync(rows, AdminGrant, target)
        || await CoversAsync(rows, "AssignShifts", target, matchJobType: true, jobTypeId: jobTypeId);

    /// <summary>One of the four on-call grants (<see cref="OnDutyService.OnCallEditGrantKeys"/>) covering the area.</summary>
    private static async Task<bool> AnyOnCallGrantCoversAsync(GrantRows rows, TargetScope area)
    {
        foreach (var key in OnDutyService.OnCallEditGrantKeys)
        {
            if (await CoversAsync(rows, key, area, deskRowsWithoutJobTypeOnly: true))
                return true;
        }
        return false;
    }

    /// <summary>R102: the caller's role is Trainee.</summary>
    private async Task<bool> IsTraineeAsync(int userId)
    {
        // SECURITY-AUDITED: SAFE — reads only the Role of one user by explicit id (the caller, or a recipient in
        // FilterRecipientsAsync), whose home desk may differ from the request's tenant. It only narrows rights.
        var role = await _db.Users.IgnoreQueryFilters()
            .Where(u => u.Id == userId)
            .Select(u => (UserRole?)u.Role)
            .FirstOrDefaultAsync();
        return role == UserRole.Trainee;
    }

    /// <summary>The shift types the calendar renders (both levels: a tab shows a subset) that the caller may assign:
    /// <see cref="IShiftAssignScope.CanAssignAsync"/> ∧ the Project-correct coverage of the type's own scope — one
    /// verdict per distinct scope.</summary>
    private async Task<IReadOnlySet<int>> AssignableShiftTypesAsync(int userId, GrantRows rows, int moleculeId, int? areaId,
        int? jobTypeId)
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
                verdict = false;
                if (await _shiftAssignScope.CanAssignAsync(userId, type))
                {
                    // The type's own scope, in ShiftAssignScope's order: its desk, else an area-wide type's area, else
                    // its molecule. A type with none of them is assignable by nobody.
                    var target = type.CompanyId is int desk ? await DeskTargetAsync(desk)
                        : type.Scope == ShiftScope.Area && type.AreaId is int area ? await AreaTargetAsync(area)
                        : type.MoleculeId is int molecule ? await MoleculeTargetAsync(molecule)
                        : null;
                    verdict = target is not null && await AssignShiftsCoversAsync(rows, target, type.JobTypeId);
                }
                verdicts[key] = verdict;
            }
            if (verdict)
                assignable.Add(type.Id);
        }
        return assignable;
    }

    /// <summary>
    /// ANN-PERF (R162): the caller's grant rows for ONE <see cref="GetPermissionsAsync"/> evaluation. The rows are read once,
    /// on the first right that needs them (every row of the caller with its grant type: the rows
    /// <see cref="IGrantService.GetUserGrantsByTypeAsync"/> returns, for every type at once), instead of one
    /// <see cref="IGrantService.GetUserGrantsByTypeAsync"/> per grant key. Read-only and untracked (review M3): nothing is
    /// added to the request's change tracker, which matters for FilterRecipientsAsync (one evaluation per recipient). Nothing
    /// outlives the evaluation: the next call (another request, another recipient) reads again.
    /// </summary>
    private sealed class GrantRows
    {
        private readonly AppDbContext _db;
        private readonly IGrantService _grantService;
        private readonly int _userId;
        private List<Grant>? _all;

        public GrantRows(AppDbContext db, IGrantService grantService, int userId)
        {
            _db = db;
            _grantService = grantService;
            _userId = userId;
        }

        /// <summary>The caller's usable rows of a grant: CanOwn, never a self-scoped (all-null) row. Exactly the rows the
        /// per-key read returned (the active grant type by key, then the caller's rows of that type).</summary>
        public async Task<List<Grant>> UsableAsync(string grantKey)
        {
            var grantType = await _grantService.GetGrantTypeByKeyAsync(grantKey);
            if (grantType == null)
                return new List<Grant>();
            // The same rows as GrantService.GetUserGrantsByTypeAsync(userId, typeId) for every type (Grants of the user, with their
            // GrantType), read untracked.
            _all ??= await _db.Grants.AsNoTracking()
                .Include(g => g.GrantType)
                .Where(g => g.UserId == _userId)
                .ToListAsync();
            return _all.Where(r => r.GrantTypeId == grantType.Id && r.CanOwn && !IsSelfScoped(r)).ToList();
        }
    }

    private static bool IsSelfScoped(Grant g)
        => !g.ProjectId.HasValue && !g.AreaId.HasValue && !g.MoleculeId.HasValue
           && !g.DepartmentId.HasValue && !g.CompanyId.HasValue && !g.JobTypeId.HasValue;

    /// <summary>N: a usable row whose (broadest) scope lies inside <paramref name="projectId"/> — Project, Area,
    /// Molecule, Department (its molecule), Company (its molecule) or a job-type-only row (the job type's area).</summary>
    private async Task<bool> HoldsInProjectAsync(GrantRows grantRows, string grantKey, int projectId)
    {
        var rows = await grantRows.UsableAsync(grantKey);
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
