using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-13b (O4c, PD-1): the assign picker shows each candidate's "shifts this week / hours this week". The count read the
/// candidates' assignments through the tenant filter on the instance, so a candidate of desk 3 showed 0 (or a partial count)
/// to an assigner on desk 16 whenever their instances were stamped with another desk, and it counted HOME and OFFLINE
/// presence rows as shifts and hours (sweep §1.E). Real SQLite; the assigner's desk is the tenant.
/// </summary>
public sealed class ShiftAssignmentPickerCountsCrossDeskTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static DateOnly WeekStart()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return today.AddDays(-((7 + (today.DayOfWeek - DayOfWeek.Sunday)) % 7));
    }

    private ShiftAssignmentService Service(AppDbContext db)
    {
        var config = new Mock<IConfiguration>();
        config.Setup(c => c["ApiKeyHmacSecret"]).Returns("test-hmac-secret-for-picker-counts");
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(x => x[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return new ShiftAssignmentService(db, localizer.Object, NullLogger<ShiftAssignmentService>.Instance,
            Mock.Of<IHierarchySettingsService>(), Mock.Of<IAuditLogService>(), config.Object,
            Mock.Of<IAppConfigCacheService>(), BusyServiceMockFactory.NoOp());
    }

    /// <summary>Talia's week as the picker sees it: three real shifts on instances stamped HQ / own desk / another desk,
    /// plus a HOME and an OFFLINE presence row (never shifts); another desk's person with one shift.</summary>
    private void SeedWeek()
    {
        var w = WeekStart();
        _world.Add(PersonShiftWorld.Normal, w.AddDays(1), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, w.AddDays(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, w.AddDays(3), PersonShiftWorld.Foreign, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.HomeType, w.AddDays(4), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.OfflineType, w.AddDays(5), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, w.AddDays(2), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
    }

    [Fact]
    public async Task Picker_ShowsTheCandidatesRealWeeklyCount_ToAnAssignerOfAnotherDesk()
    {
        SeedWeek();
        using var db = _world.ForDesk(PersonShiftWorld.Hq);

        var users = await Service(db).GetEligibleUsersForShiftTypeAsync(PersonShiftWorld.Normal);

        var talia = users.Single(u => u.UserId == PersonShiftWorld.Viewer);
        talia.AssignedShiftsThisWeek.Should().Be(3, "three real shifts, one per stamping desk; the HOME and OFFLINE rows are not shifts");
        talia.HoursThisWeek.Should().Be(24, "3 x 08:00-16:00; presence rows add no hours");
    }

    [Fact]
    public async Task Picker_AnotherPersonsShiftsAreNotTheCandidates()
    {
        SeedWeek();
        using var db = _world.ForDesk(PersonShiftWorld.Hq);

        var users = await Service(db).GetEligibleUsersForShiftTypeAsync(PersonShiftWorld.Normal);

        users.Single(u => u.UserId == PersonShiftWorld.Other).AssignedShiftsThisWeek.Should().Be(1);
    }

    [Fact]
    public async Task Picker_HomeAndOfflineRows_AreNotCountedAsShiftsOrHours()
    {
        var w = WeekStart();
        _world.Add(PersonShiftWorld.HomeType, w.AddDays(1), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.OfflineType, w.AddDays(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var users = await Service(db).GetEligibleUsersForShiftTypeAsync(PersonShiftWorld.Normal);

        var talia = users.Single(u => u.UserId == PersonShiftWorld.Viewer);
        talia.AssignedShiftsThisWeek.Should().Be(0);
        talia.HoursThisWeek.Should().Be(0);
    }

    [Fact]
    public async Task Picker_SingleDeskCandidate_UnchangedOnTheirOwnDesk()
    {
        var w = WeekStart();
        _world.Add(PersonShiftWorld.Normal, w.AddDays(1), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, w.AddDays(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var users = await Service(db).GetEligibleUsersForShiftTypeAsync(PersonShiftWorld.Normal);

        var talia = users.Single(u => u.UserId == PersonShiftWorld.Viewer);
        talia.AssignedShiftsThisWeek.Should().Be(2);
        talia.HoursThisWeek.Should().Be(16);
    }

    [Fact]
    public async Task Picker_CountsOnlyTheCurrentWeek()
    {
        var w = WeekStart();
        _world.Add(PersonShiftWorld.Normal, w.AddDays(-1), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, w.AddDays(7), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, w.AddDays(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var users = await Service(db).GetEligibleUsersForShiftTypeAsync(PersonShiftWorld.Normal);

        users.Single(u => u.UserId == PersonShiftWorld.Viewer).AssignedShiftsThisWeek.Should().Be(1);
    }
}
