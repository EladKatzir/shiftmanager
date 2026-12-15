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
using ShiftManager.Models.Support;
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
/// FX-2 (the sweep): five handlers of the Shifts calendar (<c>/Calendar/Table</c>) changed the grid and told nobody - the
/// inline "ensure instance" (calendar-inline-edit.js), "create instance", "assign user to slot" (the roster dock), "update shift
/// metadata" and "reset instance to program". Every other handler of the page already announces; these now do too, through the
/// switch-gated <see cref="IShiftBroadcaster"/>, to the calendar the shift type belongs to, after the commit.
/// Real <see cref="TableModel"/> over real SQLite.
/// </summary>
public sealed class FxTableWriterBroadcastTests : IDisposable
{
    private static readonly DateOnly Future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);

    private FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private void Reset(bool switchOn)
    {
        _kit.Dispose();
        _kit = new FxBroadcastKit(switchOn);
    }

    /// <summary>
    /// PT-37: the rename / re-time handler now asks the Blueprints edit right too. These tests are about what the handlers announce, not
    /// who may write (TableShiftMetadataAuthorizationTests covers that with the real grant service), so the right is granted here.
    /// </summary>
    private static IShiftTypeEditPolicy AllowEveryEdit()
    {
        var policy = new Mock<IShiftTypeEditPolicy>();
        policy.Setup(p => p.CanEditAsync(It.IsAny<int>(), It.IsAny<ShiftType>())).ReturnsAsync((true, (string?)null));
        return policy.Object;
    }

    private TableModel Table()
    {
        var assignment = new Mock<IShiftAssignmentService>();
        assignment.Setup(s => s.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new ShiftAssignmentValidation(true, Array.Empty<ValidationIssue>(), Array.Empty<ValidationIssue>()));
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
            calendarNotification: Mock.Of<ICalendarNotificationService>(),
            concurrencyService: FxBroadcastKit.PassThroughConcurrency(),
            grantService: grant.Object,
            jobTypeService: Mock.Of<IJobTypeService>(),
            companyLocalizationService: companyLocalization.Object,
            tenantResolver: tenant.Object,
            localizer: localizer.Object,
            auditLogService: Mock.Of<IAuditLogService>(),
            draftService: Mock.Of<IDraftModeService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>(),
            shiftTabService: Mock.Of<IShiftTabService>(),
            remediation: Mock.Of<IFailureRemediationService>(),
            assignScope: new ShiftAssignScope(_kit.Db, grant.Object, Mock.Of<ITenantResolver>(), new HttpContextAccessor()),
            shiftBroadcaster: _kit.Shifts,
            shiftTypeEditPolicy: AllowEveryEdit());

        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, W.Admin.ToString(CultureInfo.InvariantCulture)) }, "fx2-test"))
            }
        };
        return model;
    }

    private static bool Succeeded(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject.Value!;
        var ok = (bool)json.GetType().GetProperty("success")!.GetValue(json)!;
        return ok;
    }

    [Fact]
    public async Task EnsureShiftInstance_Creating_AnnouncesTheNewInstance_ToItsCalendar()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);

        var result = await Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest { ShiftTypeId = typeId, Date = Future, StaffingRequired = 2 });

        Succeeded(result).Should().BeTrue();
        var sent = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftTypeId.Should().Be(typeId);
        sent.Event.Date.Should().Be(Future);
        sent.InTransaction.Should().BeFalse("announced after the commit");
        _kit.Hub.Total.Should().Be(1);
    }

    [Fact]
    public async Task EnsureShiftInstance_AddingSlots_Announces_ButAnUnchangedCall_DoesNot()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        await _kit.AddInstanceAsync(typeId, Future, W.UserA);   // one slot, staffing 1

        // the same staffing again: nothing changes, nothing is announced
        Succeeded(await Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest { ShiftTypeId = typeId, Date = Future, StaffingRequired = 1 }))
            .Should().BeTrue();
        _kit.Hub.Attempts.Should().Be(0);

        // a larger staffing adds a slot
        Succeeded(await Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest { ShiftTypeId = typeId, Date = Future, StaffingRequired = 2 }))
            .Should().BeTrue();
        _kit.Hub.ShiftCalendars.Should().ContainSingle().Which.Group.Should().Be("shifts-1-5");
    }

    [Fact]
    public async Task EnsureShiftInstance_Refused_AnnouncesNothing()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);

        Succeeded(await Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest { ShiftTypeId = typeId, Date = Future, StaffingRequired = 99 })).Should().BeFalse();
        Succeeded(await Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest { ShiftTypeId = 9999, Date = Future, StaffingRequired = 1 })).Should().BeFalse();

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task CreateShiftInstance_AnnouncesTheNewInstance()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 6);

        var result = await Table().OnPostCreateShiftInstanceAsync(new TableModel.CreateShiftInstanceRequest { ShiftTypeId = typeId, Date = Future, StaffingRequired = 1 });

        Succeeded(result).Should().BeTrue();
        var sent = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-6");
        sent.InTransaction.Should().BeFalse();
    }

    [Fact]
    public async Task AssignUserToSlot_AnnouncesTheFilledSlot()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instance, slots) = await _kit.AddInstanceAsync(typeId, Future, (int?)null);

        var result = await Table().OnPostAssignUserToSlotAsync(new TableModel.AssignUserToSlotRequest { AssignmentId = slots[0], UserId = W.UserA });

        Succeeded(result).Should().BeTrue();
        var sent = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftInstanceId.Should().Be(instance);
        sent.Event.UserId.Should().Be(W.UserA);
        sent.Event.ChangeType.Should().Be("assigned");
        sent.InTransaction.Should().BeFalse();
    }

    [Fact]
    public async Task AssignUserToSlot_Refused_AnnouncesNothing()
    {
        Succeeded(await Table().OnPostAssignUserToSlotAsync(new TableModel.AssignUserToSlotRequest { AssignmentId = 9999, UserId = W.UserA })).Should().BeFalse();

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task UpdateShiftMetadata_AnnouncesTheShiftType()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);

        var result = await Table().OnPostUpdateShiftMetadataAsync(new TableModel.UpdateShiftMetadataRequest { ShiftTypeId = typeId, Name = "Early", StartTime = "06:00", EndTime = "14:00" });

        Succeeded(result).Should().BeTrue();
        var sent = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftTypeId.Should().Be(typeId);
        sent.Event.ChangeType.Should().Be("updated");
    }

    [Fact]
    public async Task UpdateShiftMetadata_Refused_AnnouncesNothing()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);

        Succeeded(await Table().OnPostUpdateShiftMetadataAsync(new TableModel.UpdateShiftMetadataRequest { ShiftTypeId = typeId, Name = "  ", StartTime = "06:00", EndTime = "14:00" })).Should().BeFalse();

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task ResetInstanceToProgram_AnnouncesTheInstance()
    {
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (instance, _) = await _kit.AddInstanceAsync(typeId, Future, W.UserA);
        await _kit.Db.ShiftInstances.Where(i => i.Id == instance).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDetached, true).SetProperty(i => i.OriginalProgramId, 1));
        _kit.Db.ChangeTracker.Clear();

        var result = await Table().OnPostResetInstanceToProgramAsync(new TableModel.ResetInstanceRequest { ShiftInstanceId = instance });

        Succeeded(result).Should().BeTrue();
        var sent = _kit.Hub.ShiftCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftInstanceId.Should().Be(instance);
        sent.Event.ChangeType.Should().Be("updated");
    }

    [Fact]
    public async Task AllFiveHandlers_AnnounceWithTheSwitchOff_Too()
    {
        Reset(switchOn: false);
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        var (_, slots) = await _kit.AddInstanceAsync(typeId, Future, (int?)null);

        Succeeded(await Table().OnPostEnsureShiftInstanceAsync(new TableModel.EnsureShiftInstanceRequest { ShiftTypeId = typeId, Date = Future.AddDays(1), StaffingRequired = 1 })).Should().BeTrue();
        Succeeded(await Table().OnPostCreateShiftInstanceAsync(new TableModel.CreateShiftInstanceRequest { ShiftTypeId = typeId, Date = Future.AddDays(2), StaffingRequired = 1 })).Should().BeTrue();
        Succeeded(await Table().OnPostAssignUserToSlotAsync(new TableModel.AssignUserToSlotRequest { AssignmentId = slots[0], UserId = W.UserA })).Should().BeTrue();
        Succeeded(await Table().OnPostUpdateShiftMetadataAsync(new TableModel.UpdateShiftMetadataRequest { ShiftTypeId = typeId, Name = "Early", StartTime = "06:00", EndTime = "14:00" })).Should().BeTrue();

        // FX-2 round 2 (R1): a fix of a pre-existing bug, so it does not wait for FF_CALENDAR_ANNOTATIONS.
        _kit.Hub.ShiftCalendars.Count(a => a.Group == "shifts-1-5").Should().BeGreaterThanOrEqualTo(4, "one per handler");
    }
}
