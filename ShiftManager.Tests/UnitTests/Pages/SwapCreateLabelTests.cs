using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Moq;
using ShiftManager.Data;
using ShiftManager.Pages.Requests.Swaps;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-12b (O4e): the swap form labelled each of my shifts "{date} {ShiftType.Key}" (a raw English key such as "MORNING"
/// or "P009_M1"). The label now carries the shift type's name in the viewer's language, resolved for the viewer's desk.
/// Real SQLite, the real resolver and resx strings.
/// </summary>
public sealed class SwapCreateLabelTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public SwapCreateLabelTests()
    {
        var type = _world.Db.ShiftTypes.Find(PersonShiftWorld.Normal)!;
        type.NameEn = "manager morning";
        type.NameHe = "אחמש בוקר";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose() => _world.Dispose();

    private CreateModel Model(AppDbContext db, ICompanyLocalizationService names)
    {
        var company = new Mock<ICompanyContext>();
        company.Setup(c => c.GetCompanyIdOrThrow()).Returns(PersonShiftWorld.Own);
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), "RequestSwap")).ReturnsAsync(true);
        var model = new CreateModel(new ResxStringLocalizer(), db, company.Object, grants.Object, Mock.Of<IAuditLogService>(),
            BusyServiceMockFactory.NoOp(), Mock.Of<INotificationService>(), names, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, PersonShiftWorld.Viewer.ToString(CultureInfo.InvariantCulture)),
                new Claim("CompanyId", PersonShiftWorld.Own.ToString(CultureInfo.InvariantCulture))
            }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Label_InHebrew_CarriesTheHebrewTypeName_OnAnInstanceStampedWithAnotherDesk()
    {
        _world.Add(PersonShiftWorld.Normal, Today.AddDays(1), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Model(db, ResxStringLocalizer.RealResolver(db));

        await model.OnGetAsync();

        model.MyAssignments.Should().ContainSingle().Which.Label.Should().Be($"{Iso(Today.AddDays(1))} אחמש בוקר");
    }

    [Fact]
    public async Task Label_InEnglish_CarriesTheEnglishTypeName_NotTheKey()
    {
        _world.Add(PersonShiftWorld.Normal, Today.AddDays(1), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var en = UiCulture.Set("en-US");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Model(db, ResxStringLocalizer.RealResolver(db));

        await model.OnGetAsync();

        var label = model.MyAssignments.Should().ContainSingle().Subject.Label;
        label.Should().Be($"{Iso(Today.AddDays(1))} manager morning");
        label.Should().NotContain("P009_M1");
    }

    [Fact]
    public async Task Label_IsResolvedForTheViewersDesk()
    {
        _world.Add(PersonShiftWorld.Normal, Today.AddDays(1), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var resolver = new ShiftNameResolverDouble();
        var model = Model(db, resolver.Object);

        await model.OnGetAsync();

        resolver.Calls.Should().NotBeEmpty();
        resolver.Calls.Should().OnlyContain(c => c.CompanyId == PersonShiftWorld.Own && c.Culture == "he-IL");
    }

    [Fact]
    public async Task Offers_StayInDateOrder_AndNeverIncludeAnotherPersonsShift()
    {
        _world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        _world.Add(PersonShiftWorld.Normal, Today.AddDays(1), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Model(db, new ShiftNameResolverDouble().Object);

        await model.OnGetAsync();

        model.MyAssignments.Select(a => a.Label[..10]).Should().Equal(Iso(Today.AddDays(1)), Iso(Today.AddDays(3)));
    }
}
