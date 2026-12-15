using FluentAssertions;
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
/// PT-13b fix round 1 (I-1, security review of batch 1): the trainee-promotion guard counts a trainee's shadowing rows on any
/// desk's instance (<see cref="PersonShiftQueries.ShadowingOf"/>), but <see cref="TraineeService"/> read the same rows through
/// the tenant filter, so the cancel it triggers found none of the rows stamped with another desk: the person was promoted with
/// live <c>TraineeUserId</c> references left in place. The cancel-all, the time-off cancel, the shadowed-shifts list and the
/// time-conflict probe of the assign validation now read by the PERSON. Real SQLite, a REAL <see cref="TraineeService"/>,
/// tenant filters ON for desk 1 (the viewed desk).
/// </summary>
public sealed class TraineeServiceShadowingCrossDeskTests : IDisposable
{
    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();
    private readonly Mock<INotificationService> _notifications = new();

    public void Dispose() => _world.Dispose();

    private TraineeService Service(AppDbContext db)
    {
        var dates = new Mock<ILocalizationService>();
        dates.Setup(l => l.FormatMediumDate(It.IsAny<DateOnly>())).Returns<DateOnly>(d => d.ToString("yyyy-MM-dd"));
        return new TraineeService(db, NullLogger<TraineeService>.Instance, _notifications.Object,
            new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own), new ShiftNameResolverDouble().Object, new ResxStringLocalizer(), dates.Object);
    }

    /// <summary>Two future rows the trainee shadows: one stamped with the viewed desk, one stamped with ANOTHER desk on an
    /// instance stamped with a third (the shape the promotion guard now detects).</summary>
    private (int OwnRow, int ForeignRow) SeedShadowing()
    {
        var own = _world.Add(PersonShiftWorld.Normal, Day, PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var foreign = _world.Add(PersonShiftWorld.Normal, Day.AddDays(1), PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        foreach (var id in new[] { own.SlotIds[0], foreign.SlotIds[0] })
        {
            var row = _world.Db.ShiftAssignments.Find(id)!;
            row.TraineeUserId = PersonShiftWorld.Trainee;
        }
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return (own.SlotIds[0], foreign.SlotIds[0]);
    }

    private async Task<int?> TraineeOfAsync(int slotId) => (await _world.World.SlotAsync(slotId))!.TraineeUserId;

    [Fact]
    public async Task CancelAllShadowing_CancelsTheRowsStampedWithAnotherDesk_Too()
    {
        var (own, foreign) = SeedShadowing();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var cancelled = await Service(db).CancelAllShadowingAssignmentsAsync(PersonShiftWorld.Trainee, "RoleChanged", PersonShiftWorld.Colleague);

        cancelled.Should().Be(2, "the promotion guard sees both rows; the cancel it triggers must cancel both");
        (await TraineeOfAsync(own)).Should().BeNull();
        (await TraineeOfAsync(foreign)).Should().BeNull("the row stamped with another desk is the one the old filtered read never found");
    }

    [Fact]
    public async Task CancelShadowingForTimeOff_CancelsTheRowsStampedWithAnotherDesk_Too()
    {
        var (own, foreign) = SeedShadowing();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var cancelled = await Service(db).CancelShadowingForTimeOffAsync(PersonShiftWorld.Trainee,
            Day.ToDateTime(TimeOnly.MinValue), Day.AddDays(1).ToDateTime(TimeOnly.MinValue));

        cancelled.Should().Be(2);
        (await TraineeOfAsync(own)).Should().BeNull();
        (await TraineeOfAsync(foreign)).Should().BeNull();
    }

    [Fact]
    public async Task GetTraineeShadowedShifts_ListsTheRowsStampedWithAnotherDesk_InDateOrder()
    {
        var (own, foreign) = SeedShadowing();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var shifts = await Service(db).GetTraineeShadowedShiftsAsync(PersonShiftWorld.Trainee,
            Day.ToDateTime(TimeOnly.MinValue), Day.AddDays(1).ToDateTime(TimeOnly.MinValue));

        shifts.Select(s => s.Id).Should().Equal(own, foreign);
    }

    [Fact]
    public async Task Validate_ATimeConflictWithARowStampedWithAnotherDesk_IsRefused()
    {
        _world.Db.ShiftTypes.Add(new ShiftType
        {
            Id = 310, Key = "P_SECOND", NameEn = "second", Scope = ShiftScope.Molecule, MoleculeId = ShiftAssignScopeWorld.Molecule1,
            JobTypeId = ShiftAssignScopeWorld.Alhut, Start = new TimeOnly(10, 0), End = new TimeOnly(18, 0)
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        var target = _world.Add(PersonShiftWorld.Normal, Day, PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        // the trainee already works an overlapping shift of their own, on an instance and a row stamped with other desks
        _world.Add(310, Day, PersonShiftWorld.Hq, (PersonShiftWorld.Trainee, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var (valid, error) = await Service(db).ValidateTraineeAssignmentAsync(target.SlotIds[0], PersonShiftWorld.Trainee);

        valid.Should().BeFalse("the trainee is busy on that date, whatever desk stamped the row");
        error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Validate_WithNoOverlappingRow_StaysValid()
    {
        var target = _world.Add(PersonShiftWorld.Normal, Day, PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var (valid, _) = await Service(db).ValidateTraineeAssignmentAsync(target.SlotIds[0], PersonShiftWorld.Trainee);

        valid.Should().BeTrue();
    }

    [Fact]
    public async Task ARowOfAnotherPerson_IsNeverCancelled()
    {
        var other = _world.Add(PersonShiftWorld.Normal, Day, PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        var row = _world.Db.ShiftAssignments.Find(other.SlotIds[0])!;
        row.TraineeUserId = PersonShiftWorld.MultiDesk;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var cancelled = await Service(db).CancelAllShadowingAssignmentsAsync(PersonShiftWorld.Trainee, "RoleChanged", PersonShiftWorld.Colleague);

        cancelled.Should().Be(0);
        (await TraineeOfAsync(other.SlotIds[0])).Should().Be(PersonShiftWorld.MultiDesk);
    }
}
