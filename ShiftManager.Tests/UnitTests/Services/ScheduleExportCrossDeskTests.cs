using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Export;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-15 (O4c, PD-1): the schedule export (PDF/Excel/CSV data) selected the desk's shifts by the INSTANCE's desk stamp
/// under the tenant filter: an HQ-stamped instance with the desk's people was missing from the desk's export, and the other
/// desks' people on the desk-stamped instances were exported under the desk's name. The export lists the desk's own
/// assignment rows (names and count are the desk's). Real SQLite, tenant = the exported desk.
/// </summary>
public sealed class ScheduleExportCrossDeskTests : IDisposable
{
    private const string TaliaName = "User 20";
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private ScheduleExportService Service(AppDbContext db, int deskId)
    {
        var localization = new Mock<ICompanyLocalizationService>();
        localization.Setup(l => l.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        return new ScheduleExportService(db, new PersonShiftWorld.PinnedDeskTenant(deskId),
            NullLogger<ScheduleExportService>.Instance, Mock.Of<ICompanyCacheService>(), Mock.Of<IJobTypeService>(),
            localization.Object);
    }

    private static ScheduleExportRequest Request() => new()
    {
        StartDate = PersonShiftWorld.Sunday.ToDateTime(TimeOnly.MinValue),
        EndDate = PersonShiftWorld.Day(6).ToDateTime(TimeOnly.MinValue),
        IncludeEmployeeNames = true,
        IncludeChores = false,
        IncludeOnDuty = false
    };

    private static IEnumerable<(DateTime Date, ExportShiftData Shift)> Shifts(ScheduleExportData data)
        => data.Days.SelectMany(d => d.Shifts.Select(s => (d.Date, s)));

    [Fact]
    public async Task Export_ListsTheDesksPersonOnAnHqStampedInstance_AndNotTheOtherDesksPerson()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var data = await Service(db, PersonShiftWorld.Own).CollectExportDataAsync(Request());

        var shift = Shifts(data).Should().ContainSingle().Subject.Shift;
        shift.AssignedEmployees.Should().Equal(new[] { TaliaName }, "the desk's own rows; the other desk's person is not exported under this desk");
        shift.AssignedStaff.Should().Be(1);
    }

    [Fact]
    public async Task Export_AnInstanceStampedWithTheDesk_ThatHoldsOnlyAnotherDesksPerson_IsNotExported()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(1), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var data = await Service(db, PersonShiftWorld.Own).CollectExportDataAsync(Request());

        Shifts(data).Should().BeEmpty();
    }

    [Fact]
    public async Task Export_SingleDeskInstance_Unchanged()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(5), PersonShiftWorld.Own);
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var data = await Service(db, PersonShiftWorld.Own).CollectExportDataAsync(Request());

        var shifts = Shifts(data).OrderBy(s => s.Date).Select(s => s.Shift).ToList();
        shifts.Should().HaveCount(2);
        shifts[0].AssignedEmployees.Should().Equal(new[] { TaliaName });
        shifts[1].AssignedStaff.Should().Be(0, "a never-staffed instance stamped with the desk is still exported");
    }

    [Fact]
    public async Task Export_JobTypeFilter_StillAppliesToTheDesksInstances()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var request = Request();
        request.JobTypeId = ShiftAssignScopeWorld.Text;

        var data = await Service(db, PersonShiftWorld.Own).CollectExportDataAsync(request);

        Shifts(data).Should().BeEmpty();
    }
}
