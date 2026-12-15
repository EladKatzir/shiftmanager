using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Pages.My;
using ShiftManager.Pages.Requests.Swaps;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using RequestsIndexModel = ShiftManager.Pages.Requests.IndexModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-13a (O4c, PD-1): the swap surfaces offer "my upcoming shifts". They joined the tenant-filtered instance set, so a
/// shift on an instance stamped with another desk (talia on the HQ-stamped Tue/Wed) was never offered, and the POST
/// handlers (which re-load the assignment through the same filters) would have refused it anyway: offered = accepted.
/// The manager's approve handler already reads across desks; it is pinned here so the offered shift can complete the
/// whole flow. Real SQLite, tenant filters ON for the viewer's desk. Dates are relative to today (the handlers use it).
/// </summary>
public sealed class SwapOffersCrossDeskTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>Upcoming world: tomorrow on an HQ-stamped instance, the day after on one stamped with the viewer's own desk,
    /// plus another desk's person on tomorrow's instance (never the viewer's).</summary>
    private (int HqSlot, int OwnSlot) SeedUpcoming()
    {
        var hq = _world.Add(PersonShiftWorld.Normal, Today.AddDays(1), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, PersonShiftWorld.Own), (PersonShiftWorld.Other, PersonShiftWorld.Foreign));
        var own = _world.Add(PersonShiftWorld.Normal, Today.AddDays(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        return (hq.SlotIds[0], own.SlotIds[0]);
    }

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var l = new Mock<IStringLocalizer<SharedResources>>();
        l.Setup(x => x[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        l.Setup(x => x[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return l;
    }

    private static Mock<IGrantService> Grants(params string[] granted)
    {
        var g = new Mock<IGrantService>();
        g.Setup(x => x.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((int _, string key) => granted.Contains(key));
        return g;
    }

    private static HttpContext Http(int userId)
        => new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)),
                new Claim("CompanyId", PersonShiftWorld.Own.ToString(CultureInfo.InvariantCulture))
            }, "test"))
        };

    private CreateModel SwapCreate(AppDbContext db, int userId)
    {
        var company = new Mock<ICompanyContext>();
        company.Setup(c => c.GetCompanyIdOrThrow()).Returns(PersonShiftWorld.Own);
        var model = new CreateModel(Localizer().Object, db, company.Object, Grants("RequestSwap").Object,
            Mock.Of<IAuditLogService>(), BusyServiceMockFactory.NoOp(), Mock.Of<INotificationService>(),
            new ShiftNameResolverDouble().Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));
        var http = Http(userId);
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private RequestsModel MyRequests(AppDbContext db, int userId)
    {
        var vacation = new Mock<IVacationApprovalService>();
        vacation.Setup(v => v.GetGrantBasedApproverOptionsAsync(It.IsAny<int>())).ReturnsAsync(new List<ApproverOption>());
        var localization = new Mock<ICompanyLocalizationService>();
        localization.Setup(c => c.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        var model = new RequestsModel(Localizer().Object, db, NullLogger<RequestsModel>.Instance, vacation.Object,
            Mock.Of<IFeatureFlagService>(), localization.Object, new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own),
            Mock.Of<ILeaveFanoutService>());
        var http = Http(userId);
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    [Fact]
    public async Task SwapForm_OffersTheUpcomingShiftOnTheHqStampedInstance()
    {
        SeedUpcoming();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = SwapCreate(db, PersonShiftWorld.Viewer);

        await model.OnGetAsync();

        model.MyAssignments.Should().HaveCount(2, "tomorrow's shift sits on an instance stamped with the HQ desk; the day after's on her own desk's");
        model.MyAssignments.Select(a => a.Label).Should().Contain(l => l.StartsWith(Today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public async Task SwapForm_NeverOffersAnotherPersonsShift()
    {
        var (hqSlot, _) = SeedUpcoming();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = SwapCreate(db, PersonShiftWorld.Other);

        await model.OnGetAsync();

        // Other's own row (slot 2 of the HQ instance) is offered to Other; the viewer's slot (hqSlot) is not.
        model.MyAssignments.Should().ContainSingle();
        model.MyAssignments.Select(a => a.AssignmentId).Should().NotContain(hqSlot);
    }

    [Fact]
    public async Task SwapForm_Post_AcceptsTheOfferedShift_AndTheManagerCanApproveIt()
    {
        var (hqSlot, _) = SeedUpcoming();

        // 1. the requester submits the offered (HQ-stamped) shift
        using (var db = _world.ForDesk(PersonShiftWorld.Own))
        {
            var model = SwapCreate(db, PersonShiftWorld.Viewer);
            model.SelectedAssignmentId = hqSlot;
            model.ToUserId = PersonShiftWorld.Colleague;

            var result = await model.OnPostAsync();

            result.Should().BeOfType<RedirectToPageResult>("the swap was created; a refusal would re-render the form");
            model.ModelState.ErrorCount.Should().Be(0);
        }

        var swap = await _world.Db.SwapRequests.IgnoreQueryFilters().SingleAsync();
        swap.FromAssignmentId.Should().Be(hqSlot);
        swap.CompanyId = PersonShiftWorld.Own; // the production CompanyIdInterceptor stamps the viewed desk; the test context has none
        await _world.Db.SaveChangesAsync();

        // 2. a manager of the desk approves it through the existing handler
        using (var db = _world.ForDesk(PersonShiftWorld.Own))
        {
            var assignment = new Mock<IShiftAssignmentService>();
            assignment.Setup(a => a.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
                .ReturnsAsync(new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
            var director = new Mock<IDirectorService>();
            director.Setup(d => d.GetDirectorCompanyIdsAsync(It.IsAny<int>())).ReturnsAsync(new List<int>());
            var localization = new Mock<ICompanyLocalizationService>();
            localization.Setup(c => c.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
                .ReturnsAsync("Shift");
            var index = new RequestsIndexModel(Localizer().Object, db, assignment.Object, Mock.Of<INotificationService>(),
                Mock.Of<ITraineeService>(), NullLogger<RequestsIndexModel>.Instance, director.Object,
                Grants("ManagerHomeAccess").Object, new ConcurrencyService(NullLogger<ConcurrencyService>.Instance),
                Mock.Of<IVacationApprovalService>(), Mock.Of<IFeatureFlagService>(), localization.Object,
                new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));
            var http = Http(ShiftAssignScopeWorld.Admin);
            index.PageContext = new PageContext { HttpContext = http };
            index.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());

            var approved = await index.OnPostApproveSwapAsync(swap.Id);

            index.Error.Should().BeNull("the approve handler reports its refusal reason in Error");
            approved.Should().BeOfType<RedirectToPageResult>();
        }

        (await _world.Db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == hqSlot)).UserId
            .Should().Be(PersonShiftWorld.Colleague, "the shift changed hands: the swap on an HQ-stamped instance is approvable");
        (await _world.Db.SwapRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync()).Status.Should().Be(RequestStatus.Approved);
    }

    [Fact]
    public async Task MyRequests_AvailableShifts_ListsTheShiftOnTheHqStampedInstance()
    {
        SeedUpcoming();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = MyRequests(db, PersonShiftWorld.Viewer);

        await model.OnGetAsync();

        model.AvailableShifts.Should().HaveCount(2);
        model.AvailableShifts.Select(s => s.Date).Should().Equal(Today.AddDays(1), Today.AddDays(2));
    }

    [Fact]
    public async Task MyRequests_PostSwap_AcceptsTheShiftItOffers_EvenWhenTheRowIsStampedWithTheInstanceDesk()
    {
        // offered = accepted: the POST re-loads the assignment; a slot filled by the Table / a Draft commit keeps the
        // instance's desk (HQ), so a tenant-filtered re-load (tenant = the viewer's desk) would answer "not assigned".
        var slot = _world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, null)).SlotIds[0];
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = MyRequests(db, PersonShiftWorld.Viewer);
        model.SwapRequest = new RequestsModel.SwapRequestForm { ShiftId = slot, ToUserId = 0 };

        var result = await model.OnPostSwapAsync();

        result.Should().BeOfType<RedirectToPageResult>("a refusal re-renders the page with the 'not assigned to this shift' error");
        (await _world.Db.SwapRequests.IgnoreQueryFilters().CountAsync(s => s.FromAssignmentId == slot)).Should().Be(1);
    }

    [Fact]
    public async Task MyRequests_MySwapRequestList_FindsTheViewersAssignmentsWhateverDeskTheRowIsStampedWith()
    {
        // A slot filled by the Table / a Draft commit keeps the INSTANCE's desk (N4, latent): the viewer's row is stamped HQ.
        var (slotFillStampedHq, _) = (_world.Add(PersonShiftWorld.Normal, Today.AddDays(3), PersonShiftWorld.Hq,
            (PersonShiftWorld.Viewer, null)).SlotIds[0], 0);
        _world.Db.SwapRequests.Add(new SwapRequest
        {
            CompanyId = PersonShiftWorld.Own,
            FromAssignmentId = slotFillStampedHq,
            FromUserId = PersonShiftWorld.Viewer,
            Status = RequestStatus.Pending
        });
        await _world.Db.SaveChangesAsync();
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var model = MyRequests(db, PersonShiftWorld.Viewer);

        await model.OnGetAsync();

        model.MySwapRequests.Should().ContainSingle("the viewer's own assignment ids are collected by the person, not by the row's desk stamp");
    }
}
