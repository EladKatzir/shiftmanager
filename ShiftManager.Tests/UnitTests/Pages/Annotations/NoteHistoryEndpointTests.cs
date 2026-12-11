using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-05: <c>GET /Api/Calendar/Annotations/NoteHistory?noteId</c> (05 §6, PDR-15): every reader of the note's cell sees
/// its revisions; the text of a DELETED note — in every revision — only the author and moderators. Row-id invariant: a
/// note the caller cannot see is 404.
/// </summary>
public sealed class NoteHistoryEndpointTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> GetAsync(int userId, string query, int? switchedDesk = null) =>
        _h.GetAsync(userId, query, s => new NoteHistoryModel(s), p => p.OnGetAsync(), switchedDesk);

    private Task<IActionResult> GetAsync(int userId, int noteId, int? switchedDesk = null) =>
        GetAsync(userId, "?noteId=" + noteId, switchedDesk);

    private static List<JsonElement> Revisions(IActionResult result) => H.JsonOf(result).EnumerateArray().ToList();

    [Fact]
    public async Task WhileTheSwitchIsOff_Is404()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a", W.PEmployee);
        _h.SwitchOn = false;

        H.StatusOf(await GetAsync(W.PEmployee, note)).Should().Be(404);
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_AndSkipsAntiforgery()
    {
        typeof(NoteHistoryModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(NoteHistoryModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task AReaderSeesTheRevisionsOfALiveNote_NewestFirst()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a", W.PLead);
        await _h.EditNoteAsync(note, "b", 1, W.PLead);

        var result = await GetAsync(W.PEmployee, note);

        H.StatusOf(result).Should().Be(200);
        var revisions = Revisions(result);
        revisions.Select(r => r.GetProperty("version").GetInt32()).Should().Equal(2, 1);
        revisions.Select(r => r.GetProperty("text").GetString()).Should().Equal("b", "a");
        revisions.Select(r => r.GetProperty("changeKind").GetString()).Should().Equal("edited", "created");
        revisions[0].TryGetProperty("editorName", out _).Should().BeTrue();
        revisions[0].TryGetProperty("editedAt", out _).Should().BeTrue();
    }

    [Fact]
    public async Task ADeletedNotesText_IsWithheldFromOtherReaders_ButShownToTheAuthorAndModerators()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "regret", W.PEmployee);
        await _h.DeleteNoteAsync(note, W.PEmployee, asModerator: false);

        var other = Revisions(await GetAsync(W.PTemplateless, note));
        other.Should().HaveCount(2);
        other.Should().OnlyContain(r => r.GetProperty("text").ValueKind == JsonValueKind.Null);
        other[0].GetProperty("changeKind").GetString().Should().Be("deleted");

        Revisions(await GetAsync(W.PEmployee, note)).Should().OnlyContain(r => r.GetProperty("text").GetString() == "regret");
        Revisions(await GetAsync(W.PMoleculeAdmin, note)).Should().OnlyContain(r => r.GetProperty("text").GetString() == "regret");
    }

    [Fact]
    public async Task ATeamVisibleDesk_Reads200()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.OverviewDesk1), "desk note", W.PEmployee);

        var result = await GetAsync(W.POtherDeskDirector, note);

        H.StatusOf(result).Should().Be(200);
        Revisions(result).Single().GetProperty("text").GetString().Should().Be("desk note");
    }

    [Fact]
    public async Task AForeignNoteId_Is404_AndAnUnknownIdToo()
    {
        var note = await _h.CreateNoteAsync(H.Header(H.ShiftsM1), "a", W.PEmployee);

        H.StatusOf(await GetAsync(W.POtherMoleculeAdmin, note)).Should().Be(404);
        H.StatusOf(await GetAsync(W.PP2Manager, note)).Should().Be(404);
        H.StatusOf(await GetAsync(W.Owner, note, switchedDesk: W.Desk4)).Should().Be(404);
        H.StatusOf(await GetAsync(W.PEmployee, 55555)).Should().Be(404);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?noteId=abc")]
    [InlineData("?noteId=-1")]
    [InlineData("?noteId=1&noteId=2")]
    public async Task AMissingOrMalformedNoteId_Is400(string query)
    {
        H.ShouldBeBadRequest(await GetAsync(W.PEmployee, query), "INVALID_REQUEST");
    }
}
