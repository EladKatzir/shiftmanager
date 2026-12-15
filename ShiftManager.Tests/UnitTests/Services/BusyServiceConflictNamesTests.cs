using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b (deferred site, review I-4): the conflict text of the busy detector named a shift type by the computed English name
/// (<c>new ShiftType { Key, NameEn }.Name</c>), so a Hebrew-speaking manager read "Morning" in a Hebrew message. The text now comes
/// from the localizer the service already has (no constructor change, no rule change): resx <c>NameKey</c>, <c>ShiftType_{Key}</c>,
/// the raw key, then <c>NameHe</c> (Hebrew) / <c>NameEn</c>, then the computed name. A desk's own rename (an override) is NOT
/// honoured here, by design of the minimal change. Scheduling is untouched: the same conflicts fire, only the label changes.
/// Real SQLite and the REAL resource strings.
/// </summary>
public sealed class BusyServiceConflictNamesTests : IDisposable
{
    private const int ViewedDesk = 100;
    private const int StampDesk = 101;
    private const string HebrewMorning = "ShiftType_MORNING";
    private const int UserId = 501;
    private static readonly DateOnly Date = new(2026, 6, 10);

    private readonly SqliteConnection _connection = new("DataSource=:memory:;Foreign Keys=False");
    private readonly AppDbContext _db;
    private readonly BusyService _service;

    public BusyServiceConflictNamesTests()
    {
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        var hierarchy = new Mock<IHierarchySettingsService>();
        hierarchy.Setup(h => h.GetEffectiveSettingsAsync(It.IsAny<int>()))
            .ReturnsAsync(new EffectiveSettings(RestHours: 8, WeeklyCap: 56, "Test", "Test"));
        var configCache = new Mock<IAppConfigCacheService>();
        configCache.Setup(c => c.GetConfigAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync((AppConfig?)null);
        var config = new Mock<IConfiguration>();
        config.Setup(c => c["ApiKeyHmacSecret"]).Returns("test-busy-names-secret");

        _service = new BusyService(_db, new ResxStringLocalizer(), NullLogger<BusyService>.Instance, hierarchy.Object, configCache.Object,
            config.Object, new CompanyMembershipService(_db, NullLogger<CompanyMembershipService>.Instance), new EligibilityEvaluator());

        _db.Companies.AddRange(
            new Company { Id = ViewedDesk, MoleculeId = 1, Name = "CompanyA", DisplayName = "Company A" },
            new Company { Id = StampDesk, MoleculeId = 1, Name = "CompanyB", DisplayName = "Company B" });
        _db.Users.Add(new AppUser { Id = UserId, Email = "u501@test.com", DisplayName = "User 501", CompanyId = ViewedDesk, IsActive = true, Role = UserRole.Employee });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    /// <summary>A shift type with a Hebrew and an English name and an instance of it (stamped with the OTHER desk), optionally with the user assigned.</summary>
    private async Task<int> SeedAsync(int typeId, string key, string nameEn, string nameHe, TimeOnly start, TimeOnly end, bool assigned, int stamp = StampDesk)
    {
        _db.ShiftTypes.Add(new ShiftType { Id = typeId, Key = key, NameEn = nameEn, NameHe = nameHe, Start = start, End = end, MoleculeId = 1, CompanyId = stamp, IsBlocking = true });
        var instance = new ShiftInstance { CompanyId = stamp, ShiftTypeId = typeId, WorkDate = Date, StaffingRequired = 1 };
        _db.ShiftInstances.Add(instance);
        await _db.SaveChangesAsync();
        if (assigned)
        {
            _db.ShiftAssignments.Add(new ShiftAssignment { CompanyId = stamp, UserId = UserId, ShiftInstanceId = instance.Id, CreatedAt = DateTime.UtcNow });
            await _db.SaveChangesAsync();
        }
        return instance.Id;
    }

    [Fact]
    public async Task OverlapConflict_NamesTheNeighbouringShift_InTheUiLanguage()
    {
        await SeedAsync(9100, "MORNING_B", "Morning B", "בוקר ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: true);
        var candidate = await SeedAsync(9101, "AFT_B", "Afternoon B", "צהריים ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: false);

        using var _ = UiCulture.Set("he-IL");
        var validation = await _service.ValidateAsync(new BusyTarget.Shift(candidate), userId: UserId, actorUserId: 1);

        var overlap = validation.Errors.Should().ContainSingle(e => e.Key == "OVERLAP").Subject;
        overlap.Detail!.ResourceName.Should().Be("בוקר ב", "the neighbouring shift is named in Hebrew for a Hebrew UI");
    }

    [Fact]
    public async Task OverlapConflict_ABuiltInShiftType_UsesTheResxName_InHebrew()
    {
        await SeedAsync(9105, "MORNING", "Morning", "", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: true);
        var candidate = await SeedAsync(9106, "AFT_B", "Afternoon B", "צהריים ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: false);

        using var _ = UiCulture.Set("he-IL");
        var validation = await _service.ValidateAsync(new BusyTarget.Shift(candidate), userId: UserId, actorUserId: 1);

        validation.Errors.Should().ContainSingle(e => e.Key == "OVERLAP").Which.Detail!.ResourceName
            .Should().Be(ResxStringLocalizer.Raw(HebrewMorning, "he-IL"), "a built-in type has a resx entry that wins over the English name");
    }

    [Fact]
    public async Task OverlapConflict_InEnglish_UsesTheEnglishName()
    {
        await SeedAsync(9110, "MORNING_B", "Morning B", "בוקר ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: true);
        var candidate = await SeedAsync(9111, "AFT_B", "Afternoon B", "צהריים ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: false);

        using var _ = UiCulture.Set("en-US");
        var validation = await _service.ValidateAsync(new BusyTarget.Shift(candidate), userId: UserId, actorUserId: 1);

        validation.Errors.Should().ContainSingle(e => e.Key == "OVERLAP").Which.Detail!.ResourceName.Should().Be("Morning B");
    }

    [Fact]
    public async Task ChoreOnAShiftDay_ShiftExistsWarning_NamesTheShift_InTheUiLanguage()
    {
        await SeedAsync(9120, "MORNING_B", "Morning B", "בוקר ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: true);

        using var _ = UiCulture.Set("he-IL");
        var validation = await _service.ValidateAsync(new BusyTarget.Chore(Date, MoleculeId: 1, ChoreTypeId: null), userId: UserId, actorUserId: 1);

        validation.Warnings.Should().ContainSingle(w => w.Key == "SHIFT_EXISTS_CONFLICT").Which.Detail!.ResourceName.Should().Be("בוקר ב");
    }

    [Fact]
    public async Task OnDutyOnAShiftDay_ShiftExistsWarning_NamesTheShift_InTheUiLanguage()
    {
        await SeedAsync(9130, "MORNING_B", "Morning B", "בוקר ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: true);

        using var _ = UiCulture.Set("he-IL");
        var validation = await _service.ValidateAsync(new BusyTarget.OnDuty(Date, OnDutyType.Hakam, MoleculeId: 1), userId: UserId, actorUserId: 1);

        validation.Warnings.Should().ContainSingle(w => w.Key == "SHIFT_EXISTS_CONFLICT").Which.Detail!.ResourceName.Should().Be("בוקר ב");
    }

    [Fact]
    public async Task BusyChip_OfAPersonWithAShift_NamesTheShift_InTheUiLanguage()
    {
        await SeedAsync(9140, "MORNING_B", "Morning B", "בוקר ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: true);

        using var _ = UiCulture.Set("he-IL");
        var states = await _service.GetBusyStatesAsync(new[] { UserId }, Date, moleculeId: 1);

        states[UserId].Summary.Shift!.Name.Should().Be("בוקר ב");
    }

    [Fact]
    public async Task TheSchedulingRulesAreUntouched_AnOverlapStillBlocks_WithTheNameResolved()
    {
        await SeedAsync(9150, "MORNING_B", "Morning B", "בוקר ב", new TimeOnly(8, 0), new TimeOnly(16, 0), assigned: true);
        var candidate = await SeedAsync(9151, "AFT_B", "Afternoon B", "צהריים ב", new TimeOnly(15, 0), new TimeOnly(23, 0), assigned: false);

        var validation = await _service.ValidateAsync(new BusyTarget.Shift(candidate), userId: UserId, actorUserId: 1);

        validation.CanProceed.Should().BeFalse("the overlap is still a hard error; only its label changed");
        validation.Errors.Should().Contain(e => e.Key == "OVERLAP");
    }
}
