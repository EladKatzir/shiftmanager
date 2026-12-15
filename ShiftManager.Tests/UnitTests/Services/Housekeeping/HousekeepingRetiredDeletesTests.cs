using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// PT-27: the 365-day audit delete is retired (Q26 = A) and the telemetry cleanup moved out of the notification job. These read the
/// source because the point is that the code is gone, not that some run of it happens to do nothing.
/// </summary>
public sealed class HousekeepingRetiredDeletesTests
{
    [Fact]
    public void TheBackupService_NoLongerDeletesAuditRows()
    {
        var service = CssTestHelpers.ReadRepoFile("Services", "DatabaseBackupService.cs");
        var logging = CssTestHelpers.ReadRepoFile("Services", "DatabaseBackupService.Logging.cs");

        service.Should().NotContain("CleanupOldAuditLogsAsync");
        service.Should().NotContain("DELETE FROM AuditLogs");
        service.Should().NotContain("AuditLog:RetentionDays");
        logging.Should().NotContain("LogAuditLogsCleanedUp").And.NotContain("LogAuditLogCleanupFailed");
    }

    [Fact]
    public void TheDailyNotificationJob_NoLongerRunsTheTelemetryCleanup()
    {
        var job = CssTestHelpers.ReadRepoFile("Services", "DailyNotificationJob.cs");

        job.Should().NotContain("CleanupOldDataAsync").And.NotContain("IClientTelemetryService");
    }

    [Fact]
    public void ProgramCs_RegistersTheHousekeepingJobTheArchiverAndTheAuditWriter()
    {
        var program = CssTestHelpers.ReadRepoFile("Program.cs");

        program.Should().Contain("DataHousekeepingJob");
        program.Should().Contain("IHousekeepingRunner");
        program.Should().Contain("IMonthlyArchiver");
        program.Should().Contain("ISystemAuditWriter");
        program.Should().Contain("HousekeepingSettings");
    }

    [Fact]
    public void TheAppsettingsComment_SaysTheAuditRetentionKeyIsRetired()
    {
        var settings = CssTestHelpers.ReadRepoFile("appsettings.json");

        settings.Should().Contain("AuditLog:RetentionDays").And.Contain("retired");
    }
}
