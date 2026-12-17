using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-14 (O4d, R166, Q17 (a)(b)): <c>/Admin/Analytics</c> opens on the WHOLE current month (first to last day), not "1st to today",
/// where "today" is the server's local date (PD-7). The CSV export carries the same split as the table: two trailing columns
/// <c>Done</c> and <c>Planned</c> after PT-12a's <c>Key</c>.
///
/// The real <see cref="AnalyticsModel"/> over real SQLite and the real <see cref="JusticeService"/>, both on a fixed clock.
/// </summary>
public sealed class AnalyticsDefaultPeriodTests : IDisposable
{
    private const int UserId = 7;
    private const int MoleculeId = 1;
    private const int CompanyId = 1;

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public AnalyticsDefaultPeriodTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = 1, ProjectId = 0, Name = "190", DisplayName = "190" });
        _db.Molecules.Add(new Molecule { Id = MoleculeId, AreaId = 1, Name = "Oren", DisplayName = "Oren" });
        _db.Companies.Add(new Company { Id = CompanyId, MoleculeId = MoleculeId, Name = "Camps", DisplayName = "Camps" });
        _db.Users.Add(new AppUser { Id = 101, Email = "talia@camps.test", DisplayName = "Talia", CompanyId = CompanyId, IsActive = true, Role = UserRole.Employee });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;
        private readonly TimeZoneInfo _zone;

        public FixedClock(DateTimeOffset utcNow, TimeSpan offset)
        {
            _utcNow = utcNow;
            _zone = TimeZoneInfo.CreateCustomTimeZone("pt14-page-test", offset, "pt14-page-test", "pt14-page-test");
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override TimeZoneInfo LocalTimeZone => _zone;
    }

    private AnalyticsModel BuildModel(TimeProvider clock)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { CompanyId });
        grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { MoleculeId });
        grants.Setup(g => g.GetAccessibleAreaIdsForGrantAsync(UserId, "ViewJusticeTable")).ReturnsAsync(new List<int> { 1 });

        var justice = new JusticeService(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>(), clock);
        var model = new AnalyticsModel(Mock.Of<IStringLocalizer<SharedResources>>(), justice, grants.Object, _db, NullLogger<AnalyticsModel>.Instance, clock);
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, UserId.ToString()) }, "test"))
            }
        };
        return model;
    }

    [Theory]
    [InlineData("2027-03-15T12:00:00+00:00", 0, "2027-03-01", "2027-03-31")]
    [InlineData("2027-02-10T12:00:00+00:00", 0, "2027-02-01", "2027-02-28")]
    [InlineData("2028-02-29T12:00:00+00:00", 0, "2028-02-01", "2028-02-29")]
    // 23:30 UTC on 31 March is 01:30 on 1 April in a UTC+2 zone: the server's local month is April (PD-7).
    [InlineData("2027-03-31T23:30:00+00:00", 2, "2027-04-01", "2027-04-30")]
    public async Task NoQuery_OpensOnTheWholeCurrentMonth_OfTheServerLocalDate(string utcNow, int offsetHours, string expectedStart, string expectedEnd)
    {
        var clock = new FixedClock(DateTimeOffset.Parse(utcNow), TimeSpan.FromHours(offsetHours));
        var model = BuildModel(clock);

        await model.OnGetAsync(CancellationToken.None);

        model.EffectivePeriodStart.Should().Be(DateOnly.Parse(expectedStart));
        model.EffectivePeriodEnd.Should().Be(DateOnly.Parse(expectedEnd), "the default period is the whole month, not 'to today'");
    }

    /// <summary>
    /// Fix round 1 (I-1): the period presets in the view ("This month", "Last 3 months") read the server-local date from the MODEL (same
    /// clock as the default period), and "This month" ends on the last day of the month so it opens the same whole-month view.
    /// </summary>
    [Theory]
    [InlineData("2027-03-15T12:00:00+00:00", 0, "2027-03-15", "2027-03-01", "2027-03-31")]
    [InlineData("2028-02-29T12:00:00+00:00", 0, "2028-02-29", "2028-02-01", "2028-02-29")]
    // 23:30 UTC on 31 March is 01:30 on 1 April in a UTC+2 zone: the local month is April.
    [InlineData("2027-03-31T23:30:00+00:00", 2, "2027-04-01", "2027-04-01", "2027-04-30")]
    public void PresetDates_AreTheServerLocalToday_AndTheLocalMonthBounds(string utcNow, int offsetHours, string today, string monthStart, string monthEnd)
    {
        var model = BuildModel(new FixedClock(DateTimeOffset.Parse(utcNow), TimeSpan.FromHours(offsetHours)));

        model.LocalToday.Should().Be(DateOnly.Parse(today));
        model.ThisMonthStart.Should().Be(DateOnly.Parse(monthStart));
        model.ThisMonthEnd.Should().Be(DateOnly.Parse(monthEnd));
    }

    [Fact]
    public async Task AnExplicitPeriod_IsKeptAsTyped()
    {
        var model = BuildModel(new FixedClock(new DateTimeOffset(2027, 3, 15, 12, 0, 0, TimeSpan.Zero), TimeSpan.Zero));
        model.PeriodStart = new DateOnly(2027, 1, 10);
        model.PeriodEnd = new DateOnly(2027, 1, 20);

        await model.OnGetAsync(CancellationToken.None);

        model.EffectivePeriodStart.Should().Be(new DateOnly(2027, 1, 10));
        model.EffectivePeriodEnd.Should().Be(new DateOnly(2027, 1, 20));
    }

    [Fact]
    public async Task Csv_EndsWithNightOtherKey_AndTheDoneAndPlannedColumnsSplitLikeTheTable()
    {
        // Mid-March 2027: one morning shift yesterday (done), one tomorrow (planned), of the molecule's own shift type with no job type.
        _db.ShiftTypes.Add(new ShiftType
        {
            Id = 1, Key = "MORNING", Scope = ShiftScope.Molecule, MoleculeId = MoleculeId, JobTypeId = null, NameEn = "Morning",
            Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0)
        });
        _db.ShiftInstances.AddRange(
            new ShiftInstance { Id = 1, CompanyId = CompanyId, ShiftTypeId = 1, WorkDate = new DateOnly(2027, 3, 14), StaffingRequired = 1 },
            new ShiftInstance { Id = 2, CompanyId = CompanyId, ShiftTypeId = 1, WorkDate = new DateOnly(2027, 3, 16), StaffingRequired = 1 });
        _db.ShiftAssignments.AddRange(
            new ShiftAssignment { Id = 1, CompanyId = CompanyId, ShiftInstanceId = 1, UserId = 101 },
            new ShiftAssignment { Id = 2, CompanyId = CompanyId, ShiftInstanceId = 2, UserId = 101 });
        _db.SaveChanges();
        var model = BuildModel(new FixedClock(new DateTimeOffset(2027, 3, 15, 12, 0, 0, TimeSpan.Zero), TimeSpan.Zero));
        model.Tab = "shifts";
        model.Mol = MoleculeId;
        model.PeriodStart = new DateOnly(2027, 3, 1);
        model.PeriodEnd = new DateOnly(2027, 3, 31);

        var result = await model.OnGetExportCsvAsync(CancellationToken.None);

        var file = result.Should().BeOfType<FileContentResult>().Subject;
        var text = Encoding.UTF8.GetString(file.FileContents).TrimStart('\uFEFF');
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        var headerIndex = Array.FindIndex(lines, l => l.StartsWith("Name,", StringComparison.Ordinal));
        headerIndex.Should().BeGreaterThanOrEqualTo(0);

        lines[headerIndex].Should().EndWith(",Night,Other,Key", "the breakdown columns end the row and the English Key is last");
        var row = lines.Skip(headerIndex + 1).Single().Split(',');
        row[2].Should().Be("2", "Total is the whole period");
        row[3].Should().Be("1", "Done (work dated up to today)");
        row[4].Should().Be("1", "Planned (after today)");
    }
}
