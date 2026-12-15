using FluentAssertions;
using Moq;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// PT-27 (Q25, Q26, Q1 c): the nightly housekeeping run. It archives every month older than the previous one in the first week of a month
/// (catch-up), runs the 30-day telemetry cleanup every night, honours <c>Housekeeping:Mode</c> (Off / DryRun / Apply), and writes one
/// <c>HousekeepingRun</c> audit row under an explicit desk id.
/// </summary>
public sealed class DataHousekeepingJobTests : IAsyncLifetime
{
    // 3 December: local day 3 in every time zone, so the first-week window is open.
    private static readonly DateTime FirstWeek = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    // 15 December: local day 15 in every time zone, so the window is closed.
    private static readonly DateTime MidMonth = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    private HousekeepingWorld _w = null!;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_w != null)
            await _w.DisposeAsync();
    }

    private async Task<DataHousekeepingJob> StartAsync(DateTime now, string? mode = "Apply")
    {
        _w = await HousekeepingWorld.CreateAsync(now, new Dictionary<string, string?> { ["Housekeeping:Mode"] = mode });
        return _w.NewJob();
    }

    private static DateTime D(int month, int day) => new(2026, month, day, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>Audit rows in Jul, Aug, Sep, Oct, Nov and two in Dec; API rows in Sep and Nov.</summary>
    private async Task SeedAsync()
    {
        await _w.AddAuditAsync("Seed", D(7, 2), D(7, 3), D(8, 4), D(9, 5), D(9, 6), D(9, 7), D(10, 8), D(11, 9), D(12, 1), D(12, 2));
        await _w.AddApiRequestLogsAsync(D(9, 2), D(9, 3), D(11, 4));
    }

    // ---- the first-week catch-up -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task InTheFirstWeek_Apply_ArchivesEveryMonthOlderThanThePreviousOne_ThreeMissedMonthsIncluded()
    {
        var job = await StartAsync(FirstWeek);
        await SeedAsync();

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Ran.Should().BeTrue();
        report.Mode.Should().Be(HousekeepingMode.Apply);
        report.Errors.Should().BeEmpty();
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().Equal("2026-07.zip", "2026-08.zip", "2026-09.zip", "2026-10.zip");
        _w.FilesOf(HousekeepingTable.ApiRequestLogs).Should().Equal("2026-09.zip");
        report.Archives.Select(a => (a.Table, a.Month, a.Rows, a.Deleted)).Should().BeEquivalentTo(new[]
        {
            (HousekeepingTable.AuditLogs, "2026-07", 2, 2),
            (HousekeepingTable.AuditLogs, "2026-08", 1, 1),
            (HousekeepingTable.AuditLogs, "2026-09", 3, 3),
            (HousekeepingTable.AuditLogs, "2026-10", 1, 1),
            (HousekeepingTable.ApiRequestLogs, "2026-09", 2, 2),
        });
        report.RowsDeleted.Should().Be(9);
        _w.Count("AuditLogs", "Action = 'Seed'").Should().Be(3, "November and December stay");
        _w.Count("ApiRequestLogs").Should().Be(1);
    }

    [Fact]
    public async Task OutsideTheFirstWeek_NothingIsArchived_ButTheRunStillHappens()
    {
        var job = await StartAsync(MidMonth);
        await SeedAsync();

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Ran.Should().BeTrue();
        report.Archives.Should().BeEmpty();
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().BeEmpty();
        _w.Count("AuditLogs", "Action = 'Seed'").Should().Be(10);
        _w.Telemetry.Verify(t => t.CleanupOldDataAsync(30), Times.Once, "the telemetry cleanup is nightly");
    }

    [Fact]
    public async Task DryRun_WritesTheZips_AndDeletesNoLogRows()
    {
        var job = await StartAsync(FirstWeek, "DryRun");
        await SeedAsync();

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Mode.Should().Be(HousekeepingMode.DryRun);
        report.Archives.Should().HaveCount(5).And.OnlyContain(a => a.Verified && a.Deleted == 0);
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().Equal("2026-07.zip", "2026-08.zip", "2026-09.zip", "2026-10.zip");
        _w.Count("AuditLogs", "Action = 'Seed'").Should().Be(10);
        _w.Count("ApiRequestLogs").Should().Be(3);
    }

    [Fact]
    public async Task ADryRunFollowedByApply_ReusesTheZips_AndDeletesOnce()
    {
        var job = await StartAsync(FirstWeek, "DryRun");
        await SeedAsync();
        await job.RunAsync(HousekeepingRunKind.Scheduled);
        var before = File.ReadAllBytes(_w.ZipPath(HousekeepingTable.AuditLogs, "2026-09"));

        var apply = _w.NewJob();
        _w.Configuration["Housekeeping:Mode"] = "Apply";
        var report = await apply.RunAsync(HousekeepingRunKind.Scheduled);

        report.RowsDeleted.Should().Be(9);
        File.ReadAllBytes(_w.ZipPath(HousekeepingTable.AuditLogs, "2026-09")).Should().Equal(before);
        _w.Count("AuditLogs", "Action = 'Seed'").Should().Be(3);
    }

    [Fact]
    public async Task ManualDryRun_IgnoresTheDayWindow_ZipsAreWritten_NothingAtAllIsDeleted()
    {
        var job = await StartAsync(MidMonth, "Apply");
        await SeedAsync();

        var report = await job.RunAsync(HousekeepingRunKind.ManualDryRun);

        report.Ran.Should().BeTrue();
        report.Kind.Should().Be(HousekeepingRunKind.ManualDryRun);
        report.Mode.Should().Be(HousekeepingMode.DryRun, "the button is always a dry run, whatever the configured mode");
        report.Archives.Should().HaveCount(5).And.OnlyContain(a => a.Deleted == 0);
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().HaveCount(4);
        _w.Count("AuditLogs", "Action = 'Seed'").Should().Be(10);
        _w.Telemetry.Verify(t => t.CleanupOldDataAsync(It.IsAny<int>()), Times.Never, "a dry run deletes nothing, telemetry included");
    }

    [Fact]
    public async Task ManualDryRun_RunsEvenWhenTheConfiguredModeIsOff()
    {
        var job = await StartAsync(FirstWeek, "Off");
        await SeedAsync();

        var report = await job.RunAsync(HousekeepingRunKind.ManualDryRun);

        report.Ran.Should().BeTrue();
        report.Archives.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Off_DoesNothing_NoZip_NoAuditRow_NoTelemetryCleanup()
    {
        var job = await StartAsync(FirstWeek, "Off");
        await SeedAsync();

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Ran.Should().BeFalse();
        report.NotRunReason.Should().NotBeNullOrEmpty();
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().BeEmpty();
        (await _w.AuditRowsAsync("HousekeepingRun")).Should().BeEmpty();
        _w.Telemetry.Verify(t => t.CleanupOldDataAsync(It.IsAny<int>()), Times.Never);
        _w.Count("AuditLogs").Should().Be(10);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("whatever")]
    [InlineData("99")]
    public async Task AnUnsetOrUnreadableMode_IsADryRun_NeverApply(string? mode)
    {
        var job = await StartAsync(FirstWeek, mode);
        await SeedAsync();

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Mode.Should().Be(HousekeepingMode.DryRun);
        _w.Count("AuditLogs", "Action = 'Seed'").Should().Be(10);
    }

    [Fact]
    public async Task ArchiveCreatedRows_AndTheRecentMonths_NeverLeave()
    {
        var job = await StartAsync(FirstWeek);
        await SeedAsync();
        await _w.AddAuditAsync("ArchiveCreated", D(7, 15));

        await job.RunAsync(HousekeepingRunKind.Scheduled);

        _w.Count("AuditLogs", "Action = 'ArchiveCreated'").Should().Be(1);
    }

    // ---- telemetry (moved here from the daily notification job) ------------------------------------------------------------------------------

    [Theory]
    [InlineData("Apply")]
    [InlineData("DryRun")]
    public async Task TheThirtyDayTelemetryCleanup_RunsEveryScheduledNight(string mode)
    {
        var job = await StartAsync(MidMonth, mode);
        _w.Telemetry.Setup(t => t.CleanupOldDataAsync(30)).ReturnsAsync((4, 5, 6));

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        _w.Telemetry.Verify(t => t.CleanupOldDataAsync(30), Times.Once);
        report.Telemetry.Should().Be((4, 5, 6));
    }

    [Fact]
    public async Task TheTelemetryDaysAreConfigurable()
    {
        _w = await HousekeepingWorld.CreateAsync(MidMonth, new Dictionary<string, string?> { ["Housekeeping:TelemetryRetentionDays"] = "14" });
        var job = _w.NewJob();

        await job.RunAsync(HousekeepingRunKind.Scheduled);

        _w.Telemetry.Verify(t => t.CleanupOldDataAsync(14), Times.Once);
    }

    [Fact]
    public async Task AFailingTelemetryCleanup_IsReported_AndDoesNotStopTheArchive()
    {
        var job = await StartAsync(FirstWeek);
        await SeedAsync();
        _w.Telemetry.Setup(t => t.CleanupOldDataAsync(It.IsAny<int>())).ThrowsAsync(new InvalidOperationException("boom"));

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Errors.Should().ContainSingle(e => e.Contains("telemetry", StringComparison.OrdinalIgnoreCase));
        report.RowsDeleted.Should().Be(9);
    }

    // ---- one table failing does not stop the others ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ATableThatCannotBeArchived_IsReported_AndTheOthersAreStillDone()
    {
        var job = await StartAsync(FirstWeek);
        await SeedAsync();
        // A directory where the API log's September zip has to go: its rename fails, the other tables are unaffected.
        Directory.CreateDirectory(_w.ZipPath(HousekeepingTable.ApiRequestLogs, "2026-09"));

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Errors.Should().NotBeEmpty();
        report.Archives.Single(a => a.Table == HousekeepingTable.ApiRequestLogs).Error.Should().NotBeNullOrEmpty();
        _w.Count("ApiRequestLogs").Should().Be(3, "nothing is deleted without a verified zip");
        _w.FilesOf(HousekeepingTable.AuditLogs).Should().HaveCount(4);
        _w.Count("AuditLogs", "Action = 'Seed'").Should().Be(3);
    }

    // ---- the audit row -----------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OneHousekeepingRunAuditRow_ExplicitDeskId_Counts_NoRowContents()
    {
        var job = await StartAsync(FirstWeek);
        await SeedAsync();

        await job.RunAsync(HousekeepingRunKind.Scheduled);

        var rows = await _w.AuditRowsAsync("HousekeepingRun");
        var row = rows.Should().ContainSingle().Subject;
        row.CompanyId.Should().Be(_w.DeskId);
        row.UserId.Should().BeNull();
        row.UserEmail.Should().Be("System");
        row.EntityType.Should().Be("Housekeeping");
        row.Description.Should().Contain("Apply").And.Contain("9");
        (row.Details ?? string.Empty).Should().Contain("AuditLogs").And.Contain("2026-09").And.Contain("ApiRequestLogs");
        (row.Details ?? string.Empty).Should().NotContain("שלום", "the audit row never carries row contents");
    }

    [Fact]
    public async Task ARunWithNothingToDo_StillWritesItsAuditRow()
    {
        var job = await StartAsync(MidMonth);

        await job.RunAsync(HousekeepingRunKind.Scheduled);

        (await _w.AuditRowsAsync("HousekeepingRun")).Should().HaveCount(1);
    }

    [Fact]
    public async Task TheManualDryRun_IsAuditedAsSuch()
    {
        var job = await StartAsync(MidMonth);
        await SeedAsync();

        await job.RunAsync(HousekeepingRunKind.ManualDryRun);

        var row = (await _w.AuditRowsAsync("HousekeepingRun")).Should().ContainSingle().Subject;
        row.Description.Should().Contain("DryRun").And.Contain("manual", Exactly.Once(), "the row says the run was started by hand");
    }

    [Fact]
    public async Task LastReport_IsTheReportOfTheLastRun()
    {
        var job = await StartAsync(MidMonth);
        job.LastReport.Should().BeNull();

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        job.LastReport.Should().BeSameAs(report);
    }

    // ---- only one run at a time -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhileARunIsInProgress_AnotherIsNotStarted()
    {
        var job = await StartAsync(MidMonth);
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        _w.Telemetry.Setup(t => t.CleanupOldDataAsync(It.IsAny<int>())).Returns(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return (0, 0, 0);
        });

        var first = job.RunAsync(HousekeepingRunKind.Scheduled);
        await entered.Task;
        var second = await job.RunAsync(HousekeepingRunKind.ManualDryRun);
        release.SetResult();
        var firstReport = await first;

        second.Ran.Should().BeFalse();
        second.NotRunReason.Should().NotBeNullOrEmpty();
        firstReport.Ran.Should().BeTrue();
    }

    // ---- the schedule ---------------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(2, 0, 3, 30, 90)]      // 02:00 -> 03:30 today
    [InlineData(3, 29, 3, 30, 1)]
    [InlineData(3, 30, 3, 30, 1440)]   // exactly now: tomorrow
    [InlineData(10, 0, 3, 30, 1050)]   // 10:00 -> 03:30 tomorrow
    [InlineData(23, 59, 0, 0, 1)]
    public void DelayUntilNextRun_IsTodayIfStillAhead_ElseTomorrow(int hour, int minute, int runHour, int runMinute, int expectedMinutes)
    {
        var delay = DataHousekeepingJob.DelayUntilNextRun(new DateTime(2026, 12, 3, hour, minute, 0), new TimeOnly(runHour, runMinute));

        delay.Should().Be(TimeSpan.FromMinutes(expectedMinutes));
    }
}
