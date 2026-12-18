using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Audit;

/// <summary>
/// PT-26 / B2: the kill switch of the automatic audit capture. It starts ON; a background refresher reads the GLOBAL feature-flag row at once when
/// the host starts and then every 30 seconds, so no flag query ever runs inside a save; a failing read keeps the last value and never stops the
/// host; a missing row means ON; an appsettings key switches capture off without touching the database.
/// </summary>
public sealed class AuditCaptureSwitchTests
{
    private sealed class FakeSource : IAuditCaptureFlagSource
    {
        public volatile bool Throw;
        public bool? Value = true;
        public int Reads;

        public Task<bool?> ReadGlobalAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Reads);
            if (Throw)
                throw new InvalidOperationException("database is locked");
            return Task.FromResult(Value);
        }
    }

    private static IConfiguration Config(string? enabled = null)
    {
        var values = new Dictionary<string, string?>();
        if (enabled != null)
            values["Audit:ChangeCapture:Enabled"] = enabled;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int milliseconds = 3000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            if (condition())
                return true;
            await Task.Delay(10);
        }
        return condition();
    }

    [Fact]
    public void TheSwitchStartsOn()
    {
        new AuditCaptureSwitch().IsOn.Should().BeTrue();
    }

    [Fact]
    public async Task TheRefresherReadsOnceImmediatelyAtStart_NotAfterTheFirstInterval()
    {
        var source = new FakeSource { Value = false };
        var sw = new AuditCaptureSwitch();
        var refresher = new AuditCaptureSwitchRefresher(source, sw, Config(), new RecordingLogger<AuditCaptureSwitchRefresher>(), TimeSpan.FromHours(1));

        await refresher.StartAsync(CancellationToken.None);
        try
        {
            (await WaitFor(() => !sw.IsOn)).Should().BeTrue("the first read does not wait for the interval");
            source.Reads.Should().Be(1);
        }
        finally { await refresher.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task TheRefresherFlipsTheSwitchWithinOneTick_BothWays()
    {
        var source = new FakeSource { Value = true };
        var sw = new AuditCaptureSwitch();
        var refresher = new AuditCaptureSwitchRefresher(source, sw, Config(), new RecordingLogger<AuditCaptureSwitchRefresher>(), TimeSpan.FromMilliseconds(20));

        await refresher.StartAsync(CancellationToken.None);
        try
        {
            source.Value = false;
            (await WaitFor(() => !sw.IsOn)).Should().BeTrue();
            source.Value = true;
            (await WaitFor(() => sw.IsOn)).Should().BeTrue();
        }
        finally { await refresher.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task AFailingRead_KeepsTheLastValue_LogsAWarning_AndTheHostKeepsRunning()
    {
        var source = new FakeSource { Value = false };
        var sw = new AuditCaptureSwitch();
        var logger = new RecordingLogger<AuditCaptureSwitchRefresher>();
        var refresher = new AuditCaptureSwitchRefresher(source, sw, Config(), logger, TimeSpan.FromMilliseconds(20));

        await refresher.StartAsync(CancellationToken.None);
        try
        {
            (await WaitFor(() => !sw.IsOn)).Should().BeTrue();
            source.Throw = true;
            (await WaitFor(() => logger.Count(LogLevel.Warning) >= 2)).Should().BeTrue("every failed tick warns");
            sw.IsOn.Should().BeFalse("the last known value is kept");

            source.Throw = false;
            source.Value = true;
            (await WaitFor(() => sw.IsOn)).Should().BeTrue("the loop survived the exceptions");
        }
        finally { await refresher.StopAsync(CancellationToken.None); }
        refresher.ExecuteTask!.IsFaulted.Should().BeFalse();
    }

    [Fact]
    public async Task AFailingFirstRead_LeavesTheSwitchOn()
    {
        var source = new FakeSource { Throw = true };
        var sw = new AuditCaptureSwitch();
        var refresher = new AuditCaptureSwitchRefresher(source, sw, Config(), new RecordingLogger<AuditCaptureSwitchRefresher>(), TimeSpan.FromHours(1));

        await refresher.StartAsync(CancellationToken.None);
        try
        {
            (await WaitFor(() => source.Reads >= 1)).Should().BeTrue();
            sw.IsOn.Should().BeTrue();
        }
        finally { await refresher.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task TheAppsettingsKey_SwitchesCaptureOffWithoutTheDatabase_AndIsReReadEveryTick()
    {
        var source = new FakeSource { Throw = true };   // the database is the problem
        var sw = new AuditCaptureSwitch();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Audit:ChangeCapture:Enabled"] = "false" }).Build();
        var refresher = new AuditCaptureSwitchRefresher(source, sw, config, new RecordingLogger<AuditCaptureSwitchRefresher>(), TimeSpan.FromMilliseconds(20));

        await refresher.StartAsync(CancellationToken.None);
        try
        {
            (await WaitFor(() => !sw.IsOn)).Should().BeTrue("the key applies even when the flag cannot be read");

            config["Audit:ChangeCapture:Enabled"] = "true";
            (await WaitFor(() => sw.IsOn)).Should().BeTrue("the key is read on every tick");
        }
        finally { await refresher.StopAsync(CancellationToken.None); }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    [InlineData("not-a-bool", true)]
    public async Task TheAppsettingsKey_OnlyAnExplicitFalseSwitchesOff(string? value, bool expectedOn)
    {
        var sw = new AuditCaptureSwitch();
        var refresher = new AuditCaptureSwitchRefresher(new FakeSource(), sw, Config(value), new RecordingLogger<AuditCaptureSwitchRefresher>(), TimeSpan.FromHours(1));

        await refresher.RefreshOnceAsync(CancellationToken.None);

        sw.IsOn.Should().Be(expectedOn);
    }

    [Fact]
    public async Task AStoppedHost_EndsTheRefresherWithoutAnException()
    {
        var refresher = new AuditCaptureSwitchRefresher(new FakeSource(), new AuditCaptureSwitch(), Config(), new RecordingLogger<AuditCaptureSwitchRefresher>(), TimeSpan.FromMilliseconds(20));

        await refresher.StartAsync(CancellationToken.None);
        await refresher.StopAsync(CancellationToken.None);

        refresher.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
    }

    // ----- the real flag source against SQLite ----------------------------------------------------------------------------------

    private static async Task<(SqliteDbContextFixture Fx, DbAuditCaptureFlagSource Source)> RealSource(params FeatureFlag[] rows)
    {
        var fx = await SqliteDbContextFixture.CreateAsync();
        fx.Db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        fx.Db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        fx.Db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        fx.Db.Companies.Add(new Company { Id = 1, Name = "Desk One", Slug = "d1", DisplayName = "Desk One", MoleculeId = 1 });
        fx.Db.Users.Add(new AppUser { Id = 7, Email = "u7@test", DisplayName = "User Seven", CompanyId = 1, IsActive = true });
        fx.Db.FeatureFlags.AddRange(rows);
        await fx.Db.SaveChangesAsync();
        var services = new ServiceCollection();
        services.AddScoped(_ => fx.CreateContext());
        var provider = services.BuildServiceProvider();
        return (fx, new DbAuditCaptureFlagSource(provider.GetRequiredService<IServiceScopeFactory>()));
    }

    private static FeatureFlag Flag(bool on, int? companyId = null, int? userId = null) => new()
    {
        Name = FeatureFlagSeed.Flags.AuditChangeCapture,
        IsEnabled = on,
        CompanyId = companyId,
        UserId = userId,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
    };

    [Fact]
    public async Task AMissingFlagRow_ReadsAsNull_AndTheSwitchStaysOn()
    {
        var (fx, source) = await RealSource();
        await using var _ = fx;
        var sw = new AuditCaptureSwitch();
        var refresher = new AuditCaptureSwitchRefresher(source, sw, Config(), new RecordingLogger<AuditCaptureSwitchRefresher>(), TimeSpan.FromHours(1));

        (await source.ReadGlobalAsync(CancellationToken.None)).Should().BeNull();
        await refresher.RefreshOnceAsync(CancellationToken.None);

        sw.IsOn.Should().BeTrue("a missing row is the seeded default: ON (the flag service would say false)");
    }

    [Fact]
    public async Task OnlyTheGlobalRowCounts_ACompanyOrUserRowIsIgnored()
    {
        var (fx, source) = await RealSource(Flag(true), Flag(false, companyId: 1), Flag(false, userId: 7));
        await using var _ = fx;

        (await source.ReadGlobalAsync(CancellationToken.None)).Should().BeTrue();

        fx.Db.FeatureFlags.RemoveRange(fx.Db.FeatureFlags.Where(f => f.CompanyId == null && f.UserId == null));
        fx.Db.FeatureFlags.Add(Flag(false));
        await fx.Db.SaveChangesAsync();
        (await source.ReadGlobalAsync(CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task AGlobalRowSwitchedOff_SwitchesTheCaptureOff_AfterOneRefresh()
    {
        var (fx, source) = await RealSource(Flag(false));
        await using var _ = fx;
        var sw = new AuditCaptureSwitch();
        var refresher = new AuditCaptureSwitchRefresher(source, sw, Config(), new RecordingLogger<AuditCaptureSwitchRefresher>(), TimeSpan.FromHours(1));

        await refresher.RefreshOnceAsync(CancellationToken.None);

        sw.IsOn.Should().BeFalse();
    }

    [Fact]
    public void TheDefaultTick_IsThirtySeconds()
    {
        AuditCaptureSwitchRefresher.DefaultInterval.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task TheRefresher_DoesNotQueryTheFlagService_ItReadsTheTableDirectly()
    {
        // IFeatureFlagService.IsEnabledAsync returns false for a missing row and caches for a minute; the source must not go through it.
        typeof(DbAuditCaptureFlagSource).GetConstructors().Single().GetParameters().Select(p => p.ParameterType)
            .Should().NotContain(typeof(ShiftManager.Services.IFeatureFlagService));
        await Task.CompletedTask;
    }
}
