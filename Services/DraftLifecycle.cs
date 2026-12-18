using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;
using ShiftManager.Services.Audit;

namespace ShiftManager.Services;

// SECURITY-AUDITED: this orchestrator reads/writes draft sessions with NO tenant query filter — sandboxes
// are keyed by explicit OwnerUserId and scoped by molecule (shifts/chores) or global (on-call). Draft-entry
// grants are checked by the surface's page handler; commit RE-authorizes every touched cell per-surface
// (Spec F §5b, §7) through the reconciler before any live write, inside the transaction.
// FND-07 (PDR-05, the approved exception to "never change draft commit"): an annotation pass runs inside the same
// transaction, after the scheduling cells and before the session is marked committed — see CommitAsync.
public partial class DraftLifecycle : IDraftLifecycle
{
    private readonly AppDbContext _db;
    private readonly IReadOnlyDictionary<DraftSurface, IDraftReconciler> _reconcilers;
    private readonly IDraftAnnotationStaging? _annotationStaging;
    private readonly IAnnotationFeature? _annotationFeature;
    private readonly ILogger<DraftLifecycle>? _logger;
    private readonly IAuditBulkScope? _bulkScope;

    /// <param name="db">The request's context; the commit transaction is opened on it.</param>
    /// <param name="reconcilers">One per surface.</param>
    /// <param name="annotationStaging">FND-07: the staged-annotation pass. Optional so that existing constructions
    /// compile unchanged; without it a commit never touches annotations.</param>
    /// <param name="annotationFeature">FND-07: FF_CALENDAR_ANNOTATIONS. Without it (or with the switch off) staged
    /// annotations are dropped and reported at commit, never applied.</param>
    /// <param name="logger">FX-FINAL (final review M-1): where a failed best-effort send after the commit is reported.
    /// Optional so that existing constructions compile unchanged; without it the failure is not reported.</param>
    /// <param name="bulkScope">PT-26 (B3): the audit bulk scope. A commit writes ONE <c>DraftCommitted</c> summary row instead of one automatic
    /// row per saved entity. Optional so that existing constructions compile unchanged; without it the commit's saves are audited one by one.</param>
    public DraftLifecycle(AppDbContext db, IEnumerable<IDraftReconciler> reconcilers,
        IDraftAnnotationStaging? annotationStaging = null, IAnnotationFeature? annotationFeature = null,
        ILogger<DraftLifecycle>? logger = null, IAuditBulkScope? bulkScope = null)
    {
        _db = db;
        // One reconciler per surface. Duplicate registrations are a DI misconfiguration — fail loud.
        _reconcilers = reconcilers.ToDictionary(r => r.Surface);
        _annotationStaging = annotationStaging;
        _annotationFeature = annotationFeature;
        _logger = logger;
        _bulkScope = bulkScope;
    }

    private IDraftReconciler ReconcilerFor(DraftSurface surface) =>
        _reconcilers.TryGetValue(surface, out var r)
            ? r
            : throw new InvalidOperationException($"No IDraftReconciler is registered for draft surface {surface}.");

    private static DraftScope ScopeOf(DraftSession s) =>
        new(s.Surface, s.MoleculeId, s.JobTypeId, s.AreaId, s.WeekStart, s.WeekEnd);

    public Task<DraftSession?> GetActiveAsync(int ownerUserId, DraftScope scope)
        => _db.DraftSessions.FirstOrDefaultAsync(d =>
            d.OwnerUserId == ownerUserId
            && d.Surface == scope.Surface
            && d.MoleculeId == scope.MoleculeId
            && d.JobTypeId == scope.JobTypeId
            && d.AreaId == scope.AreaId
            && d.WeekStart == scope.WeekStart
            && d.Status == DraftSessionStatus.Active);

    public async Task<DraftSession> EnterAsync(int ownerUserId, DraftScope scope)
    {
        var existing = await GetActiveAsync(ownerUserId, scope);
        if (existing != null) return existing;

        var session = new DraftSession
        {
            OwnerUserId = ownerUserId,
            Surface = scope.Surface,
            MoleculeId = scope.MoleculeId,
            JobTypeId = scope.JobTypeId,
            AreaId = scope.AreaId,
            WeekStart = scope.WeekStart,
            WeekEnd = scope.WeekEnd,
            Status = DraftSessionStatus.Active
        };
        _db.DraftSessions.Add(session);
        await _db.SaveChangesAsync(); // filtered-unique index is the race safety-net for the single-active invariant
        return session;
    }

    public async Task DiscardAsync(int draftSessionId, int ownerUserId)
    {
        var session = await _db.DraftSessions
            .FirstOrDefaultAsync(d => d.Id == draftSessionId && d.OwnerUserId == ownerUserId);
        if (session == null) return;
        _db.DraftSessions.Remove(session); // cells cascade
        await _db.SaveChangesAsync();
    }

    public async Task<DraftCommitResult> CommitAsync(int draftSessionId, int actingUserId,
        IReadOnlyList<AnnotationResolution>? annotationResolutions = null)
    {
        var empty = new DraftCommitResult(false,
            Array.Empty<CellRef>(), Array.Empty<CellRef>(), Array.Empty<CellRef>(),
            Array.Empty<DraftValidationIssue>(), Array.Empty<string>());

        var session = await _db.DraftSessions
            .FirstOrDefaultAsync(d => d.Id == draftSessionId && d.Status == DraftSessionStatus.Active);
        if (session == null) return empty;

        var reconciler = ReconcilerFor(session.Surface);
        var scope = ScopeOf(session);
        var cells = await reconciler.LoadTouchedCellsAsync(draftSessionId);

        var applied = new List<CellRef>();
        var skipped = new List<CellRef>();
        var unauthorized = new List<CellRef>();
        var issues = new List<DraftValidationIssue>();
        var notifyGroups = new HashSet<string>(StringComparer.Ordinal);

        // FND-07: the switch is read once, before the transaction (it decides apply vs drop for this commit).
        var annotationsOn = _annotationStaging != null && _annotationFeature != null
            && await _annotationFeature.IsEnabledAsync();

        // PT-26 (B3): a commit is ONE summary audit row ("Committed draft 12 (Shifts): 37 changes"), not one automatic row per saved
        // entity. The scope is opened BEFORE the transaction: on a failure the transaction is disposed (rolled back) first and the scope
        // after it, and a scope that was never completed writes nothing. The refusals above (no active session) never reach this line.
        // The count is appended only when changes were really counted (capture on, a catalog entity changed): "Committed draft 12 (Shifts): 37 changes",
        // "... 1 change", or just "Committed draft 12 (Shifts)" - never a "0 changes" the capture did not count.
        await using var bulk = _bulkScope?.Begin("DraftCommitted", "DraftSession", session.Id,
            "Committed draft " + session.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + " (" + session.Surface + ")",
            ": {changes} change{s}");

        // Spec F §5: EVERYTHING below is inside the transaction (closes the drift TOCTOU — the live re-read and
        // the reconcile write are not separable by another writer). Per-cell skip replaces all-or-nothing abort.
        await using var tx = await _db.Database.BeginTransactionAsync();

        // FX-FINAL (final server review M-9): the rollback path of a refused commit (an unresolved annotation clash, a foreign
        // resolution, any exception) also clears the change tracker — the rows this commit saved were rolled back with the
        // transaction, so the scoped context must not keep tracking them. The exception, the rollback and the data are unchanged.
        AnnotationApplyResult? annotationResult = null;
        var annotationsNotPublished = 0;
        try
        {
            foreach (var cell in cells)
            {
                if (cell.Staged == cell.Baseline) continue; // untouched-in-effect ⇒ never a conflict, nothing to apply
                var cellRef = Describe(scope.Surface, cell.Cell);

                // (a) Drift check — per-cell SKIP (do NOT abort the commit). This is the locked policy (F §2.1).
                var live = await reconciler.ReadLiveAsync(scope, cell.Cell);
                if (live != cell.Baseline) { skipped.Add(cellRef); continue; }

                // (b) Re-authorize the cell at commit — grants are NOT trusted from stage time (F §5b, §7).
                if (!await reconciler.AuthorizeCellAsync(actingUserId, scope, cell.Cell)) { unauthorized.Add(cellRef); continue; }

                // (c) Reconcile staged→live; collect per-user hard-error skips (the rest of the cell still applies).
                var cellIssues = await reconciler.ReconcileCellAsync(actingUserId, scope, cell);
                if (cellIssues.Count > 0) issues.AddRange(cellIssues);
                applied.Add(cellRef);
                foreach (var g in reconciler.NotifyGroupsFor(scope, cell.Cell)) notifyGroups.Add(g);
            }

            // FND-07 (PDR-05): the annotation pass, inside the same transaction. Switch on: re-authorize, re-check versions
            // and apply; an unresolved clash or a foreign resolution THROWS, so `tx` is disposed uncommitted and NOTHING of
            // this commit is applied — scheduling cells included (the caller answers 409 / 400). Switch off: the session's
            // staged annotations are dropped (counted for the report) and the commit is never blocked by them.
            if (_annotationStaging != null)
            {
                if (annotationsOn)
                    annotationResult = await _annotationStaging.ApplyAsync(session,
                        annotationResolutions ?? Array.Empty<AnnotationResolution>(), actingUserId);
                else
                    annotationsNotPublished = await _annotationStaging.DropStagedAsync(session);
            }

            session.Status = DraftSessionStatus.Committed;
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            bulk?.Complete();
        }
        catch
        {
            _db.ChangeTracker.Clear();
            throw;
        }

        // The summary is written NOW, right after the commit (disposing twice is harmless: the scope's own end-of-method dispose is a no-op).
        // The broadcast and the annotation publish below are not part of the commit's changes and must not be counted into it.
        if (bulk != null)
            await bulk.DisposeAsync();

        // Spec F §5.6: after the commit succeeds, fire SignalR once per distinct group (best-effort).
        if (notifyGroups.Count > 0)
        {
            try { await reconciler.BroadcastAsync(notifyGroups); }
            catch (Exception ex)
            {
                // Real-time notify is best-effort: a failed broadcast must not fail an applied commit — but it is reported
                // (FX-FINAL, final server review M-1), so a stale peer calendar can be explained from the log.
                if (_logger is not null)
                    LogBroadcastFailed(_logger, ex, session.Id);
            }
        }

        // FND-07: annotation audit rows and content-free events only after the transaction committed (best effort).
        if (annotationResult != null && annotationResult.Applied.Count > 0)
        {
            try { await _annotationStaging!.PublishAsync(annotationResult); }
            catch (Exception ex)
            {
                // Best effort, as above — the annotations are committed; only their audit rows and live events are missing.
                if (_logger is not null)
                    LogAnnotationPublishFailed(_logger, ex, session.Id);
            }
        }

        return new DraftCommitResult(true, applied, skipped, unauthorized, issues, notifyGroups.ToList())
        {
            // Null unless annotations are involved: switch on, or staged rows dropped by a switch-off commit — so a
            // switch-off commit of a draft that never staged one reports exactly what it reported before FND-07.
            Annotations = annotationResult != null
                ? new DraftAnnotationCommitSummary(annotationResult.Applied.Count, 0, annotationResult.KeptLive,
                    annotationResult.Unauthorized, annotationResult.Rejected)
                : annotationsNotPublished > 0
                    ? new DraftAnnotationCommitSummary(0, annotationsNotPublished, Array.Empty<int>(),
                        Array.Empty<RefusedAnnotation>(), Array.Empty<RefusedAnnotation>())
                    : null
        };
    }

    [LoggerMessage(EventId = 19600, Level = LogLevel.Warning,
        Message = "Draft commit {DraftSessionId}: the calendar broadcast failed after the commit was applied; other open calendars stay stale until they reload")]
    private static partial void LogBroadcastFailed(ILogger logger, Exception exception, int draftSessionId);

    [LoggerMessage(EventId = 19601, Level = LogLevel.Warning,
        Message = "Draft commit {DraftSessionId}: the annotation audit rows or live events failed after the commit was applied")]
    private static partial void LogAnnotationPublishFailed(ILogger logger, Exception exception, int draftSessionId);

    private static CellRef Describe(DraftSurface surface, CellKey cell) =>
        new(surface, cell.RowId, cell.Date,
            string.Concat(surface.ToString(), ":", cell.RowId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                          "@", cell.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
}
