using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// Batch-2 review M-7: the audit rows the housekeeping jobs write are filed under a desk and read by that desk's admins. They say WHAT
/// failed ("Telemetry cleanup failed", "Vacuum failed") and never a server file path or a raw exception text (an I/O message names the
/// file); the exception, with its path, stays in the server log.
/// </summary>
public sealed class HousekeepingAuditNoServerPathsTests
{
    private const string SecretPath = @"C:\Secret\Server\Data\app.db";
    private const string Hidden = "Secret";

    private static readonly DateTime Sep = new(2026, 9, 5, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>3 December, 04:00 local: first week of the month, inside the vacuum window.</summary>
    private static async Task<HousekeepingWorld> NightAsync(bool withRows = true)
    {
        var world = await HousekeepingWorld.CreateAsync(HousekeepingWorld.LocalToUtc(2026, 12, 3, 4, 0));
        if (withRows)
            await world.AddAuditAsync("Seed", Sep, Sep.AddDays(1));
        return world;
    }

    private static async Task<string> AllHousekeepingAuditTextAsync(HousekeepingWorld world)
    {
        var text = new System.Text.StringBuilder();
        foreach (var action in new[] { "HousekeepingRun", "HousekeepingVacuum", "HousekeepingVacuumFailed" })
            foreach (var row in await world.AuditRowsAsync(action))
                text.AppendLine(row.Description).AppendLine(row.Details);
        return text.ToString();
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Texts { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Texts.Add(formatter(state, exception));
            if (exception is not null)
                Texts.Add(exception.ToString());
        }
    }

    [Fact]
    public async Task AFailingTelemetryCleanup_NamesTheStep_NotThePath_AndTheLogKeepsThePath()
    {
        await using var world = await NightAsync();
        world.Telemetry.Setup(t => t.CleanupOldDataAsync(It.IsAny<int>())).ThrowsAsync(new IOException($"Could not find file '{SecretPath}'."));
        var log = new CapturingLogger<DataHousekeepingJob>();
        var job = new DataHousekeepingJob(world.Scopes, world.NewArchiver(), world.NewNotificationCleanup(), world.Vacuum.Object, world.Settings, world.NewAuditWriter(), log, world.Time);

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Errors.Should().ContainSingle(e => e.Contains("Telemetry cleanup failed", StringComparison.Ordinal)).Which.Should().NotContain(Hidden);
        (await AllHousekeepingAuditTextAsync(world)).Should().Contain("Telemetry cleanup failed").And.NotContain(Hidden);
        log.Texts.Should().Contain(t => t.Contains(SecretPath, StringComparison.Ordinal), "the server log has the full exception");
    }

    [Fact]
    public async Task AFailingNotificationCleanup_NamesTheStep_NotThePath()
    {
        await using var world = await NightAsync();
        var notifications = new Mock<INotificationCleanup>();
        notifications.Setup(n => n.RunAsync(It.IsAny<HousekeepingMode>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException($"Disk error on '{SecretPath}'."));
        var job = new DataHousekeepingJob(world.Scopes, world.NewArchiver(), notifications.Object, world.Vacuum.Object, world.Settings, world.NewAuditWriter(),
            new CapturingLogger<DataHousekeepingJob>(), world.Time);

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Errors.Should().Contain(e => e.Contains("Notification cleanup failed", StringComparison.Ordinal));
        report.Errors.Should().NotContain(e => e.Contains(Hidden, StringComparison.Ordinal));
        (await AllHousekeepingAuditTextAsync(world)).Should().Contain("Notification cleanup failed").And.NotContain(Hidden);
    }

    [Fact]
    public async Task AVacuumThatReportsAFailureWithAPath_IsAuditedWithoutIt_InBothRows()
    {
        await using var world = await NightAsync();
        world.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(VacuumResult.Failed(5_000_000, TimeSpan.FromSeconds(3), $"unable to open database file '{SecretPath}'"));

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.Errors.Should().Contain(e => e.Contains("Vacuum failed", StringComparison.OrdinalIgnoreCase));
        report.Errors.Should().NotContain(e => e.Contains(Hidden, StringComparison.Ordinal));
        (await world.AuditRowsAsync("HousekeepingVacuumFailed")).Should().ContainSingle();
        (await AllHousekeepingAuditTextAsync(world)).Should().NotContain(Hidden);
    }

    [Fact]
    public async Task AVacuumThatThrowsAnIoException_IsAuditedWithoutThePath()
    {
        await using var world = await NightAsync();
        world.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new IOException($"The process cannot access '{SecretPath}'."));

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.Errors.Should().NotContain(e => e.Contains(Hidden, StringComparison.Ordinal));
        (await AllHousekeepingAuditTextAsync(world)).Should().Contain("Vacuum failed").And.NotContain(Hidden);
    }

    [Fact]
    public async Task TheManualVacuumThatThrows_WritesAFailureRowWithoutThePath()
    {
        await using var world = await NightAsync(withRows: false);
        world.Vacuum.Setup(v => v.VacuumAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new IOException($"The process cannot access '{SecretPath}'."));

        var result = await world.NewJob().VacuumNowAsync();

        result.Outcome.Should().Be(VacuumOutcome.Failed);
        (await world.AuditRowsAsync("HousekeepingVacuumFailed")).Should().ContainSingle();
        (await AllHousekeepingAuditTextAsync(world)).Should().NotContain(Hidden);
    }

    [Fact]
    public async Task AnArchiveThatCannotBeWritten_IsAuditedWithoutTheArchiveFolderPath()
    {
        await using var world = await NightAsync(withRows: false);
        await world.AddApiRequestLogsAsync(Sep, Sep.AddDays(1));
        // A directory where the September zip has to go: renaming the finished zip onto it fails with an I/O error that names the path.
        Directory.CreateDirectory(world.ZipPath(HousekeepingTable.ApiRequestLogs, "2026-09"));

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        var failed = report.Archives.Single(a => a.Table == HousekeepingTable.ApiRequestLogs);
        failed.Error.Should().NotBeNullOrEmpty();
        failed.Error.Should().NotContain(world.Root);
        report.Errors.Should().NotContain(e => e.Contains(world.Root, StringComparison.OrdinalIgnoreCase));
        var runRow = (await world.AuditRowsAsync("HousekeepingRun")).Should().ContainSingle().Subject;
        (runRow.Description + runRow.Details).Should().NotContain(world.Root);
    }
}
