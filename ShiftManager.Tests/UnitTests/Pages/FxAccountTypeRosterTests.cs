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
/// FX-2 round 3 (review M-3): an account-type change moves a person on or off the rosters even when they hold no future row to clean
/// up - a Group user is not drawn on the Shifts calendar (so to / from Group user changes the Shifts, Chores and Overview rosters);
/// only a Standard user is a Chores roster entry (so Standard to / from Mil or Group user changes the Chores roster). The handler
/// announced only the clean-up of future rows; it now announces the roster change too, after the commit.
/// </summary>
public sealed class FxAccountTypeRosterTests : IDisposable
{
    private static readonly string[] GroupsShifts15Shifts10 = { "shifts-1-5", "shifts-1-0" };

    private FxBroadcastKit _kit;

    public FxAccountTypeRosterTests() => _kit = new FxBroadcastKit();

    public void Dispose() => _kit.Dispose();

    private UsersModel Model()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(true);
        grants.Setup(g => g.HasGrantForCompanyAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(true);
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

    /// <summary>UserA (DeskA, Molecule 1, job type 5) with no future rows at all, holding the given account type.</summary>
    private async Task SeedAsync(AccountType accountType, bool switchOn = true)
    {
        if (!switchOn)
        {
            _kit.Dispose();
            _kit = new FxBroadcastKit(switchOn: false);
        }
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var user = await _kit.Db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == W.UserA);
        user.AccountType = accountType;
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
    }

    private static readonly string[] ShiftRosterGroups = { "shifts-1-5", "shifts-1-0", "chores-1", "overview-1" };

    [Fact]
    public async Task StandardToGroupUser_WithNoFutureRows_AnnouncesTheRosterChange()
    {
        await SeedAsync(AccountType.Standard);

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.GroupUser);

        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(ShiftRosterGroups, "the person leaves the Shifts roster (their row, their desk's Overview)");
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction && a.Event.UserId == W.UserA);
        _kit.Hub.Chore.Should().ContainSingle("a Group user is not a chore roster entry either").Which.Group.Should().Be("chores-1");
    }

    [Fact]
    public async Task GroupUserToStandard_AnnouncesTheRosterChange()
    {
        await SeedAsync(AccountType.GroupUser);

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.Standard);

        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(ShiftRosterGroups);
        _kit.Hub.Chore.Should().ContainSingle().Which.Group.Should().Be("chores-1");
    }

    [Fact]
    public async Task StandardToMil_ChangesTheChoresRosterOnly()
    {
        await SeedAsync(AccountType.Standard);

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.Mil);

        _kit.Hub.Chore.Should().ContainSingle().Which.Group.Should().Be("chores-1");
        _kit.Hub.Assignment.Should().BeEmpty("a Mil user stays on the Shifts calendar");
    }

    [Fact]
    public async Task MilToGroupUser_ChangesTheShiftsRoster_NotTheChoresRoster()
    {
        await SeedAsync(AccountType.Mil);

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.GroupUser);

        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(ShiftRosterGroups);
        _kit.Hub.Chore.Should().BeEmpty("a Mil user was never a chore roster entry");
    }

    [Fact]
    public async Task SwitchOff_StillAnnouncesTheRosterChange_ToTheirOwnCalendarsOnly()
    {
        await SeedAsync(AccountType.Standard, switchOn: false);

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.GroupUser);

        _kit.Hub.Assignment.Select(a => a.Group).Should().BeEquivalentTo(GroupsShifts15Shifts10,
            "the Overview overlay waits for the switch (R159); the Shifts rows do not");
        _kit.Hub.Chore.Should().ContainSingle().Which.Group.Should().Be("chores-1");
    }

    [Fact]
    public async Task NoChange_AnnouncesNothing()
    {
        await SeedAsync(AccountType.Mil);

        await Model().OnPostAccountTypeAsync(W.UserA, (int)AccountType.Mil);

        _kit.Hub.Attempts.Should().Be(0);
    }
}
