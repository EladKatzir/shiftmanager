using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>POST /Api/Calendar/Annotations/NoteDelete</c> with <c>{ noteId }</c> (05 §6): the author deletes as author,
/// a moderator as moderator (<c>deletedAs</c>); everyone else 403; a note the caller cannot see 404 (row-id invariant).
/// </summary>
public sealed class NoteDeleteEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> PostAsync(int userId, object body, int? switchedDesk = null) =>
        _h.PostAsync(userId, body, s => new NoteDeleteModel(s), p => p.OnPostAsync(), switchedDesk);

    private Task<IActionResult> DeleteAsync(int userId, int noteId, int? switchedDesk = null) =>
        PostAsync(userId, new { noteId }, switchedDesk);

    private async Task<(DateTime? DeletedAt, NoteDeletionKind? Kind)> StateOfAsync(int noteId)
    {
        _h.World.Db.ChangeTracker.Clear();
        var row = await _h.World.Db.CalendarCellNotes.AsNoTracking().SingleAsync(n => n.Id == noteId);
        return (row.DeletedAt, row.DeletionKind);
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "x", W.PEmployee);
        _h.SwitchOn = false;

        H.StatusOf(await DeleteAsync(W.PEmployee, note)).Should().Be(404);
        (await StateOfAsync(note)).DeletedAt.Should().BeNull();
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_SkipsAntiforgery_AndCapsTheBody()
    {
        typeof(NoteDeleteModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(NoteDeleteModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
        typeof(NoteDeleteModel).GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task TheAuthorDeletes_AsAuthor_OneEvent_OneAuditRowWithTheNoteId()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "Private remark", W.PEmployee);

        var result = await DeleteAsync(W.PEmployee, note);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("deletedAs").GetString().Should().Be("author");
        (await StateOfAsync(note)).Kind.Should().Be(NoteDeletionKind.Author);
        var evt = _h.SingleEvent(H.ShiftsM1, "Private remark");
        evt.Kind.Should().Be("note");
        evt.ChangeType.Should().Be("deleted");
        evt.Version.Should().Be(2);
        var audit = await _h.SingleAuditAsync("CalendarCellNoteDeleted", "CalendarCellNote", note, "Private remark");
        audit.Description.Should().Contain("as=author");
    }

    [Fact]
    public async Task AModeratorDeletesSomeoneElsesNote_AsModerator()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "x", W.PEmployee);

        var result = await DeleteAsync(W.PMoleculeAdmin, note);

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("deletedAs").GetString().Should().Be("moderator");
        (await StateOfAsync(note)).Kind.Should().Be(NoteDeletionKind.Moderator);
        (await _h.AuditRowsAsync()).Single().Description.Should().Contain("as=moderator");
    }

    [Fact]
    public async Task AnEmployeeDeletingSomeoneElsesNote_Is403()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "x", W.PLead);

        H.StatusOf(await DeleteAsync(W.PEmployee, note)).Should().Be(403);
        (await StateOfAsync(note)).DeletedAt.Should().BeNull();
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task AForeignNoteId_Is404_Not403_AndAnUnknownIdToo()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "x", W.PEmployee);

        H.StatusOf(await DeleteAsync(W.POtherMoleculeAdmin, note)).Should().Be(404);
        H.StatusOf(await DeleteAsync(W.PP2Manager, note)).Should().Be(404);
        H.StatusOf(await DeleteAsync(W.Owner, note, switchedDesk: W.Desk4)).Should().Be(404);
        H.StatusOf(await DeleteAsync(W.PEmployee, 424242)).Should().Be(404);
        (await StateOfAsync(note)).DeletedAt.Should().BeNull();
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task OnATeamVisibleDesk_Is403()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.OverviewDesk1), "x", W.POtherDeskDirector);

        H.StatusOf(await DeleteAsync(W.POtherDeskDirector, note)).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Theory]
    [InlineData("{}", 400)]
    [InlineData("{\"noteId\":\"5\"}", 400)]
    [InlineData("{\"noteId\":0}", 404)]
    [InlineData("{\"noteId\":-3}", 404)]
    public async Task AMissingOrMalformedNoteId_Is400_ANonPositiveOne_Is404_NeverAWrite(string body, int status)
    {
        var result = await _h.PostRawAsync(W.PEmployee, body, s => new NoteDeleteModel(s), p => p.OnPostAsync());

        H.StatusOf(result).Should().Be(status);
        await _h.ShouldHaveNoSideEffectsAsync();
    }
}
