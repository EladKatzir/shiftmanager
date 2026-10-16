using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Helpers;

/// <summary>
/// <see cref="SqliteDbContextFixture.CreateContext"/> hands out additional contexts over the fixture's single
/// open in-memory connection. Concurrency tests need exactly that: two contexts with separate change trackers
/// that see the same database.
/// </summary>
public sealed class SqliteDbContextFixtureTests
{
    [Fact]
    public async Task CreateContext_ReturnsANewContext_ThatSeesAndIsSeenByTheOthers()
    {
        await using var fixture = await SqliteDbContextFixture.CreateAsync();
        await using var writer = fixture.CreateContext();
        await using var reader = fixture.CreateContext();

        writer.Should().NotBeSameAs(reader);
        writer.Should().NotBeSameAs(fixture.Db);
        reader.Should().NotBeSameAs(fixture.Db);

        writer.Projects.Add(new Project { Name = "P", DisplayName = "Original" });
        await writer.SaveChangesAsync();

        // A commit made through one context is visible to a context created later AND to the fixture's own Db.
        (await reader.Projects.AsNoTracking().SingleAsync()).DisplayName.Should().Be("Original");
        (await fixture.Db.Projects.AsNoTracking().SingleAsync()).DisplayName.Should().Be("Original");
    }

    [Fact]
    public async Task CreateContext_ContextsKeepSeparateChangeTrackers_UntilReloaded()
    {
        await using var fixture = await SqliteDbContextFixture.CreateAsync();
        await using var first = fixture.CreateContext();
        await using var second = fixture.CreateContext();

        first.Projects.Add(new Project { Name = "P", DisplayName = "Original" });
        await first.SaveChangesAsync();

        var tracked = await first.Projects.SingleAsync();
        var other = await second.Projects.SingleAsync();
        other.DisplayName = "Changed by second";
        await second.SaveChangesAsync();

        // `first` already tracks the row, so a plain query returns its stale copy: the trackers are independent.
        tracked.DisplayName.Should().Be("Original");
        await first.Entry(tracked).ReloadAsync();
        tracked.DisplayName.Should().Be("Changed by second", "the commit was made on the shared connection");
    }

    [Fact]
    public async Task CreateContext_KeepsTheFixturesTenantFilter()
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(1);
        await using var fixture = await SqliteDbContextFixture.CreateAsync(tenant.Object);
        await SeedTwoCompaniesWithOneChoreEachAsync(fixture.Db);

        await using var second = fixture.CreateContext();

        // Chore has a per-company query filter; both contexts must apply the same resolver, otherwise a test
        // that opens a second context would silently see other companies' rows.
        (await fixture.Db.Chores.CountAsync()).Should().Be(1, "the fixture's own context filters to company 1");
        (await second.Chores.CountAsync()).Should().Be(1, "the second context uses the same resolver");
    }

    [Fact]
    public async Task CreateContext_WithoutAResolver_DoesNotFilter()
    {
        await using var fixture = await SqliteDbContextFixture.CreateAsync();
        await SeedTwoCompaniesWithOneChoreEachAsync(fixture.Db);

        await using var second = fixture.CreateContext();

        (await second.Chores.CountAsync()).Should().Be(2, "no resolver means no company filter, as for fixture.Db");
    }

    private static async Task SeedTwoCompaniesWithOneChoreEachAsync(AppDbContext db)
    {
        var date = new DateOnly(2026, 10, 14);
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = 1, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 },
            new Company { Id = 2, Name = "B", Slug = "b", DisplayName = "B", MoleculeId = 1 });
        db.Users.AddRange(
            new AppUser { Id = 10, Email = "u10@test", DisplayName = "U10", CompanyId = 1, IsActive = true },
            new AppUser { Id = 20, Email = "u20@test", DisplayName = "U20", CompanyId = 2, IsActive = true });
        await db.SaveChangesAsync();

        db.Chores.AddRange(
            new Chore { Id = 1, CompanyId = 1, MoleculeId = 1, UserId = 10, Date = date, Title = "company 1", CreatedBy = 10 },
            new Chore { Id = 2, CompanyId = 2, MoleculeId = 1, UserId = 20, Date = date, Title = "company 2", CreatedBy = 10 });
        await db.SaveChangesAsync();
    }
}
