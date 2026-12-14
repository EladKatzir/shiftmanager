using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Api;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-2 round 3 (review I-2, M-4): the three APPROVED-LEAVE write paths the first two rounds missed - <c>/Requests</c> approve (which
/// also deletes the person's overlapping shift assignments), <c>/Requests</c> delete of an approved leave, and the REST
/// <c>TimeOffApiService.ApproveTimeOffRequestAsync</c> - tell the open calendars after the commit: the person's row (leave chip) and the
/// instances whose assignment the approval deleted (on a SHARED shift type those are on the other job-type calendars too). Real pages /
/// services over real SQLite and the recording hub.
/// </summary>
public sealed class FxLeaveWritersBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts15Shifts10Chores1Overview1 = { "shifts-1-5", "shifts-1-0", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts10Shifts15Shifts16 = { "shifts-1-0", "shifts-1-5", "shifts-1-6" };

    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return localizer.Object;
    }

    private VacationApprovalService Approvals()
    {
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
        return new VacationApprovalService(_kit.Db, Mock.Of<IGrantService>(), NullLogger<VacationApprovalService>.Instance,
            Mock.Of<INotificationService>(), Mock.Of<ITraineeService>(), Mock.Of<IHomeMaterialiserService>(), Mock.Of<IAuditLogService>(),
            Localizer(), flags.Object, Mock.Of<ICompanyMembershipService>(), _kit.Shifts);
    }

    private ShiftManager.Pages.Requests.IndexModel Requests(int actor)
    {
        var grant = new Mock<IGrantService>();
        grant.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(true);
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(W.DeskA);
        var directors = new Mock<IDirectorService>();
        directors.Setup(d => d.GetDirectorCompanyIdsAsync(It.IsAny<int>())).ReturnsAsync(new List<int>());
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(FeatureFlagSeed.Flags.VacationApprovalEnabled, It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        var model = new ShiftManager.Pages.Requests.IndexModel(
            Localizer(), _kit.Db, Mock.Of<IShiftAssignmentService>(), Mock.Of<INotificationService>(), Mock.Of<ITraineeService>(),
            NullLogger<ShiftManager.Pages.Requests.IndexModel>.Instance, directors.Object, grant.Object,
            FxBroadcastKit.PassThroughConcurrency(), Approvals(), flags.Object,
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

    private async Task<int> LeaveAsync(int userId, RequestStatus status, DateOnly? start = null)
    {
        var leave = new TimeOffRequest
        {
            CompanyId = W.DeskA,
            UserId = userId,
            StartDate = start ?? Day,
            EndDate = start ?? Day,
            Type = TimeOffType.Vacation,
            Status = status,
            CreatedAt = DateTime.UtcNow
        };
        _kit.Db.TimeOffRequests.Add(leave);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return leave.Id;
    }

    private IEnumerable<string> Groups => _kit.Hub.Assignment.Select(a => a.Group);

    // ---- /Requests approve ----------------------------------------------------------------------------------------

    [Fact]
    public async Task RequestsApprove_AnnouncesTheDeletedShift_AndThePersonsRow_AfterTheCommit()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var type = await _kit.AddShiftTypeAsync(W.Molecule1, 5);
        var (instance, _) = await _kit.AddInstanceAsync(type, Day, W.UserA);
        var leave = await LeaveAsync(W.UserA, RequestStatus.Pending);

        var result = await Requests(W.Admin).OnPostApproveTimeOffAsync(leave);

        result.Should().BeOfType<RedirectToPageResult>();
        (await _kit.Db.ShiftAssignments.CountAsync(a => a.UserId == W.UserA)).Should().Be(0, "the approval freed the person's shift");
        _kit.Hub.Assignment.Should().Contain(a => a.Group == "shifts-1-5" && a.Event.ShiftInstanceId == instance && a.Event.ChangeType == "unassigned",
            "the calendar the vacated slot was on must drop the person");
        Groups.Distinct().Should().BeEquivalentTo(GroupsShifts15Shifts10Chores1Overview1);
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction, "announced after the commit");
    }

    [Fact]
    public async Task RequestsApprove_OfAPersonWithASharedTypeShift_AlsoTellsTheOtherJobTypeCalendars()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 6);
        var shared = await _kit.AddShiftTypeAsync(W.Molecule1, null, "MORNING");
        var (instance, _) = await _kit.AddInstanceAsync(shared, Day, W.UserA);
        var leave = await LeaveAsync(W.UserA, RequestStatus.Pending);

        await Requests(W.Admin).OnPostApproveTimeOffAsync(leave);

        _kit.Hub.Assignment.Where(a => a.Event.ShiftInstanceId == instance && a.Event.ChangeType == "unassigned")
            .Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts10Shifts15Shifts16,
                "a shared type renders on every job-type calendar of the molecule (review M-4)");
    }

    [Fact]
    public async Task RequestsApprove_Refused_AnnouncesNothing()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var already = await LeaveAsync(W.UserA, RequestStatus.Approved);

        await Requests(W.Admin).OnPostApproveTimeOffAsync(already);   // not pending
        await Requests(W.Admin).OnPostApproveTimeOffAsync(98765);     // unknown
        await Requests(W.Admin).OnPostApproveTimeOffAsync(-1);        // invalid

        _kit.Hub.Attempts.Should().Be(0);
    }

    // ---- /Requests delete of an approved leave ----------------------------------------------------------------------

    [Fact]
    public async Task RequestsDelete_OfAnApprovedLeave_AnnouncesThePersonsRow_AfterTheCommit()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var leave = await LeaveAsync(W.UserA, RequestStatus.Approved);

        var result = await Requests(W.Admin).OnPostDeleteTimeOffAsync(leave);

        result.Should().BeOfType<RedirectToPageResult>();
        (await _kit.Db.TimeOffRequests.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        Groups.Should().BeEquivalentTo(GroupsShifts15Shifts10Chores1Overview1, "the leave chip left the person's row");
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction && a.Event.UserId == W.UserA);
    }

    [Fact]
    public async Task RequestsDelete_OfAPendingLeave_OrAStartedOne_AnnouncesNothing()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var pending = await LeaveAsync(W.UserA, RequestStatus.Pending);
        var started = await LeaveAsync(W.UserA, RequestStatus.Approved, start: DateOnly.FromDateTime(DateTime.Today));

        await Requests(W.Admin).OnPostDeleteTimeOffAsync(pending);
        await Requests(W.Admin).OnPostDeleteTimeOffAsync(started);

        _kit.Hub.Attempts.Should().Be(0);
    }

    // ---- REST approve -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ApiApprove_AnnouncesTheDeletedShift_AndThePersonsRow_AfterTheCommit()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var type = await _kit.AddShiftTypeAsync(W.Molecule1, 5);
        var (instance, _) = await _kit.AddInstanceAsync(type, Day, W.UserA);
        var leave = await LeaveAsync(W.UserA, RequestStatus.Pending);
        var api = new TimeOffApiService(_kit.Db, NullLogger<TimeOffApiService>.Instance, Approvals(), _kit.Shifts);

        var (request, error) = await api.ApproveTimeOffRequestAsync(W.DeskA, leave);

        error.Should().BeNull();
        request.Should().NotBeNull();
        _kit.Hub.Assignment.Should().Contain(a => a.Group == "shifts-1-5" && a.Event.ShiftInstanceId == instance && a.Event.ChangeType == "unassigned");
        Groups.Distinct().Should().BeEquivalentTo(GroupsShifts15Shifts10Chores1Overview1);
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task ApiApprove_Refused_AnnouncesNothing()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var already = await LeaveAsync(W.UserA, RequestStatus.Approved);
        var api = new TimeOffApiService(_kit.Db, NullLogger<TimeOffApiService>.Instance, Approvals(), _kit.Shifts);

        (await api.ApproveTimeOffRequestAsync(W.DeskA, already)).Error.Should().NotBeNull();
        (await api.ApproveTimeOffRequestAsync(W.DeskA, 98765)).Error.Should().NotBeNull();

        _kit.Hub.Attempts.Should().Be(0);
    }
}
