using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05 fix round 1, ruling R111: deleting a note — by its author or by a moderator — does NOT re-run the anchor
/// validator, so a note whose cell no longer validates (its date left the window, its subject moved desk) can still be
/// cleaned up. The row scope, the resolver's 404 and the read-only 403 still apply. Edit and restore KEEP validation.
/// The Cell endpoint's <c>canDelete</c> follows the same rule; <c>canEdit</c> does not.
/// </summary>
public sealed class NoteOnStaleCellEndpointTests : IAsyncLifetime
{
    public enum Staleness { DateLeftTheWindow, SubjectMovedDesk }

    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>A note by <see cref="W.PEmployee"/> on a Shifts cell of molecule 1 that validates when written and no
    /// longer validates afterwards. Returns the note id and the anchor it now has.</summary>
    private async Task<(int NoteId, CellAnchor Anchor)> StaleNoteAsync(Staleness staleness)
    {
        var anchor = staleness == Staleness.DateLeftTheWindow
            ? H.Header(H.ShiftsM1)
            : H.Person(H.ShiftsM1, W.PEmployee);
        (await W.Validator(_h.World.Db, new W.FixedTime(W.D)).ValidateAsync(anchor)).Ok
            .Should().BeTrue("the note is written on a valid cell");
        var noteId = await _h.CreateNoteAsync(anchor, "Stale cell remark", W.PEmployee);

        if (staleness == Staleness.DateLeftTheWindow)
        {
            // As if the clock had moved on: the stored date is now outside the validator's window.
            var outOfWindow = W.D.AddYears(CalendarAnchorValidator.MaxYearsAhead + 1);
            await _h.World.Db.CalendarCellNotes.Where(n => n.Id == noteId)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.Date, outOfWindow));
            anchor = new CellAnchor(anchor.Calendar, anchor.Kind, outOfWindow, anchor.TargetId);
        }
        else
        {
            // The subject left the molecule (moved to Desk3 in Molecule 2): no longer on molecule 1's roster.
            // SECURITY-AUDITED: test fixture — one explicit user id.
            await _h.World.Db.Users.IgnoreQueryFilters().Where(u => u.Id == W.PEmployee)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.CompanyId, W.Desk3));
        }
        _h.World.Db.ChangeTracker.Clear();

        (await W.Validator(_h.World.Db, new W.FixedTime(W.D)).ValidateAsync(anchor)).Ok
            .Should().BeFalse("the precondition of R111: the note's cell no longer validates");
        return (noteId, anchor);
    }

    private Task<IActionResult> DeleteAsync(int userId, int noteId) =>
        _h.PostAsync(userId, new { noteId }, s => new NoteDeleteModel(s), p => p.OnPostAsync());

    private async Task<NoteDeletionKind?> DeletionKindOfAsync(int noteId)
    {
        _h.World.Db.ChangeTracker.Clear();
        var row = await _h.World.Db.CalendarCellNotes.AsNoTracking().SingleAsync(n => n.Id == noteId);
        row.DeletedAt.Should().NotBeNull();
        return row.DeletionKind;
    }

    // The author case uses the date only: in the subject-moved case the author IS the subject (PEmployee), who no
    // longer sees molecule 1 at all after the move — that is the resolver's 404, not the validator's.
    [Theory]
    [InlineData(Staleness.DateLeftTheWindow)]
    public async Task TheAuthor_DeletesANoteOnACellThatNoLongerValidates_200(Staleness staleness)
    {
        var (noteId, _) = await StaleNoteAsync(staleness);

        var result = await DeleteAsync(W.PEmployee, noteId);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("deletedAs").GetString().Should().Be("author");
        (await DeletionKindOfAsync(noteId)).Should().Be(NoteDeletionKind.Author);
        _h.SingleEvent(H.ShiftsM1, "Stale cell remark").ChangeType.Should().Be("deleted");
        await _h.SingleAuditAsync("CalendarCellNoteDeleted", "CalendarCellNote", noteId, "Stale cell remark");
    }

    [Theory]
    [InlineData(Staleness.DateLeftTheWindow)]
    [InlineData(Staleness.SubjectMovedDesk)]
    public async Task AModerator_DeletesANoteOnACellThatNoLongerValidates_200(Staleness staleness)
    {
        var (noteId, _) = await StaleNoteAsync(staleness);

        var result = await DeleteAsync(W.PMoleculeAdmin, noteId);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("deletedAs").GetString().Should().Be("moderator");
        (await DeletionKindOfAsync(noteId)).Should().Be(NoteDeletionKind.Moderator);
        _h.SingleEvent(H.ShiftsM1, "Stale cell remark").ChangeType.Should().Be("deleted");
        var audit = await _h.SingleAuditAsync("CalendarCellNoteDeleted", "CalendarCellNote", noteId, "Stale cell remark");
        audit.Description.Should().Contain("as=moderator");
    }

    [Theory]
    [InlineData(Staleness.DateLeftTheWindow)]
    [InlineData(Staleness.SubjectMovedDesk)]
    public async Task EditAndRestore_OnTheSameNote_AreStillRefused(Staleness staleness)
    {
        var (noteId, _) = await StaleNoteAsync(staleness);

        var edit = await _h.PostAsync(W.PEmployee,
            new Dictionary<string, object?> { ["noteId"] = noteId, ["text"] = "changed", ["baseVersion"] = 1 },
            s => new NoteEditModel(s), p => p.OnPostAsync());
        var restore = await _h.PostAsync(W.PEmployee,
            new Dictionary<string, object?> { ["noteId"] = noteId, ["version"] = 1, ["baseVersion"] = 1 },
            s => new NoteRestoreModel(s), p => p.OnPostAsync());

        H.StatusOf(edit).Should().BeOneOf(400, 403, 404);
        H.StatusOf(edit).Should().NotBe(200);
        H.StatusOf(restore).Should().BeOneOf(400, 403, 404);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task TheDateCase_EditAndRestore_AnswerTheDateRule()
    {
        var (noteId, _) = await StaleNoteAsync(Staleness.DateLeftTheWindow);

        var edit = await _h.PostAsync(W.PEmployee,
            new Dictionary<string, object?> { ["noteId"] = noteId, ["text"] = "changed", ["baseVersion"] = 1 },
            s => new NoteEditModel(s), p => p.OnPostAsync());
        var restore = await _h.PostAsync(W.PEmployee,
            new Dictionary<string, object?> { ["noteId"] = noteId, ["version"] = 1, ["baseVersion"] = 1 },
            s => new NoteRestoreModel(s), p => p.OnPostAsync());

        H.ShouldBeBadRequest(edit, AnnotationErrorKeys.DateOutOfRange);
        H.ShouldBeBadRequest(restore, AnnotationErrorKeys.DateOutOfRange);
    }

    [Fact]
    public async Task Cell_OffersDelete_ButNotEdit_OnACellThatNoLongerValidates()
    {
        var (noteId, anchor) = await StaleNoteAsync(Staleness.DateLeftTheWindow);

        var result = await _h.GetAsync(W.PEmployee, H.CellQuery(anchor), s => new CellModel(s), p => p.OnGetAsync());

        H.StatusOf(result).Should().Be(200);
        var note = H.JsonOf(result).GetProperty("notes").EnumerateArray().Single(n => n.GetProperty("id").GetInt32() == noteId);
        note.GetProperty("canDelete").GetBoolean().Should().BeTrue();
        note.GetProperty("canEdit").GetBoolean().Should().BeFalse();
        H.JsonOf(result).GetProperty("permissions").GetProperty("canAddNote").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task OnAReadOnlyLevel_DeleteIsStill403()
    {
        // R111 lifts the validator only: a level the resolver marks read-only (here: the Team projection of desk 1
        // seen from desk 2) still refuses the delete, even to the note's author.
        var noteId = await _h.CreateNoteAsync(H.Header(H.OverviewDesk1), "Team-visible", W.POtherDeskDirector);

        H.StatusOf(await DeleteAsync(W.POtherDeskDirector, noteId)).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AForeignStaleNote_IsStill404()
    {
        var (noteId, _) = await StaleNoteAsync(Staleness.DateLeftTheWindow);

        H.StatusOf(await DeleteAsync(W.PP2Manager, noteId)).Should().Be(404);
        H.StatusOf(await DeleteAsync(W.POtherMoleculeAdmin, noteId)).Should().Be(404);
        await _h.ShouldHaveNoSideEffectsAsync();
    }
}
