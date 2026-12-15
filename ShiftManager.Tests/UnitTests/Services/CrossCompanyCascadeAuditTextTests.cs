using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-23: the audit row the cross-company leave cascade writes for each sibling copy names the leave's owner, both desks and the
/// approver ("name (id)"), carries the owner as its subject, and gets those names from two queries made before the loop (the
/// failure of a lookup inside that audit block would be swallowed by its own try/catch, so the text is asserted here).
/// </summary>
public sealed class CrossCompanyCascadeAuditTextTests : IDisposable
{
    private const int Employee = 10;
    private const int Approver = 20;

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly AuditRecorder _audit = new();
    private readonly VacationApprovalService _service;

    public CrossCompanyCascadeAuditTextTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantWithScopeAsync(Approver, It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        var memberships = new Mock<ICompanyMembershipService>();
        memberships.Setup(m => m.GetMembershipsAsync(It.IsAny<int>())).ReturnsAsync(new List<CompanyMembership>());
        var materialiser = new Mock<IHomeMaterialiserService>();
        materialiser.Setup(m => m.SyncMaterialisedHomeRowsAsync(It.IsAny<int>())).Returns(Task.CompletedTask);
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(s => s.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(true);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string name) => new LocalizedString(name, name));

        _service = new VacationApprovalService(_db, grants.Object, new Mock<ILogger<VacationApprovalService>>().Object,
            Mock.Of<INotificationService>(), Mock.Of<ITraineeService>(), materialiser.Object, _audit.Object, localizer.Object,
            flags.Object, memberships.Object);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task EachSiblingRow_NamesTheOwnerBothDesksAndTheApprover_AndHasTheOwnerAsSubject()
    {
        _db.Companies.AddRange(
            new Company { Id = 1, Name = "Desk One", Slug = "d1", DisplayName = "Desk One", MoleculeId = 1 },
            new Company { Id = 2, Name = "Desk Two", Slug = "d2", DisplayName = "Desk Two", MoleculeId = 1 },
            new Company { Id = 3, Name = "Desk Three", Slug = "d3", DisplayName = "Desk Three", MoleculeId = 1 });
        _db.Users.AddRange(
            new AppUser { Id = Employee, Email = "e@test", CompanyId = 1, Role = UserRole.Employee, DisplayName = "Ellie Employee", IsActive = true },
            new AppUser { Id = Approver, Email = "a@test", CompanyId = 1, Role = UserRole.Manager, DisplayName = "Alma Approver", IsActive = true });
        var group = Guid.NewGuid();
        var day = new DateOnly(2026, 5, 1);
        TimeOffRequest Copy(int company) => new()
        {
            CompanyId = company, UserId = Employee, StartDate = day, EndDate = day, Type = TimeOffType.Vacation,
            Status = RequestStatus.Pending, LeaveGroupId = group
        };
        var acting = Copy(1);
        var siblingTwo = Copy(2);
        var siblingThree = Copy(3);
        _db.TimeOffRequests.AddRange(acting, siblingTwo, siblingThree);
        await _db.SaveChangesAsync();

        var (success, message) = await _service.ApproveAsync(acting.Id, Approver);

        success.Should().BeTrue(message);
        var rows = _audit.Entries.Where(e => e.Action == "TimeOffCrossCompanyForceApprove").OrderBy(e => e.EntityId).ToList();
        rows.Should().HaveCount(2, "one row per sibling copy");
        rows.Select(r => r.SubjectUserId).Should().OnlyContain(s => s == Employee);
        rows.Select(r => r.ActorId).Should().OnlyContain(a => a == Approver);
        rows[0].Description.Should().Be(
            $"Cross-company cascade force-approve: request {siblingTwo.Id} of Ellie Employee (10) on desk Desk Two (2) " +
            $"approved via the group decision on source request {acting.Id} on desk Desk One (1) by approver Alma Approver (20). LeaveGroupId {group}.");
        rows[1].Description.Should().Contain($"request {siblingThree.Id} of Ellie Employee (10) on desk Desk Three (3)")
            .And.Contain("on desk Desk One (1) by approver Alma Approver (20)");
    }
}
