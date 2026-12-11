using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>POST /Api/Calendar/Annotations/Note</c> with <c>{ scope, kind, date, target, text }</c> (05 §6): V ∧ N on a
/// writable level → 201 <c>{ note }</c>, one audit row with the note id, one content-free event.
/// </summary>
public sealed class NoteEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> PostAsync(int userId, CellAnchor a, string? text, int? switchedDesk = null)
    {
        var body = H.AnchorBody(a);
        body["text"] = text;
        return _h.PostAsync(userId, body, s => new NoteModel(s), p => p.OnPostAsync(), switchedDesk);
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404_AndNothingIsWritten()
    {
        _h.SwitchOn = false;

        H.StatusOf(await PostAsync(W.PEmployee, H.Header(H.ShiftsM1), "x")).Should().Be(404);
        (await _h.NoteCountAsync()).Should().Be(0);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_SkipsAntiforgery_CapsTheBody_AndHasNoGet()
    {
        typeof(NoteModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(NoteModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
        typeof(NoteModel).GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
        using var caller = _h.World.As(W.PEmployee);
        new NoteModel(_h.ServicesFor(caller)).OnGet().Should().BeOfType<NotFoundResult>();
    }

    [Fact]
    public async Task AnEmployeeAddsANoteToASlot_201_WithTheNote_OneEvent_OneAuditRowWithTheNoteId()
    {
        const string text = "Bring the radio";
        var slot = H.Slot(H.ShiftsM1, W.AlhutMorning);

        var result = await PostAsync(W.PEmployee, slot, text);

        H.StatusOf(result).Should().Be(201);
        var note = H.JsonOf(result).GetProperty("note");
        var id = note.GetProperty("id").GetInt32();
        id.Should().BeGreaterThan(0);
        note.GetProperty("text").GetString().Should().Be(text);
        note.GetProperty("version").GetInt32().Should().Be(1);
        note.GetProperty("mine").GetBoolean().Should().BeTrue();
        note.GetProperty("deleted").GetBoolean().Should().BeFalse();

        var evt = _h.SingleEvent(H.ShiftsM1, text, "radio");
        evt.Kind.Should().Be("note");
        evt.ChangeType.Should().Be("created");
        evt.AnchorKind.Should().Be("slot");
        evt.TargetId.Should().Be(W.AlhutMorning);
        evt.Version.Should().Be(1);
        await _h.SingleAuditAsync("CalendarCellNoteCreated", "CalendarCellNote", id, text, "radio");
    }

    [Fact]
    public async Task AnEmptyOrOversizedNote_Is400()
    {
        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, H.Header(H.ShiftsM1), "   "), AnnotationErrorKeys.Empty);
        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, H.Header(H.ShiftsM1), new string('n', 2001)), AnnotationErrorKeys.TooLong);
        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, H.Header(H.ShiftsM1), null), "INVALID_REQUEST");
        (await _h.NoteCountAsync()).Should().Be(0);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task WithoutTheNotePermission_Is403()
    {
        _h.World.RevokeAll(W.PEmployee, "WriteOverviewNotes");

        H.StatusOf(await PostAsync(W.PEmployee, H.Header(H.ShiftsM1), "x")).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task ATeamVisibleDesk_Is403()
    {
        H.StatusOf(await PostAsync(W.POtherDeskDirector, H.Header(H.OverviewDesk1), "x")).Should().Be(403);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task CrossMolecule_CrossDesk_AndCrossProject_Are404_EvenForAnOwner()
    {
        H.StatusOf(await PostAsync(W.POtherMoleculeAdmin, H.Header(H.ShiftsM1), "x")).Should().Be(404);
        H.StatusOf(await PostAsync(W.POtherMoleculeAdmin, H.Header(H.OverviewDesk1), "x")).Should().Be(404);
        H.StatusOf(await PostAsync(W.PP2Manager, H.Header(H.ShiftsM1), "x")).Should().Be(404);
        H.StatusOf(await PostAsync(W.Owner, H.Header(CalendarRef.Overview(W.Desk4)), "x")).Should().Be(404);
        H.StatusOf(await PostAsync(W.Owner, H.Header(H.ShiftsM1), "x", switchedDesk: W.Desk4)).Should().Be(404);
        (await _h.NoteCountAsync()).Should().Be(0);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task APersonDayOffTheRoster_Is400()
    {
        // Pat is a Project-2 user: never on Molecule 1's roster — the validator refuses the anchor
        H.ShouldBeBadRequest(await PostAsync(W.PEmployee, H.Person(H.ShiftsM1, W.Pat), "x"), AnnotationErrorKeys.InvalidAnchor);
    }
}
