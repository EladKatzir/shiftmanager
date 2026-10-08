using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Api.Dto;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Api;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// REST v1 chore creation. Two things matter to the Chores calendar spec:
/// (1) a created chore carries its company's MoleculeId (the calendar reads chores by MoleculeId, so a chore
/// without one is saved but never shown — the same "created chores never show" defect family as the original bug);
/// (2) V1 has no override flow, so a second same-day chore for the same user is still refused, even though the
/// database no longer has a per-day unique index.
/// </summary>
public sealed class ChoreApiServiceTests
{
    private const int CompanyId = 2, MoleculeId = 3, CreatorId = 5, AssigneeId = 7;
    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = MoleculeId, AreaId = 1, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        // A molecule whose id equals CompanyId, so stamping the company id into MoleculeId would still satisfy the
        // foreign key and only the assertion (not a constraint error) can tell the two ids apart.
        db.Molecules.Add(new Molecule { Id = CompanyId, AreaId = 1, Name = "M2", DisplayName = "M2", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = CompanyId, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = MoleculeId });
        db.Users.AddRange(
            new AppUser { Id = CreatorId, Email = "c@test", DisplayName = "Creator", CompanyId = CompanyId, IsActive = true },
            new AppUser { Id = AssigneeId, Email = "a@test", DisplayName = "Assignee", CompanyId = CompanyId, IsActive = true });
        await db.SaveChangesAsync();
    }

    private static CreateChoreDto Dto(string title)
        => new() { UserId = AssigneeId, Date = Day.ToString("yyyy-MM-dd"), Title = title };

    // The real detector, wired the same way BusyServiceTests wires it, so the refusal below is the product's
    // actual behaviour and not a mock's.
    private static BusyService CreateRealBusyService(AppDbContext db)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string key) => new LocalizedString(key, key));
        var hierarchy = new Mock<IHierarchySettingsService>();
        hierarchy.Setup(h => h.GetEffectiveSettingsAsync(It.IsAny<int>()))
            .ReturnsAsync(new EffectiveSettings(RestHours: 8, WeeklyCap: 56, "Test", "Test"));
        var configCache = new Mock<IAppConfigCacheService>();
        configCache.Setup(c => c.GetConfigAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync((AppConfig?)null);
        var config = new Mock<IConfiguration>();
        config.Setup(c => c["ApiKeyHmacSecret"]).Returns("test-busyservice-hmac-secret");

        return new BusyService(
            db, localizer.Object, NullLogger<BusyService>.Instance, hierarchy.Object, configCache.Object,
            config.Object, new CompanyMembershipService(db, NullLogger<CompanyMembershipService>.Instance),
            new EligibilityEvaluator());
    }

    [Fact]
    public async Task CreateChoreAsync_StampsTheCompanysMoleculeId()
    {
        await using var fixture = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(fixture.Db);
        var busy = new Mock<IBusyService>();
        busy.Setup(b => b.ValidateAsync(It.IsAny<BusyTarget>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>()))
            .ReturnsAsync(new BusyValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
        var service = new ChoreApiService(fixture.Db, NullLogger<ChoreApiService>.Instance, busy.Object);

        var (chore, error) = await service.CreateChoreAsync(CompanyId, CreatorId, Dto("Mop"));

        error.Should().BeNull();
        chore.Should().NotBeNull();
        var stored = await fixture.Db.Chores.SingleAsync();
        stored.MoleculeId.Should().Be(MoleculeId,
            "the Chores calendar reads chores by MoleculeId, so a REST-created chore without one would never be shown");
    }

    [Fact]
    public async Task CreateChoreAsync_SecondSameDayChoreForTheSameUser_IsStillRefused()
    {
        await using var fixture = await SqliteDbContextFixture.CreateAsync();
        await SeedAsync(fixture.Db);
        var service = new ChoreApiService(fixture.Db, NullLogger<ChoreApiService>.Instance, CreateRealBusyService(fixture.Db));

        var first = await service.CreateChoreAsync(CompanyId, CreatorId, Dto("First"));
        first.Error.Should().BeNull();

        var second = await service.CreateChoreAsync(CompanyId, CreatorId, Dto("Second"));

        second.Chore.Should().BeNull("V1 has no override mechanism, so BusyService's overrideable CHORE_CONFLICT warning blocks the create");
        second.Error.Should().Be("User already has an active chore on this date");
        (await fixture.Db.Chores.CountAsync(c => c.UserId == AssigneeId && c.Date == Day && c.CanceledAt == null))
            .Should().Be(1, "the refusal is the service's rule — the database no longer has a per-day unique index");
    }
}
