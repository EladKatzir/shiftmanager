using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.Helpers.AnnotationRows;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// FND-02 regression guard for <c>/Admin/Users</c>: the real hard-delete handler (<c>OnPostDeleteUserAsync</c>) over a
/// real SQLite file with foreign keys enforced. A new Restrict foreign key to AppUser would make every user who ever
/// touched an annotation undeletable (05 §4: SetNull for authors and editors, Cascade for the subject — a hard-deleted
/// user's staged rows go with them), and the handler cleans none of the annotation tables itself.
/// </summary>
public sealed class CalendarAnnotationUserDeleteTests : IAsyncLifetime
{
    private ApiKeyTestDb _db = null!;
    private int _molecule;

    public async Task InitializeAsync()
    {
        _db = await ApiKeyTestDb.CreateAsync();
        await using var ctx = _db.CreateContext();
        _molecule = await ctx.Molecules.Select(m => m.Id).SingleAsync();
    }

    public Task DisposeAsync()
    {
        _db.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task DeletingASubjectUser_ThroughTheAdminPage_Succeeds_AndTakesTheirAnnotationsAndStagedChangesWithIt()
    {
        const int subject = ApiKeyTestDb.OwnerId;
        var chores = CalendarRef.Chores(_molecule);
        var person = new CellAnchor(chores, AnnotationAnchorKind.PersonDay, D, subject);
        var header = new CellAnchor(chores, AnnotationAnchorKind.DateHeader, D, 0);

        int survivingNoteId, survivingTextId;
        await using (var ctx = _db.CreateContext())
        {
            var personText = FreeText(person);
            var personNote = Note(person, author: ApiKeyTestDb.ApproverId);
            var headerText = FreeText(header, "header text", version: 2, createdBy: subject, updatedBy: subject);
            var headerNote = Note(header, "header note", author: subject);
            // A drafter other than the subject staged an edit of the subject's person-day note.
            var otherDraft = Session(ApiKeyTestDb.OtherUserId, D, DraftSessionStatus.Active);
            // The subject published a header edit in a committed draft of their own.
            var committed = Session(subject, D.AddDays(7), DraftSessionStatus.Committed);
            ctx.AddRange(personText, personNote, headerText, headerNote, otherDraft, committed);
            await ctx.SaveChangesAsync();
            ctx.AddRange(
                FreeTextRevision(headerText, 2, "header text", AnnotationChangeKind.Edited, subject, committed.Id),
                NoteRevision(headerNote, 1, "header note", editor: subject),
                Staged(otherDraft.Id, DraftAnnotationOp.NoteEdit, person, cellNoteId: personNote.Id),
                Staged(otherDraft.Id, DraftAnnotationOp.FreeTextSet, person),
                Staged(otherDraft.Id, DraftAnnotationOp.NoteEdit, header, cellNoteId: headerNote.Id),
                new UserCalendarModePreference { UserId = subject, CalendarKey = chores.CalendarKey, Mode = CalendarInteractionMode.FreeText, UpdatedAt = At });
            await ctx.SaveChangesAsync();
            survivingNoteId = headerNote.Id;
            survivingTextId = headerText.Id;
        }

        var result = await _db.DeleteUserViaAdminPageAsync(subject);

        result.Should().BeOfType<RedirectToPageResult>("the hard delete must succeed with annotations in place");
        await using var read = _db.CreateContext();
        (await read.Users.AnyAsync(u => u.Id == subject)).Should().BeFalse();
        (await read.CalendarFreeTexts.Select(f => f.Id).ToListAsync()).Should().Equal(new[] { survivingTextId }, "only the person-day row went");
        (await read.CalendarCellNotes.Select(n => n.Id).ToListAsync()).Should().Equal(new[] { survivingNoteId });
        (await read.UserCalendarModePreferences.CountAsync()).Should().Be(0);
        (await read.DraftAnnotationChanges.Select(c => c.CellNoteId).ToListAsync())
            .Should().Equal(new int?[] { survivingNoteId }, "staged changes about the subject are gone, the one about the header note stays");

        var headerTextAfter = await read.CalendarFreeTexts.SingleAsync();
        headerTextAfter.CreatedByUserId.Should().BeNull();
        headerTextAfter.UpdatedByUserId.Should().BeNull();
        (await read.CalendarCellNotes.SingleAsync()).AuthorUserId.Should().BeNull();
        var revision = await read.CalendarFreeTextRevisions.SingleAsync();
        revision.EditorUserId.Should().BeNull();
        revision.ViaDraftSessionId.Should().BeNull("the committed session of the deleted user went with them; the revision stays");
        revision.Text.Should().Be("header text");
    }

    [Fact]
    public async Task DeletingAnAuthorAndEditor_ThroughTheAdminPage_Succeeds_AndKeepsTheirNotesWithoutAnAuthor()
    {
        const int author = ApiKeyTestDb.ApproverId;
        var chores = CalendarRef.Chores(_molecule);
        var header = new CellAnchor(chores, AnnotationAnchorKind.DateHeader, D, 0);

        await using (var ctx = _db.CreateContext())
        {
            var text = FreeText(header, "t", version: 2, createdBy: author, updatedBy: author);
            var note = Note(header, "n", author: author);
            var draft = Session(ApiKeyTestDb.OtherUserId, D, DraftSessionStatus.Active);
            ctx.AddRange(text, note, draft);
            await ctx.SaveChangesAsync();
            ctx.AddRange(
                FreeTextRevision(text, 2, "t", AnnotationChangeKind.Edited, author),
                NoteRevision(note, 1, "n", editor: author),
                Staged(draft.Id, DraftAnnotationOp.NoteEdit, header, cellNoteId: note.Id));
            await ctx.SaveChangesAsync();
        }

        var result = await _db.DeleteUserViaAdminPageAsync(author);

        result.Should().BeOfType<RedirectToPageResult>();
        await using var read = _db.CreateContext();
        var textAfter = await read.CalendarFreeTexts.SingleAsync();
        textAfter.Text.Should().Be("t");
        textAfter.CreatedByUserId.Should().BeNull();
        textAfter.UpdatedByUserId.Should().BeNull();
        var noteAfter = await read.CalendarCellNotes.SingleAsync();
        noteAfter.AuthorUserId.Should().BeNull("authorship is a permission and is never reassigned to the deleting admin");
        (await read.CalendarFreeTextRevisions.SingleAsync()).EditorUserId.Should().BeNull();
        (await read.CalendarCellNoteRevisions.SingleAsync()).EditorUserId.Should().BeNull();
        (await read.DraftAnnotationChanges.SingleAsync()).CellNoteId.Should().Be(noteAfter.Id);
    }

    private DraftSession Session(int owner, DateOnly weekStart, DraftSessionStatus status) => new()
    {
        OwnerUserId = owner,
        Surface = DraftSurface.Chores,
        MoleculeId = _molecule,
        WeekStart = weekStart,
        WeekEnd = weekStart.AddDays(6),
        Status = status
    };
}
