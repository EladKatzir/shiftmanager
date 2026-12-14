using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Pages.Assignments;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using static ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-2 (the sweep): the two assignment pages that change who stands on a shift - <c>/Assignments/Manage</c> (assign a person
/// to a slot, remove a slot) and <c>/Requests</c> (a manager approves a swap) - saved and told no open Shifts calendar. They now
/// announce through the switch-gated <see cref="IShiftBroadcaster"/>, after the commit, and only when something changed.
/// </summary>
public sealed class FxAssignmentPagesBroadcastTests : IDisposable
{
    private static readonly DateOnly Date = ShiftAssignScopeWorld.D;

    // ---------------------------------------------------------------- /Assignments/Manage

    private static ManageModel Manage(ShiftAssignScopeWorld.RequestScope req, IShiftBroadcaster broadcaster, int shiftTypeId)
    {
        var model = ActivatorUtilities.CreateInstance<ManageModel>(req.Services, broadcaster);
        model.PageContext = new PageContext { HttpContext = req.Http };
        model.TempData = new TempDataDictionary(req.Http, Mock.Of<ITempDataProvider>());
        model.ShiftTypeId = shiftTypeId;
        model.Date = Date;
        return model;
    }

    [Fact]
    public async Task Manage_Assign_AnnouncesTheFilledSlot_AfterTheSave()
    {
        using var w = Create();
        var (instance, _) = w.AddInstance(StM2, Date, DeskB1);
        var spy = new Mock<IShiftBroadcaster>();
        using var req = w.As(M2Admin);
        var page = Manage(req, spy.Object, StM2);
        page.SelectedUserId = EmpB1;

        var result = await page.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await w.SlotsOfAsync(instance)).Should().ContainSingle().Which.UserId.Should().Be(EmpB1);
        spy.Verify(b => b.NotifyInstancesAsync(
            It.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { instance })), EmpB1, ShiftChange.Assigned), Times.Once);
        spy.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Manage_Assign_Refused_AnnouncesNothing()
    {
        using var w = Create();
        var spy = new Mock<IShiftBroadcaster>();
        using var req = w.As(M1Admin);
        var page = Manage(req, spy.Object, StM2);   // a foreign molecule's shift type: access denied
        page.SelectedUserId = EmpA1;

        await page.OnPostAsync();

        spy.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Manage_Remove_AnnouncesTheEmptiedSlot()
    {
        using var w = Create();
        var (instance, slots) = w.AddInstance(StM2, Date, DeskB2, Slots((EmpB2, DeskB2)));
        var spy = new Mock<IShiftBroadcaster>();
        using var req = w.As(M2Admin);

        await Manage(req, spy.Object, StM2).OnPostRemoveAsync(slots[0]);

        (await w.SlotAsync(slots[0])).Should().BeNull();
        spy.Verify(b => b.NotifyInstancesAsync(
            It.Is<IReadOnlyCollection<int>>(ids => ids.SequenceEqual(new[] { instance })), EmpB2, ShiftChange.Unassigned), Times.Once);
        spy.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Manage_Remove_Refused_Or_Missing_AnnouncesNothing()
    {
        using var w = Create();
        var (_, slots) = w.AddInstance(StM2, Date, DeskB2, Slots((EmpB2, DeskB2)));
        var spy = new Mock<IShiftBroadcaster>();

        using (var foreign = w.As(M1Admin))
            await Manage(foreign, spy.Object, StM2).OnPostRemoveAsync(slots[0]);
        using (var owner = w.As(M2Admin))
            await Manage(owner, spy.Object, StM2).OnPostRemoveAsync(987654);

        spy.VerifyNoOtherCalls();
        (await w.SlotAsync(slots[0])).Should().NotBeNull();
    }

    // ---------------------------------------------------------------- /Requests (manager approves a swap)

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private ShiftManager.Pages.Requests.IndexModel Requests(int actor)
    {
        var grant = new Mock<IGrantService>();
        grant.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(true);
        var assignment = new Mock<IShiftAssignmentService>();
        assignment.Setup(s => s.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(W.DeskA);
        var directors = new Mock<IDirectorService>();
        directors.Setup(d => d.GetDirectorCompanyIdsAsync(It.IsAny<int>())).ReturnsAsync(new List<int>());

        var model = new ShiftManager.Pages.Requests.IndexModel(
            localizer.Object, _kit.Db, assignment.Object, Mock.Of<INotificationService>(), Mock.Of<ITraineeService>(),
            NullLogger<ShiftManager.Pages.Requests.IndexModel>.Instance, directors.Object, grant.Object,
            FxBroadcastKit.PassThroughConcurrency(), Mock.Of<IVacationApprovalService>(), Mock.Of<IFeatureFlagService>(),
            Mock.Of<ICompanyLocalizationService>(), tenant.Object, _kit.Shifts);
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, actor.ToString(CultureInfo.InvariantCulture)) }, "fx2-test"))
            }
        };
        return model;
    }

    private async Task<(int Request, int Instance)> SeedSwapAsync()
    {
        var type = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instance, slots) = await _kit.AddInstanceAsync(type, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10), W.UserA);
        var swap = new SwapRequest { CompanyId = W.DeskA, FromAssignmentId = slots[0], FromUserId = W.UserA, ToUserId = W.UserB, Status = RequestStatus.Pending };
        _kit.Db.SwapRequests.Add(swap);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return (swap.Id, instance);
    }

    [Fact]
    public async Task Requests_ApproveSwap_AnnouncesTheShift_AfterTheCommit()
    {
        using var _ = _kit;
        var (request, instance) = await SeedSwapAsync();

        var result = await Requests(W.Admin).OnPostApproveSwapAsync(request);

        result.Should().BeOfType<RedirectToPageResult>();
        (await _kit.Db.SwapRequests.AsNoTracking().SingleAsync(s => s.Id == request)).Status.Should().Be(RequestStatus.Approved);
        var sent = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftInstanceId.Should().Be(instance);
        sent.Event.UserId.Should().Be(W.UserB);
        sent.Event.ChangeType.Should().Be("updated");
        sent.InTransaction.Should().BeFalse("announced after the commit");
        _kit.Hub.PrimarySends.Should().Be(1);
    }

    [Fact]
    public async Task Requests_ApproveSwap_Refused_AnnouncesNothing()
    {
        using var _ = _kit;
        var (request, _) = await SeedSwapAsync();

        await Requests(W.Admin).OnPostApproveSwapAsync(9999);      // no such request
        await Requests(W.Admin).OnPostApproveSwapAsync(-1);        // invalid id
        await Requests(W.Admin).OnPostDeclineSwapAsync(request);   // a decline changes no shift

        _kit.Hub.Attempts.Should().Be(0);
    }
}
