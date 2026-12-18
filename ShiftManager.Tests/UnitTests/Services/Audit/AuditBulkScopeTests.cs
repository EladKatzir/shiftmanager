using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Audit;

/// <summary>
/// PT-26 / B2: the bulk scope. A mass operation (a draft commit, a generator) wraps its body in <c>await using var bulk = scope.Begin(...)</c>; while the
/// scope is open the capture interceptor counts instead of writing one row per entity, and on Dispose (after <c>Complete()</c>) ONE summary row is
/// written through <see cref="IAuditLogService"/>. The ambient frame lives in an AsyncLocal, which has two traps these tests pin: a restore done inside an
/// async method does not reach the caller, and two parallel flows must not see each other's frames.
/// </summary>
public sealed class AuditBulkScopeTests
{
    private sealed class Recorder
    {
        public readonly List<AuditEntry> Entries = new();
        public Mock<IAuditLogService> Service { get; }

        public Recorder()
        {
            Service = new Mock<IAuditLogService>();
            Service.Setup(s => s.LogAsync(It.IsAny<AuditEntry>())).Callback<AuditEntry>(e => { lock (Entries) Entries.Add(e); }).Returns(Task.CompletedTask);
        }
    }

    private static CaptureResult Counts(params (string Type, string Op, int N)[] items)
    {
        var result = new CaptureResult();
        foreach (var (type, op, n) in items)
            for (var i = 0; i < n; i++)
                result.Count(type, op);
        return result;
    }

    private static AuditBulkScope NewScope(Recorder recorder) => new(recorder.Service.Object, NullLogger<AuditBulkScope>.Instance);

    [Fact]
    public async Task TheScopeIsOpenInsideTheUsing_AndClosedRightAfterItInTheSameMethod()
    {
        var scope = NewScope(new Recorder());
        AuditBulkScope.OpenFrame().Should().BeNull();

        await using (var bulk = scope.Begin(null, "X", null, "x"))
        {
            AuditBulkScope.OpenFrame().Should().NotBeNull();
        }

        AuditBulkScope.OpenFrame().Should().BeNull("the restore must reach the caller: DisposeAsync restores before its async part");
    }

    [Fact]
    public async Task TheScopeIsRestoredAfterAnException()
    {
        var scope = NewScope(new Recorder());

        var act = async () =>
        {
            await using var bulk = scope.Begin("DraftCommitted", "DraftSession", 5, "Committed");
            throw new InvalidOperationException("boom");
        };

        await act.Should().ThrowAsync<InvalidOperationException>();
        AuditBulkScope.OpenFrame().Should().BeNull();
    }

    [Fact]
    public async Task ABeginInsideAnAsyncHelper_IsOpenForTheCaller_UntilDisposed()
    {
        // Begin is synchronous on purpose: an async Begin would set the AsyncLocal in a copied context and the caller would never see it.
        var scope = NewScope(new Recorder());
        var bulk = scope.Begin(null, "X", null, "x");
        await Task.Yield();
        AuditBulkScope.OpenFrame().Should().NotBeNull();

        await bulk.DisposeAsync();

        AuditBulkScope.OpenFrame().Should().BeNull();
    }

    [Fact]
    public async Task ANestedSuppressOnlyScope_SwallowsItsCounts_TheOuterSummarySumsTheRest_AndTheOuterIsOpenAgainAfterwards()
    {
        var recorder = new Recorder();
        var scope = NewScope(recorder);

        await using (var outer = scope.Begin("DraftCommitted", "DraftSession", 5, "Committed draft 5: {changes} changes"))
        {
            AuditBulkScope.TryCount(Counts(("ShiftAssignment", "Added", 3)));
            await using (var inner = scope.Begin(null, "X", null, "generator"))
            {
                AuditBulkScope.TryCount(Counts(("ShiftInstance", "Added", 40))).Should().BeTrue();
                inner.Complete();
            }
            AuditBulkScope.OpenFrame().Should().NotBeNull("the outer scope is the innermost open one again");
            AuditBulkScope.TryCount(Counts(("ShiftAssignment", "Deleted", 1)));
            outer.Complete();
        }

        var entry = recorder.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("DraftCommitted");
        entry.EntityType.Should().Be("DraftSession");
        entry.EntityId.Should().Be(5);
        entry.Description.Should().Be("Committed draft 5: 4 changes");
        entry.Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftAssignment\":{\"Added\":3,\"Deleted\":1}}}");
    }

    [Fact]
    public async Task CountsOfSeveralSavesInsideOneScope_AreSummedPerEntityAndOperation()
    {
        var recorder = new Recorder();
        await using (var bulk = NewScope(recorder).Begin("Generated", "ShiftProgram", 2, "Generated {changes}"))
        {
            AuditBulkScope.TryCount(Counts(("ShiftInstance", "Added", 5), ("ShiftAssignment", "Added", 2)));
            AuditBulkScope.TryCount(Counts(("ShiftInstance", "Added", 7)));
            bulk.Complete();
        }

        recorder.Entries.Single().Details.Should().Be("{\"v\":1,\"op\":\"Bulk\",\"counts\":{\"ShiftAssignment\":{\"Added\":2},\"ShiftInstance\":{\"Added\":12}}}");
        recorder.Entries.Single().Description.Should().Be("Generated 14");
    }

    [Fact]
    public async Task WithoutComplete_NoSummaryRowIsWritten()
    {
        var recorder = new Recorder();
        await using (var bulk = NewScope(recorder).Begin("DraftCommitted", "DraftSession", 5, "x"))
            AuditBulkScope.TryCount(Counts(("ShiftAssignment", "Added", 3)));

        recorder.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task ASuppressOnlyScope_NeverWritesARow_EvenWhenCompleted()
    {
        var recorder = new Recorder();
        await using (var bulk = NewScope(recorder).Begin(null, "ShiftProgram", 2, "x"))
        {
            AuditBulkScope.TryCount(Counts(("ShiftInstance", "Added", 3)));
            bulk.Complete();
        }

        recorder.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WithNoScope_NothingIsCounted()
    {
        AuditBulkScope.TryCount(Counts(("ShiftAssignment", "Added", 1))).Should().BeFalse();
    }

    [Fact]
    public async Task TwoParallelFlows_EachSeeOnlyTheirOwnFrame()
    {
        var recorder = new Recorder();
        var scope = NewScope(recorder);
        var gate = new TaskCompletionSource();

        async Task Flow(string action, int n)
        {
            await using var bulk = scope.Begin(action, "DraftSession", n, "{changes}");
            await gate.Task;   // both flows are inside their scope at the same time
            AuditBulkScope.TryCount(Counts(("ShiftAssignment", "Added", n)));
            await Task.Delay(20);
            AuditBulkScope.TryCount(Counts(("ShiftAssignment", "Added", n)));
            bulk.Complete();
        }

        var a = Task.Run(() => Flow("FlowA", 3));
        var b = Task.Run(() => Flow("FlowB", 5));
        await Task.Delay(50);
        gate.SetResult();
        await Task.WhenAll(a, b);

        recorder.Entries.Should().HaveCount(2);
        recorder.Entries.Single(e => e.Action == "FlowA").Description.Should().Be("6");
        recorder.Entries.Single(e => e.Action == "FlowB").Description.Should().Be("10");
        AuditBulkScope.OpenFrame().Should().BeNull("the caller's context never held either frame");
    }

    [Fact]
    public async Task AFrameClosedInAnotherFlow_IsWalkedPast_EvenIfTheAsyncLocalStillPointsAtIt()
    {
        var scope = NewScope(new Recorder());
        var bulk = scope.Begin(null, "X", null, "x");

        await Task.Run(async () => await bulk.DisposeAsync());   // the restore happens in a copied context: the caller still points at the frame

        AuditBulkScope.OpenFrame().Should().BeNull("the frame is marked Closed");
    }

    [Fact]
    public async Task TheSummary_DoesNotSaveSomebodyElsesPendingWork()
    {
        await using var fx = await SqliteDbContextFixture.CreateAsync();
        var db = fx.Db;
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = 1, Name = "Desk One", Slug = "d1", DisplayName = "Desk One", MoleculeId = 1 });
        db.Users.Add(new AppUser { Id = 7, Email = "a@test", DisplayName = "Actor", CompanyId = 1, IsActive = true });
        db.ShiftTypes.Add(new ShiftType { Id = 5, Key = "K", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = 1, MoleculeId = 1, RowColor = "#112233" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var accessor = new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = AuditCaptureKit.SignedIn(7) };
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(1);
        var service = new AuditLogService(db, tenant.Object, accessor, NullLogger<AuditLogService>.Instance);
        var scope = new AuditBulkScope(service, NullLogger<AuditBulkScope>.Instance);
        var pending = await db.ShiftTypes.SingleAsync(t => t.Id == 5);

        await using (var bulk = scope.Begin("DraftCommitted", "DraftSession", 5, "Committed {changes}"))
        {
            AuditBulkScope.TryCount(Counts(("ShiftAssignment", "Added", 1)));
            pending.RowColor = "#445566";   // the caller's own pending work
            bulk.Complete();
        }

        db.Entry(pending).State.Should().Be(EntityState.Modified, "the summary must not save the caller's pending work");
        await using var other = fx.CreateContext();
        (await other.ShiftTypes.AsNoTracking().SingleAsync(t => t.Id == 5)).RowColor.Should().Be("#112233");
        db.ChangeTracker.Entries<AuditLog>().Should().ContainSingle(e => e.State == EntityState.Added, "the row waits for the caller's own save");
    }

    [Fact]
    public void TheScope_HasNoDbContext_ItWritesOnlyThroughTheAuditService()
    {
        typeof(AuditBulkScope).GetConstructors().Single().GetParameters().Select(p => p.ParameterType)
            .Should().NotContain(t => typeof(DbContext).IsAssignableFrom(t));
    }

    [Fact]
    public async Task ASummaryWriteThatThrows_NeverBreaksTheCaller()
    {
        var service = new Mock<IAuditLogService>();
        service.Setup(s => s.LogAsync(It.IsAny<AuditEntry>())).ThrowsAsync(new InvalidOperationException("db down"));
        var scope = new AuditBulkScope(service.Object, NullLogger<AuditBulkScope>.Instance);

        var act = async () =>
        {
            await using var bulk = scope.Begin("DraftCommitted", "DraftSession", 5, "x");
            bulk.Complete();
        };

        await act.Should().NotThrowAsync();
        AuditBulkScope.OpenFrame().Should().BeNull();
    }
}
