using System.Globalization;
using Microsoft.Extensions.Logging;

namespace ShiftManager.Services.Audit;

/// <summary>
/// PT-26 (B2): a scope around a mass operation (a draft commit, a program generator). While it is open the automatic capture COUNTS the changes
/// of every save instead of writing one audit row per entity; when the scope is disposed after <see cref="AuditBulkHandle.Complete"/> and it has a
/// summary action, ONE summary row is written through <see cref="IAuditLogService"/> (which never saves somebody else's pending work).
/// A scope without a summary action (<c>summaryAction == null</c>) is SUPPRESS-ONLY: the changes are dropped, because the operation writes its own
/// hand-written row.
///
/// <code>
/// await using var bulk = _bulkScope.Begin("DraftCommitted", "DraftSession", id, "Committed draft 12 (Shifts)", ": {changes} change{s}");
/// ... the work, the saves ...
/// bulk.Complete();
/// </code>
///
/// <c>{changes}</c> in the description is replaced by the total number of counted changes. The scope is ambient (an AsyncLocal frame): it follows the
/// flow of the caller into every await, and two parallel flows never see each other's frame. Nested scopes: counts go to the INNERMOST open scope.
///
/// A summary must never claim a count it does not have. The capture counts a save only while <see cref="IAuditCaptureSwitch"/> is on, and only for the
/// entities of the capture catalog. So the optional <c>countClause</c> (for example <c>": {changes} change{s}"</c>) is appended to the description ONLY
/// when changes were really counted (<c>{changes}</c> = the total, <c>{s}</c> = "" for one and "s" otherwise). The switch is read ONCE, at <c>Begin</c>:
/// when it was off then, the summary has no count wording and no Details (an empty count would read as "nothing changed"); when it was on and nothing was
/// counted (a commit that changed only what the catalog does not track), there is no count wording either and the Details are the empty bulk summary.
/// </summary>
public interface IAuditBulkScope
{
    /// <summary>Opens a scope. Synchronous on purpose: an async Begin would set the ambient frame in a copied context the caller never sees.</summary>
    /// <param name="summaryAction">The Action of the summary row, or null for a suppress-only scope.</param>
    /// <param name="entityType">The EntityType of the summary row.</param>
    /// <param name="entityId">The EntityId of the summary row.</param>
    /// <param name="description">The Description of the summary row; <c>{changes}</c> becomes the total count.</param>
    /// <param name="countClause">Text appended to the description ONLY when the scope really counted changes: <c>{changes}</c> is the total, <c>{s}</c> is
    /// "" for one change and "s" for more. Null: the description is used as written.</param>
    AuditBulkHandle Begin(string? summaryAction, string entityType, int? entityId, string description, string? countClause = null);
}

/// <summary>The handle of an open <see cref="IAuditBulkScope"/>.</summary>
public sealed class AuditBulkHandle : IAsyncDisposable
{
    private readonly AuditBulkScope _owner;
    private readonly AuditBulkScope.Frame _frame;
    private int _disposed;

    internal AuditBulkHandle(AuditBulkScope owner, AuditBulkScope.Frame frame)
    {
        _owner = owner;
        _frame = frame;
    }

    /// <summary>Marks the operation as successful: the summary row (if the scope has one) is written when the scope is disposed.</summary>
    public void Complete() => _frame.Completed = true;

    /// <summary>
    /// Closes the scope, then writes the summary. NOT an <c>async</c> method: the close and the restore of the ambient frame run synchronously in the
    /// CALLER's context before the first await, so the caller sees the restored state right after <c>await using</c> (an async method's context
    /// changes never flow back to its caller).
    /// </summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return ValueTask.CompletedTask;
        AuditBulkScope.Close(_frame);
        return new ValueTask(_owner.WriteSummaryAsync(_frame));
    }
}

/// <inheritdoc />
public sealed class AuditBulkScope : IAuditBulkScope
{
    internal sealed class Frame
    {
        private readonly object _gate = new();

        public Frame? Parent { get; init; }
        public string? SummaryAction { get; init; }
        public string EntityType { get; init; } = string.Empty;
        public int? EntityId { get; init; }
        public string Description { get; init; } = string.Empty;
        public string? CountClause { get; init; }

        /// <summary>Whether the capture was on when the scope was opened (read once: a flip in the middle must not make a partial count look whole).</summary>
        public bool CaptureWasOn { get; init; } = true;

        public volatile bool Closed;
        public volatile bool Completed;
        private readonly Dictionary<string, Dictionary<string, int>> _counts = new(StringComparer.Ordinal);
        private int _total;

        public void Add(CaptureResult capture)
        {
            lock (_gate)
            {
                foreach (var (type, ops) in capture.Counts)
                {
                    if (!_counts.TryGetValue(type, out var mine))
                        _counts[type] = mine = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var (op, n) in ops)
                        mine[op] = mine.GetValueOrDefault(op) + n;
                }
                _total += capture.Total;
            }
        }

        public (int Total, IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Counts) Snapshot()
        {
            lock (_gate)
                return (_total, _counts.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, int>)new Dictionary<string, int>(kv.Value), StringComparer.Ordinal));
        }
    }

    private static readonly AsyncLocal<Frame?> Current = new();

    private readonly IAuditLogService _audit;
    private readonly ILogger<AuditBulkScope> _logger;
    private readonly IAuditCaptureSwitch? _captureSwitch;

    /// <param name="audit">Where the summary row is written.</param>
    /// <param name="logger">The log of a summary that could not be written.</param>
    /// <param name="captureSwitch">Optional: without one the capture counts as on.</param>
    public AuditBulkScope(IAuditLogService audit, ILogger<AuditBulkScope> logger, IAuditCaptureSwitch? captureSwitch = null)
    {
        _audit = audit;
        _logger = logger;
        _captureSwitch = captureSwitch;
    }

    /// <inheritdoc />
    public AuditBulkHandle Begin(string? summaryAction, string entityType, int? entityId, string description, string? countClause = null)
    {
        var frame = new Frame
        {
            Parent = Current.Value,
            SummaryAction = summaryAction,
            EntityType = entityType,
            EntityId = entityId,
            Description = description,
            CountClause = countClause,
            CaptureWasOn = _captureSwitch?.IsOn ?? true,
        };
        Current.Value = frame;
        return new AuditBulkHandle(this, frame);
    }

    /// <summary>The innermost scope that is still open in this flow, or null. A closed frame is walked past, so a restore that did not reach this flow
    /// (a scope disposed from another flow) can never leave capture suppressed.</summary>
    internal static Frame? OpenFrame()
    {
        for (var frame = Current.Value; frame != null; frame = frame.Parent)
            if (!frame.Closed)
                return frame;
        return null;
    }

    /// <summary>Adds the counts of one save to the innermost open scope. False when no scope is open (the caller writes its own rows).</summary>
    internal static bool TryCount(CaptureResult capture)
    {
        var frame = OpenFrame();
        if (frame == null)
            return false;
        frame.Add(capture);
        return true;
    }

    internal static void Close(Frame frame)
    {
        frame.Closed = true;
        if (ReferenceEquals(Current.Value, frame))
            Current.Value = frame.Parent;
    }

    internal async Task WriteSummaryAsync(Frame frame)
    {
        if (!frame.Completed || frame.SummaryAction == null)
            return;
        try
        {
            var (total, counts) = frame.Snapshot();
            var number = total.ToString(CultureInfo.InvariantCulture);
            var description = frame.Description.Replace("{changes}", number, StringComparison.Ordinal);

            // The count wording only when changes were really counted: the capture was on at Begin and at least one change reached the scope.
            if (frame.CaptureWasOn && total > 0 && frame.CountClause != null)
                description += frame.CountClause
                    .Replace("{changes}", number, StringComparison.Ordinal)
                    .Replace("{s}", total == 1 ? string.Empty : "s", StringComparison.Ordinal);

            // Capture off at Begin: no Details at all (an empty count would read as "nothing changed").
            var details = frame.CaptureWasOn ? AuditChangeDetails.BuildBulk(counts) : null;
            await _audit.LogAsync(new AuditEntry(frame.SummaryAction, frame.EntityType, frame.EntityId, description, details));
        }
        catch (Exception ex)
        {
            // The audit service is fail-open already; this is the last net. The operation that was summarised has succeeded and must stay so.
            _logger.LogError("Audit bulk summary {Action} could not be written ({ErrorType})", frame.SummaryAction, ex.GetType().Name);
        }
    }
}
