using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// P0-05: <see cref="AnnotationFeature"/> is the single global emergency switch of the calendar annotations
/// redesign. It must read <c>FF_CALENDAR_ANNOTATIONS</c> from the GLOBAL row only — a company or user override row
/// must never change the answer, or two desks of one deployment would see different calendars.
///
/// The behavioural tests run against the real <see cref="FeatureFlagService"/> over real SQLite (the same fixture
/// shape as FeatureFlagServiceTests), because the point of the switch is the production resolution order, not a
/// mock of it. One further test pins the exact call made to <see cref="IFeatureFlagService"/>.
/// </summary>
public sealed class AnnotationFeatureTests : IDisposable
{
    private const string FlagName = "FF_CALENDAR_ANNOTATIONS";

    private readonly SqliteConnection _sqliteConnection;
    private readonly AppDbContext _db;
    private readonly MemoryCache _cache;
    private readonly FeatureFlagService _flagService;
    private readonly AnnotationFeature _feature;

    public AnnotationFeatureTests()
    {
        // Foreign Keys=False: the override rows below reference company/user ids that are not seeded.
        _sqliteConnection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _sqliteConnection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_sqliteConnection)
            .Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _cache = new MemoryCache(new MemoryCacheOptions());
        var localizerMock = new Mock<IStringLocalizer<SharedResources>>();
        localizerMock.Setup(l => l[It.IsAny<string>()])
            .Returns((string k) => new LocalizedString(k, k));

        _flagService = new FeatureFlagService(
            _db, _cache, new Mock<ILogger<FeatureFlagService>>().Object, localizerMock.Object);
        _feature = new AnnotationFeature(_flagService);
    }

    public void Dispose()
    {
        _cache.Dispose();
        _db.Dispose();
        _sqliteConnection.Dispose();
    }

    private async Task AddFlagRowAsync(bool isEnabled, int? companyId = null, int? userId = null)
    {
        _db.FeatureFlags.Add(new FeatureFlag
        {
            Name = FlagName,
            IsEnabled = isEnabled,
            CompanyId = companyId,
            UserId = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
    }

    [Fact]
    public void SwitchName_IsTheSeededFlagConstant()
    {
        FeatureFlagSeed.Flags.CalendarAnnotations.Should().Be(FlagName,
            "the switch name is the contract with the Owner page, the QA harness and the deployment notes");
    }

    [Fact]
    public async Task GlobalOff_IsDisabled()
    {
        await AddFlagRowAsync(isEnabled: false);

        (await _feature.IsEnabledAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task GlobalOn_IsEnabled()
    {
        await AddFlagRowAsync(isEnabled: true);

        (await _feature.IsEnabledAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task NoRowAtAll_IsDisabled()
    {
        // An older database that has not been seeded yet: the redesign must stay dark, never throw.
        (await _feature.IsEnabledAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task CompanyOverrideOn_WhileGlobalOff_IsStillDisabled()
    {
        await AddFlagRowAsync(isEnabled: false);
        await AddFlagRowAsync(isEnabled: true, companyId: 42);

        (await _feature.IsEnabledAsync()).Should().BeFalse(
            "a stale per-desk row must not turn the redesign on for one desk");
    }

    [Fact]
    public async Task CompanyOverrideOff_WhileGlobalOn_IsStillEnabled()
    {
        await AddFlagRowAsync(isEnabled: true);
        await AddFlagRowAsync(isEnabled: false, companyId: 42);

        (await _feature.IsEnabledAsync()).Should().BeTrue(
            "a stale per-desk row must not hide the redesign from one desk");
    }

    [Fact]
    public async Task UserOverrideOn_WhileGlobalOff_IsStillDisabled()
    {
        await AddFlagRowAsync(isEnabled: false);
        await AddFlagRowAsync(isEnabled: true, companyId: 42, userId: 7);

        (await _feature.IsEnabledAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task UserOverrideOff_WhileGlobalOn_IsStillEnabled()
    {
        await AddFlagRowAsync(isEnabled: true);
        await AddFlagRowAsync(isEnabled: false, companyId: 42, userId: 7);

        (await _feature.IsEnabledAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task OverrideRowsWithoutAGlobalRow_AreIgnored()
    {
        await AddFlagRowAsync(isEnabled: true, companyId: 42);
        await AddFlagRowAsync(isEnabled: true, companyId: 42, userId: 7);

        (await _feature.IsEnabledAsync()).Should().BeFalse(
            "only the global row can switch the redesign on");
    }

    [Fact]
    public async Task SavingTheGlobalFlagInTheSameProcess_IsVisibleAtOnce()
    {
        // Documents the propagation promised to the release owner: the process that saves the flag sees the new
        // value immediately (FeatureFlagService invalidates its own cache); another process sees it once its
        // 1-minute entry expires. This test pins the same-process half.
        await AddFlagRowAsync(isEnabled: false);
        (await _feature.IsEnabledAsync()).Should().BeFalse("precondition: read once so the value is cached");

        await _flagService.SetFlagAsync(FlagName, true);

        (await _feature.IsEnabledAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task ReadsTheGlobalScope_NeverAUserOrCompanyScope()
    {
        var flags = new Mock<IFeatureFlagService>(MockBehavior.Strict);
        flags.Setup(f => f.IsEnabledAsync(FlagName, null, null)).ReturnsAsync(true);

        var result = await new AnnotationFeature(flags.Object).IsEnabledAsync();

        result.Should().BeTrue();
        flags.Verify(f => f.IsEnabledAsync(FlagName, null, null), Times.Once);
        flags.VerifyNoOtherCalls();
    }
}
