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
/// Plan 11 (A2, A.3.4): the legacy Day / Week / Month views build their shift items as <see cref="CalendarItemViewModel"/>. An item of a CUSTOM shift type that
/// carries a colour gets <see cref="CalendarItemViewModel.TypeColor"/> / <see cref="CalendarItemViewModel.TypeText"/> and the class <c>shift-type-colored</c> after its
/// <c>shift-{key}</c> class (the page then writes the two variables into the item's style: the source check in <c>ShiftTypeColorRazorSinkTests</c>); a built-in type, or a custom
/// type whose stored colour is not a strict <c>#RRGGBB</c>, gets none of it and keeps exactly the class it had. Real SQLite (the PT-15 stamped-desk world), tenant = the viewed desk.
/// </summary>
public sealed class MonthWeekDayTypeColorTests : IDisposable
{
    private const string Viewer = "User 20";
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    // ---- the pages, as LegacyCalendarViewsCrossDeskTests builds them ----------------------------------------------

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

    private static DayModel Day(AppDbContext db)
        => WithUser(new DayModel(db, CompanyContext().Object, NullLogger<DayModel>.Instance, Localizer().Object,
            Mock.Of<IUserPreferenceService>(), Mock.Of<IChoreService>(), Scope(PersonShiftWorld.Own).Object, Mock.Of<IGrantService>(),
            Localization(), NameResolver().Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own)), PersonShiftWorld.Viewer);

    private static WeekModel Week(AppDbContext db)
        => WithUser(new WeekModel(db, CompanyContext().Object, NullLogger<WeekModel>.Instance, Localizer().Object,
            Mock.Of<IDirectorService>(), Mock.Of<IUserPreferenceService>(), Mock.Of<IChoreService>(), Scope(PersonShiftWorld.Own).Object,
            Mock.Of<IGrantService>(), Localization(), NameResolver().Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own)), PersonShiftWorld.Viewer);

    private static MonthModel Month(AppDbContext db)
    {
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetJobTypesForMoleculeAsync(It.IsAny<int>())).ReturnsAsync(new List<JobType>());
        return WithUser(new MonthModel(db, CompanyContext().Object, NullLogger<MonthModel>.Instance, Localizer().Object,
            Mock.Of<IDirectorService>(), Mock.Of<IUserPreferenceService>(), Mock.Of<IChoreService>(), Scope(PersonShiftWorld.Own).Object,
            Mock.Of<IGrantService>(), jobTypes.Object, NameResolver().Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own)), PersonShiftWorld.Viewer);
    }

    // ---- the cases --------------------------------------------------------------------------------------------------

    /// <summary>The normal shift type of the world with the key and stored colour of a test; talia works it on Tue 15 December.</summary>
    private void Seed(string key, string? rowColor)
    {
        var type = _world.Db.ShiftTypes.Single(st => st.Id == PersonShiftWorld.Normal);
        type.Key = key;
        type.RowColor = rowColor;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
    }

    private async Task<CalendarItemViewModel> ItemAsync(string page)
    {
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        List<CalendarItemViewModel> items;
        switch (page)
        {
            case "Day":
                var day = Day(db);
                await day.OnGetAsync(2026, 12, 15);
                items = day.Items.ToList();
                break;
            case "Week":
                var week = Week(db);
                await week.OnGetAsync(2026, 12, 15);
                items = week.Days.SelectMany(d => d.Items).ToList();
                break;
            default:
                var month = Month(db);
                await month.OnGetAsync(2026, 12);
                items = month.Weeks.SelectMany(w => w).SelectMany(d => d.Items).ToList();
                break;
        }
        return items.Where(i => i.Type == CalendarItemType.Shift).Should().ContainSingle("talia works one shift that day").Subject;
    }

    [Theory]
    [InlineData("Day")]
    [InlineData("Week")]
    [InlineData("Month")]
    public async Task ACustomTypeWithAColour_GivesItsItemTheColourTheTextAndTheClass(string page)
    {
        Seed("CUSTOM_PAINTED", "#3d5a80");

        var item = await ItemAsync(page);

        item.TypeColor.Should().Be("#3D5A80");
        item.TypeText.Should().Be("#FFFFFF");
        item.ColorClass.Should().Be("shift-custom_painted shift-type-colored", "the class every item has, then the marker the stylesheet keys on");
        item.AssigneeName.Should().Be(Viewer);
    }

    [Theory]
    [InlineData("Day")]
    [InlineData("Week")]
    [InlineData("Month")]
    public async Task ABuiltInType_IsNeverColoured_EvenWithAStoredColour(string page)
    {
        Seed("MORNING", "#3d5a80");

        var item = await ItemAsync(page);

        item.TypeColor.Should().BeNull();
        item.TypeText.Should().BeNull();
        item.ColorClass.Should().Be("shift-morning", "exactly the class it had before");
    }

    [Theory]
    [InlineData("Day")]
    [InlineData("Week")]
    [InlineData("Month")]
    public async Task ACustomTypeWhoseStoredColourIsNotAStrictHex_IsNotColoured(string page)
    {
        Seed("CUSTOM_PAINTED", "red; outline: 4px dashed #ff0000");

        var item = await ItemAsync(page);

        item.TypeColor.Should().BeNull();
        item.TypeText.Should().BeNull();
        item.ColorClass.Should().Be("shift-custom_painted");
    }
}
