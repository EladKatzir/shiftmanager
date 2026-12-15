using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-22 (owner question Q21 = A, sweep N10): the audit service never persists half of a caller's unit of work.
///
/// Before: every audit method added its row to the CALLER's scoped <see cref="AppDbContext"/> and called
/// <c>SaveChangesAsync()</c>, which also saved whatever else the caller had pending (a half-done unit of work, outside
/// the caller's own transaction/retry rule), and a failed audit save left its row tracked so that the caller's NEXT save
/// threw.
///
/// Now: if the context holds pending changes other than audit rows, the audit row is only ADDED and the caller's own
/// next <c>SaveChanges</c> persists both atomically (inside the caller's transaction if there is one); with nothing
/// else pending the row is saved at once, on the same connection/transaction as before. Fail-open stays.
///
/// A real SQLite database (not the InMemory provider) so that transactions, NOT NULL constraints and the tenant query
/// filters behave as in production. These tests use only the PRE-EXISTING service methods: the behaviour is what is
/// pinned, not the new <c>AuditEntry</c> entry point (see <c>AuditLogServiceEntryTests</c>).
/// </summary>
public sealed class AuditLogServiceFlushRuleTests : IAsyncLifetime
{
    private const int DeskA = 1, DeskB = 2;
    private const int Actor = 7;       // the signed-in user, a member of desk A
    private const int Colleague = 8;   // a user of desk B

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
            new AppUser { Id = Colleague, Email = "colleague@test", DisplayName = "Colleague Name", CompanyId = DeskB, IsActive = true });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _fx.DisposeAsync();

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private AuditLogService NewService(AppDbContext db, bool authenticated = true, ILogger<AuditLogService>? logger = null)
    {
        var http = new DefaultHttpContext();
        if (authenticated)
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, Actor.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"));
        return new AuditLogService(db, _tenant, new HttpContextAccessor { HttpContext = http }, logger ?? NullLogger<AuditLogService>.Instance);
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

    private static AppConfig Config(string key) => new() { CompanyId = DeskA, Key = key, Value = "v" };

    /// <summary>The four ways to write a row with the pre-existing API, each as (name, call).</summary>
    public static IEnumerable<object[]> EveryExistingWriter()
    {
        yield return new object[] { "LogAsync", (Func<IAuditLogService, Task>)(s => s.LogAsync("TestAction", "TestEntity", 1, "described")) };
        yield return new object[] { "LogUserActionAsync", (Func<IAuditLogService, Task>)(s => s.LogUserActionAsync(Actor, "TestAction", "TestEntity", 1, "described")) };
        yield return new object[] { "LogUserActionAsync(company)", (Func<IAuditLogService, Task>)(s => s.LogUserActionAsync(Actor, DeskA, "TestAction", "TestEntity", 1, "described")) };
        yield return new object[] { "LogSystemActionAsync", (Func<IAuditLogService, Task>)(s => s.LogSystemActionAsync("TestAction", "TestEntity", 1, "described")) };
    }

    // ---- 1. a pending business change is not flushed by the audit call ---------------------------------------------

    [Theory]
    [MemberData(nameof(EveryExistingWriter))]
    public async Task PendingBusinessChange_IsNotSavedByTheAuditCall_AndBothSaveWithTheCallersOwnSave(string writer, Func<IAuditLogService, Task> write)
    {
        var db = _fx.Db;
        var svc = NewService(db);

        db.Configs.Add(Config("k1"));
        await write(svc);

        (await ConfigKeysAsync()).Should().BeEmpty($"{writer} must not save the caller's pending work");
        (await AuditRowsAsync()).Should().BeEmpty($"{writer} only adds its row while the caller has pending work");

        await db.SaveChangesAsync();

        (await ConfigKeysAsync()).Should().Equal("k1");
        (await AuditRowsAsync()).Should().ContainSingle().Which.Action.Should().Be("TestAction");
    }

    [Fact]
    public async Task PendingModification_AndPendingDelete_AreAlsoNotFlushed()
    {
        var db = _fx.Db;
        db.Configs.AddRange(Config("keep"), Config("gone"));
        await db.SaveChangesAsync();
        var svc = NewService(db);

        var keep = await db.Configs.IgnoreQueryFilters().SingleAsync(c => c.Key == "keep");
        keep.Value = "changed";
        await svc.LogAsync("TestAction", "TestEntity", null, "modification pending");
        (await AuditRowsAsync()).Should().BeEmpty("a pending modification counts as pending work");
        await db.SaveChangesAsync();
        (await AuditRowsAsync()).Should().HaveCount(1);

        var gone = await db.Configs.IgnoreQueryFilters().SingleAsync(c => c.Key == "gone");
        db.Configs.Remove(gone);
        await svc.LogAsync("TestAction", "TestEntity", null, "delete pending");
        (await AuditRowsAsync()).Should().HaveCount(1, "a pending delete counts as pending work");
        (await ConfigKeysAsync()).Should().Contain("gone", "the delete is not saved by the audit call");
        await db.SaveChangesAsync();
        (await AuditRowsAsync()).Should().HaveCount(2);
        (await ConfigKeysAsync()).Should().Equal("keep");
    }

    // ---- 2. the caller's save throws: neither row persists ---------------------------------------------------------

    [Fact]
    public async Task CallersSaveThrows_NeitherTheBusinessRowNorTheAuditRowPersists()
    {
        var db = _fx.Db;
        var svc = NewService(db);

        db.Configs.Add(new AppConfig { CompanyId = DeskA, Key = null!, Value = "v" }); // NOT NULL violation on save
        await svc.LogAsync("TestAction", "TestEntity", 1, "described");

        var save = async () => await db.SaveChangesAsync();
        await save.Should().ThrowAsync<Exception>("the business row violates a NOT NULL constraint");

        (await ConfigKeysAsync()).Should().BeEmpty();
        (await AuditRowsAsync()).Should().BeEmpty("the audit row of an operation that did not happen must not persist");
    }

    // ---- 3. nothing pending: saved at once -------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(EveryExistingWriter))]
    public async Task NothingPending_TheAuditRowIsSavedAtOnce(string writer, Func<IAuditLogService, Task> write)
    {
        var svc = NewService(_fx.Db);

        await write(svc);

        (await AuditRowsAsync()).Should().ContainSingle($"{writer} saves its row immediately when nothing else is pending");
    }

    [Fact]
    public async Task SeveralAuditCallsWithNothingElsePending_EachSaveAtOnce()
    {
        var svc = NewService(_fx.Db);

        await svc.LogAsync("A1", "E", 1, "first");
        (await AuditRowsAsync()).Should().HaveCount(1);
        await svc.LogAsync("A2", "E", 2, "second");
        (await AuditRowsAsync()).Should().HaveCount(2);
    }

    // ---- 4. inside an explicit transaction -------------------------------------------------------------------------

    [Fact]
    public async Task InsideATransaction_WithPendingWork_RollbackTakesTheAuditRowWithTheBusinessRow()
    {
        var db = _fx.Db;
        var svc = NewService(db);

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Configs.Add(Config("in-tx"));
            await svc.LogAsync("TestAction", "TestEntity", 1, "described");
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
        }

        (await ConfigKeysAsync()).Should().BeEmpty();
        (await AuditRowsAsync()).Should().BeEmpty("the audit row was saved by the caller's save inside the transaction");
    }

    [Fact]
    public async Task InsideATransaction_WithNothingPending_TheAuditRowJoinsTheTransaction()
    {
        var db = _fx.Db;
        var svc = NewService(db);

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await svc.LogAsync("RolledBack", "TestEntity", 1, "described");
            await tx.RollbackAsync();
        }
        (await AuditRowsAsync()).Should().BeEmpty("a row saved on the caller's connection and transaction rolls back with it");
        db.ChangeTracker.Clear(); // the rolled-back row is still tracked as saved; a request would simply end here

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await svc.LogAsync("Committed", "TestEntity", 2, "described");
            await tx.CommitAsync();
        }
        (await AuditRowsAsync()).Should().ContainSingle().Which.Action.Should().Be("Committed");
    }

    // ---- 5. through the concurrency wrapper ------------------------------------------------------------------------

    [Fact]
    public async Task ThroughSaveWithConcurrencyHandling_TheAuditRowIsSavedExactlyOnce()
    {
        var db = _fx.Db;
        var svc = NewService(db);
        var concurrency = new ConcurrencyService(NullLogger<ConcurrencyService>.Instance);

        db.Configs.Add(Config("via-wrapper"));
        await svc.LogAsync("TestAction", "TestEntity", 1, "described");
        var result = await concurrency.SaveWithConcurrencyHandlingAsync(() => db.SaveChangesAsync(), "AppConfig");

        result.Success.Should().BeTrue();
        (await ConfigKeysAsync()).Should().Equal("via-wrapper");
        (await AuditRowsAsync()).Should().ContainSingle();
    }

    // ---- 6. fail-open, and a failed audit row must not poison the caller's next save -------------------------------

    [Fact]
    public async Task AFailingAuditSave_IsSwallowed_AndTheCallersNextSaveStillWorks()
    {
        var db = _fx.Db;
        var svc = NewService(db);

        // A desk that does not exist: the foreign key on AuditLogs.CompanyId rejects the row at the immediate save. It
        // must not throw into the caller (fail-open) ...
        var call = async () => await svc.LogUserActionAsync(Actor, 999, "TestAction", "TestEntity", 1, "described");
        await call.Should().NotThrowAsync();
        (await AuditRowsAsync()).Should().BeEmpty();

        // ... and the failed row must not stay tracked: the caller's own next save has to work.
        db.Configs.Add(Config("after-failure"));
        var next = async () => await db.SaveChangesAsync();
        await next.Should().NotThrowAsync("a failed audit row must not be left behind in the caller's change tracker");
        (await ConfigKeysAsync()).Should().Equal("after-failure");
        (await AuditRowsAsync()).Should().BeEmpty();
    }

    // ---- 7. who did it: the actor is named even when viewing another desk ------------------------------------------

    [Fact]
    public async Task ActorOfAnotherDesk_IsNamedInTheRow_NotShownAsDeleted()
    {
        // The viewed desk is A (tenant filter on Users = desk A); the acting user belongs to desk B (an Owner or a
        // multi-desk member acting on a desk that is not his home desk).
        var svc = NewService(_fx.Db);

        await svc.LogUserActionAsync(Colleague, DeskA, "TestAction", "TestEntity", 1, "described");

        var row = (await AuditRowsAsync()).Should().ContainSingle().Subject;
        row.UserId.Should().Be(Colleague);
        row.UserDisplayName.Should().Be("Colleague Name", "the actor exists; he is just on another desk");
        row.UserEmail.Should().Be("colleague@test");
        row.CompanyId.Should().Be(DeskA);
    }

    [Fact]
    public async Task ActorWhoNoLongerExists_StillGetsARow_WithNoUserLinkAndThePlaceholderName()
    {
        // AuditLogs.UserId has a foreign key to Users, so an actor id that is not in the table cannot be linked. The row
        // is still written (the action did happen): UserId is null, the denormalised name and e-mail carry the id.
        var db = _fx.Db;
        var svc = NewService(db);

        await svc.LogUserActionAsync(999, DeskA, "TestAction", "TestEntity", 1, "described");

        var row = (await AuditRowsAsync()).Should().ContainSingle().Subject;
        row.UserId.Should().BeNull("there is no Users row to link to");
        row.UserEmail.Should().Be("deleted-user-999");
        row.UserDisplayName.Should().Be("User #999 (deleted)");
        row.CompanyId.Should().Be(DeskA);
        db.ChangeTracker.Entries<AuditLog>().Should().OnlyContain(e => e.State == EntityState.Unchanged, "the row was saved and nothing is left pending");

        db.Configs.Add(Config("after-unknown-actor"));
        var next = async () => await db.SaveChangesAsync();
        await next.Should().NotThrowAsync();
        (await ConfigKeysAsync()).Should().Equal("after-unknown-actor");
    }

    // ---- 8. fail-open on the PENDING path too (review I-1): an audit row that cannot be stored never breaks the caller ----

    /// <summary>Rows that can never be stored: no desk, no action. (An actor with no Users row is not here: that row IS stored.)</summary>
    public static IEnumerable<object[]> EveryUnstorableRow()
    {
        // (what, tenant the request resolves to, the call)
        yield return new object[] { "tenant 0, LogAsync", 0, (Func<IAuditLogService, Task>)(s => s.LogAsync("TestAction", "TestEntity", 1, "described")) };
        yield return new object[] { "tenant 0, LogUserActionAsync", 0, (Func<IAuditLogService, Task>)(s => s.LogUserActionAsync(Actor, "TestAction", "TestEntity", 1, "described")) };
        yield return new object[] { "tenant 0, LogSystemActionAsync", 0, (Func<IAuditLogService, Task>)(s => s.LogSystemActionAsync("TestAction", "TestEntity", 1, "described")) };
        yield return new object[] { "explicit desk 0", DeskA, (Func<IAuditLogService, Task>)(s => s.LogUserActionAsync(Actor, 0, "TestAction", "TestEntity", 1, "described")) };
        yield return new object[] { "null action", DeskA, (Func<IAuditLogService, Task>)(s => s.LogUserActionAsync(Actor, null!, "TestEntity", 1, "described")) };
        yield return new object[] { "blank action", DeskA, (Func<IAuditLogService, Task>)(s => s.LogSystemActionAsync("  ", "TestEntity", 1, "described")) };
        // M-6: the two required texts. Only reachable through null!, but the branch is a promise to the caller's save.
        yield return new object[] { "null entity type", DeskA, (Func<IAuditLogService, Task>)(s => s.LogUserActionAsync(Actor, "TestAction", null!, 1, "described")) };
        yield return new object[] { "null description", DeskA, (Func<IAuditLogService, Task>)(s => s.LogUserActionAsync(Actor, "TestAction", "TestEntity", 1, null!)) };
    }

    [Theory]
    [MemberData(nameof(EveryUnstorableRow))]
    public async Task PendingWork_AnUnstorableAuditRow_IsDropped_AndTheCallersOwnSaveStillSucceeds(string what, int tenant, Func<IAuditLogService, Task> write)
    {
        _tenant.Tenant = tenant;
        var db = _fx.Db;
        var log = new CapturingLogger<AuditLogService>();
        var svc = NewService(db, logger: log);

        db.Configs.Add(Config("k1"));
        var call = async () => await write(svc);
        await call.Should().NotThrowAsync();

        db.ChangeTracker.Entries<AuditLog>().Should().BeEmpty($"{what}: a row that cannot be stored is not handed to the caller's save");
        var save = async () => await db.SaveChangesAsync();
        await save.Should().NotThrowAsync($"{what}: an audit failure must never break the business save");

        (await ConfigKeysAsync()).Should().Equal("k1");
        (await AuditRowsAsync()).Should().BeEmpty();
        log.Entries.Should().Contain(e => e.Level == LogLevel.Error, $"{what}: the dropped row is reported");
    }

    [Theory]
    [MemberData(nameof(EveryUnstorableRow))]
    public async Task NothingPending_AnUnstorableAuditRow_IsDropped_WithAnErrorLog_AndNothingStaysTracked(string what, int tenant, Func<IAuditLogService, Task> write)
    {
        _tenant.Tenant = tenant;
        var db = _fx.Db;
        var log = new CapturingLogger<AuditLogService>();
        var svc = NewService(db, logger: log);

        var call = async () => await write(svc);
        await call.Should().NotThrowAsync();

        (await AuditRowsAsync()).Should().BeEmpty();
        db.ChangeTracker.Entries<AuditLog>().Should().BeEmpty($"{what}: nothing is left in the change tracker");
        log.Entries.Should().Contain(e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task PendingWork_AnActorWithNoUsersRow_StillGetsItsRow_AndTheCallersSaveSucceeds()
    {
        // The anonymous signup and the "?? 0" fallbacks write LogUserActionAsync(0, ...). The row is real (the action
        // happened) and must reach the audit trail: no user link, the id in the denormalised actor columns.
        var db = _fx.Db;
        var svc = NewService(db);

        db.Configs.Add(Config("k1"));
        await svc.LogUserActionAsync(0, DeskA, "SignupRequested", "JoinRequest", 5, "described");

        var save = async () => await db.SaveChangesAsync();
        await save.Should().NotThrowAsync("an actor id with no Users row must not make the caller's save fail");

        (await ConfigKeysAsync()).Should().Equal("k1");
        var row = (await AuditRowsAsync()).Should().ContainSingle().Subject;
        row.UserId.Should().BeNull();
        row.UserEmail.Should().Be("deleted-user-0");
        row.UserDisplayName.Should().Be("User #0 (deleted)");
        row.CompanyId.Should().Be(DeskA);
        row.Action.Should().Be("SignupRequested");
    }

    [Fact]
    public async Task PendingWork_OneUnstorableRow_DoesNotCostTheStorableRowsAround()
    {
        var db = _fx.Db;
        var svc = NewService(db);

        db.Configs.Add(Config("k1"));
        await svc.LogUserActionAsync(Actor, "Before", "TestEntity", 1, "described");
        await svc.LogUserActionAsync(Actor, 0, "NoDesk", "TestEntity", 2, "described");
        await svc.LogUserActionAsync(Actor, "After", "TestEntity", 3, "described");
        await db.SaveChangesAsync();

        (await AuditRowsAsync()).Select(r => r.Action).Should().Equal("Before", "After");
    }

    // ---- 9. the deferred row is traceable ("the action happened but there is no audit row") ------------------------

    [Fact]
    public async Task PendingWork_TheDeferredRow_IsLoggedAtDebug_AndAnImmediateRowIsNot()
    {
        var db = _fx.Db;
        var log = new CapturingLogger<AuditLogService>();
        var svc = NewService(db, logger: log);

        await svc.LogAsync("ImmediateAction", "TestEntity", 1, "described");
        log.Entries.Should().NotContain(e => e.Message.Contains("deferred", StringComparison.OrdinalIgnoreCase));

        db.Configs.Add(Config("k1"));
        await svc.LogAsync("DeferredAction", "TestEntity", 2, "described");

        log.Entries.Should().Contain(e => e.Level == LogLevel.Debug
            && e.Message.Contains("DeferredAction", StringComparison.Ordinal)
            && e.Message.Contains("deferred", StringComparison.OrdinalIgnoreCase));
    }

    // ---- pins: the row shape of the existing methods is unchanged --------------------------------------------------

    [Fact]
    public async Task ExistingMethods_KeepTheirRowShape()
    {
        var svc = NewService(_fx.Db);

        await svc.LogAsync("CurrentUser", "E", 5, "d1", "{\"a\":1}");
        await svc.LogUserActionAsync(Actor, "ExplicitActor", "E", 6, "d2");
        await svc.LogUserActionAsync(Actor, DeskB, "ExplicitCompany", "E", 7, "d3");
        await svc.LogSystemActionAsync("System", "E", 8, "d4");

        var rows = await AuditRowsAsync();
        rows.Select(r => r.Action).Should().Equal("CurrentUser", "ExplicitActor", "ExplicitCompany", "System");
        rows[0].Should().Match<AuditLog>(r => r.CompanyId == DeskA && r.UserId == Actor && r.UserEmail == "actor@test"
            && r.UserDisplayName == "Actor Name" && r.EntityType == "E" && r.EntityId == 5 && r.Description == "d1" && r.Details == "{\"a\":1}");
        rows[1].CompanyId.Should().Be(DeskA, "the tenant");
        rows[2].CompanyId.Should().Be(DeskB, "the explicit company, not the tenant");
        rows[3].Should().Match<AuditLog>(r => r.UserId == null && r.UserEmail == "System" && r.UserDisplayName == "System"
            && r.IpAddress == "System" && r.UserAgent == "System" && r.CompanyId == DeskA);
        rows.Should().OnlyContain(r => r.Timestamp > DateTime.UtcNow.AddMinutes(-5) && r.Timestamp <= DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task NoAuthenticatedUser_LogAsyncWritesNothing()
    {
        var svc = NewService(_fx.Db, authenticated: false);

        await svc.LogAsync("TestAction", "TestEntity", 1, "described");

        (await AuditRowsAsync()).Should().BeEmpty();
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, exception, formatter(state, exception)));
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
