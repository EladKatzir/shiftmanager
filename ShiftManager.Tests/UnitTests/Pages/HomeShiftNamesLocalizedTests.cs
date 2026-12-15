using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Home;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-12b (O4e): the Home "next shift" badge printed <c>ShiftType.Name</c>, the English computed property, whatever the
/// viewer's language. The page now resolves the name through the company-localization chain in the viewer's language and
/// for the VIEWER's desk (a desk override is read under the viewer's tenant, so asking for the instance's desk finds nothing).
/// Real SQLite (tenant filters on), the real resolver and the real resx strings.
/// </summary>
public sealed class HomeShiftNamesLocalizedTests : IDisposable
{
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public HomeShiftNamesLocalizedTests()
    {
        var type = _world.Db.ShiftTypes.Find(PersonShiftWorld.Normal)!;
        type.NameEn = "manager morning";
        type.NameHe = "אחמש בוקר";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose() => _world.Dispose();

    private IndexModel BuildModel(AppDbContext db, ICompanyLocalizationService names)
    {
        var model = new IndexModel(
            context: db,
            companyContext: Mock.Of<ICompanyContext>(),
            grantService: Mock.Of<IGrantService>(),
            logger: NullLogger<IndexModel>.Instance,
            whoIsOnShiftService: Mock.Of<IWhoIsOnShiftService>(),
            announcementService: Mock.Of<IAnnouncementService>(),
            names: names,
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

    private static Task Load(IndexModel model) => model.LoadCommonDataAsync(PersonShiftWorld.Viewer, PersonShiftWorld.Own,
        today: PersonShiftWorld.Day(1), startOfWeek: PersonShiftWorld.Sunday, endOfWeek: PersonShiftWorld.Sunday.AddDays(7));

    [Fact]
    public async Task NextShiftName_InHebrew_IsTheHebrewName()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, ResxStringLocalizer.RealResolver(db));

        await Load(model);

        model.NextShiftName.Should().Be("אחמש בוקר");
    }

    [Fact]
    public async Task NextShiftName_InEnglish_IsTheEnglishName()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var en = UiCulture.Set("en-US");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, ResxStringLocalizer.RealResolver(db));

        await Load(model);

        model.NextShiftName.Should().Be("manager morning");
    }

    [Fact]
    public async Task NextShiftName_AStandardShiftType_ComesFromTheResx_NotTheEnglishKey()
    {
        var morning = _world.Db.ShiftTypes.Find(PersonShiftWorld.Normal)!;
        morning.Key = ShiftType.KEY_MORNING;
        morning.NameEn = null;
        morning.NameHe = null;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, ResxStringLocalizer.RealResolver(db));

        await Load(model);

        model.NextShiftName.Should().Be(ResxStringLocalizer.Raw("ShiftType_MORNING", "he-IL"));
        model.NextShiftName.Should().MatchRegex("[֐-׿]", "a Hebrew viewer reads Hebrew");
    }

    [Fact]
    public async Task NextShiftName_IsResolvedForTheViewersDesk_NotTheInstancesDesk()
    {
        // The shift is on an instance stamped HQ; each desk has its own override of the type's name.
        _world.Db.CompanyLocalizationOverrides.AddRange(
            new CompanyLocalizationOverride { CompanyId = PersonShiftWorld.Own, Culture = "he-IL", ResourceKey = "P009_M1", OverrideValue = "בוקר של הדסק שלי" },
            new CompanyLocalizationOverride { CompanyId = PersonShiftWorld.Hq, Culture = "he-IL", ResourceKey = "P009_M1", OverrideValue = "בוקר של המטה" });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, ResxStringLocalizer.RealResolver(db));

        await Load(model);

        model.NextShiftName.Should().Be("בוקר של הדסק שלי", "the viewer's own desk's wording wins; the instance's stamp is provenance");
    }

    [Fact]
    public async Task NextShiftName_AskedForTheViewersDesk_NeverTheInstancesDesk()
    {
        _world.Add(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var resolver = new ShiftNameResolverDouble();
        var model = BuildModel(db, resolver.Object);

        await Load(model);

        resolver.Calls.Should().NotBeEmpty();
        resolver.Calls.Should().OnlyContain(c => c.CompanyId == PersonShiftWorld.Own && c.Culture == "he-IL");
    }

    [Fact]
    public async Task NextShiftName_WithNoUpcomingShift_IsNull()
    {
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = BuildModel(db, new ShiftNameResolverDouble().Object);

        await Load(model);

        model.NextShift.Should().BeNull();
        model.NextShiftName.Should().BeNull();
    }
}
