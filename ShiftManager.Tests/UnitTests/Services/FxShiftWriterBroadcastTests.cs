using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Api;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-2 (the sweep): the service writers that change what a Shifts calendar renders but are not the calendar's own handlers -
/// trainees, swap approval, approved time off, the HOME rotation generation - now announce an <c>AssignmentChanged</c> to the
/// Shifts calendars concerned, after the commit. Real services over real SQLite, the real <see cref="ShiftBroadcaster"/> over a
/// recording hub (<see cref="FxBroadcastKit"/>).
/// </summary>
public sealed class FxShiftWriterBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts15Shifts16 = { "shifts-1-5", "shifts-1-6" };
    private static readonly string[] GroupsShifts15Shifts10 = { "shifts-1-5", "shifts-1-0" };

    private static readonly DateOnly Future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private void Reset(bool switchOn)
    {
        _kit.Dispose();
        _kit = new FxBroadcastKit(switchOn);
    }

    // ---- trainees ---------------------------------------------------------------------------------------------

    private TraineeService Trainees()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var localization = new Mock<ILocalizationService>();
        localization.Setup(l => l.FormatMediumDate(It.IsAny<DateOnly>())).Returns<DateOnly>(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var companyLocalization = new Mock<ICompanyLocalizationService>();
        companyLocalization.Setup(l => l.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync("Morning");
        return new TraineeService(_kit.Db, NullLogger<TraineeService>.Instance, Mock.Of<INotificationService>(), Mock.Of<ITenantResolver>(),
            companyLocalization.Object, localizer.Object, localization.Object, _kit.Shifts);
    }

    /// <summary>UserA works a job-type-5 shift of Molecule 1 on a future day; UserB (DeskB, same molecule) is a trainee.</summary>
    private async Task<(int Instance, int Assignment)> SeedShiftWithTraineeAvailableAsync()
    {
        await _kit.Db.Users.Where(u => u.Id == W.UserB).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Trainee));
        _kit.Db.ChangeTracker.Clear();
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instance, assignments) = await _kit.AddInstanceAsync(typeId, Future, W.UserA);
        return (instance, assignments[0]);
    }

    private async Task SetTraineeAsync(int assignmentId, int? traineeId)
    {
        await _kit.Db.ShiftAssignments.Where(a => a.Id == assignmentId).ExecuteUpdateAsync(s => s.SetProperty(a => a.TraineeUserId, traineeId));
        _kit.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Trainee_Assign_AnnouncesTheShift()
    {
        var (instance, assignment) = await SeedShiftWithTraineeAvailableAsync();

        (await Trainees().AssignTraineeToShiftAsync(assignment, W.UserB, W.Admin)).Should().BeTrue();

        var sent = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftInstanceId.Should().Be(instance);
        sent.Event.UserId.Should().Be(W.UserA);
        sent.Event.ChangeType.Should().Be("updated");
        sent.InTransaction.Should().BeFalse();
        _kit.Hub.PrimarySends.Should().Be(1);
    }

    [Fact]
    public async Task Trainee_Assign_Refused_AnnouncesNothing()
    {
        var (_, assignment) = await SeedShiftWithTraineeAvailableAsync();
        await _kit.Db.Users.Where(u => u.Id == W.UserB).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Employee));
        _kit.Db.ChangeTracker.Clear();

        (await Trainees().AssignTraineeToShiftAsync(assignment, W.UserB, W.Admin)).Should().BeFalse("not a trainee");

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Trainee_Remove_AnnouncesTheShift()
    {
        var (instance, assignment) = await SeedShiftWithTraineeAvailableAsync();
        await SetTraineeAsync(assignment, W.UserB);

        (await Trainees().RemoveTraineeFromShiftAsync(assignment, "Manual", W.Admin)).Should().BeTrue();

        var sent = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftInstanceId.Should().Be(instance);
        sent.Event.ChangeType.Should().Be("updated");
    }

    [Fact]
    public async Task Trainee_CancelAllShadowing_AnnouncesTheShifts_Once()
    {
        var (_, assignment) = await SeedShiftWithTraineeAvailableAsync();
        await SetTraineeAsync(assignment, W.UserB);

        (await Trainees().CancelAllShadowingAssignmentsAsync(W.UserB, "RoleChanged", W.Admin)).Should().Be(1);

        _kit.Hub.ShiftCalendars.Should().ContainSingle().Which.Group.Should().Be("shifts-1-5");
    }

    [Fact]
    public async Task Trainee_CancelForTimeOff_AnnouncesTheShift_ButNotInsideACallersTransaction()
    {
        var (_, assignment) = await SeedShiftWithTraineeAvailableAsync();
        await SetTraineeAsync(assignment, W.UserB);

        // inside the time-off approval's transaction the caller announces after its own commit: no event from in here
        await using (var tx = await _kit.Db.Database.BeginTransactionAsync())
        {
            (await Trainees().CancelShadowingForTimeOffAsync(W.UserB, Future.ToDateTime(TimeOnly.MinValue), Future.ToDateTime(TimeOnly.MinValue))).Should().Be(1);
            _kit.Hub.Attempts.Should().Be(0, "the transaction is still open");
            await tx.CommitAsync();
        }

        await SetTraineeAsync(assignment, W.UserB);
        (await Trainees().CancelShadowingForTimeOffAsync(W.UserB, Future.ToDateTime(TimeOnly.MinValue), Future.ToDateTime(TimeOnly.MinValue))).Should().Be(1);
        _kit.Hub.ShiftCalendars.Should().ContainSingle().Which.Group.Should().Be("shifts-1-5");
    }

    [Fact]
    public async Task Trainee_SwitchOff_StillAnnounces()
    {
        Reset(switchOn: false);
        var (_, assignment) = await SeedShiftWithTraineeAvailableAsync();

        (await Trainees().AssignTraineeToShiftAsync(assignment, W.UserB, W.Admin)).Should().BeTrue();

        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().Contain("shifts-1-5");
    }

    // ---- swap approval (REST) ---------------------------------------------------------------------------------

    private async Task<(int Request, int FromInstance, int ToInstance)> SeedSwapAsync()
    {
        var t5 = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var t6 = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 6, key: "EVENING");
        var (i1, a1) = await _kit.AddInstanceAsync(t5, Future, W.UserA);
        var (i2, a2) = await _kit.AddInstanceAsync(t6, Future, W.UserB);
        var request = new SwapRequest { CompanyId = W.DeskA, FromAssignmentId = a1[0], ToAssignmentId = a2[0], FromUserId = W.UserA, ToUserId = W.UserB, Status = RequestStatus.Pending };
        _kit.Db.SwapRequests.Add(request);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return (request.Id, i1, i2);
    }

    [Fact]
    public async Task SwapApproval_Api_AnnouncesBothShifts_AfterTheCommit()
    {
        var (request, from, to) = await SeedSwapAsync();
        var api = new SwapRequestApiService(_kit.Db, NullLogger<SwapRequestApiService>.Instance, Mock.Of<ICompanyLocalizationService>(), _kit.Shifts);

        var (_, error) = await api.ApproveSwapRequestAsync(W.DeskA, request, W.Admin);

        error.Should().BeNull();
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Shifts16);
        _kit.Hub.ShiftCalendars.Should().OnlyContain(a => !a.InTransaction && a.Event.ChangeType == "updated");
        _kit.Hub.ShiftCalendars.Single(a => a.Group == "shifts-1-5").Event.ShiftInstanceId.Should().Be(from);
        _kit.Hub.ShiftCalendars.Single(a => a.Group == "shifts-1-6").Event.ShiftInstanceId.Should().Be(to);
        _kit.Hub.PrimarySends.Should().Be(2);
    }

    [Fact]
    public async Task SwapApproval_Api_Refused_AnnouncesNothing()
    {
        var (request, _, _) = await SeedSwapAsync();
        var api = new SwapRequestApiService(_kit.Db, NullLogger<SwapRequestApiService>.Instance, Mock.Of<ICompanyLocalizationService>(), _kit.Shifts);

        (await api.ApproveSwapRequestAsync(W.DeskA, 9999, W.Admin)).Error.Should().NotBeNull();
        (await api.ApproveSwapRequestAsync(W.DeskA, request, W.Admin)).Error.Should().BeNull();
        _kit.Hub.Assignment.Clear();
        (await api.ApproveSwapRequestAsync(W.DeskA, request, W.Admin)).Error.Should().NotBeNull("already approved");

        _kit.Hub.ShiftCalendars.Should().BeEmpty("the second approval changed nothing");
    }

    // ---- approved time off ------------------------------------------------------------------------------------

    private VacationApprovalService Vacation()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(),
            It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
        var members = new Mock<ICompanyMembershipService>();
        members.Setup(m => m.GetMembershipsAsync(It.IsAny<int>())).ReturnsAsync(new List<CompanyMembership>());
        members.Setup(m => m.IsMemberAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return new VacationApprovalService(_kit.Db, grants.Object, NullLogger<VacationApprovalService>.Instance, Mock.Of<INotificationService>(),
            Mock.Of<ITraineeService>(), Mock.Of<IHomeMaterialiserService>(), Mock.Of<IAuditLogService>(), localizer.Object, flags.Object,
            members.Object, _kit.Shifts);
    }

    private async Task<int> AddRequestAsync(RequestStatus status)
    {
        var request = new TimeOffRequest
        {
            CompanyId = W.DeskA, UserId = W.UserA, StartDate = Future, EndDate = Future.AddDays(2), Type = TimeOffType.Vacation, Status = status
        };
        _kit.Db.TimeOffRequests.Add(request);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return request.Id;
    }

    [Fact]
    public async Task TimeOff_FinalApproval_AnnouncesThePersonsRow_ToTheirShiftsCalendars()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var request = await AddRequestAsync(RequestStatus.Pending);

        var (success, _) = await Vacation().ApproveAsync(request, W.Admin);

        success.Should().BeTrue();
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Shifts10);
        _kit.Hub.ShiftCalendars.Should().OnlyContain(a => a.Event.UserId == W.UserA && a.Event.Date == Future && !a.InTransaction);
        _kit.Hub.PrimarySends.Should().Be(2);
    }

    [Fact]
    public async Task TimeOff_DeclineAndCancelOfAPendingRequest_ChangeNothingRendered_SoAnnounceNothing()
    {
        var declined = await AddRequestAsync(RequestStatus.Pending);
        var canceled = await AddRequestAsync(RequestStatus.Pending);
        var svc = Vacation();

        (await svc.DeclineAsync(declined, W.Admin, "no")).Success.Should().BeTrue();
        (await svc.CancelRequestAsync(canceled, W.UserA)).Success.Should().BeTrue();

        _kit.Hub.Attempts.Should().Be(0, "only Approved time off is drawn on a calendar");
    }

    [Fact]
    public async Task TimeOff_ShortenedDates_AnnounceThePersonsRow()
    {
        var request = await AddRequestAsync(RequestStatus.Approved);

        var (success, _) = await Vacation().UpdateRequestDatesAsync(request, Future, Future.AddDays(1), W.UserA);

        success.Should().BeTrue();
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().Contain("shifts-1-0");
        _kit.Hub.ShiftCalendars.Should().OnlyContain(a => a.Event.UserId == W.UserA && !a.InTransaction, "announced after the commit");
    }

    [Fact]
    public async Task TimeOff_EnteredOnTheCalendar_AnnouncesThePersonsRow()
    {
        var (success, id, error) = await Vacation().CreateApprovedManualTimeOffAsync(W.UserA, TimeOffType.Vacation, Future, Future.AddDays(1), null, W.Admin);

        success.Should().BeTrue(error);
        id.Should().NotBeNull();
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().Contain("shifts-1-0");
        _kit.Hub.ShiftCalendars.Should().OnlyContain(a => a.Event.UserId == W.UserA && a.Event.Date == Future);
    }

    [Fact]
    public async Task TimeOff_SwitchOff_StillAnnounces()
    {
        Reset(switchOn: false);

        var (success, _, _) = await Vacation().CreateApprovedManualTimeOffAsync(W.UserA, TimeOffType.Vacation, Future, Future, null, W.Admin);

        success.Should().BeTrue();
        _kit.Hub.ShiftCalendars.Should().NotBeEmpty();
    }

    // ---- HOME rotation generation -----------------------------------------------------------------------------

    private HomeTypeService HomeTypes() => new(_kit.Db, NullLogger<HomeTypeService>.Instance, _kit.Shifts);

    private async Task SeedHomeTypeAsync()
    {
        _kit.Db.HomeTypes.Add(new HomeType { Id = 1, CompanyId = W.DeskA, MoleculeId = W.Molecule1, Name = "Rotation A", IsActive = true, CreatedBy = W.Admin });
        _kit.Db.HomeTypeOverrides.Add(new HomeTypeOverride
        {
            Id = 1, HomeTypeId = 1, UserId = W.UserA, CompanyId = W.DeskA, OverridePatternJson = $"[\"{Future:yyyy-MM-dd}\"]", CreatedBy = W.Admin
        });
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task HomeRotation_Generated_AnnouncesTheSharedHomeCalendars_OfThatMoleculeOnly()
    {
        await SeedHomeTypeAsync();

        var result = await HomeTypes().GenerateHomeShiftsAsync(1, Future.AddDays(-1), Future.AddDays(1), new List<int> { W.UserA }, W.Admin);

        result.Created.Should().Be(1);
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().Equal("shifts-1-0");
        _kit.Hub.ShiftCalendars.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task HomeRotation_GeneratedInsideACallersTransaction_LeavesTheAnnouncementToTheCaller()
    {
        await SeedHomeTypeAsync();

        await using (var tx = await _kit.Db.Database.BeginTransactionAsync())
        {
            var result = await HomeTypes().GenerateHomeShiftsAsync(1, Future.AddDays(-1), Future.AddDays(1), new List<int> { W.UserA }, W.Admin);
            result.Created.Should().Be(1);
            await tx.CommitAsync();
        }

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task HomeRotation_NothingGenerated_AnnouncesNothing()
    {
        await SeedHomeTypeAsync();

        var result = await HomeTypes().GenerateHomeShiftsAsync(1, Future.AddDays(30), Future.AddDays(32), new List<int> { W.UserA }, W.Admin);

        result.Created.Should().Be(0);
        _kit.Hub.Attempts.Should().Be(0);
    }
}
