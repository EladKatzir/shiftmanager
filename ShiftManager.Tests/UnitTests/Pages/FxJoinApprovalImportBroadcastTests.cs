using System.Globalization;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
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
/// FX-2 round 3 (review M-9): the three Admin Users writers that bring NEW PEOPLE onto a desk - approving one join request, approving a
/// batch of them, importing a CSV - were wired in round 2 but never exercised. A new person is a new row of their desk's Shifts
/// calendars (and of the Chores / Overview rosters): one announcement per desk after the commit - never one per person - and nothing when
/// the request was refused. The real <see cref="UsersModel"/> over the real SQLite world and the recording hub.
/// </summary>
public sealed class FxJoinApprovalImportBroadcastTests : IDisposable
{
    private static readonly string[] GroupsShifts15Shifts10Chores1Overview1 = { "shifts-1-5", "shifts-1-0", "chores-1", "overview-1" };
    private static readonly string[] GroupsShifts15Shifts16Chores1 = { "shifts-1-5", "shifts-1-6", "chores-1" };

    private readonly FxBroadcastKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private UsersModel Model(Action<HttpContext>? configureHttp = null, int actor = W.Admin)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(true);
        grants.Setup(g => g.HasGrantForCompanyAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(true);
        grants.Setup(g => g.HasGrantWithScopeAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>(),
            It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        grants.Setup(g => g.GetAccessibleCompanyIdsForGrantAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new List<int> { W.DeskA, W.DeskB });
        grants.Setup(g => g.BuildRoleTemplateScopeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new GrantScope(CompanyId: W.DeskA));
        grants.Setup(g => g.AssignRoleTemplateGrantsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>(), It.IsAny<int?>())).ReturnsAsync(1);
        var directors = new Mock<IDirectorService>();
        directors.Setup(d => d.CanAssignRoleAsync(It.IsAny<UserRole>())).ReturnsAsync(true);
        var jobTypes = new Mock<IJobTypeService>();
        jobTypes.Setup(j => j.GetAllJobTypesWithAreaAsync()).ReturnsAsync(new List<JobType>());
        var company = new Mock<ICompanyContext>();
        company.Setup(c => c.GetCompanyIdOrThrow()).Returns(W.DeskA);
        var concurrency = new Mock<IConcurrencyService>();
        concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, _) => { await save(); return new ConcurrencySaveResult(true); });
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));
        var model = new UsersModel(
            loc.Object, _kit.Db, NullLogger<UsersModel>.Instance, company.Object, directors.Object,
            Mock.Of<ITraineeService>(), Mock.Of<IAuditLogService>(), Mock.Of<IMailService>(), Mock.Of<INotificationService>(),
            grants.Object, Mock.Of<IRoleService>(), jobTypes.Object, concurrency.Object, Mock.Of<ITenantResolver>(),
            Mock.Of<IHierarchyService>(), Mock.Of<IUserCompanyTransferService>(), Mock.Of<IShiftCategoryService>(),
            Mock.Of<ICompanyMembershipService>(), new ChoreCategoryService(_kit.Db),
            _kit.Chores, _kit.Shifts, _kit.OnCall);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, actor.ToString(CultureInfo.InvariantCulture)) }, "fx2-test"))
        };
        configureHttp?.Invoke(http);
        model.PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private async Task<int> JoinRequestAsync(int companyId, int? jobTypeId, string email, JoinRequestStatus status = JoinRequestStatus.Pending)
    {
        var request = new UserJoinRequest
        {
            CompanyId = companyId,
            JobTypeId = jobTypeId,
            Email = email,
            DisplayName = email,
            RequestedRole = UserRole.Employee,
            Status = status,
            PasswordHash = new byte[] { 1 },
            PasswordSalt = new byte[] { 2 }
        };
        _kit.Db.UserJoinRequests.Add(request);
        await _kit.Db.SaveChangesAsync();
        _kit.Db.ChangeTracker.Clear();
        return request.Id;
    }

    private IEnumerable<string> Groups => _kit.Hub.Assignment.Select(a => a.Group);

    // ---- one join request -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ApprovingAJoinRequest_AnnouncesTheNewPersonsRow_AfterTheCommit()
    {
        var request = await JoinRequestAsync(W.DeskA, 5, "new.person@fx2.test");

        var result = await Model().OnPostApproveJoinRequestAsync(request);

        result.Should().BeOfType<RedirectToPageResult>();
        var created = await _kit.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Email == "new.person@fx2.test");
        Groups.Should().BeEquivalentTo(GroupsShifts15Shifts10Chores1Overview1);
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction && a.Event.UserId == created.Id);
    }

    [Fact]
    public async Task ARefusedJoinApproval_AnnouncesNothing()
    {
        var approved = await JoinRequestAsync(W.DeskA, 5, "already@fx2.test", JoinRequestStatus.Approved);
        var duplicate = await JoinRequestAsync(W.DeskA, 5, "user-a@fx2.test");
        _kit.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.UserA).Email = "user-a@fx2.test";
        await _kit.Db.SaveChangesAsync();

        await Model().OnPostApproveJoinRequestAsync(approved);     // already reviewed
        await Model().OnPostApproveJoinRequestAsync(duplicate);    // e-mail already a user
        await Model().OnPostApproveJoinRequestAsync(98765);        // unknown
        await Model().OnPostApproveJoinRequestAsync(-1);           // invalid

        _kit.Hub.Attempts.Should().Be(0);
    }

    // ---- a batch -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ABatchApproval_IsOneRefreshPerDesk_NotOnePerPerson()
    {
        var a1 = await JoinRequestAsync(W.DeskA, 5, "a1@fx2.test");
        var a2 = await JoinRequestAsync(W.DeskA, 6, "a2@fx2.test");
        var b1 = await JoinRequestAsync(W.DeskB, 5, "b1@fx2.test");
        var model = Model(http => http.Request.Form = new FormCollection(new Dictionary<string, StringValues>()));
        model.SelectedRequests = new List<int> { a1, a2, b1 };

        var result = await model.OnPostBatchApproveJoinRequestsAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await _kit.Db.Users.IgnoreQueryFilters().CountAsync(u => u.Email.EndsWith("@fx2.test"))).Should().Be(3);
        Groups.Count(g => g == "overview-1").Should().Be(1, "two people of DeskA, one event");
        Groups.Count(g => g == "overview-2").Should().Be(1);
        Groups.Count(g => g == "shifts-1-0").Should().Be(2, "once per desk that gained people (DeskA, DeskB of one molecule), not once per person");
        Groups.Should().Contain(GroupsShifts15Shifts16Chores1);
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task ABatchWhereNothingIsApproved_AnnouncesNothing()
    {
        var done = await JoinRequestAsync(W.DeskA, 5, "done@fx2.test", JoinRequestStatus.Approved);
        var model = Model(http => http.Request.Form = new FormCollection(new Dictionary<string, StringValues>()));
        model.SelectedRequests = new List<int> { done, 98765 };

        await model.OnPostBatchApproveJoinRequestsAsync();

        _kit.Hub.Attempts.Should().Be(0);
    }

    // ---- a CSV import ------------------------------------------------------------------------------------------------

    private static FormFile Csv(string content, string name = "people.csv")
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "BulkImportFile", name);
    }

    /// <summary>
    /// The import handler first re-runs the page's view-model load (<c>OnGetAsync</c>: roughly forty reads that have nothing to do with
    /// the write). An actor that is no row of the database ends that load at its first line, so the import itself is what runs.
    /// </summary>
    private const int ActorWithoutARow = 987654;

    [Fact]
    public async Task ABulkImport_IsOneRefreshForTheDesk_NotOnePerPerson()
    {
        var model = Model(actor: ActorWithoutARow);
        model.BulkImportFile = Csv("Email,DisplayName,Password,Role\n" +
            "imp1@fx2.test,Imp One,fx2-import-pass-0001,Employee\n" +
            "imp2@fx2.test,Imp Two,fx2-import-pass-0002,Employee\n" +
            "imp3@fx2.test,Imp Three,fx2-import-pass-0003,Employee\n");

        await model.OnPostBulkImportAsync();

        (await _kit.Db.Users.IgnoreQueryFilters().CountAsync(u => u.Email.StartsWith("imp"))).Should().Be(3);
        Groups.Count(g => g == "overview-1").Should().Be(1, "three people, one announcement of the desk");
        Groups.Count(g => g == "shifts-1-0").Should().Be(1);
        _kit.Hub.Assignment.Should().OnlyContain(a => !a.InTransaction);
    }

    [Fact]
    public async Task AnImportThatCreatesNobody_AnnouncesNothing()
    {
        var model = Model(actor: ActorWithoutARow);
        model.BulkImportFile = Csv("Email,DisplayName,Password,Role\n" +
            "bad-email,No At,fx2-import-pass-0001,Employee\n" +
            "short@fx2.test,Short Pass,tiny,Employee\n");

        await model.OnPostBulkImportAsync();

        (await _kit.Db.Users.IgnoreQueryFilters().CountAsync(u => u.Email.EndsWith("@fx2.test"))).Should().Be(0);
        _kit.Hub.Attempts.Should().Be(0);
    }
}
