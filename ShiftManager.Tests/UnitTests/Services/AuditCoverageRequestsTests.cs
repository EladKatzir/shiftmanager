using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-25a (O9, R168 "the hand-written entries stay and cover the important actions"): every decision on a time-off or swap request,
/// and the filing and cancelling of one, leaves exactly ONE readable audit row - who acted, on whose request, which dates - with the
/// person the request is about as the structured subject. Refused attempts (no permission, already processed, not found) leave none.
/// The service methods and the /Requests and /My/Requests handlers are run for real over SQLite; the audit service is the recording double.
/// </summary>
public sealed class AuditCoverageRequestsTests : IDisposable
{
    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private readonly FxBroadcastKit _kit = new();
    private readonly AuditRecorder _audit = new();

    public void Dispose() => _kit.Dispose();

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        localizer.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        return localizer.Object;
    }

    private static string Dates(DateOnly start, DateOnly end) => start == end ? $"{start:yyyy-MM-dd}" : $"{start:yyyy-MM-dd}..{end:yyyy-MM-dd}";

    private async Task<int> LeaveAsync(int userId, RequestStatus status, DateOnly? start = null, DateOnly? end = null, TimeOffType type = TimeOffType.Vacation)
    {
        var leave = new TimeOffRequest
        {
            CompanyId = W.DeskA, UserId = userId, StartDate = start ?? Day, EndDate = end ?? start ?? Day,
            Type = type, Status = status, CreatedAt = DateTime.UtcNow
        };
        _kit.Db.TimeOffRequests.Add(leave);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return leave.Id;
    }

    // ---- the service: ApproveAsync / DeclineAsync / CancelRequestAsync -------------------------------------------------

    private VacationApprovalService Service(bool approverMayApprove = true)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(),
            It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(approverMayApprove);
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
        var memberships = new Mock<ICompanyMembershipService>();
        memberships.Setup(m => m.GetMembershipsAsync(It.IsAny<int>())).ReturnsAsync(new List<CompanyMembership>());
        return new VacationApprovalService(_kit.Db, grants.Object, NullLogger<VacationApprovalService>.Instance,
            Mock.Of<INotificationService>(), Mock.Of<ITraineeService>(), Mock.Of<IHomeMaterialiserService>(), _audit.Object,
            Localizer(), flags.Object, memberships.Object, _kit.Shifts);
    }

    [Fact]
    public async Task Service_Approve_WritesOneRow_NamingTheActorTheOwnerAndTheDates()
    {
        var id = await LeaveAsync(W.UserA, RequestStatus.Pending, Day, Day.AddDays(2));

        var (ok, message) = await Service().ApproveAsync(id, W.Admin);

        ok.Should().BeTrue(message);
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestApproved");
        row.EntityType.Should().Be("TimeOffRequest");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Approved Vacation {Dates(Day, Day.AddDays(2))} of user-a ({W.UserA})");
    }

    [Fact]
    public async Task Service_ApproveWithDualApproval_FirstStep_WritesOneRowThatSaysItWasOnlyTheFirstStep()
    {
        _kit.Db.MoleculeApprovalSettings.Add(new MoleculeApprovalSettings { MoleculeId = W.Molecule1, DualApprovalDayThreshold = 1, UpdatedByUserId = W.Admin });
        _kit.Db.RoleTemplates.Add(new RoleTemplate { Id = 900, Key = "BRDirector", NameKey = "x", DescriptionKey = "x" });
        await _kit.Db.SaveChangesAsync();
        await _kit.Db.Users.Where(u => u.Id == W.Admin).ExecuteUpdateAsync(s => s.SetProperty(u => u.RoleTemplateId, 900));
        _kit.Db.ChangeTracker.Clear();
        var id = await LeaveAsync(W.UserA, RequestStatus.Pending, Day, Day.AddDays(4));

        var (ok, message) = await Service().ApproveAsync(id, W.Admin);

        ok.Should().BeTrue(message);
        (await _kit.Db.TimeOffRequests.AsNoTracking().SingleAsync(r => r.Id == id)).Status.Should().Be(RequestStatus.PendingSecondApproval);
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestFirstApproval");
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Contain($"user-a ({W.UserA})").And.Contain("second approval");
    }

    [Fact]
    public async Task Service_Decline_WritesOneRow()
    {
        var id = await LeaveAsync(W.UserA, RequestStatus.Pending);

        var (ok, message) = await Service().DeclineAsync(id, W.Admin, "no cover");

        ok.Should().BeTrue(message);
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestDeclined");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Declined Vacation {Dates(Day, Day)} of user-a ({W.UserA})");
        (row.Details ?? string.Empty).Should().NotContain("no cover", "free text typed by a person is not copied into the audit trail");
    }

    [Fact]
    public async Task Service_Cancel_WritesOneRow_ByTheRequester()
    {
        var id = await LeaveAsync(W.UserA, RequestStatus.Pending);

        var (ok, message) = await Service().CancelRequestAsync(id, W.UserA);

        ok.Should().BeTrue(message);
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestCanceled");
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.UserA);
        row.Description.Should().Be($"Canceled Vacation {Dates(Day, Day)} of user-a ({W.UserA})");
    }

    [Fact]
    public async Task Service_RefusedDecisions_WriteNoRow()
    {
        var own = await LeaveAsync(W.UserA, RequestStatus.Pending);
        var done = await LeaveAsync(W.UserA, RequestStatus.Approved, Day.AddDays(20));
        var other = await LeaveAsync(W.UserB, RequestStatus.Pending, Day.AddDays(30));

        (await Service().ApproveAsync(own, W.UserA)).Success.Should().BeFalse("nobody approves their own leave");
        (await Service().ApproveAsync(done, W.Admin)).Success.Should().BeFalse("already processed");
        (await Service().ApproveAsync(98765, W.Admin)).Success.Should().BeFalse("unknown request");
        (await Service(approverMayApprove: false).ApproveAsync(other, W.Assigner)).Success.Should().BeFalse("no approval grant");
        (await Service(approverMayApprove: false).DeclineAsync(other, W.Assigner)).Success.Should().BeFalse("no approval grant");
        (await Service().DeclineAsync(done, W.Admin)).Success.Should().BeFalse("already processed");
        (await Service().CancelRequestAsync(other, W.UserA)).Success.Should().BeFalse("not the requester's own request");
        (await Service().CancelRequestAsync(done, W.UserA)).Success.Should().BeFalse("only a pending request can be canceled");

        _audit.Entries.Should().BeEmpty();
    }

    // ---- the /Requests page: five decision handlers ---------------------------------------------------------------------

    private ShiftManager.Pages.Requests.IndexModel RequestsPage(int actor, bool mayManage = true)
    {
        var grant = new Mock<IGrantService>();
        grant.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(mayManage);
        var assignment = new Mock<IShiftAssignmentService>();
        assignment.Setup(s => s.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(W.DeskA);
        var directors = new Mock<IDirectorService>();
        directors.Setup(d => d.GetDirectorCompanyIdsAsync(It.IsAny<int>())).ReturnsAsync(new List<int>());
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        // these tests pin the swap handlers' audit rows, so the feature is switched ON here (the global hide flag is seeded ON).
        flags.Setup(f => f.IsEnabledAsync(ShiftManager.Data.SeedData.FeatureFlagSeed.Flags.HideShiftSwapRequests, It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
        var model = new ShiftManager.Pages.Requests.IndexModel(
            Localizer(), _kit.Db, assignment.Object, Mock.Of<INotificationService>(), Mock.Of<ITraineeService>(),
            NullLogger<ShiftManager.Pages.Requests.IndexModel>.Instance, directors.Object, grant.Object,
            FxBroadcastKit.PassThroughConcurrency(), Mock.Of<IVacationApprovalService>(), flags.Object,
            Mock.Of<ICompanyLocalizationService>(), tenant.Object, _kit.Shifts, _audit.Object);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, actor.ToString(CultureInfo.InvariantCulture)) }, "pt25a"))
        };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task<(int SwapId, int AssignmentId)> SwapAsync(RequestStatus status = RequestStatus.Pending, bool oneSided = false)
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 5);
        var type = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (_, slots) = await _kit.AddInstanceAsync(type, Day, W.UserA);
        var swap = new SwapRequest
        {
            CompanyId = W.DeskA, FromAssignmentId = slots[0], FromUserId = W.UserA, ToUserId = oneSided ? null : W.UserB, Status = status
        };
        _kit.Db.SwapRequests.Add(swap);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return (swap.Id, slots[0]);
    }

    [Fact]
    public async Task RequestsPage_ApproveTimeOff_WritesOneRow()
    {
        var id = await LeaveAsync(W.UserA, RequestStatus.Pending, Day, Day.AddDays(1));

        await RequestsPage(W.Admin).OnPostApproveTimeOffAsync(id);

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestApproved");
        row.EntityType.Should().Be("TimeOffRequest");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Approved Vacation {Dates(Day, Day.AddDays(1))} of user-a ({W.UserA})");
    }

    [Fact]
    public async Task RequestsPage_DeclineTimeOff_WritesOneRow()
    {
        var id = await LeaveAsync(W.UserA, RequestStatus.Pending);

        await RequestsPage(W.Admin).OnPostDeclineTimeOffAsync(id);

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestDeclined");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Declined Vacation {Dates(Day, Day)} of user-a ({W.UserA})");
    }

    [Fact]
    public async Task RequestsPage_DeleteApprovedTimeOff_WritesOneRow_ThatSurvivesTheDeletedRequest()
    {
        var id = await LeaveAsync(W.UserA, RequestStatus.Approved, Day, Day.AddDays(3));

        await RequestsPage(W.Admin).OnPostDeleteTimeOffAsync(id);

        (await _kit.Db.TimeOffRequests.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestDeleted");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Be($"Deleted approved Vacation {Dates(Day, Day.AddDays(3))} of user-a ({W.UserA})");
    }

    [Fact]
    public async Task RequestsPage_ApproveSwap_WritesOneRow_NamingBothPeople()
    {
        var (id, _) = await SwapAsync();

        await RequestsPage(W.Admin).OnPostApproveSwapAsync(id);

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SwapRequestApproved");
        row.EntityType.Should().Be("SwapRequest");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Contain($"user-a ({W.UserA})").And.Contain($"user-b ({W.UserB})").And.StartWith("Approved swap");
    }

    [Fact]
    public async Task RequestsPage_DeclineSwap_WritesOneRow()
    {
        var (id, _) = await SwapAsync();

        await RequestsPage(W.Admin).OnPostDeclineSwapAsync(id);

        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SwapRequestDeclined");
        row.EntityId.Should().Be(id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.Admin);
        row.Description.Should().Contain($"user-a ({W.UserA})").And.StartWith("Declined swap");
    }

    [Fact]
    public async Task RequestsPage_RefusedDecisions_WriteNoRow()
    {
        var done = await LeaveAsync(W.UserA, RequestStatus.Approved, Day.AddDays(20));
        var pending = await LeaveAsync(W.UserA, RequestStatus.Pending, Day.AddDays(30));
        var (swapDone, _) = await SwapAsync(RequestStatus.Approved);

        await RequestsPage(W.Admin).OnPostApproveTimeOffAsync(done);            // already processed
        await RequestsPage(W.Admin).OnPostDeclineTimeOffAsync(done);            // already processed
        await RequestsPage(W.Admin).OnPostApproveTimeOffAsync(98765);           // unknown
        await RequestsPage(W.Admin).OnPostApproveTimeOffAsync(-1);              // invalid
        await RequestsPage(W.Admin).OnPostDeleteTimeOffAsync(pending);          // only an approved leave can be deleted
        await RequestsPage(W.Admin).OnPostApproveSwapAsync(swapDone);           // already processed
        await RequestsPage(W.Admin).OnPostDeclineSwapAsync(swapDone);           // already processed
        await RequestsPage(W.Assigner, mayManage: false).OnPostApproveTimeOffAsync(pending);   // no manager access
        await RequestsPage(W.Assigner, mayManage: false).OnPostDeclineSwapAsync(swapDone);

        _audit.Entries.Should().BeEmpty();
    }

    // ---- the /My/Requests page: file a time-off request, file a swap request, cancel ---------------------------------------

    private ShiftManager.Pages.My.RequestsModel MyPage(int userId)
    {
        var approvals = new Mock<IVacationApprovalService>();
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
        var fanout = new Mock<ILeaveFanoutService>();
        fanout.Setup(l => l.FanOutAsync(It.IsAny<TimeOffRequest>(), It.IsAny<int>()))
            .ReturnsAsync(((Guid?)null, (IReadOnlyList<TimeOffRequest>)new List<TimeOffRequest>()));
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(W.DeskA);
        var model = new ShiftManager.Pages.My.RequestsModel(
            Localizer(), _kit.Db, NullLogger<ShiftManager.Pages.My.RequestsModel>.Instance, approvals.Object, flags.Object,
            Mock.Of<ICompanyLocalizationService>(), tenant.Object, fanout.Object, _audit.Object);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)) }, "pt25a"))
        };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    [Fact]
    public async Task MyRequests_FilingATimeOffRequest_WritesOneRow()
    {
        await _kit.Db.Users.Where(u => u.Id == W.UserA).ExecuteUpdateAsync(s => s.SetProperty(u => u.AccountType, AccountType.Standard));
        _kit.Db.ChangeTracker.Clear();
        var model = MyPage(W.UserA);
        model.TimeOffRequest = new ShiftManager.Pages.My.RequestsModel.TimeOffRequestForm
        {
            StartDate = Day, EndDate = Day.AddDays(1), Type = TimeOffType.Vacation, Reason = "a private reason"
        };

        await model.OnPostTimeOffAsync();

        var created = await _kit.Db.TimeOffRequests.IgnoreQueryFilters().SingleAsync();
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestCreated");
        row.EntityType.Should().Be("TimeOffRequest");
        row.EntityId.Should().Be(created.Id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.UserA);
        row.Description.Should().Be($"Requested Vacation {Dates(Day, Day.AddDays(1))} for user-a ({W.UserA})");
        $"{row.Description}{row.Details}".Should().NotContain("a private reason", "the reason a person types is not copied into the audit trail");
    }

    [Fact]
    public async Task MyRequests_FilingAPrivateTimeOffRequest_WritesNoDatesAndNoType()
    {
        await _kit.Db.Users.Where(u => u.Id == W.UserA).ExecuteUpdateAsync(s => s.SetProperty(u => u.AccountType, AccountType.Standard));
        _kit.Db.ChangeTracker.Clear();
        var model = MyPage(W.UserA);
        model.TimeOffRequest = new ShiftManager.Pages.My.RequestsModel.TimeOffRequestForm
        {
            StartDate = Day, EndDate = Day.AddDays(1), Type = TimeOffType.Vacation, Private = true, Reason = "a private reason"
        };

        await model.OnPostTimeOffAsync();

        var created = await _kit.Db.TimeOffRequests.IgnoreQueryFilters().SingleAsync();
        created.Private.Should().BeTrue("the request was filed as private");
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("TimeOffRequestCreated");
        row.EntityId.Should().Be(created.Id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.Description.Should().Be($"Requested private time off for user-a ({W.UserA})",
            "L10: a private request is logged as an operation only, with no dates and no type");
        var text = $"{row.Description}{row.Details}";
        text.Should().NotContain("Vacation").And.NotContain("a private reason");
        text.Should().NotContain(Dates(Day, Day.AddDays(1)));
    }

    [Fact]
    public async Task MyRequests_FilingASwapRequest_WritesOneRow()
    {
        await _kit.Db.Users.Where(u => u.Id == W.UserA).ExecuteUpdateAsync(s => s.SetProperty(u => u.AccountType, AccountType.Standard));
        var type = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (_, slots) = await _kit.AddInstanceAsync(type, Day, W.UserA);
        _kit.Db.ChangeTracker.Clear();
        var model = MyPage(W.UserA);
        model.SwapRequest = new ShiftManager.Pages.My.RequestsModel.SwapRequestForm { ShiftId = slots[0], ToUserId = W.UserB };

        await model.OnPostSwapAsync();

        var created = await _kit.Db.SwapRequests.IgnoreQueryFilters().SingleAsync();
        var row = _audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SwapRequestCreated");
        row.EntityType.Should().Be("SwapRequest");
        row.EntityId.Should().Be(created.Id);
        row.SubjectUserId.Should().Be(W.UserA);
        row.ActorId.Should().Be(W.UserA);
        row.Description.Should().Contain($"user-a ({W.UserA})").And.Contain($"user-b ({W.UserB})");
    }

    [Fact]
    public async Task MyRequests_Cancel_WritesNothingItself_TheServiceWritesTheOneRow()
    {
        // The page delegates to CancelRequestAsync, which audits; the page must not add a second row for the same cancel.
        var id = await LeaveAsync(W.UserA, RequestStatus.Pending);
        var approvals = new Mock<IVacationApprovalService>();
        approvals.Setup(a => a.CancelRequestAsync(id, W.UserA)).ReturnsAsync((true, "VacationApproval_Canceled"));
        var model = new ShiftManager.Pages.My.RequestsModel(
            Localizer(), _kit.Db, NullLogger<ShiftManager.Pages.My.RequestsModel>.Instance, approvals.Object, Mock.Of<IFeatureFlagService>(),
            Mock.Of<ICompanyLocalizationService>(), Mock.Of<ITenantResolver>(), Mock.Of<ILeaveFanoutService>(), _audit.Object);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, W.UserA.ToString(CultureInfo.InvariantCulture)) }, "pt25a"))
        };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());

        await model.OnPostCancelRequestAsync(id);

        approvals.Verify(a => a.CancelRequestAsync(id, W.UserA), Times.Once);
        _audit.Entries.Should().BeEmpty();
    }
}
