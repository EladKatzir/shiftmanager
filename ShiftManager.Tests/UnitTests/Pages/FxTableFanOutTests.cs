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
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Validation;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Remediation;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-2 round 2: the OLD handlers of the Shifts calendar (<c>/Calendar/Table</c>) announce to <c>shifts-{m}-{jobType ?? 0}</c> of the
/// shift type directly, so a SHARED type (HOME, OFFLINE, ... - no job type) only ever reached the job-type-less calendar and never the
/// job-type calendars that render it, nor the Chores calendar / desk Overview that overlay the person. They now also call
/// <see cref="IShiftBroadcaster.NotifyOtherCalendarsOfInstancesAsync"/> after their own announcement: the same write reaches the other
/// calendars, every distinct group exactly once (the own group is never sent twice). Real <see cref="TableModel"/> over real SQLite;
/// the page's direct notifier IS the recording hub, so both sends are seen.
/// </summary>
public sealed class FxTableFanOutTests : IDisposable
{
    private static readonly string[] GroupsShifts15Shifts16Chores1Overview1 = { "shifts-1-5", "shifts-1-6", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts15Shifts16 = { "shifts-1-5", "shifts-1-6" };

    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private TableModel Table(IAuditLogService? audit = null)
    {
        var assignment = new Mock<IShiftAssignmentService>();
        assignment.Setup(s => s.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
        assignment.Setup(s => s.ValidateTraineeAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
        assignment.Setup(s => s.AssignShiftAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(new ShiftAssignmentResult(true, 999, null, null));
        var companyContext = new Mock<ICompanyContext>();
        companyContext.Setup(c => c.GetCompanyIdOrThrow()).Returns(W.DeskA);
        var grant = new Mock<IGrantService>();
        grant.Setup(g => g.HasGrantAsync(It.IsAny<int>(), "AdminAccess")).ReturnsAsync(true);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(W.DeskA);
        var companyLocalization = new Mock<ICompanyLocalizationService>();
        companyLocalization.Setup(l => l.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync("Shift");

        var model = new TableModel(
            db: _kit.Db,
            companyContext: companyContext.Object,
            logger: NullLogger<TableModel>.Instance,
            busyUserService: Mock.Of<IBusyUserService>(),
            shiftTypeCache: Mock.Of<IShiftTypeCacheService>(),
            programService: Mock.Of<IShiftProgramService>(),
            assignmentService: assignment.Object,
            calendarNotification: _kit.Hub,
            concurrencyService: FxBroadcastKit.PassThroughConcurrency(),
            grantService: grant.Object,
            jobTypeService: Mock.Of<IJobTypeService>(),
            companyLocalizationService: companyLocalization.Object,
            tenantResolver: tenant.Object,
            localizer: localizer.Object,
            auditLogService: audit ?? Mock.Of<IAuditLogService>(),
            draftService: Mock.Of<IDraftModeService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>(),
            shiftTabService: Mock.Of<IShiftTabService>(),
            remediation: Mock.Of<IFailureRemediationService>(),
            assignScope: new ShiftAssignScope(_kit.Db, grant.Object, Mock.Of<ITenantResolver>(), new HttpContextAccessor()),
            shiftBroadcaster: _kit.Shifts);

        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, W.Admin.ToString(CultureInfo.InvariantCulture)) }, "fx2-test"))
            }
        };
        return model;
    }

    private static void Succeeded(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject.Value!;
        ((bool)json.GetType().GetProperty("success")!.GetValue(json)!).Should().BeTrue(System.Text.Json.JsonSerializer.Serialize(json));
    }

    /// <summary>A shared (job-type-less) shift type of Molecule 1; UserA is a job-type-5 person of DeskA, UserB job type 6 of DeskB.</summary>
    private async Task<int> SharedTypeAsync()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 6);
        return await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: null, "MORNING");
    }

    /// <summary>Each distinct group once: the handler's own group (sent directly) is not sent a second time by the fan-out.</summary>
    private void AssertEveryGroupOnce(params string[] expected)
    {
        var groups = _kit.Hub.Assignment.Select(a => a.Group).ToList();
        groups.Should().OnlyHaveUniqueItems("the own calendar is announced by the handler itself; the fan-out must not repeat it");
        groups.Should().BeEquivalentTo(expected);
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task AssignEmployee_OfASharedType_ReachesTheJobTypeCalendars_AndTheOverlays()
    {
        var type = await SharedTypeAsync();
        await _kit.AddInstanceAsync(type, Day, new int?[] { null });

        Succeeded(await Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest { ShiftTypeId = type, Date = Day, UserId = W.UserA }));

        AssertEveryGroupOnce("shifts-1-0", "shifts-1-5", "shifts-1-6", "chores-1", "overview-1");
    }

    [Fact]
    public async Task AssignEmployee_OfATypedShift_AddsTheOverlaysOnly()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var type = await _kit.AddShiftTypeAsync(W.Molecule1, 5);
        await _kit.AddInstanceAsync(type, Day, new int?[] { null });

        Succeeded(await Table().OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest { ShiftTypeId = type, Date = Day, UserId = W.UserA }));

        AssertEveryGroupOnce("shifts-1-5", "chores-1", "overview-1");
    }

    [Fact]
    public async Task UnassignEmployee_OfASharedType_ReachesTheOtherCalendars_AndTheRemovedPersonsOverlays()
    {
        var type = await SharedTypeAsync();
        var (_, slots) = await _kit.AddInstanceAsync(type, Day, W.UserA);

        Succeeded(await Table().OnPostUnassignEmployeeAsync(new TableModel.UnassignEmployeeRequest { AssignmentId = slots[0] }));

        AssertEveryGroupOnce("shifts-1-0", "shifts-1-5", "shifts-1-6", "chores-1", "overview-1");
    }

    [Fact]
    public async Task ClearAssignment_OfASharedType_ReachesTheOtherCalendars_AndTheClearedPersonsOverlays()
    {
        var type = await SharedTypeAsync();
        var (_, slots) = await _kit.AddInstanceAsync(type, Day, W.UserA);

        Succeeded(await Table().OnPostClearAssignmentAsync(new TableModel.ClearAssignmentRequest { AssignmentId = slots[0] }));

        AssertEveryGroupOnce("shifts-1-0", "shifts-1-5", "shifts-1-6", "chores-1", "overview-1");
    }

    [Fact]
    public async Task AddTrainee_OfASharedType_ReachesTheOtherCalendars_AndBothPeoplesDesks()
    {
        var type = await SharedTypeAsync();
        var (_, slots) = await _kit.AddInstanceAsync(type, Day, W.UserA);

        Succeeded(await Table().OnPostAddTraineeAsync(new TableModel.AddTraineeRequest { AssignmentId = slots[0], TraineeUserId = W.UserB }));

        AssertEveryGroupOnce("shifts-1-0", "shifts-1-5", "shifts-1-6", "chores-1", "overview-1", "overview-2");
    }

    [Fact]
    public async Task RemoveTrainee_OfASharedType_ReachesTheOtherCalendars_AndBothPeoplesDesks()
    {
        var type = await SharedTypeAsync();
        var (_, slots) = await _kit.AddInstanceAsync(type, Day, W.UserA);
        await _kit.Db.ShiftAssignments.Where(s => s.Id == slots[0]).ExecuteUpdateAsync(s => s.SetProperty(x => x.TraineeUserId, W.UserB));
        _kit.Db.ChangeTracker.Clear();

        Succeeded(await Table().OnPostRemoveTraineeAsync(new TableModel.RemoveTraineeRequest { AssignmentId = slots[0] }));

        AssertEveryGroupOnce("shifts-1-0", "shifts-1-5", "shifts-1-6", "chores-1", "overview-1", "overview-2");
    }

    [Fact]
    public async Task ChangeUser_OfASharedType_ReachesTheOtherCalendars_AndTheOldAndTheNewPersonsDesks()
    {
        var type = await SharedTypeAsync();
        var (_, slots) = await _kit.AddInstanceAsync(type, Day, W.UserA);

        Succeeded(await Table().OnPostChangeUserAsync(new TableModel.ChangeUserRequest { AssignmentId = slots[0], NewUserId = W.UserB }));

        AssertEveryGroupOnce("shifts-1-0", "shifts-1-5", "shifts-1-6", "chores-1", "overview-1", "overview-2");
    }

    [Fact]
    public async Task UpdateShiftStaffing_OfASharedType_ReachesTheJobTypeCalendars()
    {
        var type = await SharedTypeAsync();
        var (instance, _) = await _kit.AddInstanceAsync(type, Day, W.UserA);

        Succeeded(await Table().OnPostUpdateShiftStaffingAsync(new TableModel.UpdateShiftStaffingRequest { ShiftInstanceId = instance, StaffingRequired = 3 }));

        // the handler's own CapacityChanged to shifts-1-0 is a different event kind; the fan-out is AssignmentChanged
        AssertEveryGroupOnce("shifts-1-5", "shifts-1-6", "chores-1", "overview-1");
    }

    [Fact]
    public async Task DeleteShiftInstance_OfASharedType_ReachesTheJobTypeCalendars_AndTheOverlaysOfTheVacatedPeople()
    {
        var type = await SharedTypeAsync();
        var (instance, _) = await _kit.AddInstanceAsync(type, Day, W.UserA);

        Succeeded(await Table().OnPostDeleteShiftInstanceAsync(new TableModel.DeleteShiftInstanceRequest { ShiftInstanceId = instance }));

        AssertEveryGroupOnce("shifts-1-5", "shifts-1-6", "chores-1", "overview-1");
    }

    [Fact]
    public async Task FillRange_OfASharedType_IsOneEventPerOtherGroup_NotOnePerFilledDate()
    {
        var type = await SharedTypeAsync();
        var (source, _) = await _kit.AddInstanceAsync(type, Day, W.UserA);
        var targets = new List<string> { Day.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Day.AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Day.AddDays(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };

        Succeeded(await Table().OnPostFillRangeAsync(new TableModel.FillRangeRequest { SourceInstanceId = source, TargetDates = targets, Mode = "exact" }));

        // the handler itself sends one "Filled" event per date to shifts-1-0 (existing behaviour); the fan-out adds each OTHER group once
        var others = _kit.Hub.Assignment.Select(a => a.Group).Where(g => g != "shifts-1-0").ToList();
        others.Should().OnlyHaveUniqueItems("three filled dates are one coalesced refresh per other group");
        others.Should().BeEquivalentTo(GroupsShifts15Shifts16Chores1Overview1);
        _kit.Hub.Assignment.Count(a => a.Group == "shifts-1-0").Should().Be(3, "the pre-existing per-date events of the handler are untouched");
    }

    [Fact]
    public async Task CreateCustomShiftType_ASharedOne_ReachesTheJobTypeCalendars()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        await _kit.SetJobTypeAsync(W.UserB, 6);

        Succeeded(await Table().OnPostCreateCustomShiftTypeAsync(new TableModel.CreateCustomShiftTypeRequest
        {
            Name = "Evening-X", StartTime = "16:00", EndTime = "23:00", MoleculeId = W.Molecule1, JobTypeId = null
        }));

        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Shifts16,
            "the handler's own CapacityChanged went to shifts-1-0; the job-type calendars that render the new shared type learn too");
    }

    [Fact]
    public async Task AssignEmployee_WritesNoShiftAssignedRowOfItsOwn_TheServiceWritesTheOne_L34()
    {
        var type = await SharedTypeAsync();
        await _kit.AddInstanceAsync(type, Day, new int?[] { null });
        var audit = new Mock<IAuditLogService>();

        Succeeded(await Table(audit.Object).OnPostAssignEmployeeAsync(new TableModel.AssignEmployeeRequest { ShiftTypeId = type, Date = Day, UserId = W.UserA }));

        audit.Verify(a => a.LogAsync(It.Is<AuditEntry>(e => e.Action == "ShiftAssigned")), Times.Never,
            "the assignment service logs the assignment; a second row from the page was the duplicate");
        audit.Verify(a => a.LogUserActionAsync(It.IsAny<int>(), It.Is<AuditEntry>(e => e.Action == "ShiftAssigned")), Times.Never);
    }

    [Fact]
    public async Task CreateCustomShiftType_WithoutAMolecule_IsRefusedWithNothingWritten_L8()
    {
        var before = await _kit.Db.ShiftTypes.IgnoreQueryFilters().CountAsync();

        var result = await Table().OnPostCreateCustomShiftTypeAsync(new TableModel.CreateCustomShiftTypeRequest
        {
            Name = "No-Molecule", StartTime = "16:00", EndTime = "23:00", MoleculeId = null, JobTypeId = null
        });

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(400);
        (await _kit.Db.ShiftTypes.IgnoreQueryFilters().CountAsync()).Should().Be(before);
        _kit.Hub.Total.Should().Be(0);
    }

    [Fact]
    public async Task ARefusedWrite_FansOutNothing()
    {
        var type = await SharedTypeAsync();

        var result = await Table().OnPostUnassignEmployeeAsync(new TableModel.UnassignEmployeeRequest { AssignmentId = 9999 });

        result.Should().BeOfType<JsonResult>();
        _kit.Hub.Total.Should().Be(0);
        _ = type;
    }
}
