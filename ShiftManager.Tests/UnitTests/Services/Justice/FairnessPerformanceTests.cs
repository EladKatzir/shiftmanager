using System.Diagnostics;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit.Abstractions;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// Batch B5, plan 10 sections 9.3 / 10.2 (W-P, criterion 2): the performance fixture. One molecule, 60 eligible people on 4 desks, a 92-day
/// custom period, about one shift per person per day (5,520 assignments), 1,380 chores and 552 duties, in a real SQLite FILE in a temp folder.
/// <see cref="IJusticeService.GetFairnessViewAsync"/> for each tab is timed over one warm-up and five measured runs; the MEDIAN must stay under a
/// loose ceiling of 1,500 ms (it catches a regression of an order of magnitude without being flaky), and again with a comparison (two builds).
/// The measured medians go to the test output and are copied into the batch report. The fixed SQL command counts are pinned elsewhere
/// (<c>ShiftsChoresQueryBudgetTests</c>, <c>OnCallQueryBudgetTests</c>).
/// </summary>
[Trait("Category", "Perf")]
public sealed class FairnessPerformanceTests : IDisposable
{
    private const double CeilingMs = 1500;
    private const int Runs = 5;
    private const int People = 60;
    private const int Desks = 4;

    private static readonly FairnessPeriod Period = new(FairnessPeriodKind.Custom, new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31), false);
    private static readonly FairnessCompare Earlier = new(FairnessCompareKind.Custom, new DateOnly(2026, 7, 1), new DateOnly(2026, 9, 30), false);

    private readonly ITestOutputHelper _output;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sm-perf-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;
    private readonly DbContextOptions<AppDbContext> _options;

    public FairnessPerformanceTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_folder);
        _file = Path.Combine(_folder, "perf.db");
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite("DataSource=" + _file + ";Foreign Keys=False").Options;
        Seed();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { /* a scanner may hold the file for a moment; the folder is in %TEMP% */ }
    }

    private void Seed()
    {
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
        db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "Area", DisplayName = "Area" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "Perf M", DisplayName = "Perf M", Type = MoleculeType.Workforce });
        db.JobTypes.Add(new JobType { Id = 1, AreaId = 1, Name = "Alhut", DisplayName = "Alhut", SortOrder = 0 });
        for (var d = 1; d <= Desks; d++) db.Companies.Add(new Company { Id = d, MoleculeId = 1, Name = "Desk " + d, DisplayName = "Desk " + d });
        db.ShiftTypes.AddRange(
            new ShiftType { Id = 100, Key = "MORNING", Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 1, NameEn = "Morning", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0) },
            new ShiftType { Id = 101, Key = "NIGHT", Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 1, NameEn = "Night", Start = new TimeOnly(0, 0), End = new TimeOnly(8, 0) });
        for (var i = 0; i < People; i++)
        {
            db.Users.Add(new AppUser
            {
                Id = 1001 + i, CompanyId = 1 + i % Desks, Email = $"p{i}@perf.test", DisplayName = "Person " + (1001 + i), JobTypeId = 1,
                DoesShifts = true, DoesChores = true, IsActive = true, Role = UserRole.Employee
            });
        }
        db.SaveChanges();

        var id = 1;
        var days = Period.To.DayNumber - Period.From.DayNumber + 1;      // 92
        for (var day = 0; day < days; day++)
        {
            var date = Period.From.AddDays(day);
            for (var i = 0; i < People; i++)
            {
                var user = 1001 + i;
                var desk = 1 + i % Desks;
                var type = (i + day) % 3 == 0 ? 101 : 100;
                db.ShiftInstances.Add(new ShiftInstance { Id = id, CompanyId = desk, ShiftTypeId = type, WorkDate = date, StaffingRequired = 1 });
                db.ShiftAssignments.Add(new ShiftAssignment { Id = id, CompanyId = desk, ShiftInstanceId = id, UserId = user });
                id++;
            }
            if (day % 4 == 0) db.SaveChanges();
        }
        db.SaveChanges();

        for (var day = 0; day < days; day++)
        {
            var date = Period.From.AddDays(day);
            for (var k = 0; k < 15; k++)                                  // 92 x 15 = 1,380 chores
            {
                var i = (day * 15 + k) % People;
                db.Chores.Add(new Chore
                {
                    CompanyId = 1 + i % Desks, MoleculeId = 1, UserId = 1001 + i, Date = date, WeightMinutes = 480, Title = "chore",
                    CreatedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)
                });
            }
            for (var k = 0; k < 6; k++)                                   // 92 x 6 = 552 duties, three Hakam and three Lead a day
            {
                db.OnDuties.Add(new OnDuty
                {
                    UserId = 1001 + (day * 6 + k) % People, Date = date, Type = k < 3 ? OnDutyType.Hakam : OnDutyType.Lead,
                    CreatedBy = 1001, CreatedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)
                });
            }
            if (day % 8 == 0) db.SaveChanges();
        }
        db.SaveChanges();
    }

    private static JusticeService NewService(AppDbContext db)
        => new(db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>(), FixedClock.OnLocalDate(new DateOnly(2026, 12, 16)));

    private static FairnessAccess Access
        => new(new HashSet<int> { 1 }, new HashSet<int> { 1, 2, 3, 4 }, AllPeopleVisible: true);

    private static FairnessQuery QueryFor(FairnessTab tab, FairnessCompare? compare) => tab switch
    {
        FairnessTab.Shifts => new FairnessQuery(tab, Period, 1, 1, 1, null, Compare: compare),
        FairnessTab.Chores => new FairnessQuery(tab, Period, null, null, 1, new ChoresPath(1, 1, 1), Compare: compare),
        _ => new FairnessQuery(tab, Period, null, null, 1, null, Compare: compare),
    };

    private async Task<double> MedianMsAsync(FairnessTab tab, FairnessCompare? compare)
    {
        using var db = new AppDbContext(_options);
        var service = NewService(db);
        var query = QueryFor(tab, compare);

        var warmUp = await service.GetFairnessViewAsync(query, Access);          // the first run pays for compilation and the file cache
        warmUp.Tables.Should().NotBeEmpty($"{tab} must have a table on the fixture");
        warmUp.Tables.Sum(t => t.Rows.Count).Should().BeGreaterThan(0);

        var times = new List<double>();
        for (var run = 0; run < Runs; run++)
        {
            var watch = Stopwatch.StartNew();
            await service.GetFairnessViewAsync(query, Access);
            watch.Stop();
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        return times[Runs / 2];
    }

    [Fact]
    public async Task EachTab_BuildsInUnderTheCeiling_MedianOfFiveWarmRuns()
    {
        foreach (var tab in new[] { FairnessTab.Shifts, FairnessTab.Chores, FairnessTab.OnCall })
        {
            var median = await MedianMsAsync(tab, compare: null);
            _output.WriteLine($"W-P perf: {tab} median of {Runs} warm runs, no compare: {median:F0} ms (ceiling {CeilingMs:F0} ms)");
            median.Should().BeLessThan(CeilingMs, $"{tab} with 60 people over 92 days");
        }
    }

    [Fact]
    public async Task EachTab_WithACompare_BuildsInUnderTheCeiling_MedianOfFiveWarmRuns()
    {
        foreach (var tab in new[] { FairnessTab.Shifts, FairnessTab.Chores, FairnessTab.OnCall })
        {
            var median = await MedianMsAsync(tab, Earlier);
            _output.WriteLine($"W-P perf: {tab} median of {Runs} warm runs, with compare: {median:F0} ms (ceiling {CeilingMs:F0} ms)");
            median.Should().BeLessThan(CeilingMs, $"{tab} with 60 people over 92 days and a comparison");
        }
    }
}
