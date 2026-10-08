using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// GetAuthorIdsAsync feeds the Chores grid's note-× decision (entryId -> CreatedByUserId). An entry's CompanyId
/// is its ROW user's company, so the lookup must read across companies. These tests use a TENANT-AWARE context
/// (viewer = company 1): the resolver-less fixture registers no query filters, which would make a
/// "cross-company" assertion pass even if IgnoreQueryFilters() were removed from the service.
/// Seed: company 1 notes 1 and 2 (authors 7 and 8); company 2 note 3 (author 9).
/// </summary>
public sealed class CalendarTextEntryServiceAuthorIdsTests
{
    private const int AuthorA = 7, AuthorB = 8, AuthorC = 9;
    private static readonly DateOnly D = new(2026, 10, 9);

    private static async Task<SqliteDbContextFixture> TenantOneFixtureAsync()
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(1); // viewer is in company 1
        return await SqliteDbContextFixture.CreateAsync(tenant.Object);
    }

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = 1, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 },
            new Company { Id = 2, Name = "B", Slug = "b", DisplayName = "B", MoleculeId = 1 });
        db.Users.AddRange(
            new AppUser { Id = AuthorA, Email = "a@test", DisplayName = "A", CompanyId = 1, IsActive = true },
            new AppUser { Id = AuthorB, Email = "b@test", DisplayName = "B", CompanyId = 1, IsActive = true },
            new AppUser { Id = AuthorC, Email = "c@test", DisplayName = "C", CompanyId = 2, IsActive = true });
        await db.SaveChangesAsync();

        db.CalendarTextEntries.AddRange(
            new CalendarTextEntry { Id = 1, UserId = AuthorA, Date = D, Text = "n1", CompanyId = 1, CreatedByUserId = AuthorA },
            new CalendarTextEntry { Id = 2, UserId = AuthorA, Date = D, Text = "n2", CompanyId = 1, CreatedByUserId = AuthorB },
            new CalendarTextEntry { Id = 3, UserId = AuthorC, Date = D, Text = "n3", CompanyId = 2, CreatedByUserId = AuthorC });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Fixture_AppliesTheCompanyFilter_SoTheCrossCompanyTestMeansSomething()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        // Three notes exist across companies 1-2, but only the two in the viewer's company are visible to a plain
        // (filtered) read. If this returns 3 the fixture has no tenant filter and the cross-company test is vacuous.
        (await f.Db.CalendarTextEntries.CountAsync()).Should().Be(2, "the company filter must be active in this fixture");
    }

    [Fact]
    public async Task EmptyInput_ReturnsAnEmptyDictionary()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        var result = await new CalendarTextEntryService(f.Db).GetAuthorIdsAsync(Array.Empty<int>());

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task DuplicateIds_AppearOnce_WithTheRightAuthor()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        var result = await new CalendarTextEntryService(f.Db).GetAuthorIdsAsync(new[] { 1, 2, 1, 2, 1 });

        result.Should().BeEquivalentTo(new Dictionary<int, int> { [1] = AuthorA, [2] = AuthorB });
    }

    [Fact]
    public async Task IdsFromTwoCompanies_AreBothReturned()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        // Note 3 belongs to company 2; the viewer is in company 1.
        var result = await new CalendarTextEntryService(f.Db).GetAuthorIdsAsync(new[] { 1, 3 });

        result.Should().BeEquivalentTo(new Dictionary<int, int> { [1] = AuthorA, [3] = AuthorC });
    }

    [Fact]
    public async Task AnUnknownId_IsSimplyAbsent()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        var result = await new CalendarTextEntryService(f.Db).GetAuthorIdsAsync(new[] { 2, 999 });

        result.Should().BeEquivalentTo(new Dictionary<int, int> { [2] = AuthorB });
        result.Should().NotContainKey(999);
    }
}
