using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// The Shifts calendar's shared rules, each in exactly one place: which shift types a Shifts calendar (molecule, job
/// type) renders, which of them a tab shows, which people its By Person view lists, which assignments it reads and who
/// stays on a tab's roster. The Shifts page (both views), <see cref="ShiftTabService.GetShiftTypeTabMapAsync"/>,
/// <see cref="ShiftCalendarService"/> and the annotation anchor validator all call these, so the grid and the
/// validator cannot drift apart (FND-01). <see cref="ShiftTypesOfMolecule"/> and <see cref="ChoresOfMolecule"/> are the
/// molecule-level rules of the cross-calendar badges (EVT-01).
/// <para>The query methods only compose predicates: the caller picks the source (and whether tenant query filters
/// apply to it), the ordering and the materialization.</para>
/// </summary>
public static class ShiftCalendarQueries
{
    /// <summary>
    /// The shift types the Shifts calendar (<paramref name="moleculeId"/>, <paramref name="jobTypeId"/>) renders on its
    /// calendar level ("All"): the molecule's own shift types plus the area-scoped overlay of the molecule's area; on a
    /// job-typed calendar those of that job type or of no job type (shared), on a Tech calendar
    /// (<paramref name="jobTypeId"/> null) only those of no job type.
    /// </summary>
    /// <param name="shiftTypes">The source (ShiftType has no tenant query filter).</param>
    /// <param name="moleculeId">The calendar's molecule.</param>
    /// <param name="areaId">The molecule's area; null adds no area overlay.</param>
    /// <param name="jobTypeId">The calendar's job type; null for a Tech calendar.</param>
    public static IQueryable<ShiftType> ShiftTypesForCalendar(
        IQueryable<ShiftType> shiftTypes, int moleculeId, int? areaId, int? jobTypeId)
    {
        ArgumentNullException.ThrowIfNull(shiftTypes);

        var scoped = ShiftTypesOfMolecule(shiftTypes, moleculeId, areaId);

        return jobTypeId.HasValue
            ? scoped.Where(st => st.JobTypeId == jobTypeId.Value || st.JobTypeId == null)
            : scoped.Where(st => st.JobTypeId == null);
    }

    /// <summary>
    /// The shift types that belong to a molecule whatever the job type: its own shift types plus the area-scoped overlay
    /// of its area. This is the molecule rule every Shifts calendar of the molecule starts from
    /// (<see cref="ShiftTypesForCalendar"/> adds the job-type cut) and the whole rule of the cross-calendar "other shifts"
    /// badges (<see cref="ShiftCalendarService.GetOverlaysAsync"/>, EVT-01): a person's assignment on a shift type of
    /// another molecule, or of another area, is not a badge of this molecule.
    /// </summary>
    /// <param name="shiftTypes">The source (ShiftType has no tenant query filter).</param>
    /// <param name="moleculeId">The molecule.</param>
    /// <param name="areaId">The molecule's area; null adds no area overlay.</param>
    public static IQueryable<ShiftType> ShiftTypesOfMolecule(
        IQueryable<ShiftType> shiftTypes, int moleculeId, int? areaId)
    {
        ArgumentNullException.ThrowIfNull(shiftTypes);

        return areaId.HasValue
            ? shiftTypes.Where(st => st.MoleculeId == moleculeId
                || (st.Scope == ShiftScope.Area && st.AreaId == areaId.Value))
            : shiftTypes.Where(st => st.MoleculeId == moleculeId);
    }

    /// <summary>
    /// The chores that belong to a molecule: those stamped for it (<see cref="Chore.MoleculeId"/>), and legacy chores
    /// written before molecule scoping (no molecule) whose own desk (<see cref="Chore.CompanyId"/> - the assignee's desk
    /// when the chore was written) belongs to it. A legacy chore of a desk that belongs to no molecule belongs to none.
    /// The cross-calendar chore badges of <see cref="ShiftCalendarService.GetOverlaysAsync"/> use it (EVT-01).
    /// </summary>
    /// <param name="chores">The source. Chores span every desk of the molecule, so callers pass it with the tenant
    /// query filters ignored.</param>
    /// <param name="companies">The desks (Company has no tenant query filter).</param>
    /// <param name="moleculeId">The molecule.</param>
    public static IQueryable<Chore> ChoresOfMolecule(
        IQueryable<Chore> chores, IQueryable<Company> companies, int moleculeId)
    {
        ArgumentNullException.ThrowIfNull(chores);
        ArgumentNullException.ThrowIfNull(companies);

        return chores.Where(c => c.MoleculeId == moleculeId
            || (c.MoleculeId == null
                && companies.Any(desk => desk.Id == c.CompanyId && desk.MoleculeId == moleculeId)));
    }

    /// <summary>
    /// The chores that belong to any of several molecules: the set form of <see cref="ChoresOfMolecule"/> (the same rule per
    /// molecule, one query for the whole set). An empty set belongs to no chore.
    /// </summary>
    /// <param name="chores">The source. Chores span every desk of the molecules, so callers pass it with the tenant
    /// query filters ignored.</param>
    /// <param name="companies">The desks (Company has no tenant query filter).</param>
    /// <param name="moleculeIds">The molecules.</param>
    public static IQueryable<Chore> ChoresOfMolecules(
        IQueryable<Chore> chores, IQueryable<Company> companies, IReadOnlyCollection<int> moleculeIds)
    {
        ArgumentNullException.ThrowIfNull(chores);
        ArgumentNullException.ThrowIfNull(companies);
        ArgumentNullException.ThrowIfNull(moleculeIds);

        // An array of nullable ids, so EF translates Contains against the nullable MoleculeId columns.
        var ids = moleculeIds.Select(id => (int?)id).ToArray();

        return chores.Where(c => ids.Contains(c.MoleculeId)
            || (c.MoleculeId == null
                && companies.Any(desk => desk.Id == c.CompanyId && ids.Contains(desk.MoleculeId))));
    }

    /// <summary>
    /// The shift-type ids a tab shows: those whose entry in <paramref name="tabMap"/> (the map of
    /// <see cref="IShiftTabService.GetShiftTypeTabMapAsync"/> for the tab's own molecule and job type) contains
    /// <paramref name="tabId"/> — the tab's selection (an empty selection = every shift type of the calendar), plus the
    /// rows that render on every tab (HOME/HOME_PM/HOME_AM/OFFLINE and, on a job-typed calendar, the shared rows of no
    /// job type). The map only holds active tabs, so an inactive or foreign tab shows nothing.
    /// </summary>
    public static HashSet<int> ShiftTypeIdsOnTab(IReadOnlyDictionary<int, HashSet<int>> tabMap, int tabId)
    {
        ArgumentNullException.ThrowIfNull(tabMap);

        return tabMap.Where(entry => entry.Value.Contains(tabId)).Select(entry => entry.Key).ToHashSet();
    }

    /// <summary>
    /// The By Person roster of the Shifts calendar (<paramref name="moleculeId"/>, <paramref name="jobTypeId"/>): active
    /// people who are not group users, whose home desk belongs to the molecule, of the calendar's job type (any job
    /// type on a Tech calendar).
    /// </summary>
    /// <param name="users">The source. The roster spans every desk of the molecule, so callers pass it with the
    /// tenant query filters ignored.</param>
    /// <param name="companies">The desks (Company has no tenant query filter).</param>
    /// <param name="moleculeId">The calendar's molecule.</param>
    /// <param name="jobTypeId">The calendar's job type; null for a Tech calendar.</param>
    public static IQueryable<AppUser> UsersForCalendar(
        IQueryable<AppUser> users, IQueryable<Company> companies, int moleculeId, int? jobTypeId)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(companies);

        var roster = users.Where(u => u.IsActive
            && u.AccountType != AccountType.GroupUser
            && companies.Any(c => c.Id == u.CompanyId && c.MoleculeId == moleculeId));

        return jobTypeId.HasValue
            ? roster.Where(u => u.JobTypeId == jobTypeId.Value)
            : roster;
    }

    /// <summary>
    /// The assignments the Shifts calendar (<paramref name="moleculeId"/>, <paramref name="jobTypeId"/>) reads: slots of
    /// instances whose shift type belongs to the molecule, of the calendar's job type or of no job type (only of no job
    /// type on a Tech calendar). Area-scoped shift types without a molecule are not read.
    /// </summary>
    /// <param name="assignments">The source. Assignments span every desk of the molecule, so callers pass it with the
    /// tenant query filters ignored.</param>
    /// <param name="moleculeId">The calendar's molecule.</param>
    /// <param name="jobTypeId">The calendar's job type; null for a Tech calendar.</param>
    public static IQueryable<ShiftAssignment> AssignmentsForCalendar(
        IQueryable<ShiftAssignment> assignments, int moleculeId, int? jobTypeId)
    {
        ArgumentNullException.ThrowIfNull(assignments);

        var scoped = assignments.Where(sa => sa.ShiftInstance.ShiftType.MoleculeId == moleculeId);

        return jobTypeId.HasValue
            ? scoped.Where(sa => sa.ShiftInstance.ShiftType.JobTypeId == jobTypeId.Value
                || sa.ShiftInstance.ShiftType.JobTypeId == null)
            : scoped.Where(sa => sa.ShiftInstance.ShiftType.JobTypeId == null);
    }

    /// <summary>
    /// True when a shift type shows on EVERY tab of the Shifts calendar whatever the tab ticks (PF7): HOME (and the HOME_PM
    /// variants) and OFFLINE always do, and so does a shared type (no job type) on a job-typed calendar. The clause for shared
    /// types is gated on the calendar's job type: on a Tech calendar (<paramref name="calendarJobTypeId"/> null) every type has
    /// no job type, so it would swallow the tab's own ticks. One rule for the tab map, the Tabs editor's coverage warning and
    /// the editor's disabled "always shown" rows.
    /// </summary>
    /// <param name="calendarJobTypeId">The calendar's job type; null for a Tech calendar.</param>
    /// <param name="typeJobTypeId">The shift type's job type; null when shared.</param>
    /// <param name="key">The shift type's key.</param>
    public static bool IsOnEveryTab(int? calendarJobTypeId, int? typeJobTypeId, string key)
        => (calendarJobTypeId.HasValue && typeJobTypeId == null)
            || ShiftType.IsHomeKey(key) || key == ShiftType.KEY_OFFLINE;

    /// <summary>
    /// THE rule for what a tab shows, kept once so the grid, the note validator, the Tabs page and its warnings cannot drift. A tab is
    /// "restricted" when it ticks at least one shift type or one category; a tab that ticks nothing shows every shift type. A restricted
    /// tab shows the shift types ticked directly, every shift type whose category is ticked (so a type added to the category later
    /// appears too) and the rows that render on every tab. Restricted-ness comes from what is TICKED, never from what it resolves to:
    /// a tab that ticks only a category with no shift types shows just the every-tab rows, it does not flip to "all".
    /// </summary>
    /// <param name="alwaysOnEveryTab"><see cref="IsOnEveryTab"/> for the shift type.</param>
    /// <param name="explicitIds">The tab's directly ticked shift types (<see cref="IShiftTabService.GetShiftTypeIdsForTabAsync"/>).</param>
    /// <param name="categoryIds">The tab's ticked categories (<see cref="IShiftTabService.GetCategoryIdsForTabAsync"/>).</param>
    /// <param name="shiftTypeId">The shift type asked about.</param>
    /// <param name="shiftTypeCategoryId">The shift type's category, null when it has none.</param>
    public static bool TabShowsShiftType(bool alwaysOnEveryTab, IReadOnlySet<int> explicitIds, IReadOnlySet<int> categoryIds,
        int shiftTypeId, int? shiftTypeCategoryId)
        => alwaysOnEveryTab
            || (explicitIds.Count == 0 && categoryIds.Count == 0)
            || explicitIds.Contains(shiftTypeId)
            || (shiftTypeCategoryId is int category && categoryIds.Contains(category));

    /// <summary>
    /// L31: whether an assignment on this shift type can pull a person ONTO a tab's roster as a cross-over row. A type that is
    /// <see cref="IsOnEveryTab"/> (HOME and OFFLINE, and a shared type on a job-typed calendar) still SHOWS on every tab (PF7), but it
    /// belongs to no tab, so it must not make the people of other desks part of every tab's roster: the generated HOME rotations (four
    /// months ahead) put every person of a home type on every tab, and an approved vacation puts them there as well. Only a row on a type
    /// the tab itself can choose counts. The people of the tab's own desks, and those with a live membership of one, are listed whatever
    /// they hold (see <see cref="IsOnTabRoster"/>).
    /// </summary>
    /// <param name="calendarJobTypeId">The calendar's job type; null for a Tech calendar.</param>
    /// <param name="typeJobTypeId">The shift type's job type; null when shared.</param>
    /// <param name="key">The shift type's key.</param>
    public static bool PullsOntoTab(int? calendarJobTypeId, int? typeJobTypeId, string key)
        => !IsOnEveryTab(calendarJobTypeId, typeJobTypeId, key);

    /// <summary>
    /// Whether a person of the calendar's roster stays on a tab's roster: the tab names no desk (no restriction — the
    /// whole molecule), or their home desk is one of the tab's desks, or a live (non-deleted) membership of theirs is in
    /// one of the tab's desks (a person on several desks shows on the tab of each; the home-desk and membership halves are
    /// the tab picker's rule, <see cref="IShiftTabService.GetInTabUserIdsAsync"/>), or they have a cross-over row (an
    /// assignment on a shift type the tab shows that <see cref="PullsOntoTab"/> — HOME, OFFLINE and the shared types are shown on
    /// every tab but pull nobody onto one (L31) — and what counts as one is the caller's window).
    /// </summary>
    /// <param name="tabCompanyIds">The tab's desks (<see cref="IShiftTabService.GetCompanyIdsForTabAsync"/>).</param>
    /// <param name="homeDeskId">The person's home desk (<see cref="AppUser.CompanyId"/>).</param>
    /// <param name="memberDeskIds">The desks the person holds a live membership of
    /// (<see cref="LiveMembershipsInDesks"/>; only the tab's desks need be loaded).</param>
    /// <param name="hasCrossOverRow">Whether the person has a cross-over row on the tab.</param>
    public static bool IsOnTabRoster(IReadOnlySet<int> tabCompanyIds, int homeDeskId, IReadOnlySet<int> memberDeskIds,
        bool hasCrossOverRow)
    {
        ArgumentNullException.ThrowIfNull(tabCompanyIds);
        ArgumentNullException.ThrowIfNull(memberDeskIds);

        return tabCompanyIds.Count == 0 || tabCompanyIds.Contains(homeDeskId) || tabCompanyIds.Overlaps(memberDeskIds)
            || hasCrossOverRow;
    }

    /// <summary>
    /// The live (non-deleted) memberships of <paramref name="userIds"/> in <paramref name="deskIds"/>: the input of
    /// <see cref="IsOnTabRoster"/>'s <c>memberDeskIds</c>. Narrowed to the tab's own desks and to the people asked about, so
    /// no membership outside either is read; the people are always ones already on the calendar's roster
    /// (<see cref="UsersForCalendar"/>), so a membership never adds a person to a molecule they are not on.
    /// </summary>
    /// <param name="memberships">The source. <see cref="CompanyMembership"/> carries no tenant query filter; callers pass
    /// it with the query filters ignored, as every cross-desk read.</param>
    /// <param name="userIds">The people to read (the roster's, or the one subject's).</param>
    /// <param name="deskIds">The tab's desks (<see cref="IShiftTabService.GetCompanyIdsForTabAsync"/>).</param>
    public static IQueryable<CompanyMembership> LiveMembershipsInDesks(
        IQueryable<CompanyMembership> memberships, IReadOnlyCollection<int> userIds, IReadOnlyCollection<int> deskIds)
    {
        ArgumentNullException.ThrowIfNull(memberships);
        ArgumentNullException.ThrowIfNull(userIds);
        ArgumentNullException.ThrowIfNull(deskIds);

        return memberships.Where(m => !m.IsDeleted && deskIds.Contains(m.CompanyId) && userIds.Contains(m.UserId));
    }
}
