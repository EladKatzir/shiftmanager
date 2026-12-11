using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.Helpers.AnnotationRows;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// FND-02: the annotation schema of 05 §4 on a REAL SQLite database with foreign keys enforced (the fixture builds the
/// schema from the model, so the foreign-key and index DDL under test is what EF generates for it). The lifecycle tests
/// delete a parent through a fresh context — only the database's own ON DELETE actions can act — and read the
/// consequences through another, which is what a later request would see.
///
/// <para>Rows are built by <see cref="AnnotationRows"/>, from the FND-01 <see cref="CellAnchor"/>, so the keys under
/// test are the keys the service will write.</para>
/// </summary>
public sealed class CalendarAnnotationSchemaTests : IAsyncLifetime
{
    private SqliteDbContextFixture _fx = null!;

    // The seeded organisation (see SeedWorldAsync).
    private const int MainArea = 1, SpareArea = 2;
    private const int MainMolecule = 1, SpareMolecule = 2;
    private const int Desk = 1, OtherDesk = 2, SpareDesk = 3;
    private const int MainJobType = 1, SpareJobType = 2;
    private const int MainShiftType = 1, SpareShiftType = 2;
    private const int MainTab = 1;
    private const int Subject = 10, Author = 11, Editor = 12, Bystander = 13, DraftOwner = 14;

    private static readonly CalendarRef Shifts = CalendarRef.Shifts(MainMolecule, MainJobType);
    private static readonly CalendarRef ShiftsTab = CalendarRef.Shifts(MainMolecule, MainJobType, MainTab);

    public async Task InitializeAsync()
    {
        _fx = await SqliteDbContextFixture.CreateAsync();
        await SeedWorldAsync(_fx.Db);
    }

    public async Task DisposeAsync() => await _fx.DisposeAsync();

    // ------------------------------------------------------------------------------------------------------------
    // Happy path and uniqueness
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OneFreeTextAndTwoNotesOnOneAnchor_AreStored_WithTheirRevisions()
    {
        var anchor = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var text = FreeText(anchor, "Big boss visiting", createdBy: Author, updatedBy: Author);
        var first = Note(anchor, "first", author: Author);
        var second = Note(anchor, "second", author: Editor);
        await using (var ctx = _fx.CreateContext())
        {
            ctx.AddRange(text, first, second);
            ctx.Add(FreeTextRevision(text, 1, "Big boss visiting", editor: Author));
            ctx.Add(NoteRevision(first, 1, "first", editor: Author));
            await ctx.SaveChangesAsync();
        }

        await using var read = _fx.CreateContext();
        var texts = await read.CalendarFreeTexts.ToListAsync();
        texts.Should().ContainSingle().Which.Text.Should().Be("Big boss visiting");
        var notes = await read.CalendarCellNotes
            .Where(n => n.ScopeKey == "shifts:1:1" && n.AnchorKind == AnnotationAnchorKind.DateHeader && n.Date == D && n.TargetId == 0)
            .OrderBy(n => n.Id).ToListAsync();
        notes.Select(n => n.Text).Should().Equal("first", "second");
        (await read.CalendarFreeTextRevisions.CountAsync()).Should().Be(1);
        (await read.CalendarCellNoteRevisions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ADuplicateFreeTextAnchor_IsRefusedByTheDatabase()
    {
        var anchor = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        await SaveAsync(FreeText(anchor, "one"));

        await AssertUniqueViolationAsync(() => SaveAsync(FreeText(anchor, "two")), "CalendarFreeTexts.ScopeKey");

        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTexts.Select(f => f.Text).ToListAsync()).Should().Equal("one");
    }

    [Fact]
    public async Task TheCalendarLevelAndATabLevel_HoldIndependentTextOnTheSameCell_AndOneCalendarKeyRangeReadsBoth()
    {
        // PDR-01: "All" and a tab are two levels with their own value; one indexed read by CalendarKey returns both.
        var calendarLevel = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var tabLevel = new CellAnchor(ShiftsTab, AnnotationAnchorKind.DateHeader, D, 0);
        await SaveAsync(FreeText(calendarLevel, "All: closed"), FreeText(tabLevel, "Geo: open"));

        await using var read = _fx.CreateContext();
        var range = await read.CalendarFreeTexts
            .Where(f => f.CalendarKey == "shifts:1:1" && f.Date >= D && f.Date <= D.AddDays(6))
            .OrderBy(f => f.ScopeKey).ToListAsync();

        range.Select(f => f.ScopeKey).Should().Equal("shifts:1:1", "shifts:1:1:tab1");
        range.Select(f => f.TabId).Should().Equal((int?)null, MainTab);
        range[1].TabNameEn.Should().Be("Geo");
    }

    [Fact]
    public async Task AFreeTextRevisionNumber_IsUniquePerFreeText_ButAnotherFreeTextMayReuseIt()
    {
        var a = FreeText(new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0));
        var b = FreeText(new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D.AddDays(1), 0));
        await SaveAsync(a, b, FreeTextRevision(a, 1, "v1"), FreeTextRevision(b, 1, "v1"));

        await AssertUniqueViolationAsync(() => SaveAsync(FreeTextRevision(a, 1, "again")),
            "CalendarFreeTextRevisions.FreeTextId");
    }

    [Fact]
    public async Task AUserHasOneModePerCalendar_AndTheModeIsStoredAsItsNumber()
    {
        await SaveAsync(
            Pref(Subject, "shifts:1:1", CalendarInteractionMode.FreeText),
            Pref(Subject, "team:1", CalendarInteractionMode.QuickEntry),
            Pref(Bystander, "shifts:1:1", CalendarInteractionMode.Regular));

        await AssertUniqueViolationAsync(
            () => SaveAsync(Pref(Subject, "shifts:1:1", CalendarInteractionMode.Regular)),
            "UserCalendarModePreferences.UserId");

        var stored = await _fx.Db.Database
            .SqlQueryRaw<int>("SELECT \"Mode\" AS \"Value\" FROM \"UserCalendarModePreferences\" ORDER BY \"Id\"")
            .ToListAsync();
        stored.Should().Equal(2, 1, 0);
    }

    [Fact]
    public async Task TheAnchorIsStoredAsKeyedText_ThatIsWhatTheUniqueKeyAndTheRangeReadCompare()
    {
        await SaveAsync(FreeText(new CellAnchor(ShiftsTab, AnnotationAnchorKind.PersonDay, D, Subject)));

        var db = _fx.Db.Database;
        (await db.SqlQueryRaw<string>("SELECT \"Date\" AS \"Value\" FROM \"CalendarFreeTexts\"").SingleAsync())
            .Should().Be("2026-12-13");
        (await db.SqlQueryRaw<string>("SELECT \"ScopeKey\" AS \"Value\" FROM \"CalendarFreeTexts\"").SingleAsync())
            .Should().Be("shifts:1:1:tab1");
        (await db.SqlQueryRaw<string>("SELECT \"CalendarKey\" AS \"Value\" FROM \"CalendarFreeTexts\"").SingleAsync())
            .Should().Be("shifts:1:1");
        (await db.SqlQueryRaw<int>("SELECT \"AnchorKind\" AS \"Value\" FROM \"CalendarFreeTexts\"").SingleAsync())
            .Should().Be((int)AnnotationAnchorKind.PersonDay);
        (await db.SqlQueryRaw<int>("SELECT \"CalendarKind\" AS \"Value\" FROM \"CalendarFreeTexts\"").SingleAsync())
            .Should().Be((int)AnnotationCalendarKind.Shifts);
    }

    [Fact]
    public async Task ForeignKeysAreEnforced_SoTheLifecycleTestsBelowProveSomething()
    {
        var anchor = new CellAnchor(Shifts, AnnotationAnchorKind.PersonDay, D, 99999);

        var act = () => SaveAsync(Note(anchor));

        var ex = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        ex.InnerException.Should().BeOfType<SqliteException>().Which.SqliteExtendedErrorCode.Should().Be(787); // FOREIGN KEY
    }

    // ------------------------------------------------------------------------------------------------------------
    // Draft staging indexes (05 §4: two partial unique indexes)
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AFreeTextIsStagedOncePerAnchorAndDraft()
    {
        var session = await NewSessionAsync(DraftOwner, D);
        var otherSession = await NewSessionAsync(DraftOwner, D.AddDays(7));
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var nextDay = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D.AddDays(1), 0);
        var tabHeader = new CellAnchor(ShiftsTab, AnnotationAnchorKind.DateHeader, D, 0);
        await SaveAsync(Staged(session, DraftAnnotationOp.FreeTextSet, header, "x"));

        // Another day, another level (tab), another draft: all different anchors. Notes added on the same anchor are
        // not limited (each carries its own StagedNoteKey).
        await SaveAsync(
            Staged(session, DraftAnnotationOp.FreeTextSet, nextDay),
            Staged(session, DraftAnnotationOp.FreeTextSet, tabHeader),
            Staged(otherSession, DraftAnnotationOp.FreeTextSet, header),
            Staged(session, DraftAnnotationOp.NoteAdd, header, stagedNoteKey: Guid.NewGuid()),
            Staged(session, DraftAnnotationOp.NoteAdd, header, stagedNoteKey: Guid.NewGuid()));

        await AssertUniqueViolationAsync(
            () => SaveAsync(Staged(session, DraftAnnotationOp.FreeTextSet, header, "again")),
            "DraftAnnotationChanges.DraftSessionId");
    }

    [Fact]
    public async Task ALiveNoteIsStagedOnceAsEditOrDeletePerDraft()
    {
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var one = Note(header, "one");
        var two = Note(header, "two");
        await SaveAsync(one, two);
        var session = await NewSessionAsync(DraftOwner, D);
        var otherSession = await NewSessionAsync(DraftOwner, D.AddDays(7));
        await SaveAsync(Staged(session, DraftAnnotationOp.NoteEdit, header, cellNoteId: one.Id));

        // The other note, the other draft, notes of nobody (added, or whose note vanished): not limited.
        await SaveAsync(
            Staged(session, DraftAnnotationOp.NoteDelete, header, cellNoteId: two.Id),
            Staged(otherSession, DraftAnnotationOp.NoteDelete, header, cellNoteId: one.Id),
            Staged(session, DraftAnnotationOp.NoteAdd, header, stagedNoteKey: Guid.NewGuid()),
            Staged(session, DraftAnnotationOp.NoteEdit, header, cellNoteId: null),
            Staged(session, DraftAnnotationOp.NoteDelete, header, cellNoteId: null));

        // An edit and a delete of one note share the single slot.
        await AssertUniqueViolationAsync(
            () => SaveAsync(Staged(session, DraftAnnotationOp.NoteDelete, header, cellNoteId: one.Id)),
            "DraftAnnotationChanges.CellNoteId");
    }

    // ------------------------------------------------------------------------------------------------------------
    // Lifecycle: the foreign-key behaviours of 05 §4
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task DeletingTheSubjectUser_RemovesTheirPersonDayRowsRevisionsAndStagedChanges_EvenWhenAStagedChangeReferencesTheirNote()
    {
        // NT-17 variant: a draft holds a staged edit of the subject's person-day note. The staged row is about the
        // subject (cascade) AND points at a note that cascades away (set null): both paths must end in "deleted".
        var person = new CellAnchor(Shifts, AnnotationAnchorKind.PersonDay, D, Subject);
        var otherPerson = new CellAnchor(Shifts, AnnotationAnchorKind.PersonDay, D, Bystander);
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var personText = FreeText(person);
        var personNote = Note(person, author: Author);
        var otherText = FreeText(otherPerson);
        var otherNote = Note(otherPerson);
        var headerText = FreeText(header);
        var headerNote = Note(header, author: Subject);
        await SaveAsync(personText, personNote, otherText, otherNote, headerText, headerNote,
            FreeTextRevision(personText, 1, "v1"), NoteRevision(personNote, 1, "v1"),
            FreeTextRevision(otherText, 1, "v1"), NoteRevision(headerNote, 1, "v1", editor: Subject),
            Pref(Subject, "shifts:1:1", CalendarInteractionMode.FreeText));
        var session = await NewSessionAsync(DraftOwner, D);
        await SaveAsync(
            Staged(session, DraftAnnotationOp.NoteEdit, person, cellNoteId: personNote.Id),   // references their note
            Staged(session, DraftAnnotationOp.FreeTextSet, person),                            // about them, no note
            Staged(session, DraftAnnotationOp.NoteEdit, otherPerson, cellNoteId: otherNote.Id),
            Staged(session, DraftAnnotationOp.NoteEdit, header, cellNoteId: headerNote.Id));

        await DeleteAsync<AppUser>(Subject);

        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTexts.Where(f => f.TargetId == Subject && f.AnchorKind == AnnotationAnchorKind.PersonDay).CountAsync())
            .Should().Be(0, "person data goes with the person (PDR-12)");
        (await read.CalendarCellNotes.Where(n => n.SubjectUserId == Subject).CountAsync()).Should().Be(0);
        (await read.CalendarFreeTextRevisions.Where(r => r.FreeTextId == personText.Id).CountAsync()).Should().Be(0);
        (await read.CalendarCellNoteRevisions.Where(r => r.CellNoteId == personNote.Id).CountAsync()).Should().Be(0);
        (await read.UserCalendarModePreferences.CountAsync()).Should().Be(0);
        (await read.DraftAnnotationChanges.Where(c => c.SubjectUserId == Subject).CountAsync())
            .Should().Be(0, "staged changes about the subject go too — the delete must not fail on the staged note reference");

        // Everything that is not about them stays — including what they wrote on other people's and shared cells.
        (await read.CalendarFreeTexts.Select(f => f.Id).ToListAsync()).Should().BeEquivalentTo(new[] { otherText.Id, headerText.Id });
        (await read.CalendarCellNotes.Select(n => n.Id).ToListAsync()).Should().BeEquivalentTo(new[] { otherNote.Id, headerNote.Id });
        (await read.CalendarCellNoteRevisions.SingleAsync()).EditorUserId.Should().BeNull("the editor is deleted, the history is not");
        (await read.DraftAnnotationChanges.Select(c => c.CellNoteId).ToListAsync())
            .Should().BeEquivalentTo(new int?[] { otherNote.Id, headerNote.Id });
    }

    [Fact]
    public async Task DeletingTheAuthor_NullsAuthorUserId_AndKeepsTheNoteAndWhoDeletedIt()
    {
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var note = Note(header, "by the author", author: Author);
        var deletedByModerator = Note(header, "removed", author: Author);
        deletedByModerator.DeletedAt = At;
        deletedByModerator.DeletedByUserId = Editor;
        deletedByModerator.DeletionKind = NoteDeletionKind.Moderator;
        await SaveAsync(note, deletedByModerator);
        var session = await NewSessionAsync(DraftOwner, D);
        await SaveAsync(Staged(session, DraftAnnotationOp.NoteEdit, header, cellNoteId: note.Id));

        await DeleteAsync<AppUser>(Author);

        await using (var read = _fx.CreateContext())
        {
            var notes = await read.CalendarCellNotes.OrderBy(n => n.Id).ToListAsync();
            notes.Select(n => n.AuthorUserId).Should().OnlyContain(a => a == null, "authorship is a permission: nobody inherits it");
            notes.Select(n => n.Text).Should().Equal("by the author", "removed");
            notes[1].DeletedByUserId.Should().Be(Editor);
            (await read.DraftAnnotationChanges.SingleAsync()).CellNoteId.Should().Be(note.Id, "the note still exists");
        }

        await DeleteAsync<AppUser>(Editor);

        await using var after = _fx.CreateContext();
        var removed = await after.CalendarCellNotes.SingleAsync(n => n.DeletedAt != null);
        removed.DeletedByUserId.Should().BeNull();
        removed.DeletionKind.Should().Be(NoteDeletionKind.Moderator);
        removed.Text.Should().Be("removed", "a moderator delete never alters or loses the text");
    }

    [Fact]
    public async Task DeletingTheCreatorAndTheEditors_NullsCreatedByUpdatedByAndTheRevisionEditor_AndKeepsTheText()
    {
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var text = FreeText(header, "v2", version: 2, createdBy: Author, updatedBy: Editor);
        var note = Note(header);
        await SaveAsync(text, note,
            FreeTextRevision(text, 1, "v1", editor: Author),
            FreeTextRevision(text, 2, "v2", AnnotationChangeKind.Edited, editor: Editor),
            NoteRevision(note, 1, "n1", editor: Editor));

        await DeleteAsync<AppUser>(Editor);
        await DeleteAsync<AppUser>(Author);

        await using var read = _fx.CreateContext();
        var row = await read.CalendarFreeTexts.SingleAsync();
        row.CreatedByUserId.Should().BeNull();
        row.UpdatedByUserId.Should().BeNull();
        row.Text.Should().Be("v2");
        var revisions = await read.CalendarFreeTextRevisions.OrderBy(r => r.Version).ToListAsync();
        revisions.Select(r => r.Text).Should().Equal("v1", "v2");
        revisions.Select(r => r.EditorUserId).Should().OnlyContain(e => e == null);
        (await read.CalendarCellNoteRevisions.SingleAsync()).EditorUserId.Should().BeNull();
    }

    public static IEnumerable<object[]> ScopeParents => new[]
    {
        new object[] { "JobType" }, new object[] { "Molecule" }, new object[] { "Area" }, new object[] { "DeskCompany" }
    };

    [Theory]
    [MemberData(nameof(ScopeParents))]
    public async Task DeletingAScopeParent_NullsItsTypedColumn_AndTheRowsStayReadableByScopeKey(string parent)
    {
        // The identity is the non-null ScopeKey, so the typed column is an aid only: nulling it relocates nothing
        // (unlike CalendarDayNote.JobTypeId, where NULL means "Tech calendar").
        var scope = ParentCaseFor(parent);
        var (calendar, delete, typedOfText, typedOfNote) = (scope.Calendar, scope.Delete, scope.OfText, scope.OfNote);
        var anchor = new CellAnchor(calendar, AnnotationAnchorKind.DateHeader, D, 0);
        await SaveAsync(FreeText(anchor, "kept text"), Note(anchor, "kept note"));
        await using (var before = _fx.CreateContext())
        {
            typedOfText(await before.CalendarFreeTexts.SingleAsync()).Should().NotBeNull("the typed column is filled before the delete");
        }

        await delete();

        await using var read = _fx.CreateContext();
        var text = await read.CalendarFreeTexts
            .SingleAsync(f => f.CalendarKey == calendar.CalendarKey && f.Date >= D && f.Date <= D.AddDays(6));
        var note = await read.CalendarCellNotes.SingleAsync(n => n.ScopeKey == calendar.ScopeKey);
        typedOfText(text).Should().BeNull();
        typedOfNote(note).Should().BeNull();
        text.ScopeKey.Should().Be(calendar.ScopeKey);
        text.Text.Should().Be("kept text");
        note.Text.Should().Be("kept note");
    }

    [Fact]
    public async Task DeletingAShiftType_NullsShiftTypeId_OnLiveAndStagedRows()
    {
        var slot = new CellAnchor(Shifts, AnnotationAnchorKind.ShiftSlot, D, SpareShiftType);
        var text = FreeText(slot, "slot text");
        var note = Note(slot, "slot note");
        await SaveAsync(text, note);
        var session = await NewSessionAsync(DraftOwner, D);
        await SaveAsync(Staged(session, DraftAnnotationOp.FreeTextSet, slot, "staged slot text"));

        await DeleteAsync<ShiftType>(SpareShiftType);

        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTexts.SingleAsync()).ShiftTypeId.Should().BeNull();
        (await read.CalendarCellNotes.SingleAsync()).ShiftTypeId.Should().BeNull();
        var staged = await read.DraftAnnotationChanges.SingleAsync();
        staged.ShiftTypeId.Should().BeNull();
        staged.Text.Should().Be("staged slot text", "a removed shift type must not take the draft's other work with it");
        (await read.CalendarFreeTexts.SingleAsync()).Text.Should().Be("slot text");
    }

    [Fact]
    public async Task DeletingATab_NullsTabId_AndTheRowsStayReadable_WithTheirTabNameSnapshot()
    {
        var onTab = new CellAnchor(ShiftsTab, AnnotationAnchorKind.DateHeader, D, 0);
        await SaveAsync(FreeText(onTab, "Geo: open"), Note(onTab, "Geo note"));
        var session = await NewSessionAsync(DraftOwner, D);
        await SaveAsync(Staged(session, DraftAnnotationOp.FreeTextSet, onTab, "staged on Geo"));

        await DeleteAsync<ShiftTab>(MainTab);

        await using var read = _fx.CreateContext();
        var text = await read.CalendarFreeTexts.SingleAsync(f => f.CalendarKey == "shifts:1:1" && f.Date == D);
        text.TabId.Should().BeNull();
        text.ScopeKey.Should().Be("shifts:1:1:tab1", "the ScopeKey keeps the identity of the removed tab level");
        text.TabNameEn.Should().Be("Geo", "the snapshot labels the row as \"(removed tab)\" on All");
        text.TabNameHe.Should().Be("גאו");
        (await read.CalendarCellNotes.SingleAsync()).TabId.Should().BeNull();
        (await read.DraftAnnotationChanges.SingleAsync()).TabId.Should().BeNull();
    }

    [Fact]
    public async Task DeletingACellNote_DeletesItsRevisions_AndLeavesAStagedChangeWithoutANote()
    {
        // 05 §8: a staged edit/delete whose note vanished is a clash with only "keep live" — so the row must survive.
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var note = Note(header);
        await SaveAsync(note, NoteRevision(note, 1, "v1"));
        var session = await NewSessionAsync(DraftOwner, D);
        await SaveAsync(Staged(session, DraftAnnotationOp.NoteEdit, header, "my edit", cellNoteId: note.Id, baseVersion: 1));

        await DeleteAsync<CalendarCellNote>(note.Id);

        await using var read = _fx.CreateContext();
        (await read.CalendarCellNoteRevisions.CountAsync()).Should().Be(0);
        var staged = await read.DraftAnnotationChanges.SingleAsync();
        staged.CellNoteId.Should().BeNull();
        staged.Text.Should().Be("my edit");
        staged.BaseVersion.Should().Be(1);
    }

    [Fact]
    public async Task DeletingAFreeText_DeletesItsRevisions()
    {
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var text = FreeText(header);
        await SaveAsync(text, FreeTextRevision(text, 1, "v1"));

        await DeleteAsync<CalendarFreeText>(text.Id);

        await using var read = _fx.CreateContext();
        (await read.CalendarFreeTextRevisions.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task DiscardingADraft_DeletesItsStagedChanges_AndNothingElse()
    {
        // The existing discard (DraftLifecycle) removes the session row; its staged annotation changes cascade.
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var note = Note(header);
        var liveText = FreeText(header, "live");
        await SaveAsync(note, liveText);
        var discarded = await NewSessionAsync(DraftOwner, D);
        var kept = await NewSessionAsync(DraftOwner, D.AddDays(7));
        await SaveAsync(
            Staged(discarded, DraftAnnotationOp.FreeTextSet, header, "gone"),
            Staged(discarded, DraftAnnotationOp.NoteEdit, header, cellNoteId: note.Id),
            Staged(discarded, DraftAnnotationOp.NoteAdd, header, stagedNoteKey: Guid.NewGuid()),
            Staged(kept, DraftAnnotationOp.FreeTextSet, header, "stays"));

        await using (var ctx = _fx.CreateContext())
        {
            await new DraftLifecycle(ctx, Array.Empty<IDraftReconciler>()).DiscardAsync(discarded, DraftOwner);
        }

        await using var read = _fx.CreateContext();
        (await read.DraftAnnotationChanges.Select(c => c.Text).ToListAsync()).Should().Equal("stays");
        (await read.CalendarFreeTexts.SingleAsync()).Text.Should().Be("live");
        (await read.CalendarCellNotes.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task DeletingACommittedSession_NullsViaDraftSessionId_AndKeepsTheRevisions()
    {
        // Provenance only: the revisions a commit wrote outlive the session that produced them.
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var text = FreeText(header, "v2", version: 2);
        var note = Note(header, "n2", version: 2);
        await SaveAsync(text, note);
        var session = await NewSessionAsync(DraftOwner, D, DraftSessionStatus.Committed);
        await SaveAsync(
            FreeTextRevision(text, 1, "v1"),
            FreeTextRevision(text, 2, "v2", AnnotationChangeKind.Edited, editor: Editor, viaDraftSessionId: session),
            NoteRevision(note, 1, "n1"),
            NoteRevision(note, 2, "n2", AnnotationChangeKind.Edited, editor: Editor, viaDraftSessionId: session));

        await DeleteAsync<DraftSession>(session);

        await using var read = _fx.CreateContext();
        var textRevisions = await read.CalendarFreeTextRevisions.OrderBy(r => r.Version).ToListAsync();
        textRevisions.Select(r => r.Text).Should().Equal("v1", "v2");
        textRevisions.Select(r => r.ViaDraftSessionId).Should().OnlyContain(v => v == null);
        textRevisions[1].EditorUserId.Should().Be(Editor);
        var noteRevisions = await read.CalendarCellNoteRevisions.OrderBy(r => r.Version).ToListAsync();
        noteRevisions.Select(r => r.Text).Should().Equal("n1", "n2");
        noteRevisions.Select(r => r.ViaDraftSessionId).Should().OnlyContain(v => v == null);
    }

    [Fact]
    public async Task DeletingTheUserWhoOwnedTheCommittedSession_KeepsTheRevisionsTheyPublished()
    {
        // The user delete cascades to the owner's sessions (DraftSession.Owner); the revisions must survive both the
        // session (ViaDraftSessionId) and the editor (EditorUserId) going away in the same statement.
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var text = FreeText(header, "published", version: 2, updatedBy: DraftOwner);
        await SaveAsync(text);
        var session = await NewSessionAsync(DraftOwner, D, DraftSessionStatus.Committed);
        await SaveAsync(FreeTextRevision(text, 2, "published", AnnotationChangeKind.Edited, editor: DraftOwner, viaDraftSessionId: session));

        await DeleteAsync<AppUser>(DraftOwner);

        await using var read = _fx.CreateContext();
        (await read.DraftSessions.CountAsync()).Should().Be(0);
        var revision = await read.CalendarFreeTextRevisions.SingleAsync();
        revision.Text.Should().Be("published");
        revision.ViaDraftSessionId.Should().BeNull();
        revision.EditorUserId.Should().BeNull();
        (await read.CalendarFreeTexts.SingleAsync()).UpdatedByUserId.Should().BeNull();
    }

    [Fact]
    public async Task MovingTheSubjectToAnotherDesk_KeepsTheirPersonDayRowsUnderTheOriginalScope()
    {
        // PDR-12 / NT-60: a person-day annotation belongs to the calendar it was written on; the person's desk is only
        // a roster attribute.
        var overviewA = new CellAnchor(CalendarRef.Overview(Desk), AnnotationAnchorKind.PersonDay, D, Subject);
        var shifts = new CellAnchor(Shifts, AnnotationAnchorKind.PersonDay, D, Subject);
        await SaveAsync(FreeText(overviewA, "desk A text"), Note(overviewA, "desk A note"),
            FreeText(shifts, "shifts text"), Note(shifts, "shifts note"));

        await MoveAsync(Subject, OtherDesk);
        await AssertRowsAsync(overviewRows: 2, otherDeskRows: 0, shiftsRows: 2);

        await MoveAsync(Subject, Desk);
        await AssertRowsAsync(overviewRows: 2, otherDeskRows: 0, shiftsRows: 2);

        async Task MoveAsync(int userId, int toDesk)
        {
            await using var ctx = _fx.CreateContext();
            (await ctx.Users.SingleAsync(u => u.Id == userId)).CompanyId = toDesk;
            await ctx.SaveChangesAsync();
        }

        async Task AssertRowsAsync(int overviewRows, int otherDeskRows, int shiftsRows)
        {
            await using var read = _fx.CreateContext();
            (await read.CalendarFreeTexts.CountAsync(f => f.ScopeKey == "overview:1") + await read.CalendarCellNotes.CountAsync(n => n.ScopeKey == "overview:1"))
                .Should().Be(overviewRows);
            (await read.CalendarFreeTexts.CountAsync(f => f.ScopeKey == "overview:2") + await read.CalendarCellNotes.CountAsync(n => n.ScopeKey == "overview:2"))
                .Should().Be(otherDeskRows);
            (await read.CalendarFreeTexts.CountAsync(f => f.ScopeKey == "shifts:1:1") + await read.CalendarCellNotes.CountAsync(n => n.ScopeKey == "shifts:1:1"))
                .Should().Be(shiftsRows);
            (await read.CalendarFreeTexts.CountAsync(f => f.SubjectUserId == Subject)).Should().Be(2);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Concurrency: Version is a concurrency token
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TwoContextsUpdatingTheSameFreeText_TheSecondSaveIsRefused()
    {
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        var seeded = FreeText(header, "v1");
        await SaveAsync(seeded);

        await using var first = _fx.CreateContext();
        await using var second = _fx.CreateContext();
        var a = await first.CalendarFreeTexts.SingleAsync();
        var b = await second.CalendarFreeTexts.SingleAsync();
        a.Text = "from the first writer";
        a.Version = 2;
        await first.SaveChangesAsync();

        b.Text = "from the second writer";
        b.Version = 2;
        var act = () => second.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateConcurrencyException>("the row's Version moved while the second writer held version 1");
        await using var read = _fx.CreateContext();
        var stored = await read.CalendarFreeTexts.SingleAsync();
        stored.Text.Should().Be("from the first writer");
        stored.Version.Should().Be(2);
    }

    [Fact]
    public async Task TwoContextsUpdatingTheSameNote_TheSecondSaveIsRefused()
    {
        var header = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        await SaveAsync(Note(header, "v1"));

        await using var first = _fx.CreateContext();
        await using var second = _fx.CreateContext();
        var a = await first.CalendarCellNotes.SingleAsync();
        var b = await second.CalendarCellNotes.SingleAsync();
        a.Text = "from the first writer";
        a.Version = 2;
        await first.SaveChangesAsync();

        b.DeletedAt = At;
        b.DeletionKind = NoteDeletionKind.Author;
        b.Version = 2;
        var act = () => second.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();
        await using var read = _fx.CreateContext();
        (await read.CalendarCellNotes.SingleAsync()).DeletedAt.Should().BeNull("the refused delete must not land");
    }

    // ------------------------------------------------------------------------------------------------------------
    // The model, against the schema of 05 §4 (the migration test checks the SQL against the same expectations)
    // ------------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> DecidedForeignKeys =>
        CalendarAnnotationSchemaExpectations.ForeignKeys.Select(f => new object[] { f.ToString() });

    [Theory]
    [MemberData(nameof(DecidedForeignKeys))]
    public void EachDecidedForeignKey_HasItsDeleteBehaviour(string description)
    {
        var expected = CalendarAnnotationSchemaExpectations.ForeignKeys.Single(f => f.ToString() == description);

        var fk = EntityOf(_fx.Db, expected.Table).GetForeignKeys()
            .Single(k => k.Properties.Count == 1 && k.Properties[0].Name == expected.Column);

        fk.DeleteBehavior.Should().Be(expected.OnDelete);
        fk.PrincipalEntityType.GetTableName().Should().Be(expected.PrincipalTable);
    }

    [Fact]
    public void TheSixTablesHaveExactlyTheDecidedForeignKeys_NoneByConvention()
    {
        var actual = CalendarAnnotationSchemaExpectations.Tables
            .SelectMany(table => EntityOf(_fx.Db, table).GetForeignKeys().Select(fk =>
                $"{table}.{string.Join("+", fk.Properties.Select(p => p.Name))} -> {fk.PrincipalEntityType.GetTableName()} {fk.DeleteBehavior}"))
            .ToList();

        actual.Should().BeEquivalentTo(CalendarAnnotationSchemaExpectations.ForeignKeys.Select(f => f.ToString()));
    }

    [Fact]
    public void TheSixTablesHaveTheDecidedIndexes_AndNoOtherUniqueIndex()
    {
        foreach (var expected in CalendarAnnotationSchemaExpectations.Indexes)
        {
            var index = EntityOf(_fx.Db, expected.Table).GetIndexes()
                .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(expected.Columns));
            index.Should().NotBeNull($"{expected} is decided in 05 §4");
            index!.IsUnique.Should().Be(expected.Unique, expected.ToString());
            index.GetFilter().Should().Be(expected.Filter, expected.ToString());
        }

        var unique = CalendarAnnotationSchemaExpectations.Tables
            .SelectMany(table => EntityOf(_fx.Db, table).GetIndexes().Where(i => i.IsUnique)
                .Select(i => $"{table}({string.Join(", ", i.Properties.Select(p => p.Name))})"))
            .ToList();
        unique.Should().BeEquivalentTo(CalendarAnnotationSchemaExpectations.Indexes.Where(i => i.Unique)
            .Select(i => $"{i.Table}({string.Join(", ", i.Columns)})"));
    }

    [Fact]
    public async Task NoAnnotationEntityIsTenantScoped_NotEvenOnATenantAwareContext()
    {
        // Annotations are calendar-scoped and cross-desk by design: a desk filter would hide a note from a colleague
        // who opens the same calendar from another desk. Isolation is the Project bound of the scope resolver (05 §3).
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(SpareDesk);
        await using var tenantAware = await SqliteDbContextFixture.CreateAsync(tenant.Object);
        await SeedWorldAsync(tenantAware.Db);
        var anchor = new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0);
        tenantAware.Db.AddRange(FreeText(anchor), Note(anchor));
        await tenantAware.Db.SaveChangesAsync();

        foreach (var table in CalendarAnnotationSchemaExpectations.Tables)
        {
            var entity = EntityOf(tenantAware.Db, table);
            typeof(IBelongsToCompany).IsAssignableFrom(entity.ClrType).Should().BeFalse(table);
            entity.GetQueryFilter().Should().BeNull(table);
        }

        await using var read = tenantAware.CreateContext();
        (await read.CalendarFreeTexts.CountAsync()).Should().Be(1, "the active desk (3) is not the writer's desk (1)");
        (await read.CalendarCellNotes.CountAsync()).Should().Be(1);
    }

    [Fact]
    public void TheTextLimitsKeysAndConcurrencyTokenAreModelled()
    {
        var db = _fx.Db;
        EntityOf(db, "CalendarFreeTexts").FindProperty("Text")!.GetMaxLength().Should().Be(1000, "PDR-08");
        EntityOf(db, "CalendarFreeTextRevisions").FindProperty("Text")!.GetMaxLength().Should().Be(1000);
        EntityOf(db, "CalendarCellNotes").FindProperty("Text")!.GetMaxLength().Should().Be(2000, "PDR-08");
        EntityOf(db, "CalendarCellNoteRevisions").FindProperty("Text")!.GetMaxLength().Should().Be(2000);
        EntityOf(db, "DraftAnnotationChanges").FindProperty("Text")!.GetMaxLength().Should().Be(2000);

        foreach (var table in new[] { "CalendarFreeTexts", "CalendarCellNotes", "DraftAnnotationChanges" })
        {
            var entity = EntityOf(db, table);
            entity.FindProperty("ScopeKey")!.GetMaxLength().Should().Be(48, table);
            entity.FindProperty("CalendarKey")!.GetMaxLength().Should().Be(40, table);
        }
        foreach (var table in new[] { "CalendarFreeTexts", "CalendarCellNotes" })
        {
            var entity = EntityOf(db, table);
            entity.FindProperty("Version")!.IsConcurrencyToken.Should().BeTrue(table);
            entity.FindProperty("TabNameEn")!.GetMaxLength().Should().Be(100, table);
            entity.FindProperty("TabNameHe")!.GetMaxLength().Should().Be(100, table);
        }
        EntityOf(db, "UserCalendarModePreferences").FindProperty("CalendarKey")!.GetMaxLength().Should().Be(48);
    }

    [Fact]
    public void EveryAnnotationTableCarriesTheSameAnchorColumns_AsTheFreeText()
    {
        // 05 §4: a Cell Note has the "same anchor columns" as a Free Text and so has a staged change. The staged table had
        // lost MoleculeId, JobTypeId, AreaId, DeskCompanyId, TabNameEn and TabNameHe (review I1, ruling R103).
        var reference = EntityOf(_fx.Db, CalendarAnnotationSchemaExpectations.AnchorTables[0]);
        var problems = new List<string>();
        foreach (var table in CalendarAnnotationSchemaExpectations.AnchorTables.Skip(1))
        {
            var entity = EntityOf(_fx.Db, table);
            foreach (var column in CalendarAnnotationSchemaExpectations.AnchorColumns)
            {
                var expected = reference.FindProperty(column);
                var actual = entity.FindProperty(column);
                if (expected == null) { problems.Add($"{reference.GetTableName()}.{column} is not modelled"); continue; }
                if (actual == null) { problems.Add($"{table}.{column} is missing"); continue; }
                if (actual.ClrType != expected.ClrType) problems.Add($"{table}.{column} is {actual.ClrType.Name}, not {expected.ClrType.Name}");
                if (actual.IsNullable != expected.IsNullable) problems.Add($"{table}.{column} nullable={actual.IsNullable}, expected {expected.IsNullable}");
                if (actual.GetMaxLength() != expected.GetMaxLength()) problems.Add($"{table}.{column} max length {actual.GetMaxLength()}, expected {expected.GetMaxLength()}");
            }
        }
        string.Join("; ", problems).Should().BeEmpty("every annotation table carries the whole anchor block of 05 §4");

        foreach (var column in CalendarAnnotationSchemaExpectations.StagedDetailColumns)
        {
            var property = EntityOf(_fx.Db, CalendarAnnotationSchemaExpectations.StagedChanges).FindProperty(column);
            property.Should().NotBeNull(column);
            property!.IsNullable.Should().BeTrue($"DraftAnnotationChanges.{column} is nullable");
            property.IsForeignKey().Should().Be(false, $"DraftAnnotationChanges.{column} carries no foreign key (05 §4 lists none)");
        }
    }

    [Fact]
    public async Task AStagedChange_StoresTheSameAnchorBlockAsTheLiveRowOnTheSameCell()
    {
        // The typed scope ids and the tab-name snapshots round-trip on the staged row exactly as on a live Free Text
        // (R103), for a tab-level person cell (molecule, job type, tab, subject), a desk calendar and an area calendar.
        var anchors = new[]
        {
            new CellAnchor(ShiftsTab, AnnotationAnchorKind.PersonDay, D, Subject),
            new CellAnchor(CalendarRef.Overview(Desk), AnnotationAnchorKind.DateHeader, D, 0),
            new CellAnchor(CalendarRef.OnDuty(MainArea), AnnotationAnchorKind.DateHeader, D, 0)
        };
        var session = await NewSessionAsync(DraftOwner, D);
        foreach (var anchor in anchors)
            await SaveAsync(FreeText(anchor), Staged(session, DraftAnnotationOp.FreeTextSet, anchor));

        await using var read = _fx.CreateContext();
        var live = await read.CalendarFreeTexts.OrderBy(f => f.Id).ToListAsync();
        var staged = await read.DraftAnnotationChanges.OrderBy(c => c.Id).ToListAsync();
        live.Should().HaveCount(3);
        staged.Should().HaveCount(3);
        for (var i = 0; i < anchors.Length; i++)
        {
            foreach (var column in CalendarAnnotationSchemaExpectations.AnchorColumns)
                read.Entry(staged[i]).Property(column).CurrentValue
                    .Should().Be(read.Entry(live[i]).Property(column).CurrentValue, $"{anchors[i].AnchorKey}: {column}");
        }

        staged[0].MoleculeId.Should().Be(MainMolecule);
        staged[0].JobTypeId.Should().Be(MainJobType);
        staged[0].TabNameEn.Should().Be("Geo");
        staged[0].TabNameHe.Should().Be("גאו");
        staged[1].DeskCompanyId.Should().Be(Desk);
        staged[2].AreaId.Should().Be(MainArea);
    }

    [Fact]
    public async Task TheStagedAnchorDetailColumns_AcceptNull_AndTakeIdsNothingReferences()
    {
        // Plain nullable columns: NULL is storable, and with a foreign key on any of them the database would refuse ids no
        // row has (787).
        var session = await NewSessionAsync(DraftOwner, D);
        var staged = Staged(session, DraftAnnotationOp.FreeTextSet, new CellAnchor(Shifts, AnnotationAnchorKind.DateHeader, D, 0));
        staged.MoleculeId = staged.JobTypeId = staged.AreaId = staged.DeskCompanyId = null;
        staged.TabNameEn = staged.TabNameHe = null;
        await SaveAsync(staged);
        await using var ctx = _fx.CreateContext();

        // Column names unquoted on purpose: SQLite reads an unknown double-quoted identifier as a string literal, which would
        // hide a missing column instead of failing with "no such column".
        const string allNull = "SELECT COUNT(*) AS Value FROM \"DraftAnnotationChanges\" WHERE MoleculeId IS NULL AND JobTypeId IS NULL " +
                               "AND AreaId IS NULL AND DeskCompanyId IS NULL AND TabNameEn IS NULL AND TabNameHe IS NULL";
        (await ctx.Database.SqlQueryRaw<int>(allNull).SingleAsync()).Should().Be(1);

        var updated = await ctx.Database.ExecuteSqlRawAsync(
            "UPDATE \"DraftAnnotationChanges\" SET MoleculeId = 9001, JobTypeId = 9002, AreaId = 9003, DeskCompanyId = 9004, " +
            "TabNameEn = 'Geo', TabNameHe = 'גאו'");
        updated.Should().Be(1);

        var stored = await ctx.Database.SqlQueryRaw<string>(
            "SELECT MoleculeId || ',' || JobTypeId || ',' || AreaId || ',' || DeskCompanyId || ',' || TabNameEn || ',' || TabNameHe AS Value " +
            "FROM \"DraftAnnotationChanges\"").SingleAsync();
        stored.Should().Be("9001,9002,9003,9004,Geo,גאו");
    }

    [Fact]
    public void TheStoredEnumNumbersAreFrozen()
    {
        // Persisted as integers (and the Op numbers appear in the partial-index filters): renumbering later would
        // corrupt stored rows, so the numbers are pinned here.
        ((int)CalendarInteractionMode.Regular).Should().Be(0);
        ((int)CalendarInteractionMode.QuickEntry).Should().Be(1);
        ((int)CalendarInteractionMode.FreeText).Should().Be(2);
        ((int)DraftAnnotationOp.FreeTextSet).Should().Be(1);
        ((int)DraftAnnotationOp.NoteAdd).Should().Be(2);
        ((int)DraftAnnotationOp.NoteEdit).Should().Be(3);
        ((int)DraftAnnotationOp.NoteDelete).Should().Be(4);
        ((int)AnnotationChangeKind.Created).Should().Be(1);
        ((int)AnnotationChangeKind.Edited).Should().Be(2);
        ((int)AnnotationChangeKind.Cleared).Should().Be(3);
        ((int)AnnotationChangeKind.Deleted).Should().Be(4);
        ((int)AnnotationChangeKind.ModeratorDeleted).Should().Be(5);
        ((int)AnnotationChangeKind.Restored).Should().Be(6);
        ((int)NoteDeletionKind.Author).Should().Be(1);
        ((int)NoteDeletionKind.Moderator).Should().Be(2);
    }

    private sealed record ParentCase(CalendarRef Calendar, Func<Task> Delete, Func<CalendarFreeText, int?> OfText,
        Func<CalendarCellNote, int?> OfNote);

    private ParentCase ParentCaseFor(string parent) => parent switch
    {
        "JobType" => new ParentCase(CalendarRef.Shifts(MainMolecule, SpareJobType), () => DeleteAsync<JobType>(SpareJobType),
            f => f.JobTypeId, n => n.JobTypeId),
        "Molecule" => new ParentCase(CalendarRef.Chores(SpareMolecule), () => DeleteAsync<Molecule>(SpareMolecule),
            f => f.MoleculeId, n => n.MoleculeId),
        "Area" => new ParentCase(CalendarRef.OnDuty(SpareArea), () => DeleteAsync<Area>(SpareArea),
            f => f.AreaId, n => n.AreaId),
        "DeskCompany" => new ParentCase(CalendarRef.Overview(SpareDesk), () => DeleteAsync<Company>(SpareDesk),
            f => f.DeskCompanyId, n => n.DeskCompanyId),
        _ => throw new ArgumentOutOfRangeException(nameof(parent), parent, null)
    };

    // ------------------------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------------------------

    private static IEntityType EntityOf(AppDbContext db, string table) =>
        db.Model.GetEntityTypes().Single(e => e.GetTableName() == table);

    private async Task SaveAsync(params object[] rows)
    {
        await using var ctx = _fx.CreateContext();
        ctx.AddRange(rows);
        await ctx.SaveChangesAsync();
    }

    private async Task<int> NewSessionAsync(int owner, DateOnly weekStart, DraftSessionStatus status = DraftSessionStatus.Active)
    {
        var session = new DraftSession
        {
            OwnerUserId = owner,
            Surface = DraftSurface.Shifts,
            MoleculeId = MainMolecule,
            JobTypeId = MainJobType,
            WeekStart = weekStart,
            WeekEnd = weekStart.AddDays(6),
            Status = status
        };
        await SaveAsync(session);
        return session.Id;
    }

    /// <summary>Deletes one row with the database's own ON DELETE actions as the only cascade (nothing is tracked).</summary>
    private async Task DeleteAsync<TEntity>(int id) where TEntity : class
    {
        await using var ctx = _fx.CreateContext();
        var deleted = await ctx.Set<TEntity>().Where(e => EF.Property<int>(e, "Id") == id).ExecuteDeleteAsync();
        deleted.Should().Be(1, $"{typeof(TEntity).Name} {id} must exist and be deletable");
    }

    private static async Task AssertUniqueViolationAsync(Func<Task> save, string columnInMessage)
    {
        var ex = (await save.Should().ThrowAsync<DbUpdateException>()).Which;
        var inner = ex.InnerException.Should().BeOfType<SqliteException>().Subject;
        inner.SqliteExtendedErrorCode.Should().Be(2067, "SQLITE_CONSTRAINT_UNIQUE");
        inner.Message.Should().Contain(columnInMessage);
    }

    private static UserCalendarModePreference Pref(int userId, string calendarKey, CalendarInteractionMode mode) => new()
    {
        UserId = userId,
        CalendarKey = calendarKey,
        Mode = mode,
        UpdatedAt = At
    };

    /// <summary>Project 1 / Area 1 (+ a spare Area 2) / Molecule 1 (+ a spare Molecule 2) / Desks 1, 2 and a spare 3 (all in
    /// Molecule 1) / job types 1 and a spare 2 / shift types 1 and a spare 2 / Tab 1 of (Molecule 1, job type 1) /
    /// users 10..14 on Desk 1. The spares have no other dependants, so deleting them is possible.</summary>
    private static async Task SeedWorldAsync(AppDbContext db)
    {
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.AddRange(
            new Area { Id = MainArea, ProjectId = 1, Name = "A1", DisplayName = "A1" },
            new Area { Id = SpareArea, ProjectId = 1, Name = "A2", DisplayName = "A2" });
        db.Molecules.AddRange(
            new Molecule { Id = MainMolecule, AreaId = MainArea, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce },
            new Molecule { Id = SpareMolecule, AreaId = MainArea, Name = "M2", DisplayName = "M2", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = Desk, MoleculeId = MainMolecule, Name = "Desk1", Slug = "desk1", DisplayName = "Desk1" },
            new Company { Id = OtherDesk, MoleculeId = MainMolecule, Name = "Desk2", Slug = "desk2", DisplayName = "Desk2" },
            new Company { Id = SpareDesk, MoleculeId = MainMolecule, Name = "Desk3", Slug = "desk3", DisplayName = "Desk3" });
        db.JobTypes.AddRange(
            new JobType { Id = MainJobType, AreaId = MainArea, Name = "J1", DisplayName = "J1" },
            new JobType { Id = SpareJobType, AreaId = MainArea, Name = "J2", DisplayName = "J2" });
        db.ShiftTypes.AddRange(
            new ShiftType { Id = MainShiftType, Key = "FND02_MAIN", Scope = ShiftScope.Molecule, MoleculeId = MainMolecule },
            new ShiftType { Id = SpareShiftType, Key = "FND02_SPARE", Scope = ShiftScope.Molecule, MoleculeId = MainMolecule });
        db.ShiftTabs.Add(new ShiftTab { Id = MainTab, MoleculeId = MainMolecule, JobTypeId = MainJobType, NameEn = "Geo", NameHe = "גאו" });
        foreach (var id in new[] { Subject, Author, Editor, Bystander, DraftOwner })
        {
            db.Users.Add(new AppUser
            {
                Id = id,
                Email = $"user{id}@test.local",
                DisplayName = $"User {id}",
                CompanyId = Desk,
                IsActive = true
            });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }
}
