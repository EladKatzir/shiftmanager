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
/// FX-2 round 2: ROSTER-only changes of the Admin Users page - who is a row of which calendar, with no shift, chore or duty row touched.
/// "Participates in shifts / chores" without deleting anything, a job-type change, the chore categories (they group the Chores
/// calendar's rows) and a new person. Every Shifts / Chores / Overview page already re-renders its roster on the events it handles
/// (<c>AssignmentChanged</c>), so no client change is needed: the page announces the person's row (the Shifts calendars they are a row of,
/// the Chores calendar of their molecule, their desk's Overview), one event per group, after the commit.
/// </summary>
public sealed class FxRosterBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts10Chores1Overview1 = { "shifts-1-0", "chores-1", "overview-1" };

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private UsersModel Model(Mock<IJobTypeService>? jobTypes = null)
    {
        jobTypes ??= new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetAllJobTypesWithAreaAsync()).ReturnsAsync(new List<JobType>());
        var roles = new Mock<IRoleService>();
        roles.Setup(r => r.GetAssignableRoleTemplatesAsync()).ReturnsAsync(new List<RoleTemplate>());
        roles.Setup(r => r.GetRoleTemplateByKeyAsync(It.IsAny<string>())).ReturnsAsync((RoleTemplate?)null);
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(true);
        grants.Setup(g => g.HasGrantForCompanyAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(true);
        grants.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(new List<int> { W.DeskA });
        var concurrency = new Mock<IConcurrencyService>();
        concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        var director = new Mock<IDirectorService>();
        director.Setup(d => d.CanAssignRoleAsync(It.IsAny<UserRole>())).ReturnsAsync(true);

        var model = new UsersModel(
            loc.Object, _kit.Db, NullLogger<UsersModel>.Instance, Mock.Of<ICompanyContext>(), director.Object,
            Mock.Of<ITraineeService>(), Mock.Of<IAuditLogService>(), Mock.Of<IMailService>(), Mock.Of<INotificationService>(),
            grants.Object, roles.Object, jobTypes.Object, concurrency.Object, Mock.Of<ITenantResolver>(),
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

    private void AssertEveryGroupOnce(params string[] expected)
    {
        var groups = _kit.Hub.Assignment.Select(a => a.Group).ToList();
        groups.Should().OnlyHaveUniqueItems();
        groups.Should().BeEquivalentTo(expected);
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction && a.Event.UserId == W.UserA);
        _kit.Hub.ChoreCalendars.Should().BeEmpty();
        _kit.Hub.OnCall.Should().BeEmpty();
    }

    [Fact]
    public async Task DoesShifts_Off_WithoutDeleting_AnnouncesThePersonsRow()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await Model().OnPostDoesShiftsAsync(W.UserA, doesShifts: false);

        AssertEveryGroupOnce("shifts-1-5", "shifts-1-0", "chores-1", "overview-1");
    }

    [Fact]
    public async Task DoesShifts_On_AnnouncesThePersonsRow()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await Model().OnPostDoesShiftsAsync(W.UserA, doesShifts: true);

        AssertEveryGroupOnce("shifts-1-5", "shifts-1-0", "chores-1", "overview-1");
    }

    private void AssertOnlyTheChoresCalendar()
    {
        var sent = _kit.Hub.ChoreCalendars.Should().ContainSingle().Subject;
        sent.Group.Should().Be("chores-1");
        sent.InTransaction.Should().BeFalse();
        sent.Event.ChoreId.Should().Be(0);
        sent.Event.UserId.Should().BeNull("a person-less event: no overlay is sent to the Shifts calendars");
        _kit.Hub.Total.Should().Be(1, "the Chores calendar is the only one whose rows changed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DoesChores_Toggled_WithoutDeleting_RedrawsOnlyTheChoresCalendar(bool doesChores)
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await Model().OnPostDoesChoresAsync(W.UserA, doesChores);

        AssertOnlyTheChoresCalendar();
    }

    [Fact]
    public async Task JobTypeChange_AnnouncesTheOldAndTheNewJobTypeCalendars_AndTheOverlays_OncePerGroup()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetJobTypeAsync(6)).ReturnsAsync(new JobType { Id = 6, Name = "Six", DisplayName = "Six" });
        jobTypes.Setup(j => j.ValidateJobTypeForUserAsync(W.UserA, 6)).ReturnsAsync(JobTypeValidationResult.Valid);

        await Model(jobTypes).OnPostJobTypeAsync(W.UserA, 6);

        AssertEveryGroupOnce("shifts-1-5", "shifts-1-6", "shifts-1-0", "chores-1", "overview-1");
    }

    [Fact]
    public async Task ChoreCategories_Changed_RedrawsOnlyTheChoresCalendar()
    {
        await _kit.SetJobTypeAsync(W.UserA, 5);

        await Model().OnPostUserChoreCategoriesAsync(new UsersModel.UserChoreCategoriesRequest { UserId = W.UserA, CategoryIds = new List<int>() });

        AssertOnlyTheChoresCalendar();
    }

    [Fact]
    public async Task ARefusedChange_AnnouncesNothing()
    {
        // an unknown person: the handler answers with an error and writes nothing
        await Model().OnPostDoesShiftsAsync(9999, doesShifts: false);
        await Model().OnPostDoesChoresAsync(9999, doesChores: false);

        _kit.Hub.Total.Should().Be(0);
    }

    [Fact]
    public async Task ANewPerson_AnnouncesTheirRow()
    {
        var model = Model();
        model.NewEmail = "new.person@test.local";
        model.NewDisplayName = "New Person";
        model.NewPassword = "Aa1!aaaaaa";
        model.NewRole = "Employee";
        model.NewUserCompanyId = W.DeskA;
        model.NewJobTypeId = null;

        await model.OnPostAddAsync();

        var created = await _kit.Db.Users.IgnoreQueryFilters().SingleAsync(u => u.Email == "new.person@test.local");
        var groups = _kit.Hub.Assignment.Select(a => a.Group).ToList();
        groups.Should().OnlyHaveUniqueItems();
        groups.Should().BeEquivalentTo(GroupsShifts10Chores1Overview1);
        _kit.Hub.Assignment.Should().OnlyContain(a => a.Event.UserId == created.Id && !a.InTransaction);
    }
}
