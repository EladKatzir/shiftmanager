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
/// PT-15 (O4c, PD-1): the Home manager card ("unassigned shifts / understaffed days", next 30 days) compared the
/// INSTANCE's desk stamp with the ASSIGNMENT's desk stamp. A shared molecule-wide instance stamped with another desk never
/// counted for the viewed desk, and a fully staffed shared instance stamped with the viewed desk counted as unassigned
/// whenever some of its slots belong to other desks. A desk's shifts are the instances of its assignment rows; an instance
/// is staffed when its slots are filled, whichever desks they belong to. Real SQLite, tenant = the viewed desk.
/// </summary>
public sealed class HomeManagerCardCrossDeskTests : IDisposable
{
    private static readonly DateOnly Monday = PersonShiftWorld.Day(1);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private IndexModel BuildModel(AppDbContext db)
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
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.NameIdentifier, PersonShiftWorld.Viewer.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
            }
        };
        return model;
    }

    /// <summary>
    /// Tue (HQ): talia + another desk's person, 2/2 - staffed. Wed (HQ): talia + an empty slot of the desk, 1/2 - understaffed.
    /// Thu (Own-stamped): only another desk's person - not this desk's shift. Fri (Own-stamped, never staffed): 0/1.
    /// Sat (Own-stamped): talia + another desk's person, 2/2 - staffed (the desk's own rows alone are 1/2).
    /// </summary>
    private void Seed()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own), ((int?)null, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(5), PersonShiftWorld.Own);
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(6), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
    }

    [Fact]
    public async Task ManagerCard_CountsTheDesksUnderstaffedShifts_ByAssignmentRows_NotByInstanceStamp()
    {
        Seed();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db);

        await model.LoadManagerDataAsync(PersonShiftWorld.Own, Monday);

        model.UnassignedShiftsCount.Should().Be(2, "Wed (HQ-stamped, 1/2) and Fri (never staffed, 0/1); Tue and Sat are fully staffed, Thu is not the desk's");
        model.UnderstaffedDaysCount.Should().Be(2);
    }

    [Fact]
    public async Task ManagerCard_AnotherDesksOnlyShift_IsNotCountedForThisDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db);

        await model.LoadManagerDataAsync(PersonShiftWorld.Own, Monday);

        model.UnassignedShiftsCount.Should().Be(0);
        model.UnderstaffedDaysCount.Should().Be(0);
    }

    [Fact]
    public async Task ManagerCard_TheOtherDesksView_CountsItsOwnShift()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign), ((int?)null, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);
        var model = BuildModel(db);

        await model.LoadManagerDataAsync(PersonShiftWorld.Foreign, Monday);

        model.UnassignedShiftsCount.Should().Be(1, "the other desk's rows (one filled, one empty) make the Own-stamped instance 1/2 for them");
    }

    [Fact]
    public async Task ManagerCard_OnlyTheNext30Days()
    {
        _world.Add(PersonShiftWorld.Normal, Monday.AddDays(-1), PersonShiftWorld.Own);
        _world.Add(PersonShiftWorld.Normal, Monday.AddDays(30), PersonShiftWorld.Own);
        _world.Add(PersonShiftWorld.Normal, Monday.AddDays(29), PersonShiftWorld.Own);
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db);

        await model.LoadManagerDataAsync(PersonShiftWorld.Own, Monday);

        model.UnassignedShiftsCount.Should().Be(1, "today <= WorkDate < today + 30 days, as before");
    }
}
