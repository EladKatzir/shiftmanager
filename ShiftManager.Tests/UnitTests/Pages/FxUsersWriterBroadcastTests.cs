using System.Globalization;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.OnDutyScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-2 (the sweep): the Admin Users handlers that REMOVE or HIDE calendar data - the account-type clean-up (OD-02 review M3 named the
/// duty half), "Participates in shifts / chores" with delete, deactivation, the hard delete - told no open calendar. Each now announces
/// what it changed to the calendar it belongs to, after the data is committed: Shifts (shifts-m-j), Chores (chores-m), On-Call
/// (oncall-area). The real <see cref="UsersModel"/> over real SQLite, the three real broadcasters over one recording hub.
/// </summary>
public sealed class FxUsersWriterBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts15Shifts10 = { "shifts-1-5", "shifts-1-0" };

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private static readonly DateOnly Future = Today.AddDays(10);
    private static readonly DateOnly Past = Today.AddDays(-10);

    private FxBroadcastKit _kit;

    public FxUsersWriterBroadcastTests() => _kit = new FxBroadcastKit();

    public void Dispose() => _kit.Dispose();

    private void Reset(bool switchOn, bool hubFails = false)
    {
        _kit.Dispose();
        _kit = new FxBroadcastKit(switchOn, hubFails);
    }

    private UsersModel Model(bool grantAll = true)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(grantAll);
        grants.Setup(g => g.HasGrantForCompanyAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(grantAll);
        var concurrency = new Mock<IConcurrencyService>();
        concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));

        var model = new UsersModel(
            loc.Object, _kit.Db, NullLogger<UsersModel>.Instance, Mock.Of<ICompanyContext>(), Mock.Of<IDirectorService>(),
            Mock.Of<ITraineeService>(), Mock.Of<IAuditLogService>(), Mock.Of<IMailService>(), Mock.Of<INotificationService>(),
            grants.Object, Mock.Of<IRoleService>(), Mock.Of<IJobTypeService>(), concurrency.Object, Mock.Of<ITenantResolver>(),
            Mock.Of<IHierarchyService>(), Mock.Of<IUserCompanyTransferService>(), Mock.Of<IShiftCategoryService>(),
            Mock.Of<ICompanyMembershipService>(), new ChoreCategoryService(_kit.Db),
            _kit.Chores, _kit.Shifts, _kit.OnCall);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, W.Admin.ToString(CultureInfo.InvariantCulture)) }, "fx2-test"))
        };
        model.PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    /// <summary>UserA (DeskA, Molecule 1, job type 5) holding one past and one future of each: shift, chore, duty.</summary>
    private async Task<(int FutureInstance, int FutureChore, int FutureDuty)> SeedUserAAsync()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 5);
        await _kit.AddInstanceAsync(typeId, Past, W.UserA);
        var (futureInstance, _) = await _kit.AddInstanceAsync(typeId, Future, W.UserA);
        await _kit.AddChoreAsync(W.UserA, W.Molecule1, Past);
        var futureChore = await _kit.AddChoreAsync(W.UserA, W.Molecule1, Future);
        await _kit.World.AddLiveDutyAsync(W.UserA, Past);
        var futureDuty = await _kit.World.AddLiveDutyAsync(W.UserA, Future);
        return (futureInstance, futureChore.Id, futureDuty);
    }

    // ---- account type ----------------------------------------------------------------------------------------

    [Fact]
    public async Task AccountType_ToGroupUser_AnnouncesTheVacatedShift_TheCanceledChore_AndTheCanceledDuty_ToTheirOwnCalendars()
    {
        var (instance, chore, duty) = await SeedUserAAsync();

        var result = await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.GroupUser);

        result.Should().BeOfType<RedirectToPageResult>();
        // (round 3, M-3: the type change itself is announced as a roster change too - the removals are the "unassigned" events)
        var shift = _kit.Hub.ShiftCalendars.Where(a => a.Event.ChangeType == "unassigned").Should().ContainSingle("only the FUTURE shift was vacated").Subject;
        shift.Group.Should().Be("shifts-1-5");
        shift.Event.ShiftInstanceId.Should().Be(instance);
        shift.Event.UserId.Should().Be(W.UserA);
        shift.Event.ChangeType.Should().Be("unassigned");
        var c = _kit.Hub.ChoreCalendars.Where(x => x.Event.ChangeType == "unassigned").Should().ContainSingle().Subject;
        c.Group.Should().Be("chores-1");
        c.Event.ChoreId.Should().Be(chore);
        c.Event.ChangeType.Should().Be("unassigned");
        var o = _kit.Hub.OnCall.Should().ContainSingle("OD-02 review M3: the duty clean-up told no On-Call page").Subject;
        o.Group.Should().Be("oncall-1");
        o.Event.OnDutyId.Should().Be(duty);
        o.Event.PrimaryUserId.Should().Be(W.UserA);
        o.Event.ChangeType.Should().Be("unassigned");
        shift.InTransaction.Should().BeFalse();
        c.InTransaction.Should().BeFalse();
        o.InTransaction.Should().BeFalse();
        _kit.Hub.Assignment.Should().Contain(a => a.Group == "shifts-1-0" && a.Event.ChangeType == "updated", "the roster change of the type itself (round 3, M-3)");
    }

    [Fact]
    public async Task AccountType_ToMil_AnnouncesOnlyTheCanceledChore()
    {
        await SeedUserAAsync();

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.Mil);

        _kit.Hub.ChoreCalendars.Where(c => c.Event.ChangeType == "unassigned").Should().ContainSingle().Which.Group.Should().Be("chores-1");
        _kit.Hub.Assignment.Should().BeEmpty("Mil keeps its shifts");
        _kit.Hub.OnCall.Should().BeEmpty("Mil keeps its duties");
    }

    [Fact]
    public async Task AccountType_ToStandard_RemovesNothing_AnnouncesNothing()
    {
        await SeedUserAAsync();

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.Standard);

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task AccountType_Refused_AnnouncesNothing()
    {
        await SeedUserAAsync();

        await Model(grantAll: false).OnPostAccountTypeAsync(W.UserA, (int)AccountType.GroupUser);

        _kit.Hub.Attempts.Should().Be(0);
        (await _kit.Db.Chores.CountAsync(c => c.CanceledAt != null)).Should().Be(0);
    }

    [Fact]
    public async Task AccountType_SwitchOff_StillAnnouncesTheShiftsAndChores_AndCleansUp()
    {
        Reset(switchOn: false);
        await SeedUserAAsync();

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.GroupUser);

        // FX-2 round 2 (R1): the chores and shifts announcements are a bug fix, always on. The duty one goes through the OD-02
        // On-Call broadcaster, which keeps its own switch (that decision is OD-02's).
        _kit.Hub.ChoreCalendars.Should().NotBeEmpty();
        _kit.Hub.OnCall.Should().BeEmpty("the On-Call broadcaster keeps OD-02's switch");
        (await _kit.Db.Chores.CountAsync(c => c.CanceledAt != null)).Should().Be(1);
        (await _kit.Db.OnDuties.CountAsync(d => d.CanceledAt != null)).Should().Be(1);
    }

    [Fact]
    public async Task AccountType_ADeadHub_DoesNotBreakTheCleanup()
    {
        Reset(switchOn: true, hubFails: true);
        await SeedUserAAsync();

        var result = await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.GroupUser);

        result.Should().BeOfType<RedirectToPageResult>();
        (await _kit.Db.Chores.CountAsync(c => c.CanceledAt != null)).Should().Be(1);
        _kit.Hub.Attempts.Should().BeGreaterThan(0);
    }

    // ---- participates in shifts / chores ---------------------------------------------------------------------

    [Fact]
    public async Task DoesShifts_Off_WithDelete_AnnouncesTheVacatedShift_WithoutDelete_OnlyTheRosterChange()
    {
        var (instance, _, _) = await SeedUserAAsync();

        await Model().OnPostDoesShiftsAsync(W.UserA, doesShifts: false, deleteFutureShifts: false);
        _kit.Hub.ShiftCalendars.Should().NotContain(a => a.Event.ChangeType == "unassigned", "nothing was removed");
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Shifts10, "only the person's row moved (round 2 roster change)");

        _kit.Hub.Assignment.Clear();
        await Model().OnPostDoesShiftsAsync(W.UserA, doesShifts: false, deleteFutureShifts: true);
        var sent = _kit.Hub.ShiftCalendars.Should().Contain(a => a.Event.ChangeType == "unassigned").Subject;
        sent.Group.Should().Be("shifts-1-5");
        sent.Event.ShiftInstanceId.Should().Be(instance);
    }

    [Fact]
    public async Task DoesChores_Off_WithDelete_AnnouncesTheCanceledChore_WithoutDelete_OnlyTheChoresRoster()
    {
        var (_, chore, _) = await SeedUserAAsync();

        await Model().OnPostDoesChoresAsync(W.UserA, doesChores: false, deleteFutureChores: false);
        var roster = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        roster.Group.Should().Be("chores-1");
        roster.Event.ChoreId.Should().Be(0, "a roster change, not a chore");
        _kit.Hub.PrimarySends.Should().Be(1, "the Chores calendar only: no shift calendar, no overlay");
        _kit.Hub.Chore.Clear();

        await Model().OnPostDoesChoresAsync(W.UserA, doesChores: false, deleteFutureChores: true);
        var sent = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("chores-1");
        sent.Event.ChoreId.Should().Be(chore);
        sent.Event.ChangeType.Should().Be("unassigned");
        _kit.Hub.PrimarySends.Should().Be(1);
    }

    // ---- deactivation / hard delete --------------------------------------------------------------------------

    [Fact]
    public async Task Toggle_Deactivate_AndReactivate_AnnounceThePersonsRow_ToTheirShiftsCalendars()
    {
        await SeedUserAAsync();

        await Model().OnPostToggleAsync(W.UserA);

        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Shifts10);
        _kit.Hub.ShiftCalendars.Should().OnlyContain(a => a.Event.UserId == W.UserA && a.Event.ChangeType == "updated" && !a.InTransaction);

        _kit.Hub.Assignment.Clear();
        await Model().OnPostToggleAsync(W.UserA);
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Shifts10, "back on the roster");
    }

    [Fact]
    public async Task Toggle_Refused_AnnouncesNothing()
    {
        await SeedUserAAsync();

        await Model(grantAll: false).OnPostToggleAsync(W.UserA);

        _kit.Hub.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Toggle_Deactivate_AnnouncesTheInstancesWhoseTrainee_WasCleared()
    {
        await SeedUserAAsync();
        // UserB is training under UserA on a shift of Molecule 1's job type 6 calendar.
        var typeId = await _kit.AddShiftTypeAsync(W.Molecule1, jobTypeId: 6);
        var (instance, assignments) = await _kit.AddInstanceAsync(typeId, Future, W.UserB);
        await _kit.Db.ShiftAssignments.Where(a => a.Id == assignments[0]).ExecuteUpdateAsync(s => s.SetProperty(a => a.TraineeUserId, W.UserA));
        _kit.Db.ChangeTracker.Clear();

        await Model().OnPostToggleAsync(W.UserA);

        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().Contain("shifts-1-6", "the trainer left the shift of the job-type-6 calendar")
            .And.Contain("shifts-1-5").And.Contain("shifts-1-0");
        _kit.Hub.ShiftCalendars.Should().Contain(a => a.Group == "shifts-1-6" && a.Event.ShiftInstanceId == instance);
    }

    [Fact]
    public async Task DeleteUser_AnnouncesEverythingTheHardDeleteRemoved_AfterTheCommit()
    {
        var (_, chore, duty) = await SeedUserAAsync();

        var result = await Model().OnPostDeleteUserAsync(W.UserA);

        result.Should().BeOfType<RedirectToPageResult>();
        (await _kit.Db.Users.IgnoreQueryFilters().AnyAsync(u => u.Id == W.UserA)).Should().BeFalse();
        // the past and the future shift of the person: two instances of one calendar = one event (no single instance id)
        _kit.Hub.ShiftCalendars.Should().Contain(a => a.Group == "shifts-1-5" && a.Event.ShiftInstanceId == 0 && a.Event.UserId == W.UserA && a.Event.ChangeType == "unassigned");
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Should().Contain("shifts-1-0", "the person's row left the Tech calendar too");
        _kit.Hub.ChoreCalendars.Should().ContainSingle(c => c.Group == "chores-1" && c.Event.ChangeType == "unassigned");
        _kit.Hub.OnCall.Should().ContainSingle(o => o.Group == "oncall-1" && o.Event.ChangeType == "unassigned");
        _kit.Hub.ShiftCalendars.Select(a => a.Group).Distinct().Should().OnlyContain(g => g.StartsWith("shifts-1-"), "never outside the molecule");
        _kit.Hub.ChoreCalendars.Should().OnlyContain(c => !c.InTransaction);
        _kit.Hub.OnCall.Should().OnlyContain(o => !o.InTransaction);
        _kit.Hub.ShiftCalendars.Should().OnlyContain(a => !a.InTransaction, "the transaction is committed before anyone is told");
        chore.Should().BeGreaterThan(0);
        duty.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task DeleteUser_RefreshesTheDesksOverview_Once()
    {
        await SeedUserAAsync();

        await Model().OnPostDeleteUserAsync(W.UserA);

        _kit.Hub.Assignment.Where(a => a.Group == "overview-1").Should().HaveCount(1, "the person left their desk's Overview / Team (round 2)");
    }

    [Fact]
    public async Task DeleteUser_SwitchOff_StillAnnouncesTheShiftsAndChores()
    {
        Reset(switchOn: false);
        await SeedUserAAsync();

        var result = await Model().OnPostDeleteUserAsync(W.UserA);

        result.Should().BeOfType<RedirectToPageResult>();
        _kit.Hub.ChoreCalendars.Should().NotBeEmpty();
        _kit.Hub.ShiftCalendars.Should().NotBeEmpty();
    }
}
