using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Hubs;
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
/// FND-07 (PDR-05): the annotation pass of <see cref="DraftLifecycle.CommitAsync"/> — inside the commit transaction,
/// after the scheduling cells, before the session is marked committed. Runs on the REAL SQLite world with the real
/// staging service, authorizer and annotation service; the scheduling surface is a marker reconciler whose write shows
/// whether the commit as a whole was applied or rolled back.
/// </summary>
public sealed class DraftLifecycleAnnotationTests : IAsyncLifetime
{
    private K _k = null!;

    public async Task InitializeAsync() => _k = await K.CreateAsync();

    public Task DisposeAsync()
    {
        _k.Dispose();
        return Task.CompletedTask;
    }

    private static CellAnchor Header(DateOnly? date = null) => H.Header(K.ShiftsM1, date);

    private async Task<DraftCommitResult> CommitAsync(int sessionId, int userId,
        IReadOnlyList<AnnotationResolution>? resolutions = null)
    {
        using var caller = _k.World.As(userId);
        var lifecycle = _k.Lifecycle(caller, new K.MarkerReconciler(caller.Db));
        var result = await lifecycle.CommitAsync(sessionId, userId, resolutions);
        _k.World.Db.ChangeTracker.Clear();
        return result;
    }

    private async Task ShouldBeUntouchedAsync(int sessionId, int stagedRows)
    {
        (await _k.MarkerCountAsync()).Should().Be(0, "the scheduling cells were rolled back with the commit");
        (await _k.SessionAsync(sessionId)).Status.Should().Be(DraftSessionStatus.Active);
        (await _k.ChangesAsync(sessionId)).Should().HaveCount(stagedRows, "the staged rows survive a refused commit");
        _k.H.Events.Should().BeEmpty();
        _k.BulkEvents.Should().BeEmpty();
    }

    // =================================================================================================================
    // Happy path
    // =================================================================================================================

    [Fact]
    public async Task Commit_AppliesStagedFreeTextAndNotes_AsRevisionsViaTheDraft_AndDeletesTheStagedRows()
    {
        var own = await _k.H.CreateNoteAsync(Header(), "my note", W.PMoleculeAdmin);
        var toDelete = await _k.H.CreateNoteAsync(Header(), "delete me", W.PMoleculeAdmin);
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var tuesday = Header(W.D.AddDays(2));
        await _k.StageFreeTextAsync(session, Header(), "Avi all day", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, tuesday, "Tuesday header note", W.PMoleculeAdmin);
        await _k.StageNoteEditAsync(session, own, "my note, edited", W.PMoleculeAdmin);
        await _k.StageNoteDeleteAsync(session, toDelete, W.PMoleculeAdmin);

        var result = await CommitAsync(session, W.PMoleculeAdmin);

        result.Committed.Should().BeTrue();
        result.Applied.Should().ContainSingle("the scheduling cell applied as before");
        result.Annotations!.Applied.Should().Be(4);
        result.Annotations.NotPublished.Should().Be(0);
        result.Annotations.Unauthorized.Should().BeEmpty();
        result.Annotations.Rejected.Should().BeEmpty();

        var text = await _k.LiveFreeTextAsync(Header());
        text!.Text.Should().Be("Avi all day");
        (await _k.FreeTextRevisionsAsync(Header())).Single().ViaDraftSessionId.Should().Be(session);
        var added = (await _k.NotesAsync(tuesday)).Single();
        added.Text.Should().Be("Tuesday header note");
        added.AuthorUserId.Should().Be(W.PMoleculeAdmin);
        (await _k.NoteRevisionsAsync(added.Id)).Single().ViaDraftSessionId.Should().Be(session);
        (await _k.NoteAsync(own)).Text.Should().Be("my note, edited");
        (await _k.NoteRevisionsAsync(own)).Last().ViaDraftSessionId.Should().Be(session);
        (await _k.NoteRevisionsAsync(own)).First().ViaDraftSessionId.Should().BeNull();
        var deleted = await _k.NoteAsync(toDelete);
        deleted.DeletedAt.Should().NotBeNull();
        deleted.DeletionKind.Should().Be(NoteDeletionKind.Author);
        (await _k.NoteRevisionsAsync(toDelete)).Last().ChangeKind.Should().Be(AnnotationChangeKind.Deleted);

        (await _k.ChangesAsync(session)).Should().BeEmpty("staged rows never outlive their session's commit");
        (await _k.SessionAsync(session)).Status.Should().Be(DraftSessionStatus.Committed);
        (await _k.MarkerCountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Commit_AModeratorsStagedDelete_IsRecordedAsAModeratorDeletion()
    {
        var note = await _k.H.CreateNoteAsync(Header(), "someone's", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageNoteDeleteAsync(session, note, W.PMoleculeAdmin);

        await CommitAsync(session, W.PMoleculeAdmin);

        var row = await _k.NoteAsync(note);
        row.DeletionKind.Should().Be(NoteDeletionKind.Moderator);
        row.Text.Should().Be("someone's", "a moderator delete never alters the text (D11)");
    }

    // =================================================================================================================
    // Clashes
    // =================================================================================================================

    [Fact]
    public async Task KeepLive_SkipsTheChange_AndStillDeletesTheStagedRow()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs", W.PLead);

        var result = await CommitAsync(session, W.PMoleculeAdmin,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.KeepLive) });

        result.Annotations!.KeptLive.Should().Equal(changeId);
        result.Annotations.Applied.Should().Be(0);
        (await _k.LiveFreeTextAsync(Header()))!.Text.Should().Be("theirs");
        (await _k.FreeTextRevisionsAsync(Header())).Should().ContainSingle();
        (await _k.ChangesAsync(session)).Should().BeEmpty();
        (await _k.MarkerCountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task UseDraft_WritesANewRevision_AndHistoryKeepsTheLiveOne()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs", W.PLead);

        var result = await CommitAsync(session, W.PMoleculeAdmin,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.UseDraft, LiveVersion: 1) });

        result.Annotations!.Applied.Should().Be(1);
        var live = await _k.LiveFreeTextAsync(Header());
        live!.Text.Should().Be("mine");
        live.Version.Should().Be(2);
        var history = await _k.FreeTextRevisionsAsync(Header());
        history.Select(r => r.Text).Should().Equal("theirs", "mine");
        history[0].ViaDraftSessionId.Should().BeNull();
        history[1].ViaDraftSessionId.Should().Be(session);
    }

    [Fact]
    public async Task UseDraft_OnAnEditedNote_OverwritesIt_AsANewRevision()
    {
        var note = await _k.H.CreateNoteAsync(Header(), "v1", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);
        var changeId = await _k.StageNoteEditAsync(session, note, "draft", W.PEmployee);
        await _k.H.EditNoteAsync(note, "live v2", 1, W.PEmployee); // the author's own other tab

        await CommitAsync(session, W.PEmployee,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.UseDraft, LiveVersion: 2) });

        (await _k.NoteAsync(note)).Text.Should().Be("draft");
        (await _k.NoteRevisionsAsync(note)).Select(r => r.Text).Should().Equal("v1", "live v2", "draft");
    }

    [Fact]
    public async Task AnUnresolvedClash_Throws_AndNothingIsApplied_SchedulingCellsIncluded()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var clashing = await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, Header(W.D.AddDays(1)), "an add", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs", W.PLead);

        var act = () => CommitAsync(session, W.PMoleculeAdmin);

        var thrown = await act.Should().ThrowAsync<AnnotationClashException>();
        thrown.Which.Clashes.Should().ContainSingle().Which.ChangeId.Should().Be(clashing);
        await ShouldBeUntouchedAsync(session, stagedRows: 2);
        (await _k.LiveFreeTextAsync(Header()))!.Text.Should().Be("theirs");
        (await _k.NotesAsync(Header(W.D.AddDays(1)))).Should().BeEmpty("the non-clashing add is not applied either");
    }

    [Fact]
    public async Task AClashThatAppearsAfterThePreview_ThrowsAgain()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        (await _k.AsAsync(W.PMoleculeAdmin, s => s.PreviewClashesAsync(session))).Should().BeEmpty();
        await _k.LiveEditFreeTextAsync(Header(), "between preview and commit", W.PLead);

        var act = () => CommitAsync(session, W.PMoleculeAdmin, Array.Empty<AnnotationResolution>());

        await act.Should().ThrowAsync<AnnotationClashException>();
        await ShouldBeUntouchedAsync(session, stagedRows: 1);
    }

    [Fact]
    public async Task UseDraft_ForAKeepLiveOnlyClash_IsNoResolution_AndThrows()
    {
        var note = await _k.H.CreateNoteAsync(Header(), "x", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);
        var changeId = await _k.StageNoteEditAsync(session, note, "draft", W.PEmployee);
        await _k.H.DeleteNoteAsync(note, W.PEmployee, asModerator: false);

        var deletedVersion = (await _k.NoteAsync(note)).Version;
        var act = () => CommitAsync(session, W.PEmployee,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.UseDraft, deletedVersion) });

        (await act.Should().ThrowAsync<AnnotationClashException>()).Which.Clashes.Single().KeepLiveOnly.Should().BeTrue();
        await ShouldBeUntouchedAsync(session, stagedRows: 1);
    }

    [Fact]
    public async Task KeepLive_ForAVanishedNote_CommitsWithoutTouchingAnything()
    {
        var note = await _k.H.CreateNoteAsync(Header(), "x", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);
        var changeId = await _k.StageNoteDeleteAsync(session, note, W.PEmployee);
        await _k.World.Db.Database.ExecuteSqlRawAsync("UPDATE DraftAnnotationChanges SET CellNoteId = NULL WHERE Id = {0}", changeId);

        var result = await CommitAsync(session, W.PEmployee,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.KeepLive) });

        result.Annotations!.KeptLive.Should().Equal(changeId);
        (await _k.NoteAsync(note)).DeletedAt.Should().BeNull();
        (await _k.ChangesAsync(session)).Should().BeEmpty();
    }

    [Fact]
    public async Task AResolutionNamingAChangeOutsideTheSession_Throws_AndNothingIsApplied()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var other = await _k.AddSessionAsync(W.PEmployee);
        await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        var foreign = await _k.StageNoteAddAsync(other, Header(), "theirs", W.PEmployee);

        var act = () => CommitAsync(session, W.PMoleculeAdmin,
            new[] { new AnnotationResolution(foreign, AnnotationResolutionChoice.KeepLive) });

        (await act.Should().ThrowAsync<AnnotationResolutionException>()).Which.ChangeIds.Should().Equal(foreign);
        await ShouldBeUntouchedAsync(session, stagedRows: 1);
        (await _k.LiveFreeTextAsync(Header())).Should().BeNull();
    }

    // =================================================================================================================
    // Re-authorization at commit
    // =================================================================================================================

    [Fact]
    public async Task AGrantRemovedBeforeCommit_IsReportedUnauthorized_AndNotApplied()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        _k.World.RevokeAll(W.PMoleculeAdmin, "WriteOverviewNotes"); // R101: N gates every annotation write

        var result = await CommitAsync(session, W.PMoleculeAdmin);

        result.Committed.Should().BeTrue();
        var refused = result.Annotations!.Unauthorized.Should().ContainSingle().Subject;
        refused.ChangeId.Should().Be(changeId);
        refused.Reason.Should().Be("unauthorized");
        result.Annotations.Applied.Should().Be(0);
        (await _k.LiveFreeTextAsync(Header())).Should().BeNull();
        (await _k.ChangesAsync(session)).Should().BeEmpty();
        (await _k.MarkerCountAsync()).Should().Be(1, "the scheduling cells are not blocked by a refused annotation");
    }

    [Fact]
    public async Task ATabDeactivatedBeforeCommit_RefusesTheTabLevelChange_AndReportsIt()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var tabChange = await _k.StageFreeTextAsync(session, H.Header(K.GeoTab), "geo", W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "calendar level", W.PMoleculeAdmin);
        await _k.SetTabActiveAsync(W.TabGeo, active: false);

        var result = await CommitAsync(session, W.PMoleculeAdmin);

        result.Annotations!.Unauthorized.Select(r => r.ChangeId).Should().Equal(tabChange);
        result.Annotations.Applied.Should().Be(1);
        (await _k.LiveFreeTextAsync(H.Header(K.GeoTab))).Should().BeNull();
        (await _k.LiveFreeTextAsync(Header()))!.Text.Should().Be("calendar level");
    }

    // =================================================================================================================
    // Switch off
    // =================================================================================================================

    [Fact]
    public async Task SwitchOff_SchedulingIsApplied_StagedRowsAreDropped_AndReported_NeverAClash()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, Header(), "n1", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, Header(), "n2", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs", W.PLead); // would be a clash with the switch on
        _k.SwitchOn = false;

        var result = await CommitAsync(session, W.PMoleculeAdmin);

        result.Committed.Should().BeTrue();
        result.Applied.Should().ContainSingle();
        (await _k.MarkerCountAsync()).Should().Be(1);
        result.Annotations!.NotPublished.Should().Be(3);
        result.Annotations.Applied.Should().Be(0);
        (await _k.ChangesAsync(session)).Should().BeEmpty();
        (await _k.LiveFreeTextAsync(Header()))!.Text.Should().Be("theirs");
        (await _k.NotesAsync(Header())).Should().BeEmpty();
        (await _k.SessionAsync(session)).Status.Should().Be(DraftSessionStatus.Committed);
        _k.H.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task SwitchOff_WithNothingStaged_ReportsExactlyWhatItReportedBefore()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        _k.SwitchOn = false;

        var result = await CommitAsync(session, W.PMoleculeAdmin,
            new[] { new AnnotationResolution(424242, AnnotationResolutionChoice.UseDraft, LiveVersion: 1) });

        result.Annotations.Should().BeNull("a switch-off commit without staged annotations is the pre-FND-07 result");
        result.Committed.Should().BeTrue();
        result.Applied.Should().ContainSingle();
        result.NotifiedGroups.Should().Equal("shifts-1-1");
    }

    [Fact]
    public async Task NoStagingService_ExistingConstruction_CommitsAsBefore()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        using var caller = _k.World.As(W.PMoleculeAdmin);
        var marker = new K.MarkerReconciler(caller.Db);

        var result = await new DraftLifecycle(caller.Db, new IDraftReconciler[] { marker }).CommitAsync(session, W.PMoleculeAdmin);

        result.Committed.Should().BeTrue();
        result.Annotations.Should().BeNull();
        marker.Broadcasts.Should().ContainSingle();
    }

    // =================================================================================================================
    // Transactions
    // =================================================================================================================

    [Fact]
    public async Task ADbUpdateExceptionInsideTheAnnotationPass_Surfaces_AndRollsTheWholeCommitBack()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "applied first", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, Header(), "this insert fails", W.PMoleculeAdmin);
        // A database-level failure the annotation service does not treat as a race (not a unique violation).
        await _k.World.Db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fnd07_fail_note BEFORE INSERT ON CalendarCellNotes BEGIN SELECT RAISE(ABORT, 'fnd07 boom'); END;");

        var act = () => CommitAsync(session, W.PMoleculeAdmin);

        await act.Should().ThrowAsync<DbUpdateException>();
        await ShouldBeUntouchedAsync(session, stagedRows: 2);
        (await _k.LiveFreeTextAsync(Header())).Should().BeNull("the Free Text applied before the failure is rolled back");
    }

    // =================================================================================================================
    // Events
    // =================================================================================================================

    [Fact]
    public async Task Events_AreSentOnlyAfterTheCommit_OnePerAppliedAnchor_ContentFree()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var tuesday = Header(W.D.AddDays(2));
        await _k.StageFreeTextAsync(session, Header(), "Avi all day", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, tuesday, "Tuesday header note", W.PMoleculeAdmin);
        using var caller = _k.World.As(W.PMoleculeAdmin);
        var inTransaction = new List<bool>();
        _k.H.Notifications
            .Setup(n => n.NotifyAnnotationChangedAsync(It.IsAny<string>(), It.IsAny<CalendarAnnotationChangedEvent>()))
            .Callback<string, CalendarAnnotationChangedEvent>((group, evt) =>
            {
                inTransaction.Add(caller.Db.Database.CurrentTransaction != null);
                _k.H.Events.Add((group, evt));
            })
            .Returns(Task.CompletedTask);

        await _k.Lifecycle(caller, new K.MarkerReconciler(caller.Db)).CommitAsync(session, W.PMoleculeAdmin);

        inTransaction.Should().Equal(false, false);
        _k.H.Events.Should().HaveCount(2);
        _k.H.Events.Select(e => e.Group).Should().AllBe(CalendarGroups.For(K.ShiftsM1));
        var freeText = _k.H.Events.Single(e => e.Event.Kind == "freeText").Event;
        freeText.AnchorKind.Should().Be("header");
        freeText.Date.Should().Be(W.D);
        freeText.Version.Should().Be(1);
        freeText.ChangeType.Should().Be("saved");
        var note = _k.H.Events.Single(e => e.Event.Kind == "note").Event;
        note.Date.Should().Be(W.D.AddDays(2));
        note.ChangeType.Should().Be("created");
        foreach (var (_, evt) in _k.H.Events)
        {
            var frame = JsonSerializer.Serialize(evt);
            frame.Should().NotContain("Avi all day").And.NotContain("Tuesday header note");
        }
        _k.BulkEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task AppliedChanges_AreAudited_WithLengthsAndTheDraft_NeverTheText()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "Avi all day", W.PMoleculeAdmin);

        await CommitAsync(session, W.PMoleculeAdmin);

        var row = (await _k.H.AuditRowsAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("CalendarFreeTextSaved");
        row.EntityType.Should().Be("CalendarFreeText");
        row.EntityId.Should().Be((await _k.LiveFreeTextAsync(Header()))!.Id);
        row.Description.Should().Contain("length=11").And.Contain("draft=" + session).And.NotContain("Avi all day");
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(21, true)]
    public async Task MoreThanTwentyAppliedChangesOnACalendar_SendOneBulkEvent(int changes, bool bulk)
    {
        var session = await _k.AddSessionAsync(W.PEmployee);
        for (var i = 0; i < changes; i++)
            await _k.StageNoteAddAsync(session, Header(W.D.AddDays(i % 7)), "n" + i, W.PEmployee);

        var result = await CommitAsync(session, W.PEmployee);

        result.Annotations!.Applied.Should().Be(changes);
        if (bulk)
        {
            var (group, evt) = _k.BulkEvents.Should().ContainSingle().Subject;
            group.Should().Be(CalendarGroups.For(K.ShiftsM1));
            evt.CalendarKey.Should().Be(K.ShiftsM1.CalendarKey);
            evt.From.Should().Be(K.WeekStart);
            evt.To.Should().Be(K.WeekEnd);
            _k.H.Events.Should().BeEmpty();
        }
        else
        {
            _k.BulkEvents.Should().BeEmpty();
            _k.H.Events.Should().HaveCount(7, "one event per applied anchor (seven header cells)");
        }
    }

    // =================================================================================================================
    // Fix round 1 (R113): useDraft carries the live version it overrides
    // =================================================================================================================

    [Fact]
    public async Task UseDraft_AfterTheClashMovedAgain_Is409WithTheFreshLiveVersion_AndNothingIsOverwritten()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs v1", W.PLead);
        var seen = (await _k.AsAsync(W.PMoleculeAdmin, s => s.PreviewClashesAsync(session))).Single();
        seen.Live!.Version.Should().Be(1);
        await _k.LiveEditFreeTextAsync(Header(), "theirs v2, after the preview", W.PLead);

        var act = () => CommitAsync(session, W.PMoleculeAdmin,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.UseDraft, seen.Live.Version) });

        var fresh = (await act.Should().ThrowAsync<AnnotationClashException>()).Which.Clashes.Should().ContainSingle().Subject;
        fresh.ChangeId.Should().Be(changeId);
        fresh.Live!.Version.Should().Be(2, "the 409 carries the live version read inside the commit transaction");
        fresh.Live.Text.Should().Be("theirs v2, after the preview");
        await ShouldBeUntouchedAsync(session, stagedRows: 1);
        var live = await _k.LiveFreeTextAsync(Header());
        live!.Text.Should().Be("theirs v2, after the preview", "the newer live edit is never overwritten without asking");
        live.Version.Should().Be(2);
    }

    [Fact]
    public async Task UseDraft_WithTheMatchingLiveVersion_OnANote_Applies()
    {
        var note = await _k.H.CreateNoteAsync(Header(), "v1", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);
        var changeId = await _k.StageNoteEditAsync(session, note, "draft", W.PEmployee);
        await _k.H.EditNoteAsync(note, "live v2", 1, W.PEmployee);
        await _k.H.EditNoteAsync(note, "live v3", 2, W.PEmployee);

        var result = await CommitAsync(session, W.PEmployee,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.UseDraft, LiveVersion: 3) });

        result.Annotations!.Applied.Should().Be(1);
        (await _k.NoteAsync(note)).Text.Should().Be("draft");
        (await _k.NoteRevisionsAsync(note)).Select(r => r.Text).Should().Equal("v1", "live v2", "live v3", "draft");
    }

    [Fact]
    public async Task UseDraft_WithoutALiveVersion_IsAnInvalidResolution_AndNothingIsApplied()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs", W.PLead);

        var act = () => CommitAsync(session, W.PMoleculeAdmin,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.UseDraft) });

        (await act.Should().ThrowAsync<AnnotationResolutionException>()).Which.ChangeIds.Should().Equal(changeId);
        await ShouldBeUntouchedAsync(session, stagedRows: 1);
        (await _k.LiveFreeTextAsync(Header()))!.Text.Should().Be("theirs");
    }

    [Fact]
    public async Task KeepLive_NeedsNoVersion_EvenAfterTheClashMovedAgain()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "mine", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "theirs v1", W.PLead);
        await _k.LiveEditFreeTextAsync(Header(), "theirs v2", W.PLead);

        var result = await CommitAsync(session, W.PMoleculeAdmin,
            new[] { new AnnotationResolution(changeId, AnnotationResolutionChoice.KeepLive) });

        result.Annotations!.KeptLive.Should().Equal(changeId);
        (await _k.LiveFreeTextAsync(Header()))!.Text.Should().Be("theirs v2");
        (await _k.ChangesAsync(session)).Should().BeEmpty();
    }

    // =================================================================================================================
    // Review M-4: R102 at commit
    // =================================================================================================================

    [Fact]
    public async Task ATraineesStagedFreeTextOutsideTheirOwnPersonDay_IsRefusedAtCommit_TheirOwnIsApplied_R102()
    {
        // Even with the assign grant R102 narrows a Trainee's Free Text to their own person-day.
        _k.World.Grant(W.PTrainee, "AssignShifts", moleculeId: W.Molecule1);
        var session = await _k.AddSessionAsync(W.PTrainee);
        var own = H.Person(K.ShiftsM1, W.PTrainee);
        var alices = H.Person(K.ShiftsM1, W.Alice);
        (await _k.AsAsync(W.PTrainee, s => s.StageFreeTextAsync(session, alices, "not mine", W.PTrainee)))
            .Should().BeOfType<StageResult.Forbidden>("staging already applies R102");
        await _k.StageFreeTextAsync(session, own, "my own day", W.PTrainee);
        // A staged row for another person's day (as if staged when the rule allowed it): the commit re-authorizes it.
        await _k.World.Db.Database.ExecuteSqlRawAsync(
            "INSERT INTO DraftAnnotationChanges (DraftSessionId, Op, ScopeKey, CalendarKey, TabId, TabNameEn, TabNameHe, " +
            "CalendarKind, MoleculeId, JobTypeId, AreaId, DeskCompanyId, AnchorKind, Date, TargetId, SubjectUserId, " +
            "ShiftTypeId, CellNoteId, StagedNoteKey, Text, BaseVersion, UpdatedAt) " +
            "SELECT DraftSessionId, Op, ScopeKey, CalendarKey, TabId, TabNameEn, TabNameHe, CalendarKind, MoleculeId, " +
            "JobTypeId, AreaId, DeskCompanyId, AnchorKind, Date, {0}, {0}, ShiftTypeId, CellNoteId, StagedNoteKey, " +
            "'not mine', BaseVersion, UpdatedAt FROM DraftAnnotationChanges WHERE DraftSessionId = {1}",
            W.Alice, session);
        var foreignChange = (await _k.ChangesAsync(session)).Single(c => c.TargetId == W.Alice).Id;

        var result = await CommitAsync(session, W.PTrainee);

        result.Annotations!.Applied.Should().Be(1);
        result.Annotations.Unauthorized.Select(r => r.ChangeId).Should().Equal(foreignChange);
        (await _k.LiveFreeTextAsync(own))!.Text.Should().Be("my own day");
        (await _k.LiveFreeTextAsync(alices)).Should().BeNull("R102 is re-checked at commit");
        (await _k.ChangesAsync(session)).Should().BeEmpty();
    }
}
