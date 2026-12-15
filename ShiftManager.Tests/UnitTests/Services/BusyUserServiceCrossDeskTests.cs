using FluentAssertions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-13b (O4c, PD-1): the "busy" markers of the assign picker (DISPLAY ONLY - <c>BusyService</c> is the scheduling
/// authority and is untouched). Company mode matched shifts by <c>si.CompanyId == companyId</c> under the tenant filter:
/// a desk member working an instance stamped with another desk showed as free. HOME presence rows were also reported as
/// "shift" (OFFLINE already was not). Real SQLite; tenant/company = the picker's desk.
/// </summary>
public sealed class BusyUserServiceCrossDeskTests : IDisposable
{
    private static readonly TimeOnly From = new(9, 0);
    private static readonly TimeOnly To = new(10, 0);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static BusyUserService Service(AppDbContext db, int companyId)
    {
        var company = new Mock<ICompanyContext>();
        company.Setup(c => c.GetCompanyIdOrThrow()).Returns(companyId);
        return new BusyUserService(db, company.Object);
    }

    [Fact]
    public async Task BusyOnDate_ADeskMemberWorkingAnHqStampedInstance_IsBusy()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersAsync(PersonShiftWorld.Day(2), From, To);

        busy.Should().ContainKey(PersonShiftWorld.Viewer);
        busy[PersonShiftWorld.Viewer].HasShift.Should().BeTrue();
    }

    [Fact]
    public async Task BusyOnDate_AnotherDesksPerson_IsNotListedForThisDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersAsync(PersonShiftWorld.Day(2), From, To);

        busy.Keys.Should().BeEquivalentTo(new[] { PersonShiftWorld.Viewer }, "the company roster is the bound; the other desk's person is not on it");
    }

    [Fact]
    public async Task BusyOnDate_HomeAndOfflineRows_AreNotAShift()
    {
        _world.Add(PersonShiftWorld.HomeType, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.OfflineType, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Colleague, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersAsync(PersonShiftWorld.Day(2), new TimeOnly(0, 0), new TimeOnly(23, 59));

        busy.Should().NotContainKey(PersonShiftWorld.Viewer, "HOME is a presence status");
        busy.Should().NotContainKey(PersonShiftWorld.Colleague, "OFFLINE is a presence status");
    }

    [Fact]
    public async Task BusyOnDate_SingleDeskMember_UnchangedOnTheirOwnDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersAsync(PersonShiftWorld.Day(2), From, To);

        busy.Should().ContainKey(PersonShiftWorld.Viewer);
    }

    [Fact]
    public async Task BusyOnDate_ExcludeShiftType_StillExcludesIt()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersAsync(PersonShiftWorld.Day(2), From, To, excludeShiftTypeId: PersonShiftWorld.Normal);

        busy.Should().NotContainKey(PersonShiftWorld.Viewer);
    }

    [Fact]
    public async Task BusyOverRange_ADeskMemberWorkingAnHqStampedInstance_IsBusyThatDayOnly()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersByDateRangeAsync(PersonShiftWorld.Day(1), PersonShiftWorld.Day(3), From, To);

        busy[PersonShiftWorld.Day(2)].Should().ContainKey(PersonShiftWorld.Viewer);
        busy[PersonShiftWorld.Day(1)].Should().NotContainKey(PersonShiftWorld.Viewer);
        busy[PersonShiftWorld.Day(3)].Should().NotContainKey(PersonShiftWorld.Viewer);
    }

    [Fact]
    public async Task BusyOverRange_AnotherDesksPerson_IsNotListedForThisDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersByDateRangeAsync(PersonShiftWorld.Day(2), PersonShiftWorld.Day(2), From, To);

        busy[PersonShiftWorld.Day(2)].Should().BeEmpty();
    }

    [Fact]
    public async Task BusyOverRange_HomeRows_AreNotAShift()
    {
        _world.Add(PersonShiftWorld.HomeType, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersByDateRangeAsync(PersonShiftWorld.Day(2), PersonShiftWorld.Day(2), new TimeOnly(0, 0), new TimeOnly(23, 59));

        busy[PersonShiftWorld.Day(2)].Should().NotContainKey(PersonShiftWorld.Viewer);
    }

    [Fact]
    public async Task BusyOverRange_MoleculeMode_HomeRows_AreNotAShiftEither()
    {
        // Same display rule in molecule mode (class-wide consistency); the molecule-mode instance scope is left as it was.
        _world.Add(PersonShiftWorld.HomeType, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var busy = await Service(db, PersonShiftWorld.Own).GetBusyUsersByDateRangeForCompaniesAsync(
            PersonShiftWorld.Day(2), PersonShiftWorld.Day(2), new TimeOnly(0, 0), new TimeOnly(23, 59),
            new List<int> { PersonShiftWorld.Own, PersonShiftWorld.Foreign, PersonShiftWorld.Hq });

        busy[PersonShiftWorld.Day(2)].Should().NotContainKey(PersonShiftWorld.Viewer);
    }
}
