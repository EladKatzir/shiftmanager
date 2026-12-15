using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12a (O4b class): the desk name printed next to a person in the assign picker and in the friends lists was the English slug
/// (<c>Company.Name</c>) in Hebrew. Three services build that label: <see cref="ShiftAssignmentService.GetEligibleUsersForShiftTypeAsync"/>
/// (the molecule-wide eligible list), <see cref="ShiftCandidateService"/> (the HOME/OFFLINE "anyone in the molecule" list) and
/// <see cref="FriendshipService"/> (friends and the search). Each now resolves the desk name the way the rest of the app does
/// (<see cref="Company.ResolveLocalizedName"/>).
/// </summary>
public sealed class PickerCompanyLabelsLocalizedTests : IDisposable
{
    private const int MoleculeId = 1;
    private const int CampsId = 1;   // Name "Camps", NameHe "מחנות"
    private const int ShiftTypeId = 1;
    private const int HomeTypeId = 2;

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public PickerCompanyLabelsLocalizedTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "190", DisplayName = "190" });
        _db.Molecules.Add(new Molecule { Id = MoleculeId, AreaId = 1, Name = "Oren", DisplayName = "אורן" });
        _db.Companies.Add(new Company { Id = CampsId, MoleculeId = MoleculeId, Name = "Camps", NameHe = "מחנות" });
        _db.Users.AddRange(
            new AppUser { Id = 101, Email = "talia@camps.test", DisplayName = "Talia", CompanyId = CampsId, IsActive = true, Role = UserRole.Employee, DoesShifts = true },
            new AppUser { Id = 102, Email = "noa@camps.test", DisplayName = "Noa", CompanyId = CampsId, IsActive = true, Role = UserRole.Employee, DoesShifts = true });
        _db.ShiftTypes.AddRange(
            new ShiftType { Id = ShiftTypeId, Scope = ShiftScope.Molecule, MoleculeId = MoleculeId, Key = "CUSTOM_ONE", Start = new TimeOnly(7, 0), End = new TimeOnly(15, 0) },
            new ShiftType { Id = HomeTypeId, Scope = ShiftScope.Molecule, MoleculeId = MoleculeId, Key = ShiftType.KEY_HOME, Start = new TimeOnly(0, 0), End = new TimeOnly(0, 0) });
        _db.UserFriendships.Add(new UserFriendship { Id = 1, UserId = 101, FriendId = 102, Status = FriendshipStatus.Accepted, AcceptedAt = DateTime.UtcNow });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private ShiftAssignmentService BuildAssignmentService() => new(
        _db, Mock.Of<IStringLocalizer<SharedResources>>(), NullLogger<ShiftAssignmentService>.Instance,
        Mock.Of<IHierarchySettingsService>(), Mock.Of<IAuditLogService>(),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApiKeyHmacSecret"] = "test-secret-not-a-real-one" }).Build(),
        Mock.Of<IAppConfigCacheService>(), Mock.Of<IBusyService>());

    [Fact]
    public async Task AssignPicker_EligibleUsers_CarryTheHebrewDeskName()
    {
        using var _ = new CultureScope("he-IL");

        var users = await BuildAssignmentService().GetEligibleUsersForShiftTypeAsync(ShiftTypeId);

        users.Should().HaveCount(2);
        users.Select(u => u.CompanyName).Should().OnlyContain(n => n == "מחנות");
    }

    [Fact]
    public async Task AssignPicker_EligibleUsers_CarryTheEnglishDeskName_InEnglishUi()
    {
        using var _ = new CultureScope("en-US");

        var users = await BuildAssignmentService().GetEligibleUsersForShiftTypeAsync(ShiftTypeId);

        users.Select(u => u.CompanyName).Should().OnlyContain(n => n == "Camps");
    }

    [Fact]
    public async Task HomePicker_AnyoneInTheMolecule_CarriesTheHebrewDeskName()
    {
        using var _ = new CultureScope("he-IL");
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        var service = new ShiftCandidateService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IShiftCalendarService>(), flags.Object);

        var result = await service.GetEligibleCandidatesAsync(MoleculeId, HomeTypeId, CampsId);

        result.Users.Should().HaveCount(2);
        result.Users.Select(u => u.CompanyName).Should().OnlyContain(n => n == "מחנות");
    }

    [Fact]
    public async Task Friends_AndTheFriendSearch_CarryTheHebrewDeskName()
    {
        using var _ = new CultureScope("he-IL");
        var service = new FriendshipService(_db, Mock.Of<IStringLocalizer<SharedResources>>(), NullLogger<FriendshipService>.Instance);

        var friends = await service.GetFriendsAsync(101);
        var found = await service.SearchUsersAsync(101, "noa");

        friends.Should().ContainSingle().Which.CompanyName.Should().Be("מחנות");
        found.Should().ContainSingle().Which.CompanyName.Should().Be("מחנות");
    }
}
