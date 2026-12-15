using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Api;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-23 (O9a): the audit row of an action names the people, the shift and the desks it mentions, at write time, as
/// "name (id)". Before, the owner read "Assigned user 662 to shift instance 126" and could not tell who or what that was.
///
/// One case per central service site, on a real SQLite database with the real services; the audit service is a recorder
/// (<see cref="AuditRecorder"/>) so the exact text and the structured subject are pinned. The call sites that are pages are
/// held by <c>AuditDescriptionsNoBareIdsSourceTests</c>.
/// </summary>
public sealed class AuditDescriptionsNameSubjectsTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly AuditRecorder _audit = new();

    public AuditDescriptionsNameSubjectsTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private sealed record World(Project Project, Area Area, Molecule Molecule, Company Company, AppUser Person, AppUser Manager);

    private async Task<World> SeedAsync(string personName = "Talia Katz", string managerName = "Dana Manager")
    {
        var project = new Project { Name = "P", DisplayName = "P" }; _db.Projects.Add(project); await _db.SaveChangesAsync();
        var area = new Area { ProjectId = project.Id, Name = "A", DisplayName = "A" }; _db.Areas.Add(area); await _db.SaveChangesAsync();
        var molecule = new Molecule { AreaId = area.Id, Name = "Mol", DisplayName = "North Molecule", Type = MoleculeType.Workforce };
        _db.Molecules.Add(molecule); await _db.SaveChangesAsync();
        var company = new Company { MoleculeId = molecule.Id, Name = "Co", DisplayName = "Alpha Desk" };
        _db.Companies.Add(company); await _db.SaveChangesAsync();
        var person = new AppUser { CompanyId = company.Id, Email = "talia@test.com", DisplayName = personName, IsActive = true,
            PasswordHash = Array.Empty<byte>(), PasswordSalt = Array.Empty<byte>() };
        var manager = new AppUser { CompanyId = company.Id, Email = "dana@test.com", DisplayName = managerName, IsActive = true,
            PasswordHash = Array.Empty<byte>(), PasswordSalt = Array.Empty<byte>() };
        _db.Users.AddRange(person, manager); await _db.SaveChangesAsync();
        return new World(project, area, molecule, company, person, manager);
    }

    // ---- ShiftAssignmentService: the central site ---------------------------------------------------------------------

    private ShiftAssignmentService AssignmentService()
    {
        var localizer = Mock.Of<IStringLocalizer<SharedResources>>();
        var hierarchy = new Mock<IHierarchySettingsService>();
        hierarchy.Setup(x => x.GetEffectiveSettingsAsync(It.IsAny<int>()))
            .ReturnsAsync(new EffectiveSettings(RestHours: 11, WeeklyCap: 48, RestHoursSource: "Area", WeeklyCapSource: "Area"));
        var config = new Mock<IConfiguration>();
        config.Setup(c => c["ApiKeyHmacSecret"]).Returns("test-hmac-secret-for-unit-tests");
        return new ShiftAssignmentService(_db, localizer, Mock.Of<ILogger<ShiftAssignmentService>>(), hierarchy.Object, _audit.Object,
            config.Object, Mock.Of<IAppConfigCacheService>(), BusyServiceMockFactory.Real(_db, config.Object, restHours: 11, weeklyCap: 48));
    }

    private async Task<ShiftInstance> SeedShiftAsync(World w)
    {
        var jobType = new JobType { AreaId = w.Area.Id, Name = "Alhut", DisplayName = "Alhut", SortOrder = 1 };
        _db.JobTypes.Add(jobType); await _db.SaveChangesAsync();
        w.Person.JobTypeId = jobType.Id; w.Manager.JobTypeId = jobType.Id;
        var shiftType = new ShiftType
        {
            Scope = ShiftScope.Molecule, MoleculeId = w.Molecule.Id, JobTypeId = jobType.Id, ShiftGroupingId = null,
            Key = ShiftType.KEY_MORNING, Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0),
        };
        _db.ShiftTypes.Add(shiftType); await _db.SaveChangesAsync();
        var instance = new ShiftInstance
        {
            CompanyId = w.Company.Id, ShiftTypeId = shiftType.Id, WorkDate = DateOnly.FromDateTime(DateTime.Today.AddDays(1)),
            Name = "Morning Shift", StaffingRequired = 2,
        };
        _db.ShiftInstances.Add(instance); await _db.SaveChangesAsync();
        return instance;
    }

    [Fact]
    public async Task AssigningAShift_NamesThePersonAndTheShift_AndSetsTheSubject()
    {
        var w = await SeedAsync();
        var instance = await SeedShiftAsync(w);

        var result = await AssignmentService().AssignShiftAsync(w.Person.Id, instance.Id, w.Manager.Id);

        result.Success.Should().BeTrue(result.ErrorKey);
        var row = _audit.Entries.Should().ContainSingle(e => e.Action == "ShiftAssigned").Subject;
        row.Description.Should().Be($"Assigned Talia Katz ({w.Person.Id}) to Morning Shift {instance.WorkDate:yyyy-MM-dd} ({instance.Id})");
        row.SubjectUserId.Should().Be(w.Person.Id, "the history of this person finds the row by id");
        row.ActorId.Should().Be(w.Manager.Id);
        row.EntityType.Should().Be("ShiftAssignment");
        row.Details.Should().Contain("\"userId\":" + w.Person.Id, "the structured details are unchanged");
    }

    [Fact]
    public async Task UnassigningAShift_NamesThePersonAndTheShift_AndSetsTheSubject()
    {
        var w = await SeedAsync();
        var instance = await SeedShiftAsync(w);
        var service = AssignmentService();
        (await service.AssignShiftAsync(w.Person.Id, instance.Id, w.Manager.Id)).Success.Should().BeTrue();
        _audit.Entries.Clear();

        var removed = await service.UnassignShiftAsync(w.Person.Id, instance.Id, w.Manager.Id, "test reason");

        removed.Should().BeTrue();
        var row = _audit.Entries.Should().ContainSingle(e => e.Action == "ShiftUnassigned").Subject;
        row.Description.Should().Be($"Unassigned Talia Katz ({w.Person.Id}) from Morning Shift {instance.WorkDate:yyyy-MM-dd} ({instance.Id})");
        row.SubjectUserId.Should().Be(w.Person.Id);
        row.ActorId.Should().Be(w.Manager.Id);
    }

    [Fact]
    public async Task AssigningAShift_OfAPersonWhoseNameHasLineBreaks_StaysOneLine()
    {
        var w = await SeedAsync(personName: "Talia\r\nKatz");
        var instance = await SeedShiftAsync(w);

        (await AssignmentService().AssignShiftAsync(w.Person.Id, instance.Id, w.Manager.Id)).Success.Should().BeTrue();

        _audit.Entries.Single(e => e.Action == "ShiftAssigned").Description.Should().StartWith("Assigned Talia Katz (")
            .And.NotContain("\n").And.NotContain("\r");
    }

    // ---- UserCompanyTransferService / CompanyMoleculeTransferService: desks by name ------------------------------------

    private static Mock<IConcurrencyService> Concurrency()
    {
        var concurrency = new Mock<IConcurrencyService>();
        concurrency.Setup(c => c.SaveWithConcurrencyHandlingAsync(It.IsAny<Func<Task<int>>>(), It.IsAny<string>(), It.IsAny<int?>()))
            .Returns<Func<Task<int>>, string, int?>(async (save, _, __) => { await save(); return new ConcurrencySaveResult(true); });
        return concurrency;
    }

    private static Mock<IGrantService> Grants()
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.BuildRoleTemplateScopeAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>())).ReturnsAsync(new GrantScope(CompanyId: 1));
        grants.Setup(g => g.AssignRoleTemplateGrantsAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<GrantScope>(), It.IsAny<int?>())).ReturnsAsync(1);
        return grants;
    }

    [Fact]
    public async Task MovingAUserToAnotherDesk_NamesThePersonAndBothDesks_OnBothRows()
    {
        var w = await SeedAsync();
        var dest = new Company { MoleculeId = w.Molecule.Id, Name = "Be", DisplayName = "Beta Desk" };
        _db.Companies.Add(dest); await _db.SaveChangesAsync();
        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.WebRootPath).Returns(Path.Combine(Path.GetTempPath(), "pts7_" + Guid.NewGuid()));
        var service = new UserCompanyTransferService(_db, Grants().Object, Concurrency().Object, _audit.Object, env.Object,
            NullLogger<UserCompanyTransferService>.Instance);

        var result = await service.MoveUserToCompanyAsync(w.Person.Id, dest.Id, actingAdminId: w.Manager.Id);

        result.Success.Should().BeTrue(result.ErrorKey);
        var out_ = _audit.Entries.Should().ContainSingle(e => e.Action == "UserMovedOut").Subject;
        out_.Description.Should().Be($"User Talia Katz ({w.Person.Id}) moved to company Beta Desk ({dest.Id})");
        out_.CompanyId.Should().Be(w.Company.Id, "the row stays on the OLD desk, as before");
        var in_ = _audit.Entries.Should().ContainSingle(e => e.Action == "UserMovedIn").Subject;
        in_.Description.Should().Be($"User Talia Katz ({w.Person.Id}) moved from company Alpha Desk ({w.Company.Id})");
        in_.CompanyId.Should().Be(dest.Id, "the row stays on the NEW desk, as before");
        _audit.Entries.Should().OnlyContain(e => e.EntityType == "User" && e.EntityId == w.Person.Id && e.ActorId == w.Manager.Id);
    }

    [Fact]
    public async Task MovingADeskToAnotherMolecule_NamesTheDeskAndBothMolecules()
    {
        var w = await SeedAsync();
        var target = new Molecule { AreaId = w.Area.Id, Name = "Tg", DisplayName = "South Molecule", Type = MoleculeType.Workforce };
        _db.Molecules.Add(target); await _db.SaveChangesAsync();
        var service = new CompanyMoleculeTransferService(_db, Grants().Object, Concurrency().Object, _audit.Object,
            NullLogger<CompanyMoleculeTransferService>.Instance);

        var result = await service.MoveCompanyToMoleculeAsync(w.Company.Id, target.Id, actingAdminId: w.Manager.Id);

        result.Success.Should().BeTrue(result.ErrorKey);
        var row = _audit.Entries.Should().ContainSingle(e => e.Action == "CompanyMovedMolecule").Subject;
        row.Description.Should().Be($"Company Alpha Desk ({w.Company.Id}) moved from molecule North Molecule ({w.Molecule.Id}) to South Molecule ({target.Id})");
        row.CompanyId.Should().Be(w.Company.Id);
        row.EntityType.Should().Be("Company");
        row.EntityId.Should().Be(w.Company.Id);
    }

    // ---- VacationApprovalService: manual time-off on the calendar ------------------------------------------------------

    [Fact]
    public async Task EnteringTimeOffOnTheCalendar_NamesTheTargetAndTheActor_AndSetsTheSubject()
    {
        var w = await SeedAsync();
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(w.Manager.Id, It.IsAny<int>())).ReturnsAsync(true);
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(s => s.IsEnabledAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync(false);
        var membership = new Mock<ICompanyMembershipService>();
        membership.Setup(m => m.IsMemberAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string name) => new LocalizedString(name, name));
        var service = new VacationApprovalService(_db, grants.Object, Mock.Of<ILogger<VacationApprovalService>>(),
            Mock.Of<INotificationService>(), Mock.Of<ITraineeService>(), Mock.Of<IHomeMaterialiserService>(), _audit.Object,
            localizer.Object, flags.Object, membership.Object);
        var day = new DateOnly(2026, 8, 3);

        var (success, requestId, errorKey) = await service.CreateApprovedManualTimeOffAsync(w.Person.Id, TimeOffType.Vacation, day, day, null, w.Manager.Id);

        success.Should().BeTrue(errorKey);
        var row = _audit.Entries.Should().ContainSingle(e => e.Action == "TimeOffEnteredOnCalendar").Subject;
        row.Description.Should().Be($"Manual Vacation for Talia Katz ({w.Person.Id}) on 2026-08-03..2026-08-03 by Dana Manager ({w.Manager.Id})");
        row.SubjectUserId.Should().Be(w.Person.Id);
        row.EntityId.Should().Be(requestId);
    }
}
