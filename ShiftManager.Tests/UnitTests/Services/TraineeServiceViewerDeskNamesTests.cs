using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b (sweep 2): the trainee notifications named the shift type through the resolver with the INSTANCE's desk
/// (<c>ShiftInstance.CompanyId</c>, provenance: the desk whose user created the molecule-wide row), so a desk override read
/// under the viewer's tenant found nothing. The four call sites (assign, remove, cancel-all, cancel-for-time-off) now ask
/// for the viewing desk, <c>ITenantResolver.GetCurrentTenantId()</c>, the way every other viewer-facing name does.
/// Real SQLite; the resolver is a recording double.
/// </summary>
public sealed class TraineeServiceViewerDeskNamesTests : IDisposable
{
    private const int ViewerDesk = 1;
    private const int CreatorDesk = 77;
    private const int EmployeeId = 10;
    private const int TraineeId = 20;
    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly ShiftNameResolverDouble _resolver = new();
    private readonly TraineeService _service;

    public TraineeServiceViewerDeskNamesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(ViewerDesk);
        var localizer = new ResxStringLocalizer();
        var dates = new Mock<ILocalizationService>();
        dates.Setup(l => l.FormatMediumDate(It.IsAny<DateOnly>())).Returns<DateOnly>(d => d.ToString("yyyy-MM-dd"));
        _service = new TraineeService(_db, NullLogger<TraineeService>.Instance, Mock.Of<INotificationService>(), tenant.Object,
            _resolver.Object, localizer, dates.Object);

        _db.ShiftTypes.Add(new ShiftType
        {
            Id = 1, Key = ShiftType.KEY_MORNING, NameEn = "manager morning", NameHe = "אחמש בוקר", MoleculeId = 1,
            Start = new TimeOnly(7, 0), End = new TimeOnly(15, 0)
        });
        _db.Users.AddRange(
            new AppUser { Id = EmployeeId, CompanyId = ViewerDesk, Email = "e@t.com", DisplayName = "Employee", Role = UserRole.Employee, IsActive = true },
            new AppUser { Id = TraineeId, CompanyId = ViewerDesk, Email = "t@t.com", DisplayName = "Trainee", Role = UserRole.Trainee, IsActive = true });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    /// <summary>An instance stamped with ANOTHER desk, holding the employee's row (the viewer's desk) with or without the trainee.</summary>
    private int SeedAssignment(bool withTrainee)
    {
        var instance = new ShiftInstance { CompanyId = CreatorDesk, ShiftTypeId = 1, WorkDate = Day };
        _db.ShiftInstances.Add(instance);
        _db.SaveChanges();
        var assignment = new ShiftAssignment
        {
            CompanyId = ViewerDesk, ShiftInstanceId = instance.Id, UserId = EmployeeId,
            TraineeUserId = withTrainee ? TraineeId : null
        };
        _db.ShiftAssignments.Add(assignment);
        _db.SaveChanges();
        return assignment.Id;
    }

    private void ShouldHaveAskedForTheViewersDesk()
    {
        _resolver.Calls.Should().NotBeEmpty("a notification names the shift type");
        _resolver.Calls.Should().OnlyContain(c => c.CompanyId == ViewerDesk, "the instance's desk (provenance) is not the desk being viewed");
    }

    [Fact]
    public async Task AssignTrainee_NamesTheShiftForTheViewersDesk()
    {
        var id = SeedAssignment(withTrainee: false);

        (await _service.AssignTraineeToShiftAsync(id, TraineeId, EmployeeId)).Should().BeTrue();

        ShouldHaveAskedForTheViewersDesk();
    }

    [Fact]
    public async Task RemoveTrainee_NamesTheShiftForTheViewersDesk()
    {
        var id = SeedAssignment(withTrainee: true);

        (await _service.RemoveTraineeFromShiftAsync(id, "Manual", EmployeeId)).Should().BeTrue();

        ShouldHaveAskedForTheViewersDesk();
    }

    [Fact]
    public async Task CancelAllShadowing_NamesTheShiftForTheViewersDesk()
    {
        SeedAssignment(withTrainee: true);

        (await _service.CancelAllShadowingAssignmentsAsync(TraineeId, "RoleChanged", EmployeeId)).Should().Be(1);

        ShouldHaveAskedForTheViewersDesk();
    }

    [Fact]
    public async Task CancelShadowingForTimeOff_NamesTheShiftForTheViewersDesk()
    {
        SeedAssignment(withTrainee: true);

        (await _service.CancelShadowingForTimeOffAsync(TraineeId, Day.ToDateTime(TimeOnly.MinValue), Day.ToDateTime(TimeOnly.MinValue))).Should().Be(1);

        ShouldHaveAskedForTheViewersDesk();
    }
}
