using ShiftManager.Data.SeedData;
using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// Which desks Justice counts (plan 4.1): never a headquarters desk, never one of the seeded end-to-end test desks, matched
/// by exact slug. The rules are composed on <see cref="IQueryable{T}"/> so the filtering happens in SQL; a desk with no slug
/// is a real desk. A molecule or an area is the set of its counted desks.
/// </summary>
internal static class JusticeScopeRules
{
    // An array, so EF translates Contains; private so nothing can mutate it.
    private static readonly string[] TestDeskSlugArray =
    {
        TestDataSeed.TestCompanies.EmptyCalendarCompanySlug,
        TestDataSeed.TestCompanies.FullCalendarCompanySlug,
        TestDataSeed.TestCompanies.MultiCompanyASlug,
        TestDataSeed.TestCompanies.MultiCompanyBSlug,
    };

    /// <summary>The slugs the test-data seeder creates (<see cref="TestDataSeed.TestCompanies"/>), read-only.</summary>
    internal static IReadOnlyList<string> TestDeskSlugs => TestDeskSlugArray;

    /// <summary>Desks that count: not headquarters, not a seeded test desk.</summary>
    internal static IQueryable<Company> CountedDesks(IQueryable<Company> companies)
        => companies.Where(c => !c.IsHeadquarters && (c.Slug == null || !TestDeskSlugArray.Contains(c.Slug)));

    /// <summary>The counted desks of one molecule.</summary>
    internal static IQueryable<Company> DesksOfMolecule(IQueryable<Company> companies, int moleculeId)
        => CountedDesks(companies).Where(c => c.MoleculeId == moleculeId);

    /// <summary>The counted desks of several molecules.</summary>
    internal static IQueryable<Company> DesksOfMolecules(IQueryable<Company> companies, IReadOnlyCollection<int> moleculeIds)
    {
        var ids = moleculeIds.Select(id => (int?)id).ToArray();
        return CountedDesks(companies).Where(c => ids.Contains(c.MoleculeId));
    }

    /// <summary>The counted desks of every molecule of an area.</summary>
    internal static IQueryable<Company> DesksOfArea(IQueryable<Company> companies, IQueryable<Molecule> molecules, int areaId)
        => CountedDesks(companies).Where(c => molecules.Where(m => m.AreaId == areaId).Select(m => (int?)m.Id).Contains(c.MoleculeId));
}
