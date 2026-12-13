using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Api.Calendar.Annotations;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// LEG-02: <c>GET /Api/Calendar/Annotations/LegacyNote?type=C&amp;id=&amp;scope=</c> — the details of ONE legacy overview
/// note (a <c>CalendarTextEntry</c> of the OverviewNote kind, the text of an Overview cell, the 📋 chip / badge of the
/// other calendars) and what the caller may do with it. The shared steps (switch, caller, request shape) are LEG-01's
/// (<see cref="LegacyNoteEndpointTests"/>); this file covers what C adds.
///
/// <para>The read rule (D13, D17, D40; AC 20; RD-06): the note's SUBJECT desk — the desk the note is stamped with — is the
/// caller's ACTIVE desk (the Overview) or a desk the caller can open on Team (a read-only projection), the subject is a
/// person that desk's Overview (and, on a Team projection, the Team page) lists, and the calendar the click came from shows
/// that person's day. One 404 for "no such note", "not a note of this kind", "another desk the caller cannot open", "another
/// Project", "a person of the roster that Team does not list" and "a calendar that does not show them" (the row-id
/// invariant: load the row, derive its desk from the ROW, resolver before anything else).</para>
///
/// <para>What the details say (DEF-COVR): the text, the person, "last updated" and the note's CREATOR — labelled as the
/// creator, never as the writer of the text, because any holder of the note right may overwrite a colleague's note and the
/// row keeps its first creator. Nobody records who last edited it, so the response says so; it carries no
/// <c>authorName</c> and no <c>authorDeleted</c> (the person-note vocabulary of "written by").</para>
/// </summary>
public sealed class LegacyNoteTypeCEndpointTests : IAsyncLifetime
{
    private AnnotationEndpointHarness _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await AnnotationEndpointHarness.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly DateOnly D = W.D;
    private static readonly DateTime Created = new(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Updated = new(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc);

    // ---- seeding ---------------------------------------------------------------------------------------------------------

    /// <summary>One overview note stamped with <paramref name="desk"/> (default: the subject's home desk).</summary>
    private int Note(int subject, int author = W.Carol, DateOnly? date = null, string text = "Gate code 1234", int? desk = null,
        DateTime? updated = null, CalendarTextEntryType type = CalendarTextEntryType.OverviewNote)
    {
        var entry = new CalendarTextEntry
        {
            UserId = subject, Date = date ?? D, Text = text, CompanyId = desk ?? W.HomeDeskOf(subject), CreatedByUserId = author,
            CreatedAt = Created, UpdatedAt = updated, EntryType = type
        };
        World.Db.CalendarTextEntries.Add(entry);
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        return entry.Id;
    }

    private void Duty(int userId, DateOnly? date = null)
    {
        World.Db.OnDuties.Add(new OnDuty { UserId = userId, Date = date ?? D, Type = OnDutyType.Hakam, CreatedBy = W.Owner });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    private int CountEntries() => World.Db.CalendarTextEntries.IgnoreQueryFilters().Count();

    // ---- requests --------------------------------------------------------------------------------------------------------

    private Task<IActionResult> GetCAsync(int actor, int id, string scope, int? switchedDesk = null, string extra = "") =>
        _h.GetAsync(actor, "?type=C&id=" + id.ToString(CultureInfo.InvariantCulture) + "&scope=" + Uri.EscapeDataString(scope) + extra,
            LegacyNoteTypeBEndpointTests.Make, m => m.OnGetAsync(), switchedDesk);

    private static int StatusOf(IActionResult r) => AnnotationEndpointHarness.StatusOf(r);

    private static JsonElement BodyOf(IActionResult r) => AnnotationEndpointHarness.JsonOf(r);

    private static bool Flag(JsonElement body, string action) => body.GetProperty("actions").GetProperty(action).GetBoolean();

    // ---- 200: the details --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANote_OnTheActiveDesksOverview_Is200_WithTheTextTheSubjectAndTheLastUpdateButNoWriterClaim()
    {
        var id = Note(W.Alice, author: W.Bob, text: "Gate <b>code</b> 1234", updated: Updated);

        var result = await GetCAsync(W.PEmployee, id, "overview:1");

        StatusOf(result).Should().Be(200);
        var body = BodyOf(result);
        body.GetProperty("type").GetString().Should().Be("C");
        body.GetProperty("id").GetInt32().Should().Be(id);
        body.GetProperty("scope").GetString().Should().Be("overview:1");
        body.GetProperty("date").GetString().Should().Be("2026-12-13");
        body.GetProperty("text").GetString().Should().Be("Gate <b>code</b> 1234", "the stored text, JSON-encoded and nothing more");
        body.GetProperty("subject").GetProperty("id").GetInt32().Should().Be(W.Alice);
        body.GetProperty("subject").GetProperty("name").GetString().Should().Be("User 20");
        body.GetProperty("lastUpdatedAt").GetDateTime().Should().Be(new DateTime(2026, 12, 12, 9, 30, 0),
            "the stored UpdatedAt, UTC, serialized without an offset like every legacy note");
        body.GetProperty("edited").GetBoolean().Should().BeTrue();
        body.GetProperty("editorRecorded").GetBoolean().Should().BeFalse("nobody records who last edited a legacy overview note");
    }

    [Fact]
    public async Task TheResponse_NeverClaimsAWriter_OnlyTheCreator_LabelledAsSuch()
    {
        var id = Note(W.Alice, author: W.Bob, updated: Updated);

        var body = BodyOf(await GetCAsync(W.PEmployee, id, "overview:1"));

        body.TryGetProperty("authorName", out _).Should().BeFalse("DEF-COVR: the person-note vocabulary of 'written by' is not used");
        body.TryGetProperty("authorDeleted", out _).Should().BeFalse();
        body.TryGetProperty("author", out _).Should().BeFalse();
        body.GetProperty("creator").GetProperty("name").GetString().Should().Be("User 21");
        body.GetProperty("creator").GetProperty("deleted").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task ANeverEditedNote_IsLastUpdatedWhenItWasCreated()
    {
        var id = Note(W.Alice, author: W.Carol, updated: null);

        var body = BodyOf(await GetCAsync(W.PEmployee, id, "overview:1"));

        body.GetProperty("lastUpdatedAt").GetDateTime().Should().Be(new DateTime(2026, 12, 10, 8, 0, 0));
        body.GetProperty("edited").GetBoolean().Should().BeFalse();
        body.GetProperty("editorRecorded").GetBoolean().Should().BeTrue("an unedited note has exactly one writer: its creator");
    }

    [Fact]
    public async Task ADeletedCreator_IsNamedByThePlaceholder_NotGuessed()
    {
        var id = Note(W.Alice, author: 9999);

        var body = BodyOf(await GetCAsync(W.PEmployee, id, "overview:1"));

        body.GetProperty("creator").GetProperty("deleted").GetBoolean().Should().BeTrue();
        body.GetProperty("creator").GetProperty("name").GetString().Should().Be("L:Calendar_DayNote_UnknownAuthor");
    }

    [Fact]
    public async Task ADeactivatedCreator_IsStillNamed_ThroughTheTenantFilter()
    {
        var id = Note(W.Alice, author: W.Dan);   // Desk3's user created a note on Desk1's person

        BodyOf(await GetCAsync(W.PEmployee, id, "overview:1")).GetProperty("creator").GetProperty("name").GetString()
            .Should().Be("User 23");
    }

    [Theory]
    [InlineData("overview:1")]
    [InlineData("shifts:1:1")]
    [InlineData("shifts:1:1:tab2")]   // Tacti: every desk, every shift type
    [InlineData("chores:1")]
    public async Task ANote_OnADeskPerson_IsReadable_FromEveryCalendarThatShowsThemAsARow(string scope)
    {
        var id = Note(W.Alice);

        StatusOf(await GetCAsync(W.PEmployee, id, scope)).Should().Be(200);
    }

    [Fact]
    public async Task ANote_OnTheDutyHolder_IsReadable_FromTheOnCallBadge()
    {
        var id = Note(W.Alice);
        Duty(W.Alice);

        StatusOf(await GetCAsync(W.PEmployee, id, "onduty:1")).Should().Be(200);
    }

    [Fact]
    public async Task ANote_OnAPersonAssignedThatDay_IsReadable_FromTheByShiftBadge_EvenWhenTheyAreNoByPersonRow()
    {
        World.AddAssignment(W.AlhutMorning, D, W.Desk1, W.Carol);   // Carol's job type is Text: not on the Alhut roster
        var id = Note(W.Carol, author: W.Alice);

        StatusOf(await GetCAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetCAsync(W.PEmployee, id, "shifts:1:1:tab1")).Should().Be(200, "Geo shows the Alhut morning shift");
    }

    [Fact]
    public async Task ANote_OnADeactivatedPerson_IsStillAnOverviewRow_ForTheDesk()
    {
        var id = Note(W.Ina);

        StatusOf(await GetCAsync(W.PEmployee, id, "overview:1")).Should().Be(200,
            "the Overview page lists the desk's inactive people under its inactive filter");
    }

    [Fact]
    public async Task TheDetails_AreOneCallersViewOfPrivateData_NotCached()
    {
        var id = Note(W.Alice);
        using var caller = World.As(W.PEmployee);
        caller.Http.Request.QueryString = new Microsoft.AspNetCore.Http.QueryString("?type=C&id=" + id + "&scope=overview%3A1");
        var model = LegacyNoteTypeBEndpointTests.Make(_h.ServicesFor(caller));
        model.PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = caller.Http };

        var result = await model.OnGetAsync();

        StatusOf(result).Should().Be(200);
        caller.Http.Response.Headers.CacheControl.ToString().Should().Be("no-store");
    }

    // ---- the Team projection: read-only (RD-06) ---------------------------------------------------------------------------------

    [Fact]
    public async Task ADirectorOfAnotherDesk_ReadsTheDesksNote_ThroughTheTeamProjection_ReadOnly()
    {
        var id = Note(W.Alice, updated: Updated);

        var result = await GetCAsync(W.POtherDeskDirector, id, "overview:1");

        StatusOf(result).Should().Be(200);
        Flag(BodyOf(result), "canEdit").Should().BeFalse("a Team projection never edits");
        Flag(BodyOf(result), "canDelete").Should().BeFalse();
    }

    [Fact]
    public async Task ASwitchedMembers_HomeDesk_OpensAsTheTeamProjection_NotAs404()
    {
        var id = Note(W.Alice);

        var result = await GetCAsync(W.PMil, id, "overview:1", switchedDesk: W.Desk3);

        StatusOf(result).Should().Be(200);
        Flag(BodyOf(result), "canEdit").Should().BeFalse();
    }

    [Theory]
    [InlineData(W.Ina)]   // deactivated: Team lists active people only
    [InlineData(W.Rina)]  // no job type: Team lists people with a job type only
    public async Task ANote_OnAPersonTheTeamPageDoesNotList_IsAnUnknownId_ForATeamViewer(int subject)
    {
        var id = Note(subject);

        StatusOf(await GetCAsync(W.POtherDeskDirector, id, "overview:1")).Should().Be(404, "SEC-1: Team answers as for an unknown id");
        StatusOf(await GetCAsync(W.PEmployee, id, "overview:1")).Should().Be(200, "the desk's own Overview lists the person");
    }

    [Fact]
    public async Task TheTeamSurfaceFlag_NarrowsEveryAction_EvenOnTheCallersOwnDesk()
    {
        var id = Note(W.Alice);

        var overview = BodyOf(await GetCAsync(W.PEmployee, id, "overview:1"));
        var team = BodyOf(await GetCAsync(W.PEmployee, id, "overview:1", extra: "&surface=team"));

        Flag(overview, "canEdit").Should().BeTrue();
        Flag(team, "canEdit").Should().BeFalse("the Team page has no write path");
        Flag(team, "canDelete").Should().BeFalse();
        team.GetProperty("text").GetString().Should().Be(overview.GetProperty("text").GetString(), "it only narrows");
    }

    [Fact]
    public async Task ARepeatedOrOtherSurfaceValue_IsIgnored_NotANarrowing()
    {
        var id = Note(W.Alice);

        Flag(BodyOf(await GetCAsync(W.PEmployee, id, "overview:1", extra: "&surface=team&surface=team")), "canEdit").Should().BeTrue();
        Flag(BodyOf(await GetCAsync(W.PEmployee, id, "overview:1", extra: "&surface=other")), "canEdit").Should().BeTrue();
    }

    // ---- the actions: today's rights (WriteOverviewNotes on the active desk) -----------------------------------------------------------

    [Fact]
    public async Task AWriterOnTheActiveDesk_MayEditAndDelete()
    {
        var id = Note(W.Alice, author: W.Bob);

        var body = BodyOf(await GetCAsync(W.PEmployee, id, "overview:1"));

        Flag(body, "canEdit").Should().BeTrue("a WriteOverviewNotes holder edits any note of their active desk (today's right)");
        Flag(body, "canDelete").Should().BeTrue();
    }

    [Fact]
    public async Task ACallerWithoutTheNoteRight_ReadsButNeitherEditsNorDeletes()
    {
        var id = Note(W.Alice);
        World.RevokeAll(W.PEmployee, "WriteOverviewNotes");

        var result = await GetCAsync(W.PEmployee, id, "overview:1");

        StatusOf(result).Should().Be(200);
        Flag(BodyOf(result), "canEdit").Should().BeFalse();
        Flag(BodyOf(result), "canDelete").Should().BeFalse();
    }

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("chores:1")]
    public async Task OnTheOtherCalendars_NoActionIsOffered_TheNoteIsEditedOnTheOverview(string scope)
    {
        var id = Note(W.Alice);

        var body = BodyOf(await GetCAsync(W.PEmployee, id, scope));

        Flag(body, "canEdit").Should().BeFalse();
        Flag(body, "canDelete").Should().BeFalse();
    }

    // ---- 404: no such note, or not one the caller reads -----------------------------------------------------------------------------

    [Fact]
    public async Task AnUnknownId_Is404()
    {
        Note(W.Alice);

        StatusOf(await GetCAsync(W.PEmployee, 99999, "overview:1")).Should().Be(404);
    }

    [Fact]
    public async Task APersonNote_IsTypeB_NotAnOverviewNote()
    {
        var id = Note(W.Alice, type: CalendarTextEntryType.QuickEntry);

        foreach (var scope in new[] { "shifts:1:1", "chores:1", "overview:1" })
            StatusOf(await GetCAsync(W.PEmployee, id, scope)).Should().Be(404, scope);
    }

    [Fact]
    public async Task ADayNotesId_IsNoOverviewNote()
    {
        World.Db.CalendarDayNotes.Add(new CalendarDayNote
        {
            Date = D, Text = "Gate closed", CompanyId = W.Desk1, MoleculeId = W.Molecule1, JobTypeId = W.Alhut, CreatedByUserId = W.Alice
        });
        World.Db.SaveChanges();
        var dayNoteId = World.Db.CalendarDayNotes.IgnoreQueryFilters().Single().Id;
        World.Db.ChangeTracker.Clear();

        StatusOf(await GetCAsync(W.PEmployee, dayNoteId, "overview:1")).Should().Be(404);
    }

    [Theory]
    [InlineData(W.Dan, "overview:3")]    // Desk3 (Molecule 2): a desk a Molecule 1 caller cannot open
    [InlineData(W.Dan, "overview:1")]    // ... asked through a calendar of the caller's own desk
    [InlineData(W.Pat, "overview:4")]    // Desk4 (Project 2)
    public async Task ADesk_TheCallerCannotOpen_Is404_BeforeAnyDetail(int subject, string scope)
    {
        var id = Note(subject, author: subject);

        StatusOf(await GetCAsync(W.PEmployee, id, scope)).Should().Be(404);
    }

    [Fact]
    public async Task ANoteOfAnotherDesk_IsNotDisplayedByTheCallersOwnOverview_EvenWhenTheDeskIsTeamVisible()
    {
        // Alice is Desk1's person; her note is stamped Desk1. Desk1 is a Team-visible desk of Desk2's director, but the director's
        // own Overview (Desk2) does not list Alice: the scope the click came from must belong to the note's desk and show the subject.
        var id = Note(W.Alice);

        StatusOf(await GetCAsync(W.POtherDeskDirector, id, "overview:2")).Should().Be(404);
        StatusOf(await GetCAsync(W.POtherDeskDirector, id, "overview:1")).Should().Be(200, "Desk1's Overview, opened as a Team projection");
    }

    [Theory]
    [InlineData(W.Gus)]   // a group account is on no Overview roster
    [InlineData(W.Mila)]  // a Mil account neither
    public async Task ANote_OnAPersonWhoIsNoRowOfTheOverview_Is404(int subject)
    {
        var id = Note(subject);

        StatusOf(await GetCAsync(W.PEmployee, id, "overview:1")).Should().Be(404);
    }

    [Theory]
    [InlineData(W.Carol, "shifts:1:1")]   // Text job type: not the Alhut roster, and no assignment
    [InlineData(W.Noa, "chores:1")]       // does no chores and is in no category
    [InlineData(W.Alice, "onduty:1")]     // holds no duty that day
    public async Task ANote_OnAPersonWhoIsNoRowOfTheCalendar_Is404(int subject, string scope)
    {
        var id = Note(subject);

        StatusOf(await GetCAsync(W.PEmployee, id, scope)).Should().Be(404);
    }

    [Fact]
    public async Task ACalendarTheCallerCannotOpen_Is404()
    {
        var id = Note(W.Alice);

        StatusOf(await GetCAsync(W.PEmployee, id, "shifts:2:1")).Should().Be(404, "Molecule 2's calendar is not the caller's");
        StatusOf(await GetCAsync(W.PEmployee, id, "overview:3")).Should().Be(404);
    }

    [Fact]
    public async Task AProject2Manager_CannotReadAProject1Note_AndTheReverse()
    {
        var p1 = Note(W.Alice);
        var p2 = Note(W.Pat, author: W.Pat);

        StatusOf(await GetCAsync(W.PP2Manager, p1, "overview:1")).Should().Be(404);
        StatusOf(await GetCAsync(W.Owner, p2, "overview:4")).Should().Be(404, "the resolver is Project-bounded, an Owner included");
        StatusOf(await GetCAsync(W.PP2Manager, p2, "overview:4")).Should().Be(200);
    }

    [Fact]
    public async Task ANoteOfADeletedSubject_Is404()
    {
        var id = Note(W.Alice);
        World.Db.Users.Remove(World.Db.Users.Single(u => u.Id == W.Alice));
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();

        StatusOf(await GetCAsync(W.PEmployee, id, "overview:1")).Should().Be(404, "the subject is no row of any calendar any more");
    }

    [Fact]
    public async Task ANoteStampedWithNoDesk_Is404_NotAServerError()
    {
        var id = Note(W.Alice, desk: 0);   // a stored row whose desk stamp is no desk: CalendarRef.Overview(0) would throw

        StatusOf(await GetCAsync(W.PEmployee, id, "overview:1")).Should().Be(404);
        StatusOf(await GetCAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(404);
    }

    [Fact]
    public async Task TheAnswerForAnUnknownNote_AndForANoteTheCallerMayNotRead_IsTheSame()
    {
        var hidden = Note(W.Dan, author: W.Dan);

        var unknown = await GetCAsync(W.PEmployee, 99999, "overview:3");
        var notYours = await GetCAsync(W.PEmployee, hidden, "overview:3");

        StatusOf(unknown).Should().Be(404);
        StatusOf(notYours).Should().Be(404);
        notYours.Should().BeOfType(unknown.GetType(), "no existence oracle: the same kind of answer");
    }

    // ---- the shared steps still hold for C -------------------------------------------------------------------------------------------

    [Fact]
    public async Task AReadWritesNothing_NoRow_NoAudit_NoEvent()
    {
        var id = Note(W.Alice);
        var before = CountEntries();

        StatusOf(await GetCAsync(W.PEmployee, id, "overview:1")).Should().Be(200);
        StatusOf(await GetCAsync(W.PEmployee, id, "shifts:2:1")).Should().Be(404);

        CountEntries().Should().Be(before);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_CIs404_LikeEverythingElse()
    {
        var id = Note(W.Alice);
        _h.SwitchOn = false;

        StatusOf(await GetCAsync(W.PEmployee, id, "overview:1")).Should().Be(404);
    }

    [Fact]
    public async Task WithoutAUserInThePrincipal_Is401()
    {
        var id = Note(W.Alice);

        var result = await _h.AnonymousAsync(null, "?type=C&id=" + id + "&scope=overview%3A1",
            LegacyNoteTypeBEndpointTests.Make, m => m.OnGetAsync());

        StatusOf(result).Should().Be(401);
    }
}
