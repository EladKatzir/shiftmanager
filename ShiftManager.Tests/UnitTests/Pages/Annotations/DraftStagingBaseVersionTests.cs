using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Api.Calendar.Annotations.Draft;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using K = ShiftManager.Tests.Helpers.DraftAnnotationTestKit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-06 fix round 1 (R139): staging checks the version the drafter's editor was opened on. A drafter whose editor shows
/// an older version than the live one is answered as the live write answers a stale save — 409 <c>{ server }</c> — and
/// nothing is staged; otherwise the recorded base is the live version read by that same check, so a later live write
/// still clashes at commit. Real SQLite, two users, through the endpoints.
/// </summary>
public sealed class DraftStagingBaseVersionTests : IAsyncLifetime
{
    private const int A = W.PMoleculeAdmin;   // the drafter
    private const int B = W.PEmployee;        // the live writer (seeded through the real service)
    private const int TeamViewer = W.POtherDeskDirector;

    private K _k = null!;

    public async Task InitializeAsync() => _k = await K.CreateAsync();

    public Task DisposeAsync()
    {
        _k.Dispose();
        return Task.CompletedTask;
    }

    private H Harness => _k.H;

    private static CellAnchor Header(DateOnly? date = null) => H.Header(K.ShiftsM1, date);

    private Task<IActionResult> StageFreeTextAsync(int session, CellAnchor a, string text, object? baseVersion,
        bool withBase = true)
    {
        var body = H.AnchorBody(a);
        body["draftSessionId"] = session;
        body["text"] = text;
        if (withBase)
            body["baseVersion"] = baseVersion;
        return Harness.PostAsync(A, body, s => new DraftFreeTextModel(s, K.Staging(s)), p => p.OnPostAsync());
    }

    private Task<IActionResult> StageNoteEditAsync(int userId, int session, int noteId, string text, object? baseVersion,
        bool withBase = true)
    {
        var body = new Dictionary<string, object?> { ["draftSessionId"] = session, ["noteId"] = noteId, ["text"] = text };
        if (withBase)
            body["baseVersion"] = baseVersion;
        return Harness.PostAsync(userId, body, s => new DraftNoteEditModel(s, K.Staging(s)), p => p.OnPostAsync());
    }

    private static JsonElement ServerOf(IActionResult result)
    {
        H.StatusOf(result).Should().Be(409);
        var json = H.JsonOf(result);
        json.TryGetProperty("error", out _).Should().BeFalse("a version conflict is not DRAFT_INACTIVE");
        return json.GetProperty("server");
    }

    // =================================================================================================================
    // Free Text
    // =================================================================================================================

    [Fact]
    public async Task FreeText_OpenedOnAnOlderVersion_Is409_WithTheLiveText_AndNothingIsStaged()
    {
        var session = await _k.AddSessionAsync(A);
        var opened = await Harness.SaveFreeTextAsync(Header(), "first", 0, B);
        var live = await Harness.SaveFreeTextAsync(Header(), "B wrote this meanwhile", opened, B);

        var server = ServerOf(await StageFreeTextAsync(session, Header(), "A's draft text", opened));

        server.GetProperty("text").GetString().Should().Be("B wrote this meanwhile");
        server.GetProperty("version").GetInt32().Should().Be(live);
        server.TryGetProperty("updatedAt", out _).Should().BeTrue("the live conflict shape");
        (await _k.ChangesAsync(session)).Should().BeEmpty();
        (await _k.LiveFreeTextAsync(Header()))!.Text.Should().Be("B wrote this meanwhile");
    }

    [Fact]
    public async Task FreeText_OpenedOnTheLiveVersion_IsStaged_AndALaterLiveWriteStillClashes()
    {
        var session = await _k.AddSessionAsync(A);
        var live = await Harness.SaveFreeTextAsync(Header(), "first", 0, B);

        var result = await StageFreeTextAsync(session, Header(), "A's draft text", live);

        H.StatusOf(result).Should().Be(200);
        (await _k.ChangesAsync(session)).Single().BaseVersion.Should().Be(live);

        await Harness.SaveFreeTextAsync(Header(), "B, after the staging", live, B);
        (await _k.AsAsync(A, s => s.PreviewClashesAsync(session))).Should().ContainSingle();
    }

    [Fact]
    public async Task FreeText_OnAnEmptyCell_WithBaseZero_IsStaged_ButNotOnceSomebodyWroteThere()
    {
        var session = await _k.AddSessionAsync(A);
        var other = Header(K.WeekStart.AddDays(1));

        H.StatusOf(await StageFreeTextAsync(session, Header(), "on an empty cell", 0)).Should().Be(200);

        await Harness.SaveFreeTextAsync(other, "B was first", 0, B);
        ServerOf(await StageFreeTextAsync(session, other, "A thought it was empty", 0))
            .GetProperty("text").GetString().Should().Be("B was first");
        (await _k.ChangesAsync(session)).Should().ContainSingle();
    }

    [Fact]
    public async Task FreeText_OverACellClearedMeanwhile_Is409_WithTheEmptyLiveText_ThenStagesOnTheClearedVersion()
    {
        var session = await _k.AddSessionAsync(A);
        var opened = await Harness.SaveFreeTextAsync(Header(), "soon cleared", 0, B);
        var cleared = await Harness.SaveFreeTextAsync(Header(), "", opened, B);

        var server = ServerOf(await StageFreeTextAsync(session, Header(), "A's draft text", opened));
        server.GetProperty("text").GetString().Should().Be("");
        server.GetProperty("version").GetInt32().Should().Be(cleared);
        (await _k.ChangesAsync(session)).Should().BeEmpty();

        H.StatusOf(await StageFreeTextAsync(session, Header(), "A's draft text", cleared)).Should().Be(200);
        (await _k.ChangesAsync(session)).Single().BaseVersion.Should().Be(cleared);
    }

    [Fact]
    public async Task FreeText_StagedAgain_KeepsTheRecordedBase_ButABaseOlderThanTheRecordedOneIs409()
    {
        var session = await _k.AddSessionAsync(A);
        var v1 = await Harness.SaveFreeTextAsync(Header(), "one", 0, B);
        var v2 = await Harness.SaveFreeTextAsync(Header(), "two", v1, B);
        H.StatusOf(await StageFreeTextAsync(session, Header(), "staged on two", v2)).Should().Be(200);
        var v3 = await Harness.SaveFreeTextAsync(Header(), "three", v2, B);

        // The same editor saves again: its base is the recorded one; the clash with v3 is the commit's to report.
        H.StatusOf(await StageFreeTextAsync(session, Header(), "staged again", v2)).Should().Be(200);
        var change = (await _k.ChangesAsync(session)).Single();
        change.BaseVersion.Should().Be(v2);
        change.Text.Should().Be("staged again");

        // An editor opened before the recorded base (another tab, never refreshed) must not replace the staged text.
        var server = ServerOf(await StageFreeTextAsync(session, Header(), "from a stale tab", v1));
        server.GetProperty("version").GetInt32().Should().Be(v3);
        server.GetProperty("text").GetString().Should().Be("three");
        (await _k.ChangesAsync(session)).Single().Text.Should().Be("staged again");
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(-1, true)]
    [InlineData("5", true)]
    [InlineData(1.5, true)]
    public async Task FreeText_WithoutAUsableBaseVersion_Is400_AsTheLiveSave(object? baseVersion, bool withBase)
    {
        var session = await _k.AddSessionAsync(A);

        var result = await StageFreeTextAsync(session, Header(), "x", baseVersion, withBase);

        H.StatusOf(result).Should().Be(400);
        (await _k.ChangesAsync(session)).Should().BeEmpty();
    }

    // =================================================================================================================
    // Note edit
    // =================================================================================================================

    [Fact]
    public async Task NoteEdit_OpenedOnAnOlderVersion_Is409_WithTheLiveNote_AndNothingIsStaged()
    {
        var session = await _k.AddSessionAsync(B);
        var note = await Harness.CreateNoteAsync(Header(), "first", B);
        await Harness.EditNoteAsync(note, "edited live in another tab", 1, B);

        var server = ServerOf(await StageNoteEditAsync(B, session, note, "the draft edit", 1));

        server.GetProperty("id").GetInt32().Should().Be(note);
        server.GetProperty("text").GetString().Should().Be("edited live in another tab");
        server.GetProperty("version").GetInt32().Should().Be(2);
        server.GetProperty("mine").GetBoolean().Should().BeTrue();
        (await _k.ChangesAsync(session)).Should().BeEmpty();
    }

    [Fact]
    public async Task NoteEdit_OpenedOnTheLiveVersion_IsStaged_AndALaterLiveEditStillClashes()
    {
        var session = await _k.AddSessionAsync(B);
        var note = await Harness.CreateNoteAsync(Header(), "first", B);

        H.StatusOf(await StageNoteEditAsync(B, session, note, "the draft edit", 1)).Should().Be(200);
        (await _k.ChangesAsync(session)).Single().BaseVersion.Should().Be(1);

        await Harness.EditNoteAsync(note, "edited live afterwards", 1, B);
        (await _k.AsAsync(B, s => s.PreviewClashesAsync(session))).Should().ContainSingle();
    }

    [Fact]
    public async Task NoteEdit_StagedAgain_KeepsTheRecordedBase_ButABaseOlderThanTheRecordedOneIs409()
    {
        var session = await _k.AddSessionAsync(B);
        var note = await Harness.CreateNoteAsync(Header(), "one", B);
        await Harness.EditNoteAsync(note, "two", 1, B);
        H.StatusOf(await StageNoteEditAsync(B, session, note, "staged on two", 2)).Should().Be(200);
        await Harness.EditNoteAsync(note, "three", 2, B);

        H.StatusOf(await StageNoteEditAsync(B, session, note, "staged again", 2)).Should().Be(200);
        (await _k.ChangesAsync(session)).Single().BaseVersion.Should().Be(2);

        var server = ServerOf(await StageNoteEditAsync(B, session, note, "from a stale tab", 1));
        server.GetProperty("text").GetString().Should().Be("three");
        (await _k.ChangesAsync(session)).Single().Text.Should().Be("staged again");
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(-1, true)]
    [InlineData("1", true)]
    public async Task NoteEdit_WithoutAUsableBaseVersion_Is400_AsTheLiveEdit(object? baseVersion, bool withBase)
    {
        var session = await _k.AddSessionAsync(B);
        var note = await Harness.CreateNoteAsync(Header(), "first", B);

        var result = await StageNoteEditAsync(B, session, note, "x", baseVersion, withBase);

        H.StatusOf(result).Should().Be(400);
        (await _k.ChangesAsync(session)).Should().BeEmpty();
    }

    // =================================================================================================================
    // No new oracle: the version answer comes after every gate
    // =================================================================================================================

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Bob)]
    public async Task NoteEdit_OfAHiddenPersonsNote_WithAStaleBase_IsStillTheUnknownId404_Never409(int hidden)
    {
        var session = await _k.AddSessionAsync(TeamViewer);
        var note = await Harness.CreateNoteAsync(H.Person(H.OverviewDesk1, hidden), "NOTE-SECRET", B);
        await Harness.EditNoteAsync(note, "NOTE-SECRET-2", 1, B);

        var unknown = await StageNoteEditAsync(TeamViewer, session, 987654, "x", 1);
        var stale = await StageNoteEditAsync(TeamViewer, session, note, "x", 1);
        var current = await StageNoteEditAsync(TeamViewer, session, note, "x", 2);

        H.StatusOf(unknown).Should().Be(404, "the premise");
        H.StatusOf(stale).Should().Be(404);
        H.StatusOf(current).Should().Be(404);
        (await _k.ChangesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task NoteEdit_OfAListedPersonsNote_OrSomebodyElsesNote_WithAStaleBase_Is403_Never409()
    {
        var teamSession = await _k.AddSessionAsync(TeamViewer);
        var listed = await Harness.CreateNoteAsync(H.Person(H.OverviewDesk1, W.Alice), "listed", B);
        await Harness.EditNoteAsync(listed, "listed 2", 1, B);
        var adminSession = await _k.AddSessionAsync(A);
        var notMine = await Harness.CreateNoteAsync(Header(), "B's note", B);
        await Harness.EditNoteAsync(notMine, "B's note 2", 1, B);

        H.StatusOf(await StageNoteEditAsync(TeamViewer, teamSession, listed, "x", 1)).Should().Be(403);
        H.StatusOf(await StageNoteEditAsync(A, adminSession, notMine, "x", 1)).Should().Be(403);
        (await _k.ChangesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task FreeText_WithoutTheWriteRight_WithAStaleBase_Is403_Never409()
    {
        var session = await _k.AddSessionAsync(B);
        var v1 = await Harness.SaveFreeTextAsync(Header(), "one", 0, A);
        await Harness.SaveFreeTextAsync(Header(), "two", v1, A);

        var body = H.AnchorBody(Header());
        body["draftSessionId"] = session;
        body["text"] = "x";
        body["baseVersion"] = v1;
        var result = await Harness.PostAsync(B, body, s => new DraftFreeTextModel(s, K.Staging(s)), p => p.OnPostAsync());

        H.StatusOf(result).Should().Be(403);
        (await _k.ChangesAsync(session)).Should().BeEmpty();
    }
}
