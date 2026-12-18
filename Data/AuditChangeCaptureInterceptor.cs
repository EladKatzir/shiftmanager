using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Services.Audit;

namespace ShiftManager.Data;

/// <summary>
/// PT-26 (B2): writes an audit row for every saved change to the 45 allow-listed entity types, automatically, so a page that forgets to call the
/// audit service is still covered. See <c>docs/notes-excel/07_PLAYTEST_FIXES/task-PT-26-design.md</c> for the design and the spike that proved it.
///
/// <list type="bullet">
/// <item><b>SavingChanges</b> reads the pending changes (after DetectChanges) into a snapshot kept per context. <b>SavedChanges</b> turns the
/// snapshot into rows, adds them to the SAME context and calls SaveChanges once more under an AsyncLocal guard (the nested save is not captured).
/// The nested save runs inside the caller's transaction when there is one; with no transaction it is a second short transaction after the business
/// commit, so an audit failure (or a crash in between) loses the audit row, never the business change.</item>
/// <item><b>Fail-open everywhere.</b> Any exception while snapshotting, building rows or writing them is caught and logged as an Error (entity types,
/// operations and counts, never a value); the business save is never failed by the audit. A snapshot is dropped on every failure, concurrency and
/// cancellation hook, and always reset at the start of the next save.</item>
/// <item>Capture runs only when the switch is on, the guard is not set and the request has an authenticated person (a cookie user or an API key's
/// owner). Seeders, migrations, hosted jobs and the anonymous sign-in write nothing.</item>
/// <item>Inside an open <see cref="IAuditBulkScope"/> the changes are COUNTED for the scope's summary and no rows are written.</item>
/// </list>
/// </summary>
public sealed class AuditChangeCaptureInterceptor : SaveChangesInterceptor
{
    /// <summary>Where the actor of the current request is cached (<see cref="HttpContext.Items"/>).</summary>
    internal const string ActorItemKey = "ShiftManager.AuditCapture.Actor";

    /// <summary>
    /// How long the audit write may wait for the database outside a caller's transaction, in seconds. The production connection strings carry no timeout,
    /// so a busy database (another writer holds the lock) would otherwise hold the request for Microsoft.Data.Sqlite's 30 s default.
    /// </summary>
    internal const int AuditWriteTimeoutSeconds = 5;

    private readonly IHttpContextAccessor _accessor;
    private readonly IAuditCaptureSwitch _switch;
    private readonly ILogger<AuditChangeCaptureInterceptor> _logger;
    private readonly AsyncLocal<bool> _writing = new();
    private readonly ConditionalWeakTable<DbContext, Pending> _pending = new();

    public AuditChangeCaptureInterceptor(
        IHttpContextAccessor accessor,
        IAuditCaptureSwitch captureSwitch,
        ILogger<AuditChangeCaptureInterceptor> logger)
    {
        _accessor = accessor;
        _switch = captureSwitch;
        _logger = logger;
    }

    /// <summary>Whether a snapshot is waiting for the SavedChanges of this context (for tests of the drop hooks).</summary>
    internal bool HasPending(DbContext context) => _pending.TryGetValue(context, out _);

    private sealed class Pending
    {
        public Pending(CaptureResult capture, int actorId, HttpContext http)
        {
            Capture = capture;
            ActorId = actorId;
            Http = http;
        }

        public CaptureResult Capture { get; }
        public int ActorId { get; }
        public HttpContext Http { get; }
    }

    // ----- SavingChanges: snapshot ---------------------------------------------------------------------------------------

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        TakeSnapshot(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        TakeSnapshot(eventData.Context);
        return new ValueTask<InterceptionResult<int>>(result);
    }

    private void TakeSnapshot(DbContext? context)
    {
        if (context == null)
            return;
        try
        {
            // A snapshot that is still here belongs to a save that never reached a hook (it must never be replayed).
            _pending.Remove(context);
            if (_writing.Value)
                return;
            if (!_switch.IsOn)
                return;
            var http = _accessor.HttpContext;
            if (http == null || !TryGetActorId(http, out var actorId))
                return;

            var countOnly = AuditBulkScope.OpenFrame() != null;
            var capture = AuditCaptureEngine.Capture(context.ChangeTracker, withValues: !countOnly, _logger);
            if (capture.Total > 0)
                _pending.AddOrUpdate(context, new Pending(capture, actorId, http));
        }
        catch (Exception ex)
        {
            DropSnapshot(context);
            _logger.LogError("Audit capture could not read the pending changes ({ErrorType}); this save is NOT audited. Pending: {Summary}",
                ex.GetType().Name, SummarizePending(context));
        }
    }

    private static bool TryGetActorId(HttpContext http, out int actorId)
    {
        actorId = 0;
        var user = http.User;
        if (user?.Identity?.IsAuthenticated != true)
            return false;
        // A cookie user carries NameIdentifier; an API key's principal carries UserId (the key's owner).
        return (int.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out actorId) && actorId > 0)
            || (int.TryParse(user.FindFirst("UserId")?.Value, out actorId) && actorId > 0);
    }

    // ----- SavedChanges: write -------------------------------------------------------------------------------------------

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        var context = eventData.Context;
        if (context == null || !TryTake(context, out var pending))
            return result;
        try
        {
            if (!ReadyToWrite(context, pending))
                return result;
            var actor = await GetActorAsync(context, pending);
            var rows = BuildRows(pending, actor);
            if (rows.Count > 0)
                await WriteAsync(context, rows);
        }
        catch (Exception ex)
        {
            LogLostRows(ex, pending);
        }
        return result;
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        var context = eventData.Context;
        if (context == null || !TryTake(context, out var pending))
            return result;
        try
        {
            if (!ReadyToWrite(context, pending))
                return result;
            var actor = GetActor(context, pending);
            var rows = BuildRows(pending, actor);
            if (rows.Count > 0)
                Write(context, rows);
        }
        catch (Exception ex)
        {
            LogLostRows(ex, pending);
        }
        return result;
    }

    private bool TryTake(DbContext context, out Pending pending)
    {
        if (!_pending.TryGetValue(context, out pending!))
            return false;
        _pending.Remove(context);
        return !_writing.Value;
    }

    /// <summary>False when nothing is to be written now: the changes were only counted for a bulk scope, or the save left somebody else's changes pending.</summary>
    private bool ReadyToWrite(DbContext context, Pending pending)
    {
        if (!pending.Capture.WithValues)
        {
            AuditBulkScope.TryCount(pending.Capture);
            return false;
        }

        // Nested-save hygiene: a nested SaveChanges would also save every other pending entry (acceptAllChangesOnSuccess:false leaves the
        // business entries pending). It is never ours to save: skip, and say so.
        var detect = context.ChangeTracker.AutoDetectChangesEnabled;
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            foreach (var entry in context.ChangeTracker.Entries())
            {
                if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                {
                    _logger.LogWarning("Audit capture skipped: the save left other changes pending (acceptAllChangesOnSuccess:false?); {Summary} not written",
                        SummarizeCounts(pending.Capture));
                    return false;
                }
            }
        }
        finally
        {
            context.ChangeTracker.AutoDetectChangesEnabled = detect;
        }
        return true;
    }

    private List<AuditLog> BuildRows(Pending pending, AuditActor actor)
        => AuditCaptureEngine.ToRows(
            pending.Capture,
            actor,
            () => TenantOf(pending.Http),
            DateTime.UtcNow,
            (type, op) => _logger.LogError("Audit row dropped: no desk for {Type} {Operation} (the entity names none and the request has no tenant)", type, op));

    private static int TenantOf(HttpContext http)
    {
        try
        {
            return http.RequestServices?.GetService<ITenantResolver>()?.GetCurrentTenantId() ?? 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    // ----- the actor ---------------------------------------------------------------------------------------------------------

    /// <summary>The actor of a request with the id it was looked up for (a request object is only trusted for that id).</summary>
    internal sealed record CachedActor(int ActorId, AuditActor Actor);

    private static AuditActor? CachedActorOf(Pending pending)
        => pending.Http.Items.TryGetValue(ActorItemKey, out var cached) && cached is CachedActor entry && entry.ActorId == pending.ActorId
            ? entry.Actor
            : null;

    private async Task<AuditActor> GetActorAsync(DbContext context, Pending pending)
    {
        if (CachedActorOf(pending) is { } cached)
            return cached;
        // SECURITY-AUDITED: IgnoreQueryFilters() is SAFE here. The lookup is by the primary key of the ACTING user (the authenticated caller's own
        // id, taken from the signed-in principal, never from the request body) and reads only Email and DisplayName for the denormalised actor
        // columns of the audit row; nothing read is returned to a caller. The tenant filter would hide an actor who works on a desk that is not his
        // home desk (an Owner, a multi-desk member) and the row would name him "deleted".
        var found = await context.Set<AppUser>().IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == pending.ActorId)
            .Select(u => new { u.Email, u.DisplayName })
            .FirstOrDefaultAsync(CancellationToken.None);
        return Remember(pending, found?.Email, found?.DisplayName);
    }

    private AuditActor GetActor(DbContext context, Pending pending)
    {
        if (CachedActorOf(pending) is { } cached)
            return cached;
        // SECURITY-AUDITED: see GetActorAsync (same lookup, synchronous overload).
        var found = context.Set<AppUser>().IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == pending.ActorId)
            .Select(u => new { u.Email, u.DisplayName })
            .FirstOrDefault();
        return Remember(pending, found?.Email, found?.DisplayName);
    }

    private static AuditActor Remember(Pending pending, string? email, string? displayName)
    {
        var http = pending.Http;
        var actor = email == null
            // No Users row (a deleted user): AuditLogs.UserId has a foreign key to Users, so the row carries no user link; the id stays readable in the name.
            ? new AuditActor(null, $"deleted-user-{pending.ActorId}", $"User #{pending.ActorId} (deleted)", IpOf(http), UserAgentOf(http))
            : new AuditActor(pending.ActorId, email, displayName ?? string.Empty, IpOf(http), UserAgentOf(http));
        http.Items[ActorItemKey] = new CachedActor(pending.ActorId, actor);
        return actor;
    }

    private static string IpOf(HttpContext http) => http.Connection?.RemoteIpAddress?.ToString() ?? "Unknown";

    private static string UserAgentOf(HttpContext http) => http.Request?.Headers["User-Agent"].ToString() ?? "Unknown";

    // ----- the nested save -----------------------------------------------------------------------------------------------------

    private async Task WriteAsync(DbContext context, List<AuditLog> rows)
    {
        var detect = context.ChangeTracker.AutoDetectChangesEnabled;
        var timeout = context.Database.GetCommandTimeout();
        var bounded = context.Database.CurrentTransaction == null;
        _writing.Value = true;
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            // In the caller's transaction the write lock is already the caller's; outside one the audit write must not wait the 30 s default.
            if (bounded)
                context.Database.SetCommandTimeout(AuditWriteTimeoutSeconds);
            context.Set<AuditLog>().AddRange(rows);
            // CancellationToken.None: the business change is committed already; a cancelled request must not leave it half-audited.
            await context.SaveChangesAsync(CancellationToken.None);
        }
        finally
        {
            if (bounded)
                context.Database.SetCommandTimeout(timeout);
            DetachAll(context, rows);
            context.ChangeTracker.AutoDetectChangesEnabled = detect;
            _writing.Value = false;
        }
    }

    private void Write(DbContext context, List<AuditLog> rows)
    {
        var detect = context.ChangeTracker.AutoDetectChangesEnabled;
        var timeout = context.Database.GetCommandTimeout();
        var bounded = context.Database.CurrentTransaction == null;
        _writing.Value = true;
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            if (bounded)
                context.Database.SetCommandTimeout(AuditWriteTimeoutSeconds);
            context.Set<AuditLog>().AddRange(rows);
            context.SaveChanges();
        }
        finally
        {
            if (bounded)
                context.Database.SetCommandTimeout(timeout);
            DetachAll(context, rows);
            context.ChangeTracker.AutoDetectChangesEnabled = detect;
            _writing.Value = false;
        }
    }

    /// <summary>Takes the audit rows out of the change tracker: after a failed save they must not make the caller's next save fail; after a good one they
    /// would only grow the tracker.</summary>
    private static void DetachAll(DbContext context, List<AuditLog> rows)
    {
        foreach (var row in rows)
        {
            try
            {
                context.Entry(row).State = EntityState.Detached;
            }
            catch (Exception)
            {
                // The context may be in a state where an entry cannot be touched; the row stays in memory only.
            }
        }
    }

    // ----- failure paths ------------------------------------------------------------------------------------------------------

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => DropSnapshot(eventData.Context);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        DropSnapshot(eventData.Context);
        return Task.CompletedTask;
    }

    // EF does NOT raise SaveChangesFailed for a concurrency conflict; it raises this one instead (spike case 4).
    public override InterceptionResult ThrowingConcurrencyException(ConcurrencyExceptionEventData eventData, InterceptionResult result)
    {
        DropSnapshot(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(ConcurrencyExceptionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        DropSnapshot(eventData.Context);
        return new ValueTask<InterceptionResult>(result);
    }

    public override void SaveChangesCanceled(DbContextEventData eventData) => DropSnapshot(eventData.Context);

    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        DropSnapshot(eventData.Context);
        return Task.CompletedTask;
    }

    private void DropSnapshot(DbContext? context)
    {
        if (context == null)
            return;
        try
        {
            _pending.Remove(context);
        }
        catch (Exception)
        {
            // Removing from a weak table cannot meaningfully fail; never let a hook throw into EF.
        }
    }

    // ----- logging (types, operations and counts only: never a value) ---------------------------------------------------------

    private void LogLostRows(Exception ex, Pending pending)
    {
        var code = (ex as DbUpdateException)?.InnerException is Microsoft.Data.Sqlite.SqliteException sqlite ? $" SQLite error {sqlite.SqliteErrorCode}" : string.Empty;
        _logger.LogError(
            "Audit rows were LOST ({ErrorType}{Code}); the business change was saved. Lost: {Summary}",
            ex.GetType().Name, code, SummarizeCounts(pending.Capture));
    }

    private static string SummarizeCounts(CaptureResult capture)
        => capture.Counts.Count == 0
            ? "nothing"
            : string.Join(", ", capture.Counts.OrderBy(t => t.Key, StringComparer.Ordinal)
                .SelectMany(t => t.Value.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{t.Key} {o.Key} x{o.Value}")));

    private static string SummarizePending(DbContext context)
    {
        var detect = context.ChangeTracker.AutoDetectChangesEnabled;
        try
        {
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            var counts = context.ChangeTracker.Entries()
                .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .GroupBy(e => $"{e.Metadata.ClrType.Name} {e.State}")
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key} x{g.Count()}");
            return string.Join(", ", counts);
        }
        catch (Exception)
        {
            return "unavailable";
        }
        finally
        {
            context.ChangeTracker.AutoDetectChangesEnabled = detect;
        }
    }
}
