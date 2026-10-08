using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// The Chores calendar roster is molecule-wide, but Chore.CompanyId is the ASSIGNEE's company and Chore
/// has a per-company query filter. GetChoresForMoleculeAsync must therefore bypass that filter and scope
/// by MoleculeId, or a viewer in company A never sees company B's chores (the original bug).
/// These tests use a TENANT-AWARE context — the older fixtures have no resolver, so the filter is OFF there.
/// Seed: molecule 1 = companies 1 and 2; molecule 2 = company 3.
/// </summary>
public sealed class ChoreMoleculeReadTests
{
    private static readonly DateOnly D = new(2026, 10, 8);

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.AddRange(
            new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce },
            new Molecule { Id = 2, AreaId = 1, Name = "M2", DisplayName = "M2", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = 1, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 },
            new Company { Id = 2, Name = "B", Slug = "b", DisplayName = "B", MoleculeId = 1 },
            new Company { Id = 3, Name = "C", Slug = "c", DisplayName = "C", MoleculeId = 2 });
        db.Users.AddRange(
            new AppUser { Id = 10, Email = "u10@test", DisplayName = "U10", CompanyId = 1, IsActive = true },
            new AppUser { Id = 20, Email = "u20@test", DisplayName = "U20", CompanyId = 2, IsActive = true },
            new AppUser { Id = 30, Email = "u30@test", DisplayName = "U30", CompanyId = 3, IsActive = true });
        await db.SaveChangesAsync();

        db.ChoreTypes.Add(new ChoreType { Id = 1, MoleculeId = 1, Name = "Kitchen", DisplayName = "Kitchen", CreatedByUserId = 10 });
        await db.SaveChangesAsync();

        db.Chores.AddRange(
            new Chore { Id = 1, CompanyId = 1, MoleculeId = 1, UserId = 10, Date = D, Title = "own company", CreatedBy = 10, ChoreTypeId = 1 },
            new Chore { Id = 2, CompanyId = 2, MoleculeId = 1, UserId = 20, Date = D, Title = "sibling company", CreatedBy = 10 },
            new Chore { Id = 3, CompanyId = 3, MoleculeId = 2, UserId = 30, Date = D, Title = "other molecule", CreatedBy = 10 },
            new Chore { Id = 4, CompanyId = 2, MoleculeId = 1, UserId = 20, Date = D.AddDays(1), Title = "canceled", CreatedBy = 10,
                        CanceledAt = DateTime.UtcNow, CanceledBy = 10 },
            new Chore { Id = 5, CompanyId = 2, MoleculeId = 1, UserId = 20, Date = D.AddDays(30), Title = "out of range", CreatedBy = 10 });
        await db.SaveChangesAsync();
    }

    private static ChoreService MakeService(AppDbContext db) => new(
        db,
        Mock.Of<ITenantResolver>(),
        Mock.Of<IHttpContextAccessor>(),
        Mock.Of<IDirectorService>(),
        Mock.Of<IGrantService>(),
        Mock.Of<ILogger<ChoreService>>(),
        Mock.Of<ICompanyCacheService>(),
        BusyServiceMockFactory.Real(db),
        new EligibilityEvaluator());

    private static async Task<SqliteDbContextFixture> TenantOneFixtureAsync()
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(1); // viewer is in company 1
        return await SqliteDbContextFixture.CreateAsync(tenant.Object);
    }

    [Fact]
    public async Task Fixture_AppliesTheCompanyFilter_SoTheOtherTestsMeanSomething()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        // Five chore rows exist across companies 1-3, but only ONE belongs to the viewer's company (1).
        // A plain (filtered) read must therefore return exactly 1 — if it returns 5 the fixture has no
        // tenant filter and every other test in this class would pass for the wrong reason.
        (await f.Db.Chores.CountAsync()).Should().Be(1, "the company filter must be active in this fixture");
    }

    [Fact]
    public async Task GetChoresForMolecule_ReturnsSiblingCompanyChores_ForAViewerInAnotherCompany()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        var result = await MakeService(f.Db).GetChoresForMoleculeAsync(1, D, D.AddDays(6));

        result.Select(c => c.Id).Should().BeEquivalentTo(new[] { 1, 2 },
            "both companies of molecule 1 are in the roster; molecule 2 and canceled/out-of-range rows are not");
    }

    [Fact]
    public async Task GetChoresForMolecule_ExcludesCanceled_UnlessAsked()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);
        var svc = MakeService(f.Db);

        (await svc.GetChoresForMoleculeAsync(1, D, D.AddDays(6))).Select(c => c.Id).Should().NotContain(4);
        (await svc.GetChoresForMoleculeAsync(1, D, D.AddDays(6), includeCanceled: true)).Select(c => c.Id).Should().Contain(4);
    }

    [Fact]
    public async Task GetChoresForMolecule_IsInclusiveOfBothEndDates()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        var result = await MakeService(f.Db).GetChoresForMoleculeAsync(1, D, D);

        result.Select(c => c.Id).Should().BeEquivalentTo(new[] { 1, 2 });
    }

    [Fact]
    public async Task GetChoresForMolecule_LoadsChoreType_ForChipNaming()
    {
        await using var f = await TenantOneFixtureAsync();
        await SeedAsync(f.Db);

        var result = await MakeService(f.Db).GetChoresForMoleculeAsync(1, D, D);

        result.Single(c => c.Id == 1).ChoreType.Should().NotBeNull();
        result.Single(c => c.Id == 1).ChoreType!.Name.Should().Be("Kitchen");
    }
}
