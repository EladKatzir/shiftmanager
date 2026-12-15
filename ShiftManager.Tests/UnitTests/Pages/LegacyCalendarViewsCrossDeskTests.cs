using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.ViewModels;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-15 (O4c, PD-1): the legacy Day / Week / Month views select a desk's shifts by <c>ShiftInstance.CompanyId</c>
/// (provenance, not ownership). Talia's desk view therefore missed every shift on an instance stamped with the HQ desk,
/// and on the instances that did show it listed other desks' people. A desk's shifts are the assignment rows stamped with
/// the desk. Real SQLite, tenant = scope = the viewed desk (<c>Own</c>); the viewer is talia.
/// </summary>
public sealed class LegacyCalendarViewsCrossDeskTests : IDisposable
{
    private const string TaliaName = "User 20";
    private const string OtherName = "User 21";
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var l = new Mock<IStringLocalizer<SharedResources>>();
        l.Setup(x => x[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        l.Setup(x => x[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return l;
    }

    private static Mock<IScopeFilterService> Scope(params int[] desks)
    {
        var s = new Mock<IScopeFilterService>();
        s.Setup(x => x.GetCurrentScope(It.IsAny<string>())).Returns(("company", (int?)null));
        s.Setup(x => x.ValidateScopeAccessAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>())).ReturnsAsync(true);
        s.Setup(x => x.ResolveCompanyIdsForScopeAsync(It.IsAny<string>(), It.IsAny<int?>())).ReturnsAsync(desks.ToList());
        s.Setup(x => x.ShouldFilterToCurrentUserOnly(It.IsAny<string>())).Returns(false);
        return s;
    }

    private static Mock<ICompanyLocalizationService> NameResolver()
    {
        var c = new Mock<ICompanyLocalizationService>();
        c.Setup(x => x.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        return c;
    }

    private static Mock<ICompanyContext> CompanyContext()
    {
        var c = new Mock<ICompanyContext>();
        c.Setup(x => x.CompanyId).Returns(PersonShiftWorld.Own);
        c.Setup(x => x.GetCompanyIdOrThrow()).Returns(PersonShiftWorld.Own);
        return c;
    }

    private static T WithUser<T>(T model, int userId) where T : PageModel
    {
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture))
                }, "test"))
            }
        };
        return model;
    }

    private static ILocalizationService Localization()
    {
        var l = new Mock<ILocalizationService>();
        l.Setup(x => x.FormatMediumDate(It.IsAny<DateOnly>())).Returns<DateOnly>(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return l.Object;
    }

    private DayModel Day(AppDbContext db, int[] desks, int userId = PersonShiftWorld.Viewer)
        => WithUser(new DayModel(db, CompanyContext().Object, NullLogger<DayModel>.Instance, Localizer().Object,
            Mock.Of<IUserPreferenceService>(), Mock.Of<IChoreService>(), Scope(desks).Object, Mock.Of<IGrantService>(),
            Localization(), NameResolver().Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own)), userId);

    private WeekModel Week(AppDbContext db, int[] desks, int userId = PersonShiftWorld.Viewer)
        => WithUser(new WeekModel(db, CompanyContext().Object, NullLogger<WeekModel>.Instance, Localizer().Object,
            Mock.Of<IDirectorService>(), Mock.Of<IUserPreferenceService>(), Mock.Of<IChoreService>(), Scope(desks).Object,
            Mock.Of<IGrantService>(), Localization(), NameResolver().Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own)), userId);

    private MonthModel Month(AppDbContext db, int[] desks, int userId = PersonShiftWorld.Viewer)
    {
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetJobTypesForMoleculeAsync(It.IsAny<int>())).ReturnsAsync(new List<JobType>());
        return WithUser(new MonthModel(db, CompanyContext().Object, NullLogger<MonthModel>.Instance, Localizer().Object,
            Mock.Of<IDirectorService>(), Mock.Of<IUserPreferenceService>(), Mock.Of<IChoreService>(), Scope(desks).Object,
            Mock.Of<IGrantService>(), jobTypes.Object, NameResolver().Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own)), userId);
    }

    private static List<CalendarItemViewModel> ShiftItems(IEnumerable<CalendarItemViewModel> items)
        => items.Where(i => i.Type == CalendarItemType.Shift).ToList();

    /// <summary>Tue: an HQ-stamped instance with talia (slot Own) and another desk's person (slot Foreign), requiring 2.
    /// Mon: an Own-stamped instance holding ONLY another desk's person.</summary>
    private void SeedMatrix()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(1), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
    }

    // ---------------------------------------------------------------- Day

    [Fact]
    public async Task Day_ListsTheDesksPersonOnAnHqStampedInstance_AndNotTheOtherDesksPerson()
    {
        SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Day(db, new[] { PersonShiftWorld.Own });

        await page.OnGetAsync(2026, 12, 15);

        var shifts = ShiftItems(page.Items);
        shifts.Select(i => i.AssigneeName).Should().Equal(new[] { TaliaName }, "talia's shift on the HQ-stamped instance is the desk's; the other desk's person is not");
    }

    [Fact]
    public async Task Day_AnInstanceStampedWithThisDesk_ThatHoldsOnlyAnotherDesksPerson_IsNotListed()
    {
        SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Day(db, new[] { PersonShiftWorld.Own });

        await page.OnGetAsync(2026, 12, 14);

        ShiftItems(page.Items).Should().BeEmpty("the instance's stamp is provenance; none of its rows belongs to the desk");
    }

    [Fact]
    public async Task Day_StaffingNumerator_IsTheWholeInstanceFilled_NotTheDesksRows()
    {
        SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Day(db, new[] { PersonShiftWorld.Own });

        await page.OnGetAsync(2026, 12, 15);

        ShiftItems(page.Items).Single().StaffingInfo.Should().Be("2/2", "two of the instance's two slots are filled (one by each desk)");
    }

    [Fact]
    public async Task Day_ANeverStaffedInstanceStampedWithTheDesk_IsStillShownAsUnassigned()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Own);
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Day(db, new[] { PersonShiftWorld.Own });

        await page.OnGetAsync(2026, 12, 16);

        var item = ShiftItems(page.Items).Should().ContainSingle().Subject;
        item.StaffingInfo.Should().Be("0/1");
    }

    [Fact]
    public async Task Day_SingleDeskInstance_UnchangedForTheOwnDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Day(db, new[] { PersonShiftWorld.Own });

        await page.OnGetAsync(2026, 12, 17);

        var item = ShiftItems(page.Items).Should().ContainSingle().Subject;
        item.AssigneeName.Should().Be(TaliaName);
        item.StaffingInfo.Should().Be("1/1");
    }

    [Fact]
    public async Task Day_MoleculeWideScope_ListsEveryDesksRows()
    {
        SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Day(db, new[] { PersonShiftWorld.Own, PersonShiftWorld.Foreign, PersonShiftWorld.Hq });

        await page.OnGetAsync(2026, 12, 15);

        ShiftItems(page.Items).Select(i => i.AssigneeName).Should().BeEquivalentTo(new[] { TaliaName, OtherName },
            "a wider scope lists the rows of every desk it covers");
    }

    // ---------------------------------------------------------------- Week

    [Fact]
    public async Task Week_ListsTheDesksPersonOnAnHqStampedInstance_AndNotTheOtherDesksPerson()
    {
        SeedMatrix();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Week(db, new[] { PersonShiftWorld.Own });

        await page.OnGetAsync(2026, 12, 15);

        var all = page.Days.SelectMany(d => ShiftItems(d.Items)).ToList();
        all.Select(i => (i.Date, i.AssigneeName)).Should().Equal(new[] { (PersonShiftWorld.Day(2), TaliaName) });
        all.Single().StaffingInfo.Should().Be("2/2");
    }

    // ---------------------------------------------------------------- Month

    [Fact]
    public async Task Month_ListsTheDesksPersonOnAnHqStampedInstance_AndNotTheOtherDesksPerson()
    {
        SeedMatrix();
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(4), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Month(db, new[] { PersonShiftWorld.Own });

        await page.OnGetAsync(2026, 12);

        var all = page.Weeks.SelectMany(w => w).SelectMany(d => ShiftItems(d.Items)).ToList();
        all.Select(i => (i.Date, i.AssigneeName)).Should().BeEquivalentTo(new[]
        {
            (PersonShiftWorld.Day(2), TaliaName), (PersonShiftWorld.Day(3), TaliaName), (PersonShiftWorld.Day(4), TaliaName)
        }, "Dec 15 and 16 sit on HQ-stamped instances, Dec 17 on her own desk's; no other desk's name appears");
    }

    [Fact]
    public async Task Month_JobTypeFilter_StillAppliesToTheDesksInstances()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var page = Month(db, new[] { PersonShiftWorld.Own });

        await page.OnGetAsync(2026, 12, jobTypeId: ShiftAssignScopeWorld.Text);

        page.Weeks.SelectMany(w => w).SelectMany(d => ShiftItems(d.Items)).Should().BeEmpty(
            "the shift type belongs to the Alhut job type; filtering on another one hides it");
    }
}
