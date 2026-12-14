using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;

namespace ShiftManager.Services;

/// <summary>Where a person is a row: the molecule and the desk (company) of their HOME, and their job type.</summary>
internal sealed record PersonHome(int UserId, int MoleculeId, int CompanyId, int? JobTypeId);

/// <summary>
/// FX-2 round 2 (F1): the home of each of some people, for the broadcasters that tell the calendars OVERLAYING a write (the Chores
/// calendar and the Overview / Team of the person's desk, or the Shifts calendars of the person's job type) to refresh. One query per
/// 500 people, only ids selected; people without a desk that belongs to a molecule are left out (they are a row of no calendar).
/// </summary>
internal static class CalendarHomes
{
    public static async Task<List<PersonHome>> ResolveAsync(AppDbContext db, IEnumerable<int> userIds)
    {
        var ids = userIds.Where(id => id > 0).Distinct().ToList();
        var homes = new List<PersonHome>();
        // SECURITY-AUDITED: SAFE - users by explicit id; only the ids of their HOME desk, its molecule and their job type are selected,
        // nothing about the person. Company carries no tenant filter.
        foreach (var chunk in ids.Chunk(500))
        {
            homes.AddRange(await (from u in db.Users.IgnoreQueryFilters().AsNoTracking()
                                  where chunk.Contains(u.Id)
                                  join c in db.Companies.AsNoTracking() on u.CompanyId equals c.Id
                                  where c.MoleculeId != null
                                  select new PersonHome(u.Id, c.MoleculeId!.Value, c.Id, u.JobTypeId)).ToListAsync());
        }
        return homes;
    }
}
