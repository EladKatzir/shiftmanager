using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// The one home of the Chores and Overview roster predicates: who a Chores calendar (molecule) and an Overview
/// calendar (desk) show. The Chores page (<c>ChoresModel.GetUsersForMoleculeAsync</c>), the Overview page
/// (<c>OverviewModel.LoadUsersAsync</c>) and the annotation anchor validator all call these, so a roster change
/// reaches the grid and the validator together. The Shifts rosters live in <see cref="ShiftCalendarQueries"/>.
///
/// <para>Each function is IQueryable in, IQueryable out and translates on SQLite. They neither order nor project:
/// each caller keeps its own order and projection. The callers pass the users set they read (usually
/// <c>Users.IgnoreQueryFilters()</c>, because both rosters can span desks other than the request's) and own the
/// matching <c>SECURITY-AUDITED</c> comment.</para>
/// </summary>
public static class CalendarRosterQueries
{
    /// <summary>
    /// The Chores roster of a molecule: active Standard accounts (Mil and GroupUser excluded) whose home desk belongs to
    /// the molecule and who take part in chores (D9): opted in through <see cref="AppUser.DoesChores"/> or a member of
    /// at least one chore category.
    /// </summary>
    /// <param name="users">The users to filter.</param>
    /// <param name="companies">The desks (Company has no tenant query filter).</param>
    /// <param name="moleculeId">The Chores calendar's molecule.</param>
    public static IQueryable<AppUser> UsersForChores(IQueryable<AppUser> users, IQueryable<Company> companies,
        int moleculeId)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(companies);
        return users.Where(u => u.IsActive
            && u.AccountType == AccountType.Standard
            && (u.DoesChores || u.ChoreCategories.Count > 0)
            && companies.Any(c => c.Id == u.CompanyId && c.MoleculeId == moleculeId));
    }

    /// <summary>
    /// The Overview roster of a desk: the Standard accounts (Mil and GroupUser excluded) whose home desk it is, active or
    /// not. The page narrows it by its users filter (active by default, inactive on request); a person of the desk is
    /// on the calendar under one filter or the other.
    /// </summary>
    /// <param name="users">The users to filter.</param>
    /// <param name="deskCompanyId">The Overview calendar's desk.</param>
    public static IQueryable<AppUser> UsersForOverview(IQueryable<AppUser> users, int deskCompanyId)
    {
        ArgumentNullException.ThrowIfNull(users);
        return users.Where(u => u.CompanyId == deskCompanyId && u.AccountType == AccountType.Standard);
    }

    /// <summary>
    /// The Team page's rows of a desk (<c>TeamModel.LoadUsersAsync</c>): the ACTIVE Standard accounts of the desk who hold one of
    /// the given job types. The page passes the one job type the viewer picked; the cell labels of a Team projection pass every
    /// job type the page offers for the desk's molecule (the viewer may pick any of them), so a person is named to a Team-only
    /// viewer exactly when the Team page could show them. A person without a job type is on no Team row.
    /// </summary>
    /// <param name="users">The users to filter.</param>
    /// <param name="deskCompanyId">The desk whose Team calendar it is.</param>
    /// <param name="jobTypeIds">The job type(s) of the rows.</param>
    public static IQueryable<AppUser> UsersForTeam(IQueryable<AppUser> users, int deskCompanyId, IReadOnlyCollection<int> jobTypeIds)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(jobTypeIds);
        return users.Where(u => u.CompanyId == deskCompanyId
                             && u.JobTypeId != null
                             && jobTypeIds.Contains(u.JobTypeId.Value)
                             && u.AccountType == AccountType.Standard
                             && u.IsActive);
    }
}
