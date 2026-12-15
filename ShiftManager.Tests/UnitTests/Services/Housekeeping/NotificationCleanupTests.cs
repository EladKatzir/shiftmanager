using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// PT-28: a notification that was read is deleted 90 days after it was read (after it was created, if it has no read time); an unread
/// one is never deleted, however old. In batches of 1,000, no zip. "Now" is 2026-12-15 10:00 UTC, so the line is 2026-09-16 10:00 UTC.
/// </summary>
public sealed class NotificationCleanupTests : IAsyncLifetime
{
    private static readonly DateTime MidMonth = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Line = new(2026, 9, 16, 10, 0, 0, DateTimeKind.Utc);

    private HousekeepingWorld _w = null!;
    private int _user;

    public async Task InitializeAsync()
    {
        _w = await HousekeepingWorld.CreateAsync(MidMonth);
        _user = await _w.AddUserAsync();
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    [Fact]
    public async Task Apply_DeletesReadNotificationsOlderThan90Days_AndNothingElse()
    {
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var ids = await _w.AddNotificationsAsync(_user,
            (true, old, Line.AddSeconds(-1)),         // 0 read just before the line: deleted
            (true, old, Line),                        // 1 read exactly on the line: kept (strictly older only)
            (true, old, Line.AddDays(1)),             // 2 read recently: kept
            (false, old, null),                       // 3 unread and ancient: kept
            (true, old, null),                        // 4 read, no read time, created long ago: deleted
            (true, Line.AddDays(3), null),            // 5 read, no read time, created recently: kept
            (true, old, MidMonth.AddDays(-1)));       // 6 created long ago but read yesterday: kept

        var result = await _w.NewNotificationCleanup().RunAsync(HousekeepingMode.Apply);

        result.Should().Be(new NotificationCleanupResult(2, 2));
        _w.Ids("UserNotifications").Should().Equal(new[] { ids[1], ids[2], ids[3], ids[5], ids[6] });
    }

    [Fact]
    public async Task DryRun_CountsWhatApplyWouldDelete_ButDeletesNothing()
    {
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await _w.AddNotificationsAsync(_user, (true, old, old), (true, old, old), (false, old, null));

        var result = await _w.NewNotificationCleanup().RunAsync(HousekeepingMode.DryRun);

        result.Should().Be(new NotificationCleanupResult(2, 0));
        _w.Count("UserNotifications").Should().Be(3);
    }

    [Fact]
    public async Task Off_DoesNothing()
    {
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await _w.AddNotificationsAsync(_user, (true, old, old));

        var result = await _w.NewNotificationCleanup().RunAsync(HousekeepingMode.Off);

        result.Should().Be(new NotificationCleanupResult(0, 0));
        _w.Count("UserNotifications").Should().Be(1);
    }

    [Fact]
    public async Task MoreThanOneBatch_IsDeletedCompletely()
    {
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await _w.AddNotificationsAsync(_user, Enumerable.Range(0, 2350).Select(_ => (true, old, (DateTime?)old)).ToArray());
        await _w.AddNotificationsAsync(_user, (false, old, null));

        var result = await _w.NewNotificationCleanup().RunAsync(HousekeepingMode.Apply);

        result.Should().Be(new NotificationCleanupResult(2350, 2350));
        _w.Count("UserNotifications").Should().Be(1);
    }

    [Fact]
    public async Task EveryDesksNotifications_AreCleaned_NoTenantFilterHidesAnyOfThem()
    {
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await _w.AddNotificationsAsync(_user, (true, old, old));
        int otherDesk;
        await using (var db = _w.Fixture.CreateContext())
        {
            var other = new Company { Name = "Desk B", Slug = "desk-b", DisplayName = "Desk B" };
            db.Companies.Add(other);
            await db.SaveChangesAsync();
            var user = new AppUser { Email = "o@test", DisplayName = "o", CompanyId = other.Id, IsActive = true };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            db.UserNotifications.Add(new UserNotification { CompanyId = other.Id, UserId = user.Id, Title = "t", Message = "m", IsRead = true, CreatedAt = old, ReadAt = old });
            await db.SaveChangesAsync();
            otherDesk = other.Id;
        }

        _w.Count("UserNotifications", $"CompanyId = {otherDesk}").Should().Be(1, "the second desk's row must really be stored under the second desk");

        var result = await _w.NewNotificationCleanup().RunAsync(HousekeepingMode.Apply);

        result.Deleted.Should().Be(2);
        _w.Count("UserNotifications").Should().Be(0);
    }

    [Fact]
    public async Task TheRetention_IsConfigurable()
    {
        await using var world = await HousekeepingWorld.CreateAsync(MidMonth, new Dictionary<string, string?> { ["Housekeeping:NotificationRetentionDays"] = "10" });
        var user = await world.AddUserAsync();
        await world.AddNotificationsAsync(user,
            (true, MidMonth.AddDays(-30), MidMonth.AddDays(-11)),
            (true, MidMonth.AddDays(-30), MidMonth.AddDays(-9)));

        var result = await world.NewNotificationCleanup().RunAsync(HousekeepingMode.Apply);

        result.Should().Be(new NotificationCleanupResult(1, 1));
    }

    // ---- inside the nightly run ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Apply", 0)]
    [InlineData("DryRun", 1)]
    public async Task TheNightlyRun_CleansNotificationsEveryNight_ApplyDeletes_DryRunOnlyCounts(string mode, int remaining)
    {
        await using var world = await HousekeepingWorld.CreateAsync(MidMonth, new Dictionary<string, string?> { ["Housekeeping:Mode"] = mode });
        var user = await world.AddUserAsync();
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await world.AddNotificationsAsync(user, (true, old, old));

        var report = await world.NewJob().RunAsync(HousekeepingRunKind.Scheduled);

        report.Notifications.Should().Be(new NotificationCleanupResult(1, mode == "Apply" ? 1 : 0));
        world.Count("UserNotifications").Should().Be(remaining);
        var details = (await world.AuditRowsAsync("HousekeepingRun")).Single().Details ?? string.Empty;
        details.Should().Contain("Notifications");
    }

    [Fact]
    public async Task TheManualDryRun_CountsNotifications_NeverDeletes()
    {
        var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await _w.AddNotificationsAsync(_user, (true, old, old));

        var report = await _w.NewJob().RunAsync(HousekeepingRunKind.ManualDryRun);

        report.Notifications.Should().Be(new NotificationCleanupResult(1, 0));
        _w.Count("UserNotifications").Should().Be(1);
    }

    [Fact]
    public async Task AFailingCleanup_IsReported_AndDoesNotStopTheRun()
    {
        var job = _w.NewJob();
        _w.Execute("DROP TABLE UserNotifications");

        var report = await job.RunAsync(HousekeepingRunKind.Scheduled);

        report.Ran.Should().BeTrue();
        report.Errors.Should().ContainSingle(e => e.Contains("notification", StringComparison.OrdinalIgnoreCase));
        _w.Telemetry.Verify(t => t.CleanupOldDataAsync(30), Moq.Times.Once);
    }
}
