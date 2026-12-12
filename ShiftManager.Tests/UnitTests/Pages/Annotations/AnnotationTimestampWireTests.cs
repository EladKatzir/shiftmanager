using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-04 fix round 1 (U-3): every timestamp the annotation endpoints send carries a zone designator. The columns hold UTC
/// (<c>UtcNow()</c>), but SQLite hands them back as <see cref="DateTimeKind.Unspecified"/>, and System.Text.Json writes
/// such a value WITHOUT a <c>Z</c>; <c>new Date("2026-12-13T12:00:00")</c> in a browser is LOCAL time, so an Israeli user
/// would see a note's time 2-3 hours early. The fix sits at the JSON boundary of this endpoint family (its own
/// <see cref="AnnotationEndpointModel.JsonOptions"/>), so Cell, the note results and both histories are right at once.
/// <para>How the rest of the app renders stored UTC times: they are converted on the SERVER with the viewer's time zone
/// (<c>ILocalizationService.FormatDateTime</c> / <c>DateTimeLocalizer</c> in Services/LocalizationService.cs, which treats
/// Unspecified as UTC), or sent as ISO strings with a <c>Z</c> — the annotation JSON was the exception.</para>
/// </summary>
public sealed class AnnotationTimestampWireTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly CellAnchor Anchor = H.Person(H.ShiftsM1, W.PEmployee);

    private Task<IActionResult> Cell() =>
        _h.GetAsync(W.PEmployee, H.CellQuery(Anchor), s => new CellModel(s), p => p.OnGetAsync());

    private Task<IActionResult> NoteHistory(int noteId) =>
        _h.GetAsync(W.PEmployee, "?noteId=" + noteId, s => new NoteHistoryModel(s), p => p.OnGetAsync());

    private Task<IActionResult> FreeTextHistory() =>
        _h.GetAsync(W.PEmployee, H.CellQuery(Anchor), s => new FreeTextHistoryModel(s), p => p.OnGetAsync());

    /// <summary>The serialized timestamp has a zone: a trailing Z or a +hh:mm / -hh:mm offset.</summary>
    private static void ShouldCarryAZone(string? stamp, string what) =>
        stamp.Should().MatchRegex(@"(Z|[+-]\d{2}:\d{2})$", what + " must say which zone it is in: " + stamp);

    [Fact]
    public async Task ThePremise_ASQLiteReadBackIsKindUnspecified_AndWithoutTheFixItWouldBeSentWithoutAZone()
    {
        var note = await _h.CreateNoteAsync(Anchor, "a note", W.PEmployee);

        using var caller = _h.World.As(W.PEmployee);
        var stored = caller.Db.CalendarCellNotes.Where(n => n.Id == note).Select(n => n.CreatedAt).Single();

        stored.Kind.Should().Be(DateTimeKind.Unspecified, "EF Core + SQLite materialises a DateTime column without a kind");
        JsonSerializer.Serialize(stored).Should().NotEndWith("Z\"", "System.Text.Json's default writes a zone-less value as local-looking text");
    }

    [Fact]
    public async Task TheCellRead_SendsEveryTimestampWithAZone_AndTheSameInstantThatWasStored()
    {
        await _h.SaveFreeTextAsync(Anchor, "free text", 0, W.PEmployee);
        var note = await _h.CreateNoteAsync(Anchor, "a note", W.PEmployee);
        await _h.EditNoteAsync(note, "an edited note", 1, W.PEmployee);

        var json = H.JsonOf(await Cell());

        var n = json.GetProperty("notes").EnumerateArray().Single();
        ShouldCarryAZone(n.GetProperty("createdAt").GetString(), "createdAt");
        ShouldCarryAZone(n.GetProperty("updatedAt").GetString(), "updatedAt");
        ShouldCarryAZone(json.GetProperty("freeText").GetProperty("updatedAt").GetString(), "freeText.updatedAt");

        // the instant is the stored UTC instant, not shifted
        var noon = new DateTimeOffset(W.D.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        DateTimeOffset.Parse(n.GetProperty("createdAt").GetString()!, CultureInfo.InvariantCulture).Should().Be(noon);
    }

    [Fact]
    public async Task TheNoteHistory_AndTheFreeTextHistory_SendEditedAtWithAZone()
    {
        await _h.SaveFreeTextAsync(Anchor, "free text", 0, W.PEmployee);
        var note = await _h.CreateNoteAsync(Anchor, "a note", W.PEmployee);
        await _h.EditNoteAsync(note, "an edited note", 1, W.PEmployee);

        var noteRows = H.JsonOf(await NoteHistory(note)).EnumerateArray().ToList();
        noteRows.Should().NotBeEmpty();
        foreach (var row in noteRows)
            ShouldCarryAZone(row.GetProperty("editedAt").GetString(), "note history editedAt");

        var freeTextRows = H.JsonOf(await FreeTextHistory()).EnumerateArray().ToList();
        freeTextRows.Should().NotBeEmpty();
        foreach (var row in freeTextRows)
            ShouldCarryAZone(row.GetProperty("editedAt").GetString(), "free text history editedAt");
    }

    [Fact]
    public async Task AWriteResult_SendsTheNoteWithAZoneToo()
    {
        var note = await _h.CreateNoteAsync(Anchor, "a note", W.PEmployee);
        var result = await _h.PostAsync(W.PEmployee, new { noteId = note, text = "an edited note", baseVersion = 1 },
            s => new NoteEditModel(s), p => p.OnPostAsync());

        H.StatusOf(result).Should().Be(200);
        var saved = H.JsonOf(result).GetProperty("note");
        ShouldCarryAZone(saved.GetProperty("createdAt").GetString(), "createdAt");
        ShouldCarryAZone(saved.GetProperty("updatedAt").GetString(), "updatedAt");
    }

    [Fact]
    public void TheConverter_TreatsUnspecifiedAsUtc_AndConvertsLocalToUtc_AndNeverChangesAnInstant()
    {
        var options = AnnotationEndpointModel.JsonOptions;

        JsonSerializer.Serialize(new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Unspecified), options).Should().Be("\"2026-12-13T12:00:00Z\"");
        JsonSerializer.Serialize(new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc), options).Should().Be("\"2026-12-13T12:00:00Z\"");
        var local = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Local);
        JsonSerializer.Serialize(local, options).Should().Be("\"" + local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + "\"");
        JsonSerializer.Serialize(new DateTime(2026, 12, 13, 12, 0, 0, 123, DateTimeKind.Unspecified).AddTicks(4567), options).Should().Be("\"2026-12-13T12:00:00.1234567Z\"");
        JsonSerializer.Serialize((DateTime?)null, options).Should().Be("null");
        JsonSerializer.Serialize((DateTime?)new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Unspecified), options).Should().Be("\"2026-12-13T12:00:00Z\"");
    }

    [Fact]
    public void TheConverter_ReadsATimestampAsItAlwaysDid()
    {
        var options = AnnotationEndpointModel.JsonOptions;

        JsonSerializer.Deserialize<DateTime>("\"2026-12-13T12:00:00Z\"", options).Should().Be(new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc));
    }
}
