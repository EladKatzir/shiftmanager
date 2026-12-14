using FluentAssertions;
using Microsoft.Extensions.Logging;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using K = ShiftManager.Tests.Helpers.DraftAnnotationTestKit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-FINAL (final server review M-1): the two post-commit sends of <see cref="DraftLifecycle.CommitAsync"/> — the
/// scheduling broadcast and the annotation audit/events — stay best effort (an applied commit is never failed by a dead
/// hub), but a failure is no longer swallowed silently: it is logged as a warning, with the exception, so a stale peer
/// calendar can be explained from the log.
/// </summary>
public sealed class DraftLifecycleBestEffortLoggingTests : IAsyncLifetime
{
    private K _k = null!;

    public async Task InitializeAsync() => _k = await K.CreateAsync();

    public Task DisposeAsync()
    {
        _k.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task AFailingSchedulingBroadcast_DoesNotFailTheCommit_AndIsLoggedAsAWarning()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        using var caller = _k.World.As(W.PMoleculeAdmin);
        var logger = new CapturingLogger<DraftLifecycle>();
        var reconciler = new ThrowingBroadcastReconciler(new K.MarkerReconciler(caller.Db));
        var lifecycle = new DraftLifecycle(caller.Db, new IDraftReconciler[] { reconciler }, _k.Staging(caller), _k.Feature(), logger);

        var result = await lifecycle.CommitAsync(session, W.PMoleculeAdmin, null);

        result.Committed.Should().BeTrue("a dead hub never fails an applied commit");
        reconciler.BroadcastCalls.Should().Be(1);
        var warning = logger.Entries.Should().ContainSingle().Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("hub is down");
    }

    [Fact]
    public async Task AFailingAnnotationPublish_DoesNotFailTheCommit_AndIsLoggedAsAWarning()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, H.Header(K.ShiftsM1), "staged note", W.PMoleculeAdmin);
        using var caller = _k.World.As(W.PMoleculeAdmin);
        var logger = new CapturingLogger<DraftLifecycle>();
        var staging = new PublishThrowsStaging(_k.Staging(caller));
        var lifecycle = new DraftLifecycle(caller.Db, new IDraftReconciler[] { new K.MarkerReconciler(caller.Db) },
            staging, _k.Feature(), logger);

        var result = await lifecycle.CommitAsync(session, W.PMoleculeAdmin, null);

        result.Committed.Should().BeTrue("the annotations are committed; only their audit row and event failed");
        result.Annotations!.Applied.Should().Be(1);
        staging.PublishCalls.Should().Be(1);
        var warning = logger.Entries.Should().ContainSingle().Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("events are down");
    }

    // ---- doubles -----------------------------------------------------------------------------------------------------

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, exception, formatter(state, exception)));
    }

    private sealed class ThrowingBroadcastReconciler : IDraftReconciler
    {
        private readonly K.MarkerReconciler _inner;

        public ThrowingBroadcastReconciler(K.MarkerReconciler inner) => _inner = inner;

        public int BroadcastCalls { get; private set; }

        public DraftSurface Surface => _inner.Surface;
        public Task<string> CaptureBaselineAsync(DraftScope scope, CellKey cell) => _inner.CaptureBaselineAsync(scope, cell);
        public Task<IReadOnlyList<DraftCellState>> LoadTouchedCellsAsync(int draftSessionId) => _inner.LoadTouchedCellsAsync(draftSessionId);
        public Task<string> ReadLiveAsync(DraftScope scope, CellKey cell) => _inner.ReadLiveAsync(scope, cell);
        public Task<bool> AuthorizeCellAsync(int actingUserId, DraftScope scope, CellKey cell) => _inner.AuthorizeCellAsync(actingUserId, scope, cell);
        public Task<IReadOnlyList<DraftValidationIssue>> ReconcileCellAsync(int actingUserId, DraftScope scope, DraftCellState staged) =>
            _inner.ReconcileCellAsync(actingUserId, scope, staged);
        public IEnumerable<string> NotifyGroupsFor(DraftScope scope, CellKey cell) => _inner.NotifyGroupsFor(scope, cell);

        public Task BroadcastAsync(IEnumerable<string> groups)
        {
            BroadcastCalls++;
            throw new InvalidOperationException("the hub is down");
        }
    }

    private sealed class PublishThrowsStaging : IDraftAnnotationStaging
    {
        private readonly IDraftAnnotationStaging _inner;

        public PublishThrowsStaging(IDraftAnnotationStaging inner) => _inner = inner;

        public int PublishCalls { get; private set; }

        public Task<DraftSessionAccess> CheckSessionAsync(int draftSessionId, int userId) => _inner.CheckSessionAsync(draftSessionId, userId);
        public Task<StageResult> StageFreeTextAsync(int draftSessionId, CellAnchor a, string text, int userId, int baseVersion) =>
            _inner.StageFreeTextAsync(draftSessionId, a, text, userId, baseVersion);
        public Task<StageResult> StageNoteAddAsync(int draftSessionId, CellAnchor a, string text, int userId) =>
            _inner.StageNoteAddAsync(draftSessionId, a, text, userId);
        public Task<StageResult> StageNoteEditAsync(int draftSessionId, int cellNoteId, string text, int userId, int baseVersion) =>
            _inner.StageNoteEditAsync(draftSessionId, cellNoteId, text, userId, baseVersion);
        public Task<StageResult> StageNoteDeleteAsync(int draftSessionId, int cellNoteId, int userId) =>
            _inner.StageNoteDeleteAsync(draftSessionId, cellNoteId, userId);
        public Task<IReadOnlyList<StagedAnnotationView>> GetStagedAsync(int draftSessionId) => _inner.GetStagedAsync(draftSessionId);
        public Task<bool> HasStagedAsync(int draftSessionId) => _inner.HasStagedAsync(draftSessionId);
        public Task<IReadOnlyList<AnnotationClash>> PreviewClashesAsync(int draftSessionId) => _inner.PreviewClashesAsync(draftSessionId);
        public Task<AnnotationApplyResult> ApplyAsync(DraftSession session, IReadOnlyList<AnnotationResolution> resolutions, int actingUserId) =>
            _inner.ApplyAsync(session, resolutions, actingUserId);
        public Task<int> DropStagedAsync(DraftSession session) => _inner.DropStagedAsync(session);

        public Task PublishAsync(AnnotationApplyResult result)
        {
            PublishCalls++;
            throw new InvalidOperationException("the events are down");
        }
    }
}
