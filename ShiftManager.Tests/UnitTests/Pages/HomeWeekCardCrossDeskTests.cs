using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Pages.Home;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-13a (O4c, PD-1): Home's "next shift" and "this week" card read the person's own assignments, not the
/// assignments whose INSTANCE happens to carry the viewer's desk stamp. The playtest: talia (desk 3) has three shifts
/// Tue/Wed/Thu, two on instances stamped with the HQ desk, and Home showed one of three.
/// Real SQLite, tenant filters ON for the viewer's desk (<see cref="PersonShiftWorld"/>).
/// </summary>
public sealed class HomeWeekCardCrossDeskTests : IDisposable
{
    private static readonly DateOnly Monday = PersonShiftWorld.Day(1);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private IndexModel BuildModel(AppDbContext db, int viewerId)
    {
        var model = new IndexModel(
            context: db,
            companyContext: Mock.Of<ICompanyContext>(),
            grantService: Mock.Of<IGrantService>(),
            logger: NullLogger<IndexModel>.Instance,
            whoIsOnShiftService: Mock.Of<IWhoIsOnShiftService>(),
            announcementService: Mock.Of<IAnnouncementService>(),
            names: new ShiftNameResolverDouble().Object,
            tenantResolver: new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, viewerId.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                "test"))
        };
        model.PageContext = new PageContext { HttpContext = http };
        return model;
    }

    [Fact]
    public async Task WeekCard_CountsAllThreeShifts_TwoOnInstancesStampedWithTheHqDesk()
    {
        _world.SeedTaliaWeek();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, PersonShiftWorld.Viewer);

        await model.LoadCommonDataAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own,
            today: Monday, startOfWeek: PersonShiftWorld.Sunday, endOfWeek: PersonShiftWorld.Sunday.AddDays(7));

        model.ShiftsThisWeek.Should().Be(3, "Tue and Wed sit on HQ-stamped instances, Thu on her own desk's; another person's Mon/Tue rows are not hers");
        model.DaysWithShiftsThisWeek.Should().Be(3);
        model.NextShift.Should().NotBeNull();
        model.NextShift!.ShiftInstance.WorkDate.Should().Be(PersonShiftWorld.Day(2), "the earliest upcoming shift is Tuesday's");
        model.NextShift.ShiftInstance.ShiftType.Should().NotBeNull("the card renders the shift type, so the navigation must be loaded");
        model.NextShift.UserId.Should().Be(PersonShiftWorld.Viewer);
    }

    [Fact]
    public async Task WeekCard_HomeAndOfflinePresence_StillNotCountedAsShifts()
    {
        _world.SeedTaliaWeek(); // Fri 18 = a HOME instance stamped HQ carrying talia
        _world.Add(PersonShiftWorld.OfflineType, PersonShiftWorld.Day(6), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, PersonShiftWorld.Viewer);

        await model.LoadCommonDataAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own,
            Monday, PersonShiftWorld.Sunday, PersonShiftWorld.Sunday.AddDays(7));

        model.ShiftsThisWeek.Should().Be(3, "HOME/OFFLINE are presence statuses, not shifts (the rule is unchanged)");
        model.DaysWithShiftsThisWeek.Should().Be(3);
        (model.DaysWithShiftsThisWeek + model.VacationDaysThisWeek + model.OfflineDaysThisWeek).Should().Be(7);
    }

    [Fact]
    public async Task WeekCard_SingleDeskUser_NoCrossDeskStamp_ShowsWhatItAlwaysShowed()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, null));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, null));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, PersonShiftWorld.Viewer);

        await model.LoadCommonDataAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own,
            Monday, PersonShiftWorld.Sunday, PersonShiftWorld.Sunday.AddDays(7));

        model.ShiftsThisWeek.Should().Be(2);
        model.NextShift!.ShiftInstance.WorkDate.Should().Be(PersonShiftWorld.Day(2));
    }

    [Fact]
    public async Task WeekCard_MultiDeskUserViewingTheSecondDesk_StillSeesAllOfTheirOwnShifts_Q5A()
    {
        // Q5 = A: Home shows all of the person's OWN shifts, any desk. A multi-desk user (home Own, member of Foreign)
        // viewing Foreign: the row stamped Own on an Own instance and the row stamped Foreign on an HQ instance both count.
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.MultiDesk, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.MultiDesk, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);
        var model = BuildModel(db, PersonShiftWorld.MultiDesk);

        await model.LoadCommonDataAsync(PersonShiftWorld.MultiDesk, PersonShiftWorld.Own,
            Monday, PersonShiftWorld.Sunday, PersonShiftWorld.Sunday.AddDays(7));

        model.ShiftsThisWeek.Should().Be(2);
        model.NextShift!.ShiftInstance.WorkDate.Should().Be(PersonShiftWorld.Day(2));
    }

    [Fact]
    public async Task WeekCard_CountsASlotFilledRowStampedWithTheInstanceDesk_N4Latent()
    {
        // A slot filled by the Table or a Draft commit keeps the instance's desk (HQ), not the assignee's (N4).
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, null));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, PersonShiftWorld.Viewer);

        await model.LoadCommonDataAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own,
            Monday, PersonShiftWorld.Sunday, PersonShiftWorld.Sunday.AddDays(7));

        model.ShiftsThisWeek.Should().Be(1, "the shift is the person's whatever desk the row is stamped with");
    }

    [Fact]
    public async Task WeekCard_AnotherDesksPerson_NeverLeaksIn()
    {
        _world.SeedTaliaWeek();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, PersonShiftWorld.Other);

        await model.LoadCommonDataAsync(PersonShiftWorld.Other, PersonShiftWorld.Foreign,
            Monday, PersonShiftWorld.Sunday, PersonShiftWorld.Sunday.AddDays(7));

        // Other (desk Foreign) has Mon (instance stamped Own) and Tue (instance stamped HQ): exactly their two, none of talia's.
        model.ShiftsThisWeek.Should().Be(2);
        model.NextShift!.UserId.Should().Be(PersonShiftWorld.Other);
    }
}
