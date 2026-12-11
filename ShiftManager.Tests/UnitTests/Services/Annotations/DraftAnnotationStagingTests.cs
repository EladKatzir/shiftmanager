using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using K = ShiftManager.Tests.Helpers.DraftAnnotationTestKit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FND-07 (PDR-05): <see cref="DraftAnnotationStaging"/> over the REAL SQLite world — staging writes nothing live and is
/// private to the drafter; it applies the live write's rules plus the draft's own (owner, calendar, week); the preview
/// reports exactly the clashes 05 §8 defines.
/// </summary>
public sealed class DraftAnnotationStagingTests : IAsyncLifetime
{
    private K _k = null!;

    public async Task InitializeAsync() => _k = await K.CreateAsync();

    public Task DisposeAsync()
    {
        _k.Dispose();
        return Task.CompletedTask;
    }

    private static CellAnchor Header(DateOnly? date = null) => H.Header(K.ShiftsM1, date);

    // =================================================================================================================
    // Free Text
    // =================================================================================================================

    [Fact]
    public async Task StagingFreeText_WritesNoLiveRow_OthersSeeNothing_TheDrafterSeesItStaged()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);

        var changeId = await _k.StageFreeTextAsync(session, Header(), "Avi all day", W.PMoleculeAdmin);

        (await _k.LiveFreeTextAsync(Header())).Should().BeNull("staging never writes the live table");
        var range = await _k.H.Service().GetRangeAsync(K.ShiftsM1, K.WeekStart, K.WeekEnd);
        range.Cells.Should().BeEmpty("a colleague's range read shows nothing staged");
        var staged = await _k.AsAsync(W.PMoleculeAdmin, s => s.GetStagedAsync(session));
        staged.Should().ContainSingle();
        staged[0].ChangeId.Should().Be(changeId);
        staged[0].Op.Should().Be(DraftAnnotationOp.FreeTextSet);
        staged[0].Text.Should().Be("Avi all day");
        staged[0].BaseVersion.Should().Be(0);
        staged[0].Anchor.Should().Be(Header());
        await _k.H.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task StagingTheSameAnchorTwice_KeepsOneChangeRow_WithTheFirstBaseVersion()
    {
        await _k.H.SaveFreeTextAsync(Header(), "live", 0, W.PLead);
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);

        var first = await _k.StageFreeTextAsync(session, Header(), "one", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "live 2", W.PLead); // live moves to v2 between the two stagings
        var second = await _k.StageFreeTextAsync(session, Header(), "two", W.PMoleculeAdmin);

        second.Should().Be(first);
        var rows = await _k.ChangesAsync(session);
        rows.Should().ContainSingle();
        rows[0].Text.Should().Be("two");
        rows[0].BaseVersion.Should().Be(1, "BaseVersion is the live version at FIRST staging");
    }

    [Fact]
    public async Task StagedRows_CarryTheAnchorBlockOfTheLiveRows()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var tabHeader = H.Header(K.GeoTab);

        await _k.StageFreeTextAsync(session, tabHeader, "geo", W.PMoleculeAdmin);

        var row = (await _k.ChangesAsync(session)).Single();
        row.ScopeKey.Should().Be(K.GeoTab.ScopeKey);
        row.CalendarKey.Should().Be(K.ShiftsM1.ScopeKey);
        row.TabId.Should().Be(W.TabGeo);
        row.TabNameEn.Should().Be("Geo");
        row.TabNameHe.Should().Be("Geo he");
        row.CalendarKind.Should().Be(AnnotationCalendarKind.Shifts);
        row.MoleculeId.Should().Be(W.Molecule1);
        row.JobTypeId.Should().Be(W.Alhut);
        row.AnchorKind.Should().Be(AnnotationAnchorKind.DateHeader);
        row.Date.Should().Be(W.D);
    }

    [Theory]
    [InlineData("other job type")]
    [InlineData("chores")]
    [InlineData("after the week")]
    [InlineData("before the week")]
    public async Task AnAnchorOutsideTheDraftsCalendarOrWeek_IsInvalid(string where)
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var anchor = where switch
        {
            "other job type" => H.Header(CalendarRef.Shifts(W.Molecule1, W.Text)),
            "chores" => H.Header(CalendarRef.Chores(W.Molecule1)),
            "after the week" => Header(K.WeekEnd.AddDays(1)),
            _ => Header(K.WeekStart.AddDays(-1))
        };

        var result = await _k.AsAsync(W.PMoleculeAdmin, s => s.StageFreeTextAsync(session, anchor, "x", W.PMoleculeAdmin));

        result.Should().Be(new StageResult.Invalid(DraftAnnotationErrorKeys.OutsideDraft));
        (await _k.ChangesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task TheLastDayOfTheWeek_IsInside()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(K.WeekEnd), "sat", W.PMoleculeAdmin);
        (await _k.ChangesAsync(session)).Should().ContainSingle();
    }

    [Fact]
    public async Task ACallerWithoutTheWriteRight_IsForbidden()
    {
        // PEmployee can view Molecule 1's Shifts calendar (notes allowed) but holds no assign right: header Free Text 403.
        var session = await _k.AddSessionAsync(W.PEmployee);

        var result = await _k.AsAsync(W.PEmployee, s => s.StageFreeTextAsync(session, Header(), "x", W.PEmployee));

        result.Should().BeOfType<StageResult.Forbidden>();
        (await _k.ChangesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ACalendarOfAnotherProject_InTheDraftsShape_IsNotFound()
    {
        // A Project-2 draft (Molecule 4) staged by a Project-1 user: the cell is "in the draft", but the resolver's
        // Project bound answers 404 before anything else.
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin, moleculeId: W.Molecule4, jobTypeId: W.P2Job);
        var anchor = H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job));

        var result = await _k.AsAsync(W.PMoleculeAdmin, s => s.StageFreeTextAsync(session, anchor, "x", W.PMoleculeAdmin));

        result.Should().BeOfType<StageResult.NotFound>();
    }

    [Fact]
    public async Task FreeTextLongerThanTheLimit_IsInvalid()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var result = await _k.AsAsync(W.PMoleculeAdmin,
            s => s.StageFreeTextAsync(session, Header(), new string('a', 1001), W.PMoleculeAdmin));
        result.Should().Be(new StageResult.Invalid(AnnotationErrorKeys.TooLong));
    }

    [Fact]
    public async Task AnInactiveTab_IsReadOnly_Forbidden()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var oldTab = H.Header(CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive));
        var result = await _k.AsAsync(W.PMoleculeAdmin, s => s.StageFreeTextAsync(session, oldTab, "x", W.PMoleculeAdmin));
        result.Should().BeOfType<StageResult.Forbidden>();
    }

    // =================================================================================================================
    // Session rules
    // =================================================================================================================

    [Fact]
    public async Task AnotherUsersSession_AndAnUnknownSession_AreNotFound()
    {
        var foreign = await _k.AddSessionAsync(W.PLead);

        (await _k.AsAsync(W.PMoleculeAdmin, s => s.StageFreeTextAsync(foreign, Header(), "x", W.PMoleculeAdmin)))
            .Should().BeOfType<StageResult.NotFound>();
        (await _k.AsAsync(W.PMoleculeAdmin, s => s.StageFreeTextAsync(987654, Header(), "x", W.PMoleculeAdmin)))
            .Should().BeOfType<StageResult.NotFound>();
        (await _k.AsAsync(W.PMoleculeAdmin, s => s.CheckSessionAsync(foreign, W.PMoleculeAdmin)))
            .Should().Be(DraftSessionAccess.NotFound);
        (await _k.ChangesAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(DraftSessionStatus.Committed)]
    [InlineData(DraftSessionStatus.Discarded)]
    public async Task TheCallersOwnSessionThatIsNoLongerActive_IsInactive(DraftSessionStatus status)
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin, status: status);

        (await _k.AsAsync(W.PMoleculeAdmin, s => s.StageFreeTextAsync(session, Header(), "x", W.PMoleculeAdmin)))
            .Should().BeOfType<StageResult.Inactive>();
        (await _k.AsAsync(W.PMoleculeAdmin, s => s.CheckSessionAsync(session, W.PMoleculeAdmin)))
            .Should().Be(DraftSessionAccess.Inactive);
    }

    [Fact]
    public async Task AnOnCallDraftWithoutAnArea_HasNoAnnotationCalendar()
    {
        var session = await _k.AddSessionAsync(W.POnDutyManager, DraftSurface.OnCall, areaId: null);
        var anchor = new CellAnchor(CalendarRef.OnDuty(W.Area1), AnnotationAnchorKind.DateHeader, W.D, 0);

        var result = await _k.AsAsync(W.POnDutyManager, s => s.StageFreeTextAsync(session, anchor, "x", W.POnDutyManager));

        result.Should().Be(new StageResult.Invalid(DraftAnnotationErrorKeys.OutsideDraft));
    }

    // =================================================================================================================
    // Cell Notes
    // =================================================================================================================

    [Fact]
    public async Task NoteAdd_IsStagedWithAKey_AndNoLiveNote()
    {
        var session = await _k.AddSessionAsync(W.PEmployee);

        var changeId = await _k.StageNoteAddAsync(session, Header(), "Tuesday header note", W.PEmployee);

        var row = (await _k.ChangesAsync(session)).Single();
        row.Id.Should().Be(changeId);
        row.Op.Should().Be(DraftAnnotationOp.NoteAdd);
        row.StagedNoteKey.Should().NotBeNull();
        row.CellNoteId.Should().BeNull();
        row.Text.Should().Be("Tuesday header note");
        (await _k.NotesAsync(Header())).Should().BeEmpty();
        await _k.H.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task NoteAdd_TwiceOnOneAnchor_IsTwoChanges_AndEmptyTextIsInvalid()
    {
        var session = await _k.AddSessionAsync(W.PEmployee);
        await _k.StageNoteAddAsync(session, Header(), "a", W.PEmployee);
        await _k.StageNoteAddAsync(session, Header(), "b", W.PEmployee);
        (await _k.ChangesAsync(session)).Should().HaveCount(2);

        (await _k.AsAsync(W.PEmployee, s => s.StageNoteAddAsync(session, Header(), "  \r\n ", W.PEmployee)))
            .Should().Be(new StageResult.Invalid(AnnotationErrorKeys.Empty));
    }

    [Fact]
    public async Task NoteAdd_WithoutTheNotePermission_IsForbidden()
    {
        var session = await _k.AddSessionAsync(W.PEmployee);
        _k.World.RevokeAll(W.PEmployee, "WriteOverviewNotes");

        (await _k.AsAsync(W.PEmployee, s => s.StageNoteAddAsync(session, Header(), "x", W.PEmployee)))
            .Should().BeOfType<StageResult.Forbidden>();
    }

    [Fact]
    public async Task NoteEdit_OfTheOwnNote_IsStagedAgainstItsVersion_ThenADeleteReplacesIt()
    {
        var note = await _k.H.CreateNoteAsync(Header(), "draft me", W.PEmployee);
        await _k.H.EditNoteAsync(note, "v2", 1, W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);

        var edit = await _k.StageNoteEditAsync(session, note, "edited in draft", W.PEmployee);
        var row = (await _k.ChangesAsync(session)).Single();
        row.Op.Should().Be(DraftAnnotationOp.NoteEdit);
        row.CellNoteId.Should().Be(note);
        row.BaseVersion.Should().Be(2);
        row.Text.Should().Be("edited in draft");

        var delete = await _k.StageNoteDeleteAsync(session, note, W.PEmployee);

        delete.Should().Be(edit, "one staged edit or delete per note and draft");
        var replaced = (await _k.ChangesAsync(session)).Single();
        replaced.Op.Should().Be(DraftAnnotationOp.NoteDelete);
        replaced.Text.Should().BeNull();
        replaced.BaseVersion.Should().Be(2);
        (await _k.NoteAsync(note)).Text.Should().Be("v2", "staging never writes the live note");
    }

    [Fact]
    public async Task NoteEdit_OfSomeoneElsesNote_IsForbidden_AndAModeratorMayStageItsDelete()
    {
        var note = await _k.H.CreateNoteAsync(Header(), "not yours", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);

        (await _k.AsAsync(W.PMoleculeAdmin, s => s.StageNoteEditAsync(session, note, "x", W.PMoleculeAdmin)))
            .Should().BeOfType<StageResult.Forbidden>();
        await _k.StageNoteDeleteAsync(session, note, W.PMoleculeAdmin);
        (await _k.ChangesAsync(session)).Single().Op.Should().Be(DraftAnnotationOp.NoteDelete);
    }

    [Fact]
    public async Task NoteEdit_UnknownNote_OrANoteOfAnotherProject_IsNotFound()
    {
        var p2Note = await _k.H.CreateNoteAsync(H.Header(CalendarRef.Shifts(W.Molecule4, W.P2Job)), "p2", W.PP2Manager);
        var session = await _k.AddSessionAsync(W.PEmployee);

        (await _k.AsAsync(W.PEmployee, s => s.StageNoteEditAsync(session, 99999, "x", W.PEmployee)))
            .Should().BeOfType<StageResult.NotFound>();
        (await _k.AsAsync(W.PEmployee, s => s.StageNoteEditAsync(session, p2Note, "x", W.PEmployee)))
            .Should().BeOfType<StageResult.NotFound>();
        (await _k.AsAsync(W.PEmployee, s => s.StageNoteDeleteAsync(session, p2Note, W.PEmployee)))
            .Should().BeOfType<StageResult.NotFound>();
    }

    [Fact]
    public async Task NoteEdit_OfAVisibleNoteOutsideTheDraftWeek_IsInvalid_AfterTheGate()
    {
        var note = await _k.H.CreateNoteAsync(Header(K.WeekEnd.AddDays(1)), "next week", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);

        (await _k.AsAsync(W.PEmployee, s => s.StageNoteEditAsync(session, note, "x", W.PEmployee)))
            .Should().Be(new StageResult.Invalid(DraftAnnotationErrorKeys.OutsideDraft));
    }

    [Fact]
    public async Task NoteEdit_OfADeletedNote_IsNotFound()
    {
        var note = await _k.H.CreateNoteAsync(Header(), "gone", W.PEmployee);
        await _k.H.DeleteNoteAsync(note, W.PEmployee, asModerator: false);
        var session = await _k.AddSessionAsync(W.PEmployee);

        (await _k.AsAsync(W.PEmployee, s => s.StageNoteEditAsync(session, note, "x", W.PEmployee)))
            .Should().BeOfType<StageResult.NotFound>();
    }

    // =================================================================================================================
    // Discard
    // =================================================================================================================

    [Fact]
    public async Task Discard_DeletesTheStagedChanges()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var other = await _k.AddSessionAsync(W.PLead, moleculeId: W.Molecule2);
        await _k.StageFreeTextAsync(session, Header(), "x", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, Header(), "n", W.PMoleculeAdmin);
        _k.World.Db.DraftAnnotationChanges.Add(new DraftAnnotationChange
        {
            DraftSessionId = other, Op = DraftAnnotationOp.NoteAdd, ScopeKey = "shifts:2:1", CalendarKey = "shifts:2:1",
            AnchorKind = AnnotationAnchorKind.DateHeader, Date = W.D, Text = "other", StagedNoteKey = Guid.NewGuid()
        });
        await _k.World.Db.SaveChangesAsync();
        // Production SQLite enforces foreign keys (the world's connection turns them off for seeding): the discard's
        // cascade is the database's, as in production.
        await _k.World.Db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON");

        using (var caller = _k.World.As(W.PMoleculeAdmin))
            await _k.Lifecycle(caller).DiscardAsync(session, W.PMoleculeAdmin);

        (await _k.ChangesAsync(session)).Should().BeEmpty();
        (await _k.ChangesAsync(other)).Should().ContainSingle("another session's staged rows are untouched");
    }

    // =================================================================================================================
    // Preview
    // =================================================================================================================

    [Fact]
    public async Task Preview_NoClash_WhenLiveIsUnchanged()
    {
        await _k.H.SaveFreeTextAsync(Header(), "live", 0, W.PLead);
        var note = await _k.H.CreateNoteAsync(Header(), "mine", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);
        await _k.StageNoteEditAsync(session, note, "mine 2", W.PEmployee);
        await _k.StageNoteAddAsync(session, Header(), "new", W.PEmployee);
        var adminSession = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(adminSession, Header(), "draft", W.PMoleculeAdmin);

        (await _k.AsAsync(W.PEmployee, s => s.PreviewClashesAsync(session))).Should().BeEmpty();
        (await _k.AsAsync(W.PMoleculeAdmin, s => s.PreviewClashesAsync(adminSession))).Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_Clash_WhenTheLiveFreeTextMoved()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var changeId = await _k.StageFreeTextAsync(session, Header(), "draft text", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "live text", W.PLead);

        var clashes = await _k.AsAsync(W.PMoleculeAdmin, s => s.PreviewClashesAsync(session));

        var clash = clashes.Should().ContainSingle().Subject;
        clash.ChangeId.Should().Be(changeId);
        clash.Op.Should().Be(DraftAnnotationOp.FreeTextSet);
        clash.Anchor.Should().Be(Header());
        clash.Live!.Text.Should().Be("live text");
        clash.Live.Version.Should().Be(1);
        clash.Live.UpdatedByName.Should().NotBeNullOrEmpty();
        clash.DraftText.Should().Be("draft text");
        clash.KeepLiveOnly.Should().BeFalse();
    }

    [Fact]
    public async Task Preview_Clash_WhenAStagedEditTargetsANoteThatChanged_WasDeleted_OrVanished()
    {
        var changed = await _k.H.CreateNoteAsync(Header(), "changed", W.PEmployee);
        var deleted = await _k.H.CreateNoteAsync(Header(), "secret deleted text", W.PEmployee);
        var vanished = await _k.H.CreateNoteAsync(Header(), "vanished", W.PEmployee);
        var session = await _k.AddSessionAsync(W.PEmployee);
        var c1 = await _k.StageNoteEditAsync(session, changed, "e1", W.PEmployee);
        var c2 = await _k.StageNoteEditAsync(session, deleted, "e2", W.PEmployee);
        var c3 = await _k.StageNoteDeleteAsync(session, vanished, W.PEmployee);

        await _k.H.EditNoteAsync(changed, "changed live", 1, W.PEmployee);
        await _k.H.DeleteNoteAsync(deleted, W.PMoleculeAdmin, asModerator: true);
        // The note row is gone: the FK SetNull leaves the staged row with CellNoteId NULL (done here by hand, as the
        // world's connection does not enforce foreign keys).
        await _k.World.Db.Database.ExecuteSqlRawAsync(
            "UPDATE DraftAnnotationChanges SET CellNoteId = NULL WHERE Id = {0}", c3);

        var clashes = (await _k.AsAsync(W.PEmployee, s => s.PreviewClashesAsync(session))).ToDictionary(c => c.ChangeId);

        clashes.Keys.Should().BeEquivalentTo(new[] { c1, c2, c3 });
        clashes[c1].KeepLiveOnly.Should().BeFalse();
        clashes[c1].Live!.Text.Should().Be("changed live");
        clashes[c1].Live!.Version.Should().Be(2);
        clashes[c2].KeepLiveOnly.Should().BeTrue("an edit of a deleted note cannot be applied");
        clashes[c2].Live!.Deleted.Should().BeTrue();
        clashes[c2].Live!.Text.Should().BeEmpty("a deleted note's text is never shown (PDR-15)");
        clashes[c3].KeepLiveOnly.Should().BeTrue();
        clashes[c3].Live.Should().BeNull("a vanished note has no live side");
    }

    [Fact]
    public async Task Preview_NoteAddsNeverClash()
    {
        var session = await _k.AddSessionAsync(W.PEmployee);
        await _k.StageNoteAddAsync(session, Header(), "staged add", W.PEmployee);
        await _k.H.CreateNoteAsync(Header(), "a live note appears", W.PLead);

        (await _k.AsAsync(W.PEmployee, s => s.PreviewClashesAsync(session))).Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_DoesNotReportAClashForAChangeTheOwnerMayNoLongerWrite()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "draft", W.PMoleculeAdmin);
        await _k.LiveEditFreeTextAsync(Header(), "live", W.PLead);
        _k.World.RevokeAll(W.PMoleculeAdmin, "WriteOverviewNotes");

        (await _k.AsAsync(W.PMoleculeAdmin, s => s.PreviewClashesAsync(session))).Should().BeEmpty(
            "the commit reports it as unauthorized; asking to resolve it would be pointless");
    }

    // =================================================================================================================
    // ApplyAsync's own contract
    // =================================================================================================================

    [Fact]
    public async Task Apply_OutsideATransaction_Throws_AndWritesNothing()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        await _k.StageFreeTextAsync(session, Header(), "x", W.PMoleculeAdmin);
        var draft = await _k.SessionAsync(session);

        var act = () => _k.AsAsync(W.PMoleculeAdmin, s => s.ApplyAsync(draft, Array.Empty<AnnotationResolution>(), W.PMoleculeAdmin));

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await _k.LiveFreeTextAsync(Header())).Should().BeNull();
        (await _k.ChangesAsync(session)).Should().ContainSingle();
    }

    [Fact]
    public async Task DropStaged_DeletesOnlyThisSessionsRows_AndCountsThem()
    {
        var session = await _k.AddSessionAsync(W.PMoleculeAdmin);
        var other = await _k.AddSessionAsync(W.PEmployee);
        await _k.StageFreeTextAsync(session, Header(), "x", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(session, Header(), "n", W.PMoleculeAdmin);
        await _k.StageNoteAddAsync(other, Header(), "keep", W.PEmployee);
        var draft = await _k.SessionAsync(session);

        var dropped = await _k.AsAsync(W.PMoleculeAdmin, s => s.DropStagedAsync(draft));

        dropped.Should().Be(2);
        (await _k.ChangesAsync(session)).Should().BeEmpty();
        (await _k.ChangesAsync(other)).Should().ContainSingle();
    }
}
