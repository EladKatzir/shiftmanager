using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Requests.Swaps;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-23 review M-1: filing a swap names the target person in its audit row from the user the page ALREADY loaded to validate the
/// target; it does not read the same person a second time.
/// </summary>
public sealed class SwapCreateAuditNameTests : IAsyncLifetime
{
    private const int Requester = 10;
    private const int Target = 14;

    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;
    private AnnotationQueryCounter _counter = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await _connection.OpenAsync();
        _counter = new AnnotationQueryCounter();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).AddInterceptors(_counter).Options;
        _db = new AppDbContext(options, new AuditPagesWorld.TestTenant { Id = 1 });
        await _db.Database.EnsureCreatedAsync();
        _db.Users.AddRange(
            new AppUser { Id = Requester, Email = "alef@test", DisplayName = "Alef Requester", CompanyId = 1, IsActive = true },
            new AppUser { Id = Target, Email = "dalet@test", DisplayName = "Dalet Target", CompanyId = 1, IsActive = true });
        _db.ShiftTypes.Add(new ShiftType { Id = 5, Key = ShiftType.KEY_NIGHT, Start = new TimeOnly(22, 0), End = new TimeOnly(6, 0), MoleculeId = 1, CompanyId = 1 });
        _db.ShiftInstances.Add(new ShiftInstance { Id = 100, CompanyId = 1, ShiftTypeId = 5, WorkDate = new DateOnly(2026, 12, 15), Name = "Night", StaffingRequired = 1 });
        _db.ShiftAssignments.Add(new ShiftAssignment { Id = 700, CompanyId = 1, ShiftInstanceId = 100, UserId = Requester });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task TheTargetIsNamedFromTheLoadedUser_WithoutASecondRead()
    {
        var audit = new AuditRecorder();
        var company = new Mock<ICompanyContext>();
        company.Setup(c => c.GetCompanyIdOrThrow()).Returns(1);
        company.Setup(c => c.CompanyId).Returns(1);
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(true);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var model = new CreateModel(localizer.Object, _db, company.Object, grants.Object, audit.Object,
            BusyServiceMockFactory.NoOp(), Mock.Of<INotificationService>(), Mock.Of<ICompanyLocalizationService>(), Mock.Of<ITenantResolver>())
        {
            SelectedAssignmentId = 700,
            ToUserId = Target
        };
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Requester.ToString()) }, "m1"))
            }
        };
        _counter.Reset();

        await model.OnPostAsync();

        var row = audit.Entries.Should().ContainSingle().Subject;
        row.Action.Should().Be("SwapRequestCreated");
        row.Description.Should().Be("Created swap request for assignment 700 to Dalet Target (14) (warnings: 0)");
        // The page reads user 14 once (the target check), the requester once (the notification text); the audit text adds no read.
        _counter.CountFor("Users").Should().Be(ExpectedUserReads);
    }

    private const int ExpectedUserReads = 2;
}
