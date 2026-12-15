using FluentAssertions;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-24: the date filters are LOCAL calendar days (the page shows local times) compared against the stored UTC timestamps.
/// A row written at 23:30 local time on the end date belongs to that day; one at 00:30 local time on the next day does not.
/// </summary>
public sealed class AuditLogDateRangeTests : IAsyncLifetime
{
    // UTC+2 all year (no daylight saving): local 23:30 on 12-15 is 21:30Z, local 00:30 on 12-16 is 22:30Z.
    private static readonly TimeZoneInfo Plus2 = TimeZoneInfo.CreateCustomTimeZone("pt24-plus2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");
    private static readonly TimeZoneInfo Minus5 = TimeZoneInfo.CreateCustomTimeZone("pt24-minus5", TimeSpan.FromHours(-5), "UTC-5", "UTC-5");

    private AuditPagesWorld _w = null!;

    public async Task InitializeAsync()
    {
        _w = await AuditPagesWorld.CreateAsync();
        await _w.AddAuditAsync(description: "before-start", at: Utc(2026, 12, 14, 21, 30));      // 23:30 local on 12-14
        await _w.AddAuditAsync(description: "start-edge", at: Utc(2026, 12, 14, 22, 30));        // 00:30 local on 12-15
        await _w.AddAuditAsync(description: "end-edge", at: Utc(2026, 12, 15, 21, 30));          // 23:30 local on 12-15
        await _w.AddAuditAsync(description: "after-end", at: Utc(2026, 12, 15, 22, 30));         // 00:30 local on 12-16
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private static DateTime Utc(int y, int mo, int d, int h, int mi) => new(y, mo, d, h, mi, 0, DateTimeKind.Utc);

    private static readonly DateTime Dec15 = new(2026, 12, 15);

    [Fact]
    public void ALocalDay_StartsAtLocalMidnight_InUtc()
    {
        AuditLogFilter.LocalDayStartUtc(Dec15, Plus2).Should().Be(Utc(2026, 12, 14, 22, 0));
        AuditLogFilter.LocalDayStartUtc(Dec15, Minus5).Should().Be(Utc(2026, 12, 15, 5, 0));
        AuditLogFilter.LocalDayStartUtc(Dec15.AddHours(13), TimeZoneInfo.Utc).Should().Be(Utc(2026, 12, 15, 0, 0), "only the date part counts");
    }

    [Fact]
    public void ALocalMidnightThatDoesNotExist_StartsOneHourLater_AndDoesNotThrow()
    {
        // clocks jump 00:00 -> 01:00 on 2026-12-15 in this zone, so local 00:00 never happens
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 12, 15),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 12, 31));
        var gap = TimeZoneInfo.CreateCustomTimeZone("pt24-gap", TimeSpan.FromHours(2), "gap", "gap std", "gap dst", new[] { rule });
        gap.IsInvalidTime(new DateTime(2026, 12, 15, 0, 0, 0)).Should().BeTrue("the test zone really skips local midnight");

        var start = () => AuditLogFilter.LocalDayStartUtc(Dec15, gap);

        start.Should().NotThrow();
        TimeZoneInfo.ConvertTimeFromUtc(start(), gap).Should().Be(new DateTime(2026, 12, 15, 1, 0, 0));
    }

    [Fact]
    public async Task DeskPage_ARowAt2330LocalOnTheEndDate_IsIncluded_AndOneAt0030TheNextDayIsNot()
    {
        var page = _w.AdminPage();
        page.DisplayZone = Plus2;
        page.StartDate = Dec15;
        page.EndDate = Dec15;

        await page.OnGetAsync();

        page.AuditLogs.Select(a => a.Description).Should().BeEquivalentTo("start-edge", "end-edge");
    }

    [Fact]
    public async Task DeskPage_TheCsvUsesTheSameLocalDays()
    {
        var page = _w.AdminPage();
        page.DisplayZone = Plus2;
        page.StartDate = Dec15;
        page.EndDate = Dec15;

        var (_, rows) = AuditPagesWorld.CsvOf(await page.OnGetExportCsvAsync());

        rows.Skip(1).Select(r => r[5]).Should().BeEquivalentTo("start-edge", "end-edge");
    }

    [Fact]
    public async Task OwnerSearch_UsesLocalDaysToo_ForTheScreenAndTheCsv()
    {
        var screen = _w.SearchPage();
        screen.DisplayZone = Plus2;
        screen.StartDate = Dec15;
        screen.EndDate = Dec15;
        await screen.OnGetAsync();
        var file = _w.SearchPage();
        file.DisplayZone = Plus2;
        file.StartDate = Dec15;
        file.EndDate = Dec15;

        var (_, rows) = AuditPagesWorld.CsvOf(await file.OnGetExportCsvAsync());

        screen.AuditLogs.Select(a => a.Description).Should().BeEquivalentTo("start-edge", "end-edge");
        rows.Skip(1).Select(r => r[6]).Should().BeEquivalentTo("start-edge", "end-edge");
    }

    [Fact]
    public async Task ANegativeOffsetZone_CutsTheDayAtItsOwnMidnight()
    {
        // UTC-5: local 12-15 is 05:00Z on 12-15 up to 05:00Z on 12-16; none of the seeded rows (21:30Z, 22:30Z) falls before 12-15 05:00Z
        var page = _w.AdminPage();
        page.DisplayZone = Minus5;
        page.StartDate = Dec15;
        page.EndDate = Dec15;

        await page.OnGetAsync();

        page.AuditLogs.Select(a => a.Description).Should().BeEquivalentTo("end-edge", "after-end");
    }
}
