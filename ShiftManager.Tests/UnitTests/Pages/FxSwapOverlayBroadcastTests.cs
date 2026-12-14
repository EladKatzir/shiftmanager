using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Api;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-2 round 3 (review M-2): a swap approval moves a shift from one person to another (or just removes the first), so BOTH people's
/// rows changed on the calendars that overlay them: the person who GAVE the shift away must have their desk's Overview and molecule's
/// Chores calendar refreshed too, not only the person who now holds it. Covers <c>/Requests</c> approve and the REST approve (one-sided
/// removal leaves nobody on the slot to read the removed person off).
/// </summary>
public sealed class FxSwapOverlayBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts15Chores1Overview1 = { "shifts-1-5", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts15Chores1Overview1Overview2 = { "shifts-1-5", "chores-1", "overview-1", "overview-2" };

    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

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

    private async Task<int> SeedSwapAsync(bool oneSided)
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 5);
        var type = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (_, slots) = await _kit.AddInstanceAsync(type, Day, W.UserA);
        var swap = new SwapRequest
        {
            CompanyId = W.DeskA,
            FromAssignmentId = slots[0],
            FromUserId = W.UserA,
            ToUserId = oneSided ? null : W.UserB,
            Status = RequestStatus.Pending
        };
        _kit.Db.SwapRequests.Add(swap);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return swap.Id;
    }

    [Fact]
    public async Task RequestsApproveSwap_RefreshesTheOverlaysOfTheGiver_NotOnlyOfTheNewHolder()
    {
        var request = await SeedSwapAsync(oneSided: false);

        await Requests(W.Admin).OnPostApproveSwapAsync(request);

        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Chores1Overview1Overview2,
            "UserA (DeskA) gave the shift to UserB (DeskB): both desks' Overview, the molecule's Chores, one event each");
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task ApiApproveSwap_OneSidedRemoval_RefreshesTheOverlaysOfTheRemovedPerson()
    {
        var request = await SeedSwapAsync(oneSided: true);
        var api = new SwapRequestApiService(_kit.Db, NullLogger<SwapRequestApiService>.Instance, Mock.Of<ICompanyLocalizationService>(), _kit.Shifts);

        var (_, error) = await api.ApproveSwapRequestAsync(W.DeskA, request, W.Admin);

        error.Should().BeNull();
        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Chores1Overview1,
            "the slot is empty now: the removed person's desk and molecule are told, not read off the slot");
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
    }
}
