using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-22 (PD-8): the structured entry point of the audit service. <see cref="AuditEntry"/> carries the new
/// <c>SubjectUserId</c> (the person an action is ABOUT, so a history can be found by id instead of by description text) and
/// an optional explicit company; the three new overloads write it with the current user, an explicit user, or the system as
/// the actor. They follow the same flush rule as the pre-existing methods (pinned in
/// <see cref="AuditLogServiceFlushRuleTests"/>) and the same fail-open rule.
/// </summary>
public sealed class AuditLogServiceEntryTests : IAsyncLifetime
{
    private const int DeskA = 1, DeskB = 2;
    private const int Actor = 7;       // signed in, desk A
    private const int Colleague = 8;   // desk B
    private const int Subject = 12;    // the person the actions are about, desk A

    private readonly StubTenant _tenant = new() { Tenant = DeskA };
    private SqliteDbContextFixture _fx = null!;

    public async Task InitializeAsync()
    {
        _fx = await SqliteDbContextFixture.CreateAsync(_tenant);
        var db = _fx.Db;
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = DeskA, Name = "A", Slug = "a", DisplayName = "A", MoleculeId = 1 },
            new Company { Id = DeskB, Name = "B", Slug = "b", DisplayName = "B", MoleculeId = 1 });
        db.Users.AddRange(
            new AppUser { Id = Actor, Email = "actor@test", DisplayName = "Actor Name", CompanyId = DeskA, IsActive = true },
            new AppUser { Id = Colleague, Email = "colleague@test", DisplayName = "Colleague Name", CompanyId = DeskB, IsActive = true },
            new AppUser { Id = Subject, Email = "subject@test", DisplayName = "Subject Name", CompanyId = DeskA, IsActive = true });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _fx.DisposeAsync();

    private AuditLogService NewService(AppDbContext db, bool authenticated = true, bool withHttpContext = true)
    {
        var accessor = new HttpContextAccessor();
        if (withHttpContext)
        {
            var http = new DefaultHttpContext();
            if (authenticated)
                http.User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.NameIdentifier, Actor.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"));
            accessor.HttpContext = http;
        }
        return new AuditLogService(db, _tenant, accessor, NullLogger<AuditLogService>.Instance);
    }

    private async Task<List<AuditLog>> AuditRowsAsync()
    {
        await using var ctx = _fx.CreateContext();
        return await ctx.AuditLogs.IgnoreQueryFilters().AsNoTracking().OrderBy(a => a.Id).ToListAsync();
    }

    private async Task<List<string>> ConfigKeysAsync()
    {
        await using var ctx = _fx.CreateContext();
        return await ctx.Configs.IgnoreQueryFilters().AsNoTracking().OrderBy(c => c.Key).Select(c => c.Key).ToListAsync();
    }

    // ---- the record ------------------------------------------------------------------------------------------------

    [Fact]
    public void AuditEntry_OptionalPartsDefaultToNull()
    {
        var entry = new AuditEntry("Act", "Ent", 5, "desc");

        entry.Should().Be(new AuditEntry("Act", "Ent", 5, "desc", null, null, null));
        entry.Details.Should().BeNull();
        entry.SubjectUserId.Should().BeNull();
        entry.CompanyId.Should().BeNull();
    }

    // ---- LogAsync(AuditEntry): the current user is the actor -------------------------------------------------------

    [Fact]
    public async Task LogAsync_Entry_WritesTheStructuredSubject_WithTheCurrentUserAsActorAndTheTenantAsCompany()
    {
        var svc = NewService(_fx.Db);

        await svc.LogAsync(new AuditEntry("ShiftAssigned", "ShiftAssignment", 44, "Assigned Subject Name (12) to a shift",
            Details: "{\"x\":1}", SubjectUserId: Subject));

        var row = (await AuditRowsAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("ShiftAssigned");
        row.EntityType.Should().Be("ShiftAssignment");
        row.EntityId.Should().Be(44);
        row.Description.Should().Be("Assigned Subject Name (12) to a shift");
        row.Details.Should().Be("{\"x\":1}");
        row.SubjectUserId.Should().Be(Subject);
        row.UserId.Should().Be(Actor);
        row.UserDisplayName.Should().Be("Actor Name");
        row.UserEmail.Should().Be("actor@test");
        row.CompanyId.Should().Be(DeskA, "no explicit company: the viewed desk, as before");
    }

    [Fact]
    public async Task LogAsync_Entry_ExplicitCompanyWinsOverTheTenant()
    {
        var svc = NewService(_fx.Db);

        await svc.LogAsync(new AuditEntry("Act", "Ent", null, "d", CompanyId: DeskB));

        (await AuditRowsAsync()).Should().ContainSingle().Which.CompanyId.Should().Be(DeskB);
    }

    [Fact]
    public async Task LogAsync_Entry_WithoutAnAuthenticatedUser_WritesNothing()
    {
        var svc = NewService(_fx.Db, authenticated: false);

        await svc.LogAsync(new AuditEntry("Act", "Ent", null, "d"));

        (await AuditRowsAsync()).Should().BeEmpty("same rule as the pre-existing LogAsync");
    }

    // ---- LogUserActionAsync(userId, AuditEntry): an explicit actor -------------------------------------------------

    [Fact]
    public async Task LogUserActionAsync_Entry_NamesTheExplicitActor_EvenFromAnotherDesk()
    {
        var svc = NewService(_fx.Db);

        await svc.LogUserActionAsync(Colleague, new AuditEntry("Act", "Ent", 1, "d", SubjectUserId: Subject, CompanyId: DeskA));

        var row = (await AuditRowsAsync()).Should().ContainSingle().Subject;
        row.UserId.Should().Be(Colleague);
        row.UserDisplayName.Should().Be("Colleague Name");
        row.SubjectUserId.Should().Be(Subject);
        row.CompanyId.Should().Be(DeskA);
    }

    // ---- LogSystemActionAsync(AuditEntry): no user, works without any HTTP context ---------------------------------

    [Fact]
    public async Task LogSystemActionAsync_Entry_WritesASystemRow_UnderTheExplicitCompany_WithoutAnHttpContext()
    {
        var svc = NewService(_fx.Db, withHttpContext: false); // a background job: no request at all

        await svc.LogSystemActionAsync(new AuditEntry("HousekeepingRun", "Housekeeping", null, "counts", Details: "{}",
            SubjectUserId: Subject, CompanyId: DeskB));

        var row = (await AuditRowsAsync()).Should().ContainSingle().Subject;
        row.UserId.Should().BeNull();
        row.UserEmail.Should().Be("System");
        row.UserDisplayName.Should().Be("System");
        row.IpAddress.Should().Be("System");
        row.UserAgent.Should().Be("System");
        row.CompanyId.Should().Be(DeskB);
        row.SubjectUserId.Should().Be(Subject);
        row.Action.Should().Be("HousekeepingRun");
    }

    // ---- the flush rule applies to the three entry points too ------------------------------------------------------

    public static IEnumerable<object[]> EveryEntryWriter()
    {
        yield return new object[] { "LogAsync(entry)", (Func<IAuditLogService, Task>)(s => s.LogAsync(new AuditEntry("Act", "Ent", 1, "d", SubjectUserId: Subject))) };
        yield return new object[] { "LogUserActionAsync(user, entry)", (Func<IAuditLogService, Task>)(s => s.LogUserActionAsync(Actor, new AuditEntry("Act", "Ent", 1, "d", SubjectUserId: Subject))) };
        yield return new object[] { "LogSystemActionAsync(entry)", (Func<IAuditLogService, Task>)(s => s.LogSystemActionAsync(new AuditEntry("Act", "Ent", 1, "d", SubjectUserId: Subject, CompanyId: DeskA))) };
    }

    [Theory]
    [MemberData(nameof(EveryEntryWriter))]
    public async Task EntryWriters_DoNotSaveTheCallersPendingWork_AndSaveWithTheCallersSave(string writer, Func<IAuditLogService, Task> write)
    {
        var db = _fx.Db;
        var svc = NewService(db);
        db.Configs.Add(new AppConfig { CompanyId = DeskA, Key = "pending", Value = "v" });

        await write(svc);

        (await ConfigKeysAsync()).Should().BeEmpty($"{writer} must not flush the caller's work");
        (await AuditRowsAsync()).Should().BeEmpty();
        await db.SaveChangesAsync();
        (await AuditRowsAsync()).Should().ContainSingle().Which.SubjectUserId.Should().Be(Subject);
        (await ConfigKeysAsync()).Should().Equal("pending");
    }

    [Theory]
    [MemberData(nameof(EveryEntryWriter))]
    public async Task EntryWriters_WithNothingPending_SaveAtOnce(string writer, Func<IAuditLogService, Task> write)
    {
        var svc = NewService(_fx.Db);

        await write(svc);

        (await AuditRowsAsync()).Should().ContainSingle($"{writer} saves at once when nothing else is pending");
    }

    // ---- the pre-existing methods write the new column as null -----------------------------------------------------

    [Fact]
    public async Task PreExistingMethods_LeaveTheSubjectNull()
    {
        var svc = NewService(_fx.Db);

        await svc.LogAsync("Old1", "E", 1, "d");
        await svc.LogUserActionAsync(Actor, "Old2", "E", 2, "d");
        await svc.LogUserActionAsync(Actor, DeskA, "Old3", "E", 3, "d");
        await svc.LogSystemActionAsync("Old4", "E", 4, "d");

        (await AuditRowsAsync()).Should().HaveCount(4).And.OnlyContain(r => r.SubjectUserId == null);
    }

    private sealed class StubTenant : ITenantResolver
    {
        public int Tenant;
        public int GetCurrentTenantId() => Tenant;
        public void SetCurrentTenantId(int companyId) => Tenant = companyId;
        public bool HasTenant() => true;
        public int? GetDirectorSelectedMoleculeId() => null;
    }
}
