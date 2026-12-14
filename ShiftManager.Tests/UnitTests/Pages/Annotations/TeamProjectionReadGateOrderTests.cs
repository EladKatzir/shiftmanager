using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// SEC-1: ORDER. A Team viewer's request about a person the Team page does not list must be answered BEFORE anything about
/// that person is read: the annotation service is a STRICT mock here (a call that is not set up fails the test), so a gate
/// that ran after the read would throw. Only the calls the endpoint cannot do without (the note row that names a note's cell)
/// are set up, forwarding to the real service. The response of each is compared with the answer for an unknown id in
/// <see cref="TeamProjectionReadGateTests"/>; this class pins that the read never happened.
/// </summary>
public sealed class TeamProjectionReadGateOrderTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;
    private const int Hidden = W.Ina;

    private H _h = null!;
    private int _hiddenNote;
    private int _listedNote;

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        foreach (var person in new[] { Hidden, W.Alice })
            await _h.SaveFreeTextAsync(H.Person(H.OverviewDesk1, person), "FT-SECRET-" + person, 0, W.PEmployee);
        _hiddenNote = await _h.CreateNoteAsync(H.Person(H.OverviewDesk1, Hidden), "NOTE-SECRET", W.PEmployee);
        _listedNote = await _h.CreateNoteAsync(H.Person(H.OverviewDesk1, W.Alice), "NOTE-LISTED", W.PEmployee);
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static AnnotationEndpointServices With(AnnotationEndpointServices s, ICalendarAnnotationService annotations) =>
        new(s.Feature, s.Resolver, s.Authorizer, s.Validator, annotations, s.Notifications, s.Audit, s.TeamRoster, s.Db,
            s.Localizer, s.Logger);

    /// <summary>A strict annotation service that can load a note's row (forwarding to the real service) and nothing else.</summary>
    private static Mock<ICalendarAnnotationService> OnlyTheNoteRow(AnnotationEndpointServices s)
    {
        var strict = new Mock<ICalendarAnnotationService>(MockBehavior.Strict);
        strict.Setup(a => a.GetNoteFactsAsync(It.IsAny<int>())).Returns<int>(s.Annotations.GetNoteFactsAsync);
        return strict;
    }

    private static string Query(CellAnchor anchor) => H.CellQuery(anchor);

    [Fact]
    public async Task GetCell_OfAHiddenPerson_ReadsNothingAboutThem()
    {
        var strict = new Mock<ICalendarAnnotationService>(MockBehavior.Strict);

        var result = await _h.GetAsync(TeamViewer, Query(H.Person(H.OverviewDesk1, Hidden)),
            s => new CellModel(With(s, strict.Object)), p => p.OnGetAsync());

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetProperty("notes").GetArrayLength().Should().Be(0);
        strict.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetFreeTextHistory_OfAHiddenPerson_ReadsNothingAboutThem()
    {
        var strict = new Mock<ICalendarAnnotationService>(MockBehavior.Strict);

        var result = await _h.GetAsync(TeamViewer, Query(H.Person(H.OverviewDesk1, Hidden)),
            s => new FreeTextHistoryModel(With(s, strict.Object)), p => p.OnGetAsync());

        H.StatusOf(result).Should().Be(200);
        H.JsonOf(result).GetArrayLength().Should().Be(0);
        strict.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetNoteHistory_OfAHiddenPersonsNote_ReadsNoRevision_AndAListedPersonsNoteDoes()
    {
        Mock<ICalendarAnnotationService>? strictForHidden = null;

        var hidden = await _h.GetAsync(TeamViewer, "?noteId=" + _hiddenNote.ToString(CultureInfo.InvariantCulture),
            s => new NoteHistoryModel(With(s, (strictForHidden = OnlyTheNoteRow(s)).Object)), p => p.OnGetAsync());
        H.StatusOf(hidden).Should().Be(404);
        strictForHidden!.Verify(a => a.GetNoteFactsAsync(_hiddenNote), Times.Once);
        strictForHidden.VerifyNoOtherCalls();

        // The control: the same viewer, a listed person's note, DOES reach the revision read (so the strict mock would throw).
        var act = async () => await _h.GetAsync(TeamViewer, "?noteId=" + _listedNote.ToString(CultureInfo.InvariantCulture),
            s => new NoteHistoryModel(With(s, OnlyTheNoteRow(s).Object)), p => p.OnGetAsync());
        await act.Should().ThrowAsync<MockException>("a listed person's note history is read: the gate lets it through");
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    [InlineData("restore")]
    public async Task ANoteWrite_OnAHiddenPersonsNote_WritesAndReadsNothingBeyondTheNoteRow(string write)
    {
        Mock<ICalendarAnnotationService>? strict = null;
        var noteId = _hiddenNote;
        var result = write switch
        {
            "edit" => await _h.PostAsync(TeamViewer, new { noteId, text = "x", baseVersion = 1 },
                s => new NoteEditModel(With(s, (strict = OnlyTheNoteRow(s)).Object)), p => p.OnPostAsync()),
            "delete" => await _h.PostAsync(TeamViewer, new { noteId },
                s => new NoteDeleteModel(With(s, (strict = OnlyTheNoteRow(s)).Object)), p => p.OnPostAsync()),
            _ => await _h.PostAsync(TeamViewer, new { noteId, version = 1, baseVersion = 1 },
                s => new NoteRestoreModel(With(s, (strict = OnlyTheNoteRow(s)).Object)), p => p.OnPostAsync())
        };

        H.StatusOf(result).Should().Be(404);
        strict!.Verify(a => a.GetNoteFactsAsync(noteId), Times.Once);
        strict.VerifyNoOtherCalls();
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task GetRange_OfATeamProjection_DropsTheHiddenPersonsCell_FromWhateverTheServiceReturned()
    {
        // The service is told to return a cell of a hidden person (as the real one does for any stored cell): the endpoint
        // must not pass it on. A listed person's cell and a date header stay.
        var summary = new CellAnnotationSummary("PREVIEW", false, 1, 1, Array.Empty<InheritedLevelSummary>());
        var date = W.D;
        var cells = new Dictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), CellAnnotationSummary>
        {
            [(AnnotationAnchorKind.PersonDay, date, Hidden)] = summary with { FreeTextPreview = "HIDDEN-PREVIEW" },
            [(AnnotationAnchorKind.PersonDay, date, W.Alice)] = summary with { FreeTextPreview = "LISTED-PREVIEW" },
            [(AnnotationAnchorKind.DateHeader, date, 0)] = summary with { FreeTextPreview = "HEADER-PREVIEW" }
        };
        var service = new Mock<ICalendarAnnotationService>(MockBehavior.Strict);
        service.Setup(a => a.GetRangeAsync(It.IsAny<CalendarRef>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new AnnotationRange(cells));

        var result = await _h.GetAsync(TeamViewer, "?scope=overview%3A1&from=2026-12-13&to=2026-12-19",
            s => new RangeModel(With(s, service.Object)), p => p.OnGetAsync());

        H.StatusOf(result).Should().Be(200);
        var body = H.JsonOf(result).GetRawText();
        body.Should().Contain("LISTED-PREVIEW").And.Contain("HEADER-PREVIEW").And.NotContain("HIDDEN-PREVIEW");
    }

    [Fact]
    public async Task GetRange_OfTheDesksOwnOverview_KeepsEveryPersonsCell()
    {
        var summary = new CellAnnotationSummary("PREVIEW", false, 1, 1, Array.Empty<InheritedLevelSummary>());
        var cells = new Dictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), CellAnnotationSummary>
        {
            [(AnnotationAnchorKind.PersonDay, W.D, Hidden)] = summary with { FreeTextPreview = "INACTIVE-PREVIEW" },
            [(AnnotationAnchorKind.PersonDay, W.D, W.Alice)] = summary with { FreeTextPreview = "LISTED-PREVIEW" }
        };
        var service = new Mock<ICalendarAnnotationService>(MockBehavior.Strict);
        service.Setup(a => a.GetRangeAsync(It.IsAny<CalendarRef>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new AnnotationRange(cells));

        var result = await _h.GetAsync(W.PEmployee, "?scope=overview%3A1&from=2026-12-13&to=2026-12-19",
            s => new RangeModel(With(s, service.Object)), p => p.OnGetAsync());

        H.JsonOf(result).GetRawText().Should().Contain("INACTIVE-PREVIEW").And.Contain("LISTED-PREVIEW");
    }

    [Fact]
    public async Task GetLegacyNote_OfAHiddenMember_ReachesNeitherTheGrantsNorTheRemovalRule()
    {
        // The legacy note (type B) of the inactive member Ina, read by the Team-only viewer. After the gate nothing is asked of the
        // grant service (the delete rule) or of the text-entry service beyond loading the row.
        var entry = new ShiftManager.Models.CalendarTextEntry
        {
            UserId = Hidden, Date = W.D, Text = "LEGACY-SECRET", CompanyId = W.Desk1, CreatedByUserId = W.Carol,
            CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc),
            EntryType = ShiftManager.Models.CalendarTextEntryType.QuickEntry
        };
        _h.World.Db.CalendarTextEntries.Add(entry);
        await _h.World.Db.SaveChangesAsync();
        _h.World.Db.ChangeTracker.Clear();
        var grants = new Mock<IGrantService>(MockBehavior.Strict);
        var dayNotes = new Mock<ICalendarDayNoteService>(MockBehavior.Strict);
        var textEntries = new Mock<ICalendarTextEntryService>(MockBehavior.Strict);

        var result = await _h.GetAsync(TeamViewer,
            "?type=B&id=" + entry.Id.ToString(CultureInfo.InvariantCulture) + "&scope=overview%3A1",
            s =>
            {
                textEntries.Setup(t => t.GetByIdAsync(It.IsAny<int>()))
                    .Returns<int>(id => new ShiftManager.Services.CalendarTextEntryService(s.Db).GetByIdAsync(id));
                return new LegacyNoteModel(s, dayNotes.Object, grants.Object, textEntries.Object);
            },
            p => p.OnGetAsync());

        H.StatusOf(result).Should().Be(404);
        grants.VerifyNoOtherCalls();
        dayNotes.VerifyNoOtherCalls();
        textEntries.Verify(t => t.GetByIdAsync(entry.Id), Times.Once);
        textEntries.VerifyNoOtherCalls();
    }
}
