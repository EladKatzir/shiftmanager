using System.Diagnostics;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.Helpers.AuditCaptureWorld;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-26 / B2: the real failure the shared-connection tests cannot show. A FILE database in WAL mode allows one writer at a time; when another
/// connection holds the write lock at the moment the audit rows are written, the nested save waits for the busy timeout (5 s, as in production) and then
/// fails with SQLITE_BUSY. The business change was committed before that, so it must stay committed; nothing may be thrown; the wait must be bounded;
/// an Error must say which rows were lost (types and counts, never values).
/// </summary>
public sealed class AuditCaptureBusyDatabaseTests
{
    /// <summary>Takes the write lock of a second connection the moment a save has completed, before the capture interceptor (registered after it) writes its rows.</summary>
    private sealed class LockAfterBusinessSave : SaveChangesInterceptor
    {
        private readonly SqliteConnection _other;
        public bool Armed { get; set; }
        public LockAfterBusinessSave(SqliteConnection other) => _other = other;

        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            Lock();
            return result;
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            Lock();
            return new ValueTask<int>(result);
        }

        private void Lock()
        {
            if (!Armed)
                return;
            Armed = false;
            using var cmd = _other.CreateCommand();
            cmd.CommandText = "BEGIN IMMEDIATE";
            cmd.ExecuteNonQuery();
        }
    }

    [Fact]
    public async Task WhenAnotherConnectionHoldsTheWriteLock_TheBusinessChangeStaysCommitted_NothingIsThrown_TheWaitIsBounded_AndTheLossIsLogged()
    {
        var path = Path.Combine(Path.GetTempPath(), "pt26_busy_" + Guid.NewGuid().ToString("N") + ".db");
        var connectionString = $"Data Source={path};Default Timeout=5";
        try
        {
            var log = new RecordingLogger<AuditChangeCaptureInterceptor>();
            var accessor = new FlowHttpContextAccessor();
            var capture = new AuditChangeCaptureInterceptor(accessor, new AuditCaptureSwitch(), log);

            await using var other = new SqliteConnection(connectionString);
            await other.OpenAsync();
            var locker = new LockAfterBusinessSave(other);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connectionString)
                .AddInterceptors(
                    new CompanyIdInterceptor(new ServiceCollection().BuildServiceProvider(), new ConfigurationBuilder().Build(), NullLogger<CompanyIdInterceptor>.Instance),
                    locker,
                    capture)
                .Options;

            await using var ctx = new AppDbContext(options, null);
            await ctx.Database.EnsureCreatedAsync();
            await ctx.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
            AuditCaptureWorld.Seed(ctx);
            ctx.ChangeTracker.Clear();
            accessor.HttpContext = AuditCaptureKit.SignedIn(Actor);

            var a = await ctx.ShiftAssignments.SingleAsync(x => x.Id == AssignmentId);
            a.Note = "committed before the lock";
            locker.Armed = true;
            var watch = Stopwatch.StartNew();

            var act = async () => await ctx.SaveChangesAsync();
            await act.Should().NotThrowAsync("an audit failure never fails the business save");
            watch.Stop();

            // Bounded: the busy timeout (5 s), not the 30 s command default and not forever.
            watch.Elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(3), "the nested save really waited for the lock");
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));

            using (var release = other.CreateCommand())
            {
                release.CommandText = "ROLLBACK";
                release.ExecuteNonQuery();
            }

            await using (var check = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options, null))
            {
                (await check.ShiftAssignments.AsNoTracking().SingleAsync(x => x.Id == AssignmentId)).Note.Should().Be("committed before the lock");
                (await check.AuditLogs.AsNoTracking().CountAsync()).Should().Be(0, "the audit rows were lost, the business change was not");
            }

            ctx.ChangeTracker.Entries<ShiftManager.Models.AuditLog>().Should().BeEmpty("the rows that failed to save were detached");
            var error = log.Messages(LogLevel.Error).Should().ContainSingle().Subject;
            error.Should().Contain("LOST").And.Contain("ShiftAssignment Modified x1").And.Contain("SQLite error 5");
            error.Should().NotContain("committed before the lock");

            // The context is not poisoned: the next save works and writes its own row.
            a.Note = "after the lock";
            await ctx.SaveChangesAsync();
            await using var after = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options, null);
            (await after.AuditLogs.AsNoTracking().ToListAsync()).Should().ContainSingle().Which.Action.Should().Be("Auto:ShiftAssignment:Modified");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            {
                try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { /* a temp file; the OS cleans it */ }
            }
        }
    }
}
