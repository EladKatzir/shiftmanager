using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ShiftManager.Services;
using ShiftManager.Services.Housekeeping;

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>PT-27: Program.cs wires the housekeeping engine, the job and the audit writer, and the app boots with them.</summary>
public sealed class HousekeepingRegistrationTests : IClassFixture<ServerBootSmokeTests.SmokeTestFactory>
{
    private readonly ServerBootSmokeTests.SmokeTestFactory _factory;

    public HousekeepingRegistrationTests(ServerBootSmokeTests.SmokeTestFactory factory) => _factory = factory;

    [Fact]
    public void TheHousekeepingServices_Resolve_AndTheRunnerIsTheHostedJob()
    {
        _ = _factory.Server;   // boots the host
        var services = _factory.Services;

        services.GetRequiredService<IMonthlyArchiver>().Should().BeOfType<MonthlyArchiver>();
        services.GetRequiredService<ISystemAuditWriter>().Should().BeOfType<SystemAuditWriter>();
        var runner = services.GetRequiredService<IHousekeepingRunner>();
        runner.Should().BeOfType<DataHousekeepingJob>();
        services.GetServices<IHostedService>().Should().ContainSingle(s => s is DataHousekeepingJob).Which.Should().BeSameAs(runner,
            "the Owner page's button and the nightly run are one instance, so one run at a time");
    }

    [Fact]
    public void TheShippedMode_IsADryRun()
    {
        _ = _factory.Server;

        _factory.Services.GetRequiredService<HousekeepingSettings>().Current.Mode.Should().Be(HousekeepingMode.DryRun);
    }
}
