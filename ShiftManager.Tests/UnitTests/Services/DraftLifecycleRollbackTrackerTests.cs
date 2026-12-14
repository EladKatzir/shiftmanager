using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using K = ShiftManager.Tests.Helpers.DraftAnnotationTestKit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-FINAL (final server review M-9): a Draft commit that is refused after its scheduling cells were applied (an unresolved
/// annotation clash, a foreign resolution) rolls the transaction back, but the entities that commit had loaded and saved stayed
/// tracked in the scoped context — rows that no longer exist in the database. The callers answer 409/400 and save nothing, so no
/// double write was found; the rollback path now also clears the change tracker, as defence in depth. The refusal, the exception
/// and the data are exactly as before.
/// </summary>
public sealed class DraftLifecycleRollbackTrackerTests : IAsyncLifetime
{
    private K _k = null!;

    public async Task InitializeAsync() => _k = await K.CreateAsync();

    public Task DisposeAsync()
    {
        _k.Dispose();
        return Task.CompletedTask;
    }

    private static CellAnchor Header() => H.Header(K.ShiftsM1, null);

    [Fact]
    public async Task ARefusedCommit_LeavesNothingTrackedInTheContext_ThatWasRolledBack()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs", W.PLead);
        using var caller = _k.World.As(W.PMoleculeAdmin);
        var lifecycle = _k.Lifecycle(caller, new K.MarkerReconciler(caller.Db));

        var act = () => lifecycle.CommitAsync(session, W.PMoleculeAdmin, null);

        await act.Should().ThrowAsync<AnnotationClashException>("the unresolved clash still refuses the commit");
        caller.Db.ChangeTracker.Entries().Should().BeEmpty(
            "the scheduling row the commit saved was rolled back with the transaction; the context must not still track it");
        (await _k.MarkerCountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task TheSameContext_CanCommitAgainAfterTheRefusal_WithTheClashResolved()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs", W.PLead);
        using var caller = _k.World.As(W.PMoleculeAdmin);
        var reconciler = new K.MarkerReconciler(caller.Db);

        var refused = () => _k.Lifecycle(caller, reconciler).CommitAsync(session, W.PMoleculeAdmin, null);
        await refused.Should().ThrowAsync<AnnotationClashException>();
        var result = await _k.Lifecycle(caller, reconciler).CommitAsync(session, W.PMoleculeAdmin,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.KeepLive) });

        result.Committed.Should().BeTrue();
        (await _k.MarkerCountAsync()).Should().Be(1, "the retry applied the scheduling cell once, not twice");
        (await _k.SessionAsync(session)).Status.Should().Be(DraftSessionStatus.Committed);
    }
}
