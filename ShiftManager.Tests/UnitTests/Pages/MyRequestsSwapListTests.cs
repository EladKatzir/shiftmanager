using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.My;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-12b (O4e): "my swap requests" on /My/Requests listed placeholders ("Swap Request", "Target User", today's date,
/// "will fix with proper join later"). Each row now carries the real shift (its date and its type's name in the viewer's
/// language) and the target person's name, read by the person (PD-1: the shift may sit on an instance stamped with another
/// desk). Real SQLite, tenant filters ON for the viewer's desk, the real resolver and resx strings.
/// </summary>
public sealed class MyRequestsSwapListTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public MyRequestsSwapListTests()
    {
        var type = _world.Db.ShiftTypes.Find(PersonShiftWorld.Normal)!;
        type.NameEn = "manager morning";
        type.NameHe = "אחמש בוקר";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose() => _world.Dispose();

    private int SeedSwap(int slotId, int? toUserId, RequestStatus status = RequestStatus.Pending)
    {
        var swap = new SwapRequest
        {
            CompanyId = PersonShiftWorld.Own, FromAssignmentId = slotId, FromUserId = PersonShiftWorld.Viewer,
            ToUserId = toUserId, Status = status, CreatedAt = DateTime.UtcNow
        };
        _world.Db.SwapRequests.Add(swap);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return swap.Id;
    }

    private RequestsModel Model(AppDbContext db, ICompanyLocalizationService names)
    {
        var vacation = new Mock<IVacationApprovalService>();
        vacation.Setup(v => v.GetGrantBasedApproverOptionsAsync(It.IsAny<int>())).ReturnsAsync(new List<ApproverOption>());
        var model = new RequestsModel(new ResxStringLocalizer(), db, NullLogger<RequestsModel>.Instance, vacation.Object,
            Mock.Of<IFeatureFlagService>(), names, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own), Mock.Of<ILeaveFanoutService>());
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

    [Fact]
    public async Task Row_CarriesTheRealShiftDate_TheTypeNameInHebrew_AndTheTargetPersonsName()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        SeedSwap(hq.SlotIds[0], PersonShiftWorld.Other);
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Model(db, ResxStringLocalizer.RealResolver(db));

        await model.OnGetAsync();

        var row = model.MySwapRequests.Should().ContainSingle().Subject;
        row.ShiftDate.Should().Be(Today.AddDays(3), "the date of the offered shift, not today's");
        row.ShiftTypeName.Should().Be("אחמש בוקר");
        row.ToUserName.Should().Be("User 21");
        row.Status.Should().Be("Pending");
    }

    [Fact]
    public async Task Row_InEnglish_NamesTheTypeInEnglish()
    {
        var own = _world.Add(PersonShiftWorld.Normal, Today.AddDays(4), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        SeedSwap(own.SlotIds[0], PersonShiftWorld.Other, RequestStatus.Approved);
        using var en = UiCulture.Set("en-US");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Model(db, ResxStringLocalizer.RealResolver(db));

        await model.OnGetAsync();

        var row = model.MySwapRequests.Should().ContainSingle().Subject;
        row.ShiftDate.Should().Be(Today.AddDays(4));
        row.ShiftTypeName.Should().Be("manager morning");
        row.Status.Should().Be("Approved");
    }

    [Fact]
    public async Task Row_ATargetOnAnotherDesk_IsNamedToo_AndARequestWithoutATarget_HasNoName()
    {
        var a = _world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var b = _world.Add(PersonShiftWorld.Normal, Today.AddDays(5), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        SeedSwap(a.SlotIds[0], PersonShiftWorld.MultiDesk);
        SeedSwap(b.SlotIds[0], null);
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Model(db, new ShiftNameResolverDouble().Object);

        await model.OnGetAsync();

        model.MySwapRequests.Should().HaveCount(2);
        model.MySwapRequests.Single(r => r.ShiftDate == Today.AddDays(3)).ToUserName.Should().Be("User 11");
        model.MySwapRequests.Single(r => r.ShiftDate == Today.AddDays(5)).ToUserName.Should().BeEmpty();
    }

    [Fact]
    public async Task Row_NoPlaceholderTextSurvives()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        SeedSwap(hq.SlotIds[0], PersonShiftWorld.Other);
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Model(db, new ShiftNameResolverDouble().Object);

        await model.OnGetAsync();

        var row = model.MySwapRequests.Single();
        row.ShiftTypeName.Should().NotBe("Swap Request");
        row.ToUserName.Should().NotBe("Target User");
        row.ShiftDate.Should().NotBe(Today);
    }

    [Fact]
    public async Task OtherPeoplesRequests_NeverAppear()
    {
        var other = _world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Own, (PersonShiftWorld.Other, PersonShiftWorld.Own));
        _world.Db.SwapRequests.Add(new SwapRequest
        {
            CompanyId = PersonShiftWorld.Own, FromAssignmentId = other.SlotIds[0], FromUserId = PersonShiftWorld.Other,
            ToUserId = PersonShiftWorld.Viewer, Status = RequestStatus.Pending
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = Model(db, new ShiftNameResolverDouble().Object);

        await model.OnGetAsync();

        model.MySwapRequests.Should().BeEmpty();
    }
}
