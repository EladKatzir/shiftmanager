using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-17 (O4c, PD-1): program generation asked "does this desk already have an instance for (type, date)?" through the
/// tenant filter, so an instance of the molecule's shift stamped with ANOTHER desk (the common case: it was created by a
/// person on the HQ desk) was invisible and a second instance for the same shift and date was created. The Shifts calendar,
/// the Table and the Draft commit all find the instance by (shift type, date) across desks; generation now does the same and
/// reuses it. Real SQLite, tenant filters ON for the program's desk (the program is the desk's own).
/// </summary>
public sealed class ShiftProgramNoDuplicateInstanceTests : IDisposable
{
    private static readonly DateOnly Sunday = PersonShiftWorld.Day(0);
    private static readonly DateOnly Monday = PersonShiftWorld.Day(1);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private int SeedProgram(int staffing = 1)
    {
        var program = new ShiftProgram
        {
            CompanyId = PersonShiftWorld.Own, ShiftTypeId = PersonShiftWorld.Normal, Name = "weekly", IsActive = true,
            DefaultStaffingRequired = staffing, CreatedBy = PersonShiftWorld.Colleague, UpdatedBy = PersonShiftWorld.Colleague,
            ProgramDays =
            {
                new ProgramDay { DayOfWeek = DayOfWeek.Sunday },
                new ProgramDay { DayOfWeek = DayOfWeek.Monday }
            }
        };
        _world.Db.ShiftPrograms.Add(program);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return program.Id;
    }

    private static ShiftProgramService Service(AppDbContext db)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string k) => new LocalizedString(k, k));
        return new ShiftProgramService(db, NullLogger<ShiftProgramService>.Instance,
            new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own), localizer.Object);
    }

    private async Task<List<ShiftInstance>> InstancesOnAsync(DateOnly date)
        => (await _world.World.InstancesOfAsync(PersonShiftWorld.Normal)).Where(i => i.WorkDate == date).ToList();

    [Fact]
    public async Task Generation_ReusesAnInstanceStampedWithAnotherDesk_InsteadOfCreatingASecondOne()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var result = await Service(db).GenerateInstancesAsync(programId, Sunday, Monday);

        result.Success.Should().BeTrue();
        (await InstancesOnAsync(Sunday)).Should().ContainSingle("the shift already has its Sunday instance; it only sits on the HQ desk")
            .Which.Id.Should().Be(hq.InstanceId);
        (await InstancesOnAsync(Monday)).Should().ContainSingle("Monday had none: it is created, stamped with the program's desk")
            .Which.CompanyId.Should().Be(PersonShiftWorld.Own);
        result.Value!.Select(i => i.WorkDate).Should().Equal(new[] { Monday }, "only Monday's instance is new");
    }

    [Fact]
    public async Task Generation_LeavesTheExistingInstancesSlotsAlone()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday);

        var slots = await _world.World.SlotsOfAsync(hq.InstanceId);
        slots.Should().ContainSingle();
        slots[0].UserId.Should().Be(PersonShiftWorld.Viewer);
        slots[0].CompanyId.Should().Be(PersonShiftWorld.Own);
    }

    [Fact]
    public async Task Generation_WithOverwrite_ReusesThatInstance_AddsTheMissingSlotsStampedAsToday_AndKeepsTheFilledOne()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram(staffing: 3);
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday, overwriteExisting: true);

        (await InstancesOnAsync(Sunday)).Should().ContainSingle().Which.StaffingRequired.Should().Be(3);
        var slots = await _world.World.SlotsOfAsync(hq.InstanceId);
        slots.Should().HaveCount(3, "one filled slot (on another desk's row) plus two new empty ones; the filtered read must not undercount");
        slots.Count(s => s.UserId == PersonShiftWorld.Viewer).Should().Be(1);
        slots.Where(s => s.UserId == null).Should().OnlyContain(s => s.CompanyId == PersonShiftWorld.Own, "new slots are stamped with the program's desk, as before");
    }

    [Fact]
    public async Task Generation_Twice_StillLeavesOneInstancePerDate()
    {
        _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram();

        for (var run = 0; run < 2; run++)
        {
            using var db = _world.ForDesk(PersonShiftWorld.Own);
            await Service(db).GenerateInstancesAsync(programId, Sunday, Monday);
        }

        (await InstancesOnAsync(Sunday)).Should().HaveCount(1);
        (await InstancesOnAsync(Monday)).Should().HaveCount(1);
    }

    [Fact]
    public async Task Generation_AnInstanceOfAnotherShiftTypeOnTheSameDate_DoesNotBlockIt()
    {
        _world.Add(PersonShiftWorld.HomeType, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday);

        (await InstancesOnAsync(Sunday)).Should().ContainSingle("the HOME row is a different shift type").Which.CompanyId.Should().Be(PersonShiftWorld.Own);
    }

    [Fact]
    public async Task Generation_AnInstanceOnTheProgramsOwnDesk_IsStillSkippedWithoutOverwrite()
    {
        var own = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Own, (null, null));
        var programId = SeedProgram(staffing: 2);
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var result = await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday);

        result.Value.Should().BeEmpty();
        (await InstancesOnAsync(Sunday)).Should().ContainSingle().Which.Id.Should().Be(own.InstanceId);
        (await _world.World.SlotsOfAsync(own.InstanceId)).Should().ContainSingle();
    }
}
