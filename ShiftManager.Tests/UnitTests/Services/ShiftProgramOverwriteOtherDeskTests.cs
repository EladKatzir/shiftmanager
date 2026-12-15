using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Validation;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-17 review I-2 / ruling D14: with "overwrite existing", generation reuses the instance another desk created for the same
/// (shift type, date). Overwriting it would silently replace that desk's capacity, clear its manual detach/override flags,
/// re-parent it to this program and delete its empty slots. The rule now: an overwrite touches an instance only when it is
/// the PROGRAM'S OWN (<c>OriginalProgramId == program.Id</c>) or stamped with the program's desk. Another desk's reused
/// instance is left exactly as it is, reported as a skipped warning in the result, and its empty slots are never removed.
/// A molecule guard refuses a program whose shift type no longer belongs to its desk's molecule. Real SQLite.
/// </summary>
public sealed class ShiftProgramOverwriteOtherDeskTests : IDisposable
{
    private static readonly DateOnly Sunday = PersonShiftWorld.Day(0);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private int SeedProgram(int staffing = 3)
    {
        var program = new ShiftProgram
        {
            CompanyId = PersonShiftWorld.Own, ShiftTypeId = PersonShiftWorld.Normal, Name = "weekly", IsActive = true,
            DefaultStaffingRequired = staffing, CreatedBy = PersonShiftWorld.Colleague, UpdatedBy = PersonShiftWorld.Colleague,
            ProgramDays = { new ProgramDay { DayOfWeek = DayOfWeek.Sunday } }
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
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns((string k, object[] _) => new LocalizedString(k, k));
        return new ShiftProgramService(db, NullLogger<ShiftProgramService>.Instance, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own), localizer.Object);
    }

    private async Task<ShiftInstance> InstanceAsync(int id)
        => await _world.Db.ShiftInstances.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == id);

    [Fact]
    public async Task Overwrite_OnAnotherDesksInstance_LeavesItExactlyAsItIs_AndReportsTheSkip()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        await _world.Db.ShiftInstances.Where(i => i.Id == hq.InstanceId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.StaffingRequired, 4).SetProperty(i => i.IsDetached, true).SetProperty(i => i.OverriddenFields, "{\"staffing\":true}"));
        var programId = SeedProgram(staffing: 3);
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var result = await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday, overwriteExisting: true);

        result.Success.Should().BeTrue();
        var instance = await InstanceAsync(hq.InstanceId);
        instance.StaffingRequired.Should().Be(4, "another desk's capacity is not rewritten");
        instance.IsDetached.Should().BeTrue("another desk's manual detach is not undone");
        instance.OverriddenFields.Should().Be("{\"staffing\":true}");
        instance.OriginalProgramId.Should().NotBe(programId, "the instance is not re-parented to this program");
        (await _world.World.SlotsOfAsync(hq.InstanceId)).Should().ContainSingle("no slots are added to another desk's instance");
        result.Value.Should().BeEmpty("nothing was created or updated");
        result.Issues.Should().ContainSingle(i => i.Severity == ValidationSeverity.Warning && i.Key == "PROGRAM_OVERWRITE_SKIPPED_OTHER_DESK",
            "the skip is counted in the result, one warning per skipped instance");
    }

    [Fact]
    public async Task Overwrite_NeverRemovesAnotherDesksEmptySlots_WhenCapacityShrinks()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq,
            (null, PersonShiftWorld.Hq), (null, PersonShiftWorld.Hq), (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram(staffing: 1);
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday, overwriteExisting: true);

        (await _world.World.SlotsOfAsync(hq.InstanceId)).Should().HaveCount(3, "another desk's instance and its empty slots are left alone");
    }

    [Fact]
    public async Task Overwrite_OnTheProgramsOwnDesksInstance_StillRewritesIt()
    {
        var own = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram(staffing: 3);
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var result = await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday, overwriteExisting: true);

        (await InstanceAsync(own.InstanceId)).StaffingRequired.Should().Be(3);
        (await _world.World.SlotsOfAsync(own.InstanceId)).Should().HaveCount(3, "as before: the missing slots are added, stamped with the program's desk");
        result.Value.Should().ContainSingle();
        result.Issues.Should().BeEmpty();
    }

    [Fact]
    public async Task Overwrite_OnAnotherDesksInstanceThatThisProgramGenerated_StillRewritesIt()
    {
        var programId = SeedProgram(staffing: 3);
        var hq = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        await _world.Db.ShiftInstances.Where(i => i.Id == hq.InstanceId).ExecuteUpdateAsync(s => s.SetProperty(i => i.OriginalProgramId, programId));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var result = await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday, overwriteExisting: true);

        (await InstanceAsync(hq.InstanceId)).StaffingRequired.Should().Be(3, "the instance is this program's own (it carries its id)");
        result.Value.Should().ContainSingle();
        result.Issues.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutOverwrite_AnotherDesksInstance_IsReused_AndUntouched_WithNoWarning()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram(staffing: 3);
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var result = await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday);

        (await InstanceAsync(hq.InstanceId)).StaffingRequired.Should().Be(1);
        result.Issues.Should().BeEmpty("a skip is only reported for a requested overwrite");
    }

    [Fact]
    public async Task AProgramWhoseShiftTypeLeftTheDesksMolecule_IsRefused()
    {
        _world.Add(PersonShiftWorld.Normal, Sunday, PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var programId = SeedProgram();
        await _world.Db.Companies.IgnoreQueryFilters().Where(c => c.Id == PersonShiftWorld.Own).ExecuteUpdateAsync(s => s.SetProperty(c => c.MoleculeId, 99));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var result = await Service(db).GenerateInstancesAsync(programId, Sunday, Sunday, overwriteExisting: true);

        result.Success.Should().BeFalse("the desk moved to another molecule: its old program must not rewrite the old molecule's instances");
        result.ErrorKey.Should().Be("Error_ShiftProgramService_ShiftTypeNotInMolecule");
    }
}
