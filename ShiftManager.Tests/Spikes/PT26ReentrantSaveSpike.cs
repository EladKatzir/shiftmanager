// =====================================================================================================================
// PT-26 SPIKE (plan 11, batch B2, "Step 0") -- THROW-AWAY. This is NOT product code and NOT a regression test of the
// product: it exists to answer one question before any B2 code is written, and it is deleted when B2's own interceptor
// tests (AuditChangeCaptureInterceptorTests) replace it.
//
// QUESTION. Can a SaveChangesInterceptor read the pending changes in SavingChanges, and in SavedChanges add audit rows to
// the SAME context and call SaveChanges(Async) AGAIN (guarded by an AsyncLocal so the nested save is not captured), on
// real SQLite (SqliteDbContextFixture), in each of these situations:
//   1 implicit transaction (async)            2 explicit BeginTransactionAsync + commit
//   3 explicit + rollback (extra rows too)     4 SaveWithConcurrencyHandlingAsync (conflict, then the caller's retry)
//   5 the SYNC SaveChanges() overload          (+ extras: failing audit save, failing business save, cancellation,
//                                               acceptAllChangesOnSuccess:false, hand-written row coexistence)
//
// The "catalog" here is a stand-in: ShiftType and ShiftInstance. The interceptor is registered next to the real
// CompanyIdInterceptor in the same order as Program.cs:156, so the nested save also passes through it.
// =====================================================================================================================
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit.Abstractions;

namespace ShiftManager.Tests.Spikes;

public sealed class PT26ReentrantSaveSpike
{
    private readonly ITestOutputHelper _out;

    public PT26ReentrantSaveSpike(ITestOutputHelper output) => _out = output;

    // ---------------------------------------------------------------------------------------------------------------
    // CASE 1: implicit transaction, async. Added + Modified + Deleted in ONE save.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Case1_ImplicitTransaction_Async()
    {
        await using var w = await World.CreateAsync();
        var type5 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 5);
        var type6 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 6);
        type5.RowColor = "#445566";
        w.Ctx.ShiftTypes.Remove(type6);
        var added = new ShiftType { Key = "CUSTOM_C", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = 1, MoleculeId = 1 };
        w.Ctx.ShiftTypes.Add(added);

        var saved = await w.Ctx.SaveChangesAsync();
        Dump(w, "case 1");

        saved.Should().Be(3, "the caller still sees only the count of ITS save");
        var rows = await w.AuditRows();
        rows.Select(r => r.Action).Should().BeEquivalentTo("Auto:ShiftType:Added", "Auto:ShiftType:Modified", "Auto:ShiftType:Deleted");
        rows.Single(r => r.Action.EndsWith(":Added", StringComparison.Ordinal)).EntityId.Should().Be(added.Id, "the store-generated key is readable from the kept EntityEntry in SavedChanges");
        rows.Single(r => r.Action.EndsWith(":Deleted", StringComparison.Ordinal)).EntityId.Should().Be(6);
        rows.Single(r => r.Action.EndsWith(":Modified", StringComparison.Ordinal)).Details.Should().Contain("RowColor");
        rows.Should().OnlyContain(r => r.UserEmail == "actor@test", "the actor lookup ran on the same context inside SavedChanges");
        w.Capture.ExtraSaves.Should().Be(1);
        w.Capture.SavingCalls.Should().Be(2, "the nested save raises SavingChanges again");
        w.Capture.GuardSkips.Should().Be(1, "and the AsyncLocal guard stops it from being captured");
        w.Capture.ActorLookups.Should().Be(1);
        w.Ctx.ChangeTracker.HasChanges().Should().BeFalse();
        SpikeCapture.GuardIsSet.Should().BeFalse("the guard is released after the nested save");
        // Evidence for the atomicity question: in an IMPLICIT transaction the business save and the audit save are TWO transactions.
        w.Log.Count("tx-begin").Should().Be(2);
        w.Log.Count("tx-commit").Should().Be(2);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // CASE 2: explicit BeginTransactionAsync + commit (the DraftLifecycle.CommitAsync shape).
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Case2_ExplicitTransaction_Commit()
    {
        await using var w = await World.CreateAsync();
        var type5 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 5);

        await using (var tx = await w.Ctx.Database.BeginTransactionAsync())
        {
            type5.RowColor = "#445566";
            await w.Ctx.SaveChangesAsync();
            await tx.CommitAsync();
        }
        Dump(w, "case 2");

        (await w.AuditRows()).Should().ContainSingle(r => r.Action == "Auto:ShiftType:Modified");
        w.Capture.ExtraSaves.Should().Be(1);
        w.Log.Count("tx-begin").Should().Be(1, "ONE transaction: the nested save joins the caller's");
        w.Log.Count("tx-commit").Should().Be(1);
        w.Capture.TxAtSaving.Should().Be(w.Capture.TxAtNestedSave, "the nested save runs on the caller's transaction");
        w.Log.IndexOf("cmd: INSERT INTO \"AuditLogs\"").Should().BeLessThan(w.Log.IndexOf("tx-commit"), "the audit INSERT is inside the transaction");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // CASE 3: explicit transaction + rollback: the audit rows must vanish with the business change.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Case3_ExplicitTransaction_Rollback()
    {
        await using var w = await World.CreateAsync();
        var type5 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 5);
        var type6 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 6);

        await using (var tx = await w.Ctx.Database.BeginTransactionAsync())
        {
            type5.RowColor = "#445566";
            w.Ctx.ShiftTypes.Remove(type6);
            await w.Ctx.SaveChangesAsync();
            w.Capture.ExtraSaves.Should().Be(1, "the audit rows were written inside the transaction before the rollback");
            await tx.RollbackAsync();
        }
        Dump(w, "case 3");

        (await w.AuditRows()).Should().BeEmpty("the audit rows rolled back with the business change");
        await using var plain = w.Fx.CreateContext();
        (await plain.ShiftTypes.AsNoTracking().SingleAsync(t => t.Id == 5)).RowColor.Should().Be("#112233");
        (await plain.ShiftTypes.AsNoTracking().CountAsync(t => t.Id == 6)).Should().Be(1);
        w.Log.Count("tx-rollback").Should().Be(1);
        // Tracker hygiene after a rollback: EF does not revert the tracked entities (callers do ChangeTracker.Clear(), as DraftLifecycle does).
        w.Ctx.ChangeTracker.Entries<AuditLog>().Should().OnlyContain(e => e.State == EntityState.Unchanged,
            "rolled-back audit rows stay TRACKED as Unchanged, exactly like the rolled-back business rows (they are not re-saved)");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // CASE 4: SaveWithConcurrencyHandlingAsync. NOTE the service does NOT retry: it catches DbUpdateConcurrencyException,
    // reloads the entries and returns Success=false. The "retry" is the caller's second call.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Case4_SaveWithConcurrencyHandlingAsync_ConflictThenCallerRetry()
    {
        await using var w = await World.CreateAsync();
        var concurrency = new ConcurrencyService(NullLogger<ConcurrencyService>.Instance);

        var instance = await w.Ctx.ShiftInstances.SingleAsync(i => i.Id == 100);   // A loads it
        await using (var other = w.Fx.CreateContext())                              // B (no interceptors) changes the token first
        {
            var theirs = await other.ShiftInstances.SingleAsync(i => i.Id == 100);
            theirs.Concurrency = 5;
            await other.SaveChangesAsync();
        }

        instance.StaffingRequired = 3;
        instance.Concurrency = 1;     // the app bumps the legacy token by hand; it must NOT show up in "changed"
        var first = await concurrency.SaveWithConcurrencyHandlingAsync(() => w.Ctx.SaveChangesAsync(), "ShiftInstance", 100);
        Dump(w, "case 4, after the conflicting save");

        first.Success.Should().BeFalse("the token no longer matches");
        (await w.AuditRows()).Should().BeEmpty("a failed save writes no audit row");
        w.Capture.ExtraSaves.Should().Be(0);
        // FINDING: EF does NOT raise SaveChangesFailed for a DbUpdateConcurrencyException; it raises ThrowingConcurrencyException instead.
        w.Capture.FailedHookCalls.Should().Be(0, "SaveChangesFailed is not raised for a concurrency conflict");
        w.Capture.ConcurrencyHookCalls.Should().Be(1, "ThrowingConcurrencyException is the hook that fires");
        w.Capture.HasPending(w.Ctx).Should().BeFalse("the ThrowingConcurrencyException override dropped the snapshot");

        // The caller's retry (after the service reloaded the entry): re-apply and save again.
        instance.StaffingRequired = 3;
        instance.Concurrency = 6;
        var second = await concurrency.SaveWithConcurrencyHandlingAsync(() => w.Ctx.SaveChangesAsync(), "ShiftInstance", 100);
        Dump(w, "case 4, after the retry");

        second.Success.Should().BeTrue();
        var rows = await w.AuditRows();
        rows.Should().ContainSingle("the retry writes ONE set of rows, not two");
        rows[0].Action.Should().Be("Auto:ShiftInstance:Modified");
        rows[0].Details.Should().Contain("StaffingRequired").And.NotContain("Concurrency",
            "a concurrency token (EF metadata IsConcurrencyToken) is excluded from the changed list");
        w.Capture.ExtraSaves.Should().Be(1);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // CASE 5: the SYNC overloads (implicit, and explicit + rollback).
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Case5a_Sync_SaveChanges_Implicit()
    {
        await using var w = await World.CreateAsync();
        var type5 = w.Ctx.ShiftTypes.Single(t => t.Id == 5);
        type5.RowColor = "#445566";
        w.Ctx.ShiftTypes.Add(new ShiftType { Key = "CUSTOM_D", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = 1, MoleculeId = 1 });

        var saved = w.Ctx.SaveChanges();
        Dump(w, "case 5a");

        saved.Should().Be(2);
        (await w.AuditRows()).Select(r => r.Action).Should().BeEquivalentTo("Auto:ShiftType:Modified", "Auto:ShiftType:Added");
        (await w.AuditRows()).Single(r => r.Action.EndsWith(":Added", StringComparison.Ordinal)).EntityId.Should().BePositive();
        w.Capture.ExtraSaves.Should().Be(1);
        w.Capture.SyncSavedCalls.Should().Be(2, "the sync SavedChanges override ran for the outer save and again for the nested one (guard-skipped); the async one did not");
        SpikeCapture.GuardIsSet.Should().BeFalse();
    }

    [Fact]
    public async Task Case5b_Sync_SaveChanges_ExplicitTransaction_Rollback()
    {
        await using var w = await World.CreateAsync();
        var type5 = w.Ctx.ShiftTypes.Single(t => t.Id == 5);

        using (var tx = w.Ctx.Database.BeginTransaction())
        {
            type5.RowColor = "#445566";
            w.Ctx.SaveChanges();
            w.Capture.ExtraSaves.Should().Be(1);
            tx.Rollback();
        }
        Dump(w, "case 5b");

        (await w.AuditRows()).Should().BeEmpty();
        w.Capture.TxAtSaving.Should().Be(w.Capture.TxAtNestedSave);
        w.Capture.TxAtSaving.Should().NotBe("none");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // EXTRA A: the audit save itself FAILS (fail-open must hold): implicit transaction.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task ExtraA_AuditSaveFails_Implicit_BusinessStaysCommitted_AndNextSaveIsNotPoisoned()
    {
        await using var w = await World.CreateAsync();
        w.Capture.BreakAuditRow = true;                       // UserEmail = null -> NOT NULL constraint fails
        var type5 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 5);
        type5.RowColor = "#445566";

        var saved = await w.Ctx.SaveChangesAsync();           // must not throw
        Dump(w, "extra A, failing audit save");

        saved.Should().Be(1);
        w.Capture.LastAuditFailure.Should().NotBeNull();
        (await w.AuditRows()).Should().BeEmpty();
        await using (var plain = w.Fx.CreateContext())
            (await plain.ShiftTypes.AsNoTracking().SingleAsync(t => t.Id == 5)).RowColor.Should().Be("#445566",
                "IMPLICIT mode: the business change is already committed when the audit save fails (two transactions; the audit row is lost, not the business change)");
        w.Ctx.ChangeTracker.Entries<AuditLog>().Should().BeEmpty("the failed rows were detached");
        w.Ctx.ChangeTracker.HasChanges().Should().BeFalse();

        w.Capture.BreakAuditRow = false;
        type5.RowColor = "#778899";
        await w.Ctx.SaveChangesAsync();
        (await w.AuditRows()).Should().ContainSingle("the next save writes only its own row");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // EXTRA B: the audit save fails INSIDE an explicit transaction: EF 9 savepoints keep the caller's transaction usable.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task ExtraB_AuditSaveFails_ExplicitTransaction_BusinessStillCommits()
    {
        await using var w = await World.CreateAsync();
        w.Capture.BreakAuditRow = true;
        var type5 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 5);

        await using (var tx = await w.Ctx.Database.BeginTransactionAsync())
        {
            type5.RowColor = "#445566";
            await w.Ctx.SaveChangesAsync();                   // outer ok, nested audit save fails and is swallowed
            type5.RowColor = "#778899";
            w.Capture.BreakAuditRow = false;
            await w.Ctx.SaveChangesAsync();                   // the SAME transaction is still usable
            await tx.CommitAsync();
        }
        Dump(w, "extra B");

        w.Capture.LastAuditFailure.Should().NotBeNull();
        await using var plain = w.Fx.CreateContext();
        (await plain.ShiftTypes.AsNoTracking().SingleAsync(t => t.Id == 5)).RowColor.Should().Be("#778899");
        (await w.AuditRows()).Should().ContainSingle("only the second save produced an audit row");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // EXTRA C: the BUSINESS save fails (duplicate key): the snapshot must be dropped, and the next save must not replay it.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task ExtraC_BusinessSaveFails_SnapshotDropped_NextSaveWritesOnlyItsOwnRows()
    {
        await using var w = await World.CreateAsync();
        w.Ctx.ShiftTypes.Add(new ShiftType { Id = 5, Key = "DUP", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = 1, MoleculeId = 1 });

        var act = async () => await w.Ctx.SaveChangesAsync();
        await act.Should().ThrowAsync<DbUpdateException>();
        Dump(w, "extra C, failed business save");

        w.Capture.HasPending(w.Ctx).Should().BeFalse();
        w.Capture.FailedHookCalls.Should().Be(1);
        w.Ctx.ChangeTracker.Clear();
        var type6 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 6);
        type6.RowColor = "#abcdef";
        await w.Ctx.SaveChangesAsync();

        var rows = await w.AuditRows();
        rows.Should().ContainSingle();
        rows[0].EntityId.Should().Be(6);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // EXTRA D: a cancelled save. Does EF call SaveChangesCanceled, and is anything left behind?
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task ExtraD_CancelledSave_NothingLeftBehind()
    {
        await using var w = await World.CreateAsync();
        var type5 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 5);
        type5.RowColor = "#445566";
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await w.Ctx.SaveChangesAsync(cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
        Dump(w, "extra D, cancelled save");
        _out.WriteLine($"Canceled hook calls: {w.Capture.CanceledHookCalls}; Failed hook calls: {w.Capture.FailedHookCalls}; SavingCalls: {w.Capture.SavingCalls}; pending left: {w.Capture.HasPending(w.Ctx)}");

        w.Capture.ExtraSaves.Should().Be(0);
        (await w.AuditRows()).Should().BeEmpty();
        // Whatever the hooks saw, the next save must write exactly its own row (SavingChanges resets the snapshot first).
        type5.RowColor = "#778899";
        await w.Ctx.SaveChangesAsync();
        (await w.AuditRows()).Should().ContainSingle();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // EXTRA E: SaveChanges(acceptAllChangesOnSuccess:false). After such a save the entries are STILL Added/Modified/Deleted,
    // so a nested SaveChanges would re-save them. The spike interceptor detects it and skips; production code has no caller.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task ExtraE_AcceptAllChangesOnSuccessFalse_IsDetectedAndSkipped()
    {
        await using var w = await World.CreateAsync();
        var added = new ShiftType { Key = "CUSTOM_E", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = 1, MoleculeId = 1 };
        w.Ctx.ShiftTypes.Add(added);

        await w.Ctx.SaveChangesAsync(acceptAllChangesOnSuccess: false);
        Dump(w, "extra E");

        w.Ctx.Entry(added).State.Should().Be(EntityState.Added, "EF leaves the entry pending when acceptAllChangesOnSuccess is false");
        w.Capture.AcceptAllFalseSkips.Should().Be(1);
        w.Capture.ExtraSaves.Should().Be(0);
        await using var plain = w.Fx.CreateContext();
        (await plain.ShiftTypes.AsNoTracking().CountAsync(t => t.Key == "CUSTOM_E")).Should().Be(1, "inserted exactly once");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // EXTRA F: R168 coexistence: a hand-written audit row deferred into the same save, and an audit-row-only save.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task ExtraF_HandWrittenRow_Coexists_AndAuditOnlySaveIsNotCaptured()
    {
        await using var w = await World.CreateAsync();
        var type5 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 5);
        type5.RowColor = "#445566";
        // what AuditLogService.PersistAsync does when the caller has other pending work: ADD, do not save.
        w.Ctx.AuditLogs.Add(new AuditLog
        {
            CompanyId = 1, UserId = 7, UserEmail = "actor@test", UserDisplayName = "Actor Seven", Action = "ShiftTypeColorChanged",
            EntityType = "ShiftType", EntityId = 5, Description = "hand-written", Timestamp = DateTime.UtcNow, IpAddress = "x", UserAgent = "x",
        });
        await w.Ctx.SaveChangesAsync();

        var rows = await w.AuditRows();
        rows.Select(r => r.Action).Should().BeEquivalentTo("ShiftTypeColorChanged", "Auto:ShiftType:Modified");
        w.Capture.ExtraSaves.Should().Be(1);

        // PersistAsync with nothing else pending: a save of an AuditLog row only. AuditLog is not on the capture list.
        w.Ctx.AuditLogs.Add(new AuditLog
        {
            CompanyId = 1, UserId = 7, UserEmail = "actor@test", UserDisplayName = "Actor Seven", Action = "Alone",
            EntityType = "X", Description = "alone", Timestamp = DateTime.UtcNow, IpAddress = "x", UserAgent = "x",
        });
        await w.Ctx.SaveChangesAsync();
        Dump(w, "extra F");
        w.Capture.ExtraSaves.Should().Be(1, "an audit-row-only save triggers no extra save");
        (await w.AuditRows()).Should().HaveCount(3);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // EXTRA G (VARIANT, not the plan's design): the interceptor OWNS a transaction when the caller has none, so an implicit
    // save and its audit rows are atomic. G1 = success and a failing audit save; G2 = business failures must not leak it.
    // ---------------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task ExtraG1_OwnedTransaction_ImplicitSaveBecomesAtomic()
    {
        await using var w = await World.CreateAsync();
        w.Capture.OwnTransaction = true;
        var type5 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 5);
        type5.RowColor = "#445566";
        await w.Ctx.SaveChangesAsync();
        Dump(w, "extra G1 success");

        w.Log.Count("tx-begin").Should().Be(1, "business UPDATE and audit INSERT share ONE transaction");
        w.Log.Count("tx-commit").Should().Be(1);
        w.Ctx.Database.CurrentTransaction.Should().BeNull();
        (await w.AuditRows()).Should().ContainSingle();

        // a failing audit save inside the owned transaction: the business change must still commit (fail-open)
        w.Capture.BreakAuditRow = true;
        type5.RowColor = "#778899";
        await w.Ctx.SaveChangesAsync();
        Dump(w, "extra G1 failing audit save");
        w.Ctx.Database.CurrentTransaction.Should().BeNull();
        await using var plain = w.Fx.CreateContext();
        (await plain.ShiftTypes.AsNoTracking().SingleAsync(t => t.Id == 5)).RowColor.Should().Be("#778899");
        (await w.AuditRows()).Should().ContainSingle("the second save wrote no audit row");
    }

    [Fact]
    public async Task ExtraG2_OwnedTransaction_BusinessFailuresDoNotLeakTheTransaction()
    {
        await using var w = await World.CreateAsync();
        w.Capture.OwnTransaction = true;

        // (a) a constraint failure (DbUpdateException -> SaveChangesFailed)
        w.Ctx.ShiftTypes.Add(new ShiftType { Id = 5, Key = "DUP", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = 1, MoleculeId = 1 });
        var dup = async () => await w.Ctx.SaveChangesAsync();
        await dup.Should().ThrowAsync<DbUpdateException>();
        Dump(w, "extra G2a constraint failure");
        w.Ctx.Database.CurrentTransaction.Should().BeNull("the owned transaction was rolled back by the failure hook");
        w.Ctx.ChangeTracker.Clear();

        // (b) a concurrency conflict (DbUpdateConcurrencyException -> ThrowingConcurrencyException, NOT SaveChangesFailed)
        var instance = await w.Ctx.ShiftInstances.SingleAsync(i => i.Id == 100);
        await using (var other = w.Fx.CreateContext())
        {
            var theirs = await other.ShiftInstances.SingleAsync(i => i.Id == 100);
            theirs.Concurrency = 5;
            await other.SaveChangesAsync();
        }
        instance.StaffingRequired = 3;
        var conflict = async () => await w.Ctx.SaveChangesAsync();
        await conflict.Should().ThrowAsync<DbUpdateConcurrencyException>();
        Dump(w, "extra G2b concurrency conflict");
        w.Ctx.Database.CurrentTransaction.Should().BeNull("the owned transaction was rolled back by ThrowingConcurrencyException");
        w.Capture.StaleOwnedDisposed.Should().Be(0);

        // (c) a cancelled save
        w.Ctx.ChangeTracker.Clear();
        var type6 = await w.Ctx.ShiftTypes.SingleAsync(t => t.Id == 6);
        type6.RowColor = "#abcdef";
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = async () => await w.Ctx.SaveChangesAsync(cts.Token);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
        Dump(w, "extra G2c cancelled save");
        w.Ctx.Database.CurrentTransaction.Should().BeNull("the owned transaction was rolled back by SaveChangesCanceled");
        w.Capture.StaleOwnedDisposed.Should().Be(0);
        (await w.AuditRows()).Should().BeEmpty();
    }

    private void Dump(World w, string title)
    {
        _out.WriteLine($"----- {title} -----");
        _out.WriteLine(w.Log.ToString());
    }

    // =================================================================================================================
    // The spike interceptor (stand-in for B2's AuditChangeCaptureInterceptor).
    // =================================================================================================================
    private sealed class SpikeCapture : SaveChangesInterceptor
    {
        private static readonly AsyncLocal<bool> Writing = new();
        public static bool GuardIsSet => Writing.Value;

        private readonly ConditionalWeakTable<DbContext, Pending> _pending = new();
        private readonly EventLog _log;

        public SpikeCapture(EventLog log) => _log = log;

        public int ActorId { get; set; } = 7;
        public bool BreakAuditRow { get; set; }
        public int ExtraSaves { get; private set; }
        public int SavingCalls { get; private set; }
        public int GuardSkips { get; private set; }
        public int ActorLookups { get; private set; }
        public int FailedHookCalls { get; private set; }
        public int CanceledHookCalls { get; private set; }
        public int SyncSavedCalls { get; private set; }
        public int AcceptAllFalseSkips { get; private set; }
        public int ConcurrencyHookCalls { get; private set; }
        public int StaleOwnedDisposed { get; private set; }
        /// <summary>Variant under test in ExtraG: the interceptor begins the transaction itself when the caller has none.</summary>
        public bool OwnTransaction { get; set; }
        public string TxAtSaving { get; private set; } = "n/a";
        public string TxAtNestedSave { get; private set; } = "n/a";
        public Exception? LastAuditFailure { get; private set; }

        public bool HasPending(DbContext c) => _pending.TryGetValue(c, out _);

        private sealed record Snap(string Type, EntityState State, int? KeyBefore, string[] Changed, EntityEntry Entry);

        private sealed class Pending
        {
            public List<Snap> Items { get; } = new();
            public IDbContextTransaction? Owned { get; set; }
        }

        private static string Tx(DbContext c) => c.Database.CurrentTransaction?.TransactionId.ToString("N")[..4] ?? "none";

        // ---- SavingChanges: snapshot --------------------------------------------------------------------------------
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            var ctx = eventData.Context;
            TakeSnapshot(ctx);
            if (OwnTransaction && ctx is not null && _pending.TryGetValue(ctx, out var p) && ctx.Database.CurrentTransaction is null)
                p.Owned = ctx.Database.BeginTransaction();
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var ctx = eventData.Context;
            TakeSnapshot(ctx);
            if (OwnTransaction && ctx is not null && _pending.TryGetValue(ctx, out var p) && ctx.Database.CurrentTransaction is null)
                p.Owned = await ctx.Database.BeginTransactionAsync(cancellationToken);
            return result;
        }

        private void TakeSnapshot(DbContext? ctx)
        {
            if (ctx is null) return;
            SavingCalls++;
            if (Writing.Value)
            {
                GuardSkips++;
                _log.Add("capture: SavingChanges skipped (guard set)");
                return;
            }
            if (_pending.TryGetValue(ctx, out var stale))
            {
                // A snapshot that is still here means no failure hook ran for the previous save.
                if (stale.Owned is not null) { stale.Owned.Dispose(); StaleOwnedDisposed++; _log.Add("capture: STALE owned transaction disposed (a failure hook did not fire)"); }
                _pending.Remove(ctx); // never replay a stale snapshot
            }
            var p = new Pending();
            foreach (var e in ctx.ChangeTracker.Entries()) // Entries() runs DetectChanges
            {
                if (e.Entity is not (ShiftType or ShiftInstance)) continue;
                if (e.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
                var changed = Array.Empty<string>();
                if (e.State == EntityState.Modified)
                {
                    changed = e.Properties
                        .Where(pr => !pr.Metadata.IsConcurrencyToken && !pr.Metadata.IsKey() && !Equals(pr.OriginalValue, pr.CurrentValue))
                        .Select(pr => pr.Metadata.Name)
                        .OrderBy(n => n, StringComparer.Ordinal)
                        .ToArray();
                    if (changed.Length == 0) continue;
                }
                int? key = e.State == EntityState.Added ? null : (int?)e.Property("Id").OriginalValue;
                p.Items.Add(new Snap(e.Metadata.ClrType.Name, e.State, key, changed, e));
            }
            TxAtSaving = Tx(ctx);
            if (p.Items.Count > 0)
            {
                _pending.Add(ctx, p);
                _log.Add($"capture: SavingChanges snapshot of {p.Items.Count} entries; tx={TxAtSaving}");
            }
        }

        // ---- SavedChanges: write -------------------------------------------------------------------------------------
        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            var ctx = eventData.Context;
            if (ctx is not null && !Writing.Value && _pending.TryGetValue(ctx, out var p))
            {
                _pending.Remove(ctx);
                if (StillPending(p)) { if (p.Owned is not null) await p.Owned.CommitAsync(cancellationToken); return result; }
                Writing.Value = true;
                try
                {
                    var actor = await ctx.Set<AppUser>().IgnoreQueryFilters().AsNoTracking()
                        .Where(u => u.Id == ActorId).Select(u => new { u.Email, u.DisplayName })
                        .FirstOrDefaultAsync(cancellationToken);
                    ActorLookups++;
                    var rows = BuildRows(p, actor?.Email, actor?.DisplayName);
                    if (rows.Count > 0)
                    {
                        ctx.Set<AuditLog>().AddRange(rows);
                        ExtraSaves++;
                        TxAtNestedSave = Tx(ctx);
                        _log.Add($"capture: nested SaveChangesAsync starts; tx={TxAtNestedSave}; rows={rows.Count}");
                        try
                        {
                            await ctx.SaveChangesAsync(cancellationToken);
                            _log.Add("capture: nested save OK");
                        }
                        catch (Exception ex)
                        {
                            LastAuditFailure = ex;
                            foreach (var r in rows) ctx.Entry(r).State = EntityState.Detached;
                            _log.Add($"capture: nested save FAILED ({ex.GetType().Name}); rows detached");
                        }
                    }
                }
                finally
                {
                    Writing.Value = false;
                }
                if (p.Owned is not null)
                {
                    await p.Owned.CommitAsync(cancellationToken);
                    await p.Owned.DisposeAsync();
                    _log.Add("capture: owned transaction committed after the nested save");
                }
            }
            return result;
        }

        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            SyncSavedCalls++;
            var ctx = eventData.Context;
            if (ctx is not null && !Writing.Value && _pending.TryGetValue(ctx, out var p))
            {
                _pending.Remove(ctx);
                if (StillPending(p)) { p.Owned?.Commit(); return result; }
                Writing.Value = true;
                try
                {
                    var actor = ctx.Set<AppUser>().IgnoreQueryFilters().AsNoTracking()
                        .Where(u => u.Id == ActorId).Select(u => new { u.Email, u.DisplayName })
                        .FirstOrDefault();
                    ActorLookups++;
                    var rows = BuildRows(p, actor?.Email, actor?.DisplayName);
                    if (rows.Count > 0)
                    {
                        ctx.Set<AuditLog>().AddRange(rows);
                        ExtraSaves++;
                        TxAtNestedSave = Tx(ctx);
                        _log.Add($"capture: nested SaveChanges (sync) starts; tx={TxAtNestedSave}; rows={rows.Count}");
                        try
                        {
                            ctx.SaveChanges();
                            _log.Add("capture: nested save OK");
                        }
                        catch (Exception ex)
                        {
                            LastAuditFailure = ex;
                            foreach (var r in rows) ctx.Entry(r).State = EntityState.Detached;
                            _log.Add($"capture: nested save FAILED ({ex.GetType().Name}); rows detached");
                        }
                    }
                }
                finally
                {
                    Writing.Value = false;
                }
                if (p.Owned is not null)
                {
                    p.Owned.Commit();
                    p.Owned.Dispose();
                    _log.Add("capture: owned transaction committed after the nested save");
                }
            }
            return result;
        }

        /// <summary>acceptAllChangesOnSuccess:false leaves the entries pending; a nested save would re-save them.</summary>
        private bool StillPending(Pending p)
        {
            if (!p.Items.Any(i => i.Entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
                return false;
            AcceptAllFalseSkips++;
            _log.Add("capture: SavedChanges found snapshot entries still pending (acceptAllChangesOnSuccess:false) -> skipped");
            return true;
        }

        private List<AuditLog> BuildRows(Pending p, string? email, string? name)
        {
            var rows = new List<AuditLog>();
            foreach (var s in p.Items)
            {
                var id = s.State == EntityState.Added ? (int?)s.Entry.Property("Id").CurrentValue : s.KeyBefore;
                rows.Add(new AuditLog
                {
                    CompanyId = 1,
                    UserId = ActorId,
                    UserEmail = BreakAuditRow ? null! : email ?? "?",
                    UserDisplayName = name ?? "?",
                    Action = $"Auto:{s.Type}:{s.State}",
                    EntityType = s.Type,
                    EntityId = id,
                    Description = $"{s.Type} ({id}) {s.State}",
                    Details = JsonSerializer.Serialize(new { v = 1, op = s.State.ToString(), changed = s.Changed }),
                    Timestamp = DateTime.UtcNow,
                    IpAddress = "spike",
                    UserAgent = "spike",
                });
            }
            return rows;
        }

        // ---- failure paths -------------------------------------------------------------------------------------------
        private void Drop(DbContext? c)
        {
            if (c is null || !_pending.TryGetValue(c, out var p)) return;
            _pending.Remove(c);
            if (p.Owned is not null) { p.Owned.Dispose(); _log.Add("capture: owned transaction rolled back (disposed uncommitted)"); }
        }

        public override void SaveChangesFailed(DbContextErrorEventData eventData)
        {
            FailedHookCalls++;
            Drop(eventData.Context);
            _log.Add("capture: SaveChangesFailed -> snapshot dropped");
        }

        public override InterceptionResult ThrowingConcurrencyException(ConcurrencyExceptionEventData eventData, InterceptionResult result)
        {
            ConcurrencyHookCalls++;
            Drop(eventData.Context);
            _log.Add("capture: ThrowingConcurrencyException -> snapshot dropped");
            return result;
        }

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(ConcurrencyExceptionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            => new(ThrowingConcurrencyException(eventData, result));

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            SaveChangesFailed(eventData);
            return Task.CompletedTask;
        }

        public override void SaveChangesCanceled(DbContextEventData eventData)
        {
            CanceledHookCalls++;
            Drop(eventData.Context);
            _log.Add("capture: SaveChangesCanceled -> snapshot dropped");
        }

        public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
        {
            SaveChangesCanceled(eventData);
            return Task.CompletedTask;
        }
    }

    // =================================================================================================================
    // Evidence collectors: ordered log of transactions, savepoints and commands (test-only).
    // =================================================================================================================
    private sealed class EventLog
    {
        private readonly List<string> _lines = new();
        public void Add(string line) => _lines.Add(line);
        public int Count(string prefix) => _lines.Count(l => l.StartsWith(prefix, StringComparison.Ordinal));
        public int IndexOf(string prefix) => _lines.FindIndex(l => l.StartsWith(prefix, StringComparison.Ordinal));
        public override string ToString() => string.Join(Environment.NewLine, _lines);
    }

    private sealed class SpikeTxLog : DbTransactionInterceptor
    {
        private readonly EventLog _log;
        public SpikeTxLog(EventLog log) => _log = log;
        private static string Id(TransactionEndEventData e) => e.TransactionId.ToString("N")[..4];

        public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        { _log.Add($"tx-begin {Id(eventData)}"); return result; }

        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        { _log.Add($"tx-begin {Id(eventData)}"); return new ValueTask<DbTransaction>(result); }

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
            => _log.Add($"tx-commit {Id(eventData)}");

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        { _log.Add($"tx-commit {Id(eventData)}"); return Task.CompletedTask; }

        public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
            => _log.Add($"tx-rollback {Id(eventData)}");

        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        { _log.Add($"tx-rollback {Id(eventData)}"); return Task.CompletedTask; }

        public override void CreatedSavepoint(DbTransaction transaction, TransactionEventData eventData) => _log.Add("  savepoint created");
        public override Task CreatedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
        { _log.Add("  savepoint created"); return Task.CompletedTask; }
        public override void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData) => _log.Add("  savepoint ROLLED BACK TO");
        public override Task RolledBackToSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
        { _log.Add("  savepoint ROLLED BACK TO"); return Task.CompletedTask; }
        public override void ReleasedSavepoint(DbTransaction transaction, TransactionEventData eventData) => _log.Add("  savepoint released");
        public override Task ReleasedSavepointAsync(DbTransaction transaction, TransactionEventData eventData, CancellationToken cancellationToken = default)
        { _log.Add("  savepoint released"); return Task.CompletedTask; }
    }

    private sealed class SpikeCmdLog : DbCommandInterceptor
    {
        private readonly EventLog _log;
        public SpikeCmdLog(EventLog log) => _log = log;

        private void Note(DbCommand c)
        {
            var text = c.CommandText.TrimStart().Replace('\r', ' ').Replace('\n', ' ');
            if (text.StartsWith("PRAGMA", StringComparison.Ordinal)) return;
            _log.Add("cmd: " + (text.Length > 44 ? text[..44] : text));
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        { Note(command); return result; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Note(command); return new ValueTask<InterceptionResult<DbDataReader>>(result); }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        { Note(command); return result; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        { Note(command); return new ValueTask<InterceptionResult<int>>(result); }
    }

    // =================================================================================================================
    // World: the real SqliteDbContextFixture seeds the schema + data; the context under test shares its connection and
    // carries the production interceptor pair (CompanyIdInterceptor, then the spike) plus the evidence collectors.
    // =================================================================================================================
    private sealed class World : IAsyncDisposable
    {
        public SqliteDbContextFixture Fx { get; private init; } = null!;
        public EventLog Log { get; private init; } = null!;
        public SpikeCapture Capture { get; private init; } = null!;
        public AppDbContext Ctx { get; private init; } = null!;

        public static async Task<World> CreateAsync()
        {
            var fx = await SqliteDbContextFixture.CreateAsync();
            var db = fx.Db;
            db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
            db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
            db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
            db.Companies.Add(new Company { Id = 1, Name = "Desk One", Slug = "d1", DisplayName = "Desk One", MoleculeId = 1 });
            db.Users.Add(new AppUser { Id = 7, Email = "actor@test", DisplayName = "Actor Seven", CompanyId = 1, IsActive = true });
            db.ShiftTypes.AddRange(
                new ShiftType { Id = 5, Key = "CUSTOM_A", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = 1, MoleculeId = 1, RowColor = "#112233" },
                new ShiftType { Id = 6, Key = "CUSTOM_B", Start = new TimeOnly(16, 0), End = new TimeOnly(23, 0), CompanyId = 1, MoleculeId = 1 });
            db.ShiftInstances.Add(new ShiftInstance { Id = 100, CompanyId = 1, ShiftTypeId = 5, WorkDate = new DateOnly(2026, 12, 15), Name = "Named", StaffingRequired = 1 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var log = new EventLog();
            var capture = new SpikeCapture(log);
            var companyIdInterceptor = new CompanyIdInterceptor(
                new ServiceCollection().BuildServiceProvider(), new ConfigurationBuilder().Build(), NullLogger<CompanyIdInterceptor>.Instance);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite((SqliteConnection)db.Database.GetDbConnection())
                .AddInterceptors(companyIdInterceptor, capture, new SpikeTxLog(log), new SpikeCmdLog(log))
                .Options;
            return new World { Fx = fx, Log = log, Capture = capture, Ctx = new AppDbContext(options, null) };
        }

        /// <summary>Audit rows as stored (read through a context WITHOUT the interceptors; call only when no transaction is open).</summary>
        public async Task<List<AuditLog>> AuditRows()
        {
            await using var plain = Fx.CreateContext();
            return await plain.AuditLogs.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Ctx.DisposeAsync();
            await Fx.DisposeAsync();
        }
    }
}
