using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// LEG-03: <c>GET /Api/Calendar/Annotations/LegacyNote?type=B&amp;id=&amp;scope=</c> — the details of ONE person note (a
/// <c>CalendarTextEntry</c> of type QuickEntry, the grey text chips and 📝 badges of every calendar) and what the caller may
/// do with it. The shared steps (switch, caller, request shape) are LEG-01's and are tested in
/// <see cref="LegacyNoteEndpointTests"/>; this file covers what B adds.
///
/// <para>The read rule (D13, D40; AC 20): the note's SUBJECT (the row's user) is a row of the given scope on the note's date,
/// and the Project-bounded resolver says the caller can view that scope — one 404 for "no such note", "not a row of this
/// calendar", "another Project" and "not yours" (the row-id invariant). What counts as "a row of the scope":
/// Shifts — the By Person roster (the anchor validator's person-day rule, tabs and cross-over included) or a live assignment
/// of the day on a shift type the level shows (the By Shift badge); Chores — the chores roster; On-Call — a duty of the day in
/// the area; Overview — the desk's own people, deactivated ones included (the page lists them under its "inactive" filter).
/// A note of the OverviewNote kind is type C (LEG-02), never B.</para>
///
/// <para>The delete offered is <c>DeleteTextEntry</c>'s rule (the equivalence for every persona is in
/// <see cref="LegacyTextEntryRemovabilityEquivalenceTests"/>).</para>
/// </summary>
public sealed class LegacyNoteTypeBEndpointTests : IAsyncLifetime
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

    // ---- seeding ---------------------------------------------------------------------------------------------------------

    private int Entry(int subject, int author = W.Carol, DateOnly? date = null, string text = "Left early",
        CalendarTextEntryType type = CalendarTextEntryType.QuickEntry)
    {
        var entry = new CalendarTextEntry
        {
            UserId = subject, Date = date ?? D, Text = text, CompanyId = W.HomeDeskOf(subject), CreatedByUserId = author,
            CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc), EntryType = type
        };
        World.Db.CalendarTextEntries.Add(entry);
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        return entry.Id;
    }

    private void Duty(int userId, DateOnly? date = null, bool canceled = false)
    {
        World.Db.OnDuties.Add(new OnDuty
        {
            UserId = userId, Date = date ?? D, Type = OnDutyType.Hakam, CreatedBy = W.Owner,
            CanceledAt = canceled ? new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) : null
        });
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
    }

    private int CountEntries() => World.Db.CalendarTextEntries.IgnoreQueryFilters().Count();

    // ---- requests --------------------------------------------------------------------------------------------------------

    internal static LegacyNoteModel Make(AnnotationEndpointServices services) =>
        new(services, new CalendarDayNoteService(services.Db),
            new GrantService(services.Db, new HierarchyService(services.Db), Mock.Of<IAuditLogService>()),
            new CalendarTextEntryService(services.Db));

    private Task<IActionResult> GetBAsync(int actor, int id, string scope, int? switchedDesk = null) =>
        _h.GetAsync(actor, "?type=B&id=" + id.ToString(CultureInfo.InvariantCulture) + "&scope=" + Uri.EscapeDataString(scope),
            Make, m => m.OnGetAsync(), switchedDesk);

    private static int StatusOf(IActionResult r) => AnnotationEndpointHarness.StatusOf(r);

    private static JsonElement BodyOf(IActionResult r) => AnnotationEndpointHarness.JsonOf(r);

    // ---- 200: every calendar kind -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANote_OnAPersonOfTheByPersonRoster_Is200_WithItsDetailsAndTheAllowedActions()
    {
        var id = Entry(W.Alice, author: W.Bob, text: "Left early <b>x</b>");

        var result = await GetBAsync(W.PEmployee, id, "shifts:1:1");

        StatusOf(result).Should().Be(200);
        var body = BodyOf(result);
        body.GetProperty("type").GetString().Should().Be("B");
        body.GetProperty("id").GetInt32().Should().Be(id);
        body.GetProperty("scope").GetString().Should().Be("shifts:1:1");
        body.GetProperty("date").GetString().Should().Be("2026-12-13");
        body.GetProperty("text").GetString().Should().Be("Left early <b>x</b>", "the stored text, JSON-encoded and nothing more");
        body.GetProperty("authorName").GetString().Should().Be("User 21");
        body.GetProperty("authorDeleted").GetBoolean().Should().BeFalse();
        body.GetProperty("createdAt").GetDateTime().Should().Be(new DateTime(2026, 12, 12, 9, 30, 0),
            "UTC, serialized without an offset exactly as type A does");
        body.GetProperty("subject").GetProperty("id").GetInt32().Should().Be(W.Alice);
        body.GetProperty("subject").GetProperty("name").GetString().Should().Be("User 20");
        body.GetProperty("actions").GetProperty("canEdit").GetBoolean().Should().BeFalse("legacy notes are never edited");
        body.GetProperty("actions").GetProperty("canDelete").ValueKind.Should().BeOneOf(JsonValueKind.True, JsonValueKind.False);
    }

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("shifts:1:1:tab2")]   // Tacti: every desk, every shift type
    [InlineData("chores:1")]
    [InlineData("overview:1")]
    public async Task ANote_OnADeskPerson_IsReadable_OnEveryCalendarThatHasThemAsARow(string scope)
    {
        var id = Entry(W.Alice);

        StatusOf(await GetBAsync(W.PEmployee, id, scope)).Should().Be(200);
    }

    [Fact]
    public async Task ANote_OnTheDutyHolder_IsReadable_OnTheOnCallCalendarOfTheirArea()
    {
        var id = Entry(W.Alice);
        Duty(W.Alice);

        StatusOf(await GetBAsync(W.PEmployee, id, "onduty:1")).Should().Be(200);
    }

    [Fact]
    public async Task ANote_OnAPersonAssignedThatDay_IsReadable_FromTheByShiftBadge_EvenWhenTheyAreNoByPersonRow()
    {
        // Carol's job type is Text: not on the Alhut By Person roster, but she holds the Alhut morning shift on D, so the
        // By Shift row of that shift draws her note as a badge
        World.AddAssignment(W.AlhutMorning, D, W.Desk1, W.Carol);
        var id = Entry(W.Carol, author: W.Alice);

        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1:tab2")).Should().Be(200, "Tacti shows every shift type");
        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1:tab1")).Should().Be(200, "Geo shows the Alhut morning shift");
    }

    [Fact]
    public async Task TheByShiftBadge_OfAShiftTheTabDoesNotShow_IsNoRowOfThatTab()
    {
        World.AddAssignment(W.AlhutEvening, D, W.Desk1, W.Carol);   // Geo's selection is the morning shift only
        var id = Entry(W.Carol);

        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1:tab1")).Should().Be(404);
    }

    [Fact]
    public async Task ACrossOverPerson_IsOnTheTabRoster_ByTheirAssignmentOnTheTab()
    {
        // Bob is Desk2 (not a Geo desk) but holds the Geo shift on D (the validator's cross-over rule, R90)
        var id = Entry(W.Bob);

        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1:tab1")).Should().Be(200);
    }

    // ---- 404: the subject is no row of the scope ------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Carol, "shifts:1:1")]   // Text job type: not the Alhut roster, and no assignment
    [InlineData(W.Gus, "shifts:1:1")]     // a group account is on no roster
    [InlineData(W.Ina, "shifts:1:1")]     // deactivated: the By Person roster lists active people
    [InlineData(W.Noa, "chores:1")]       // does no chores and is in no category
    [InlineData(W.Ina, "chores:1")]
    [InlineData(W.Mila, "overview:1")]    // a Mil account is no Overview row
    [InlineData(W.Gus, "overview:1")]
    [InlineData(W.Bob, "overview:1")]     // Desk2's person is a row of Desk2's Overview, not Desk1's
    [InlineData(W.Alice, "onduty:1")]     // holds no duty that day
    [InlineData(W.Dan, "shifts:1:1")]     // another molecule's person
    public async Task ANote_OnAPersonWhoIsNoRowOfTheScope_Is404(int subject, string scope)
    {
        var id = Entry(subject);

        StatusOf(await GetBAsync(W.PEmployee, id, scope)).Should().Be(404);
    }

    [Fact]
    public async Task ANote_OnADeactivatedPerson_IsStillAnOverviewRow_ForTheDesk()
    {
        var id = Entry(W.Ina);

        var result = await GetBAsync(W.PEmployee, id, "overview:1");

        StatusOf(result).Should().Be(200, "the Overview page lists the desk's inactive people under its inactive filter");
        BodyOf(result).GetProperty("subject").GetProperty("name").GetString().Should().Be("User 26");
    }

    [Fact]
    public async Task TheDutyOfAnotherDay_ACanceledDuty_AndAnotherAreasDuty_AreNoRowOfTheOnCallCalendar()
    {
        var id = Entry(W.Alice);
        Duty(W.Alice, D.AddDays(1));
        Duty(W.Alice, canceled: true);

        StatusOf(await GetBAsync(W.PEmployee, id, "onduty:1")).Should().Be(404);

        World.Db.OnDuties.RemoveRange(World.Db.OnDuties.IgnoreQueryFilters());
        World.Db.SaveChanges();
        Duty(W.Alice);
        StatusOf(await GetBAsync(W.PEmployee, id, "onduty:1")).Should().Be(200);
        StatusOf(await GetBAsync(W.Owner, id, "onduty:2")).Should().Be(404, "Area 2 holds no duty of Alice's");
    }

    [Fact]
    public async Task AnOverviewNote_IsTypeC_NotAPersonNote()
    {
        var id = Entry(W.Alice, type: CalendarTextEntryType.OverviewNote);

        foreach (var scope in new[] { "shifts:1:1", "chores:1", "overview:1" })
            StatusOf(await GetBAsync(W.PEmployee, id, scope)).Should().Be(404, scope);
    }

    [Fact]
    public async Task AnUnknownId_Is404()
    {
        Entry(W.Alice);

        StatusOf(await GetBAsync(W.PEmployee, 99999, "shifts:1:1")).Should().Be(404);
    }

    [Fact]
    public async Task ADayNotesId_IsNoPersonNote()
    {
        World.Db.CalendarDayNotes.Add(new CalendarDayNote
        {
            Date = D, Text = "Gate closed", CompanyId = W.Desk1, MoleculeId = W.Molecule1, JobTypeId = W.Alhut, CreatedByUserId = W.Alice
        });
        World.Db.SaveChanges();
        var dayNoteId = World.Db.CalendarDayNotes.IgnoreQueryFilters().Single().Id;
        World.Db.ChangeTracker.Clear();

        // the same number may name a person note elsewhere, never this one: B reads text entries only
        StatusOf(await GetBAsync(W.PEmployee, dayNoteId, "shifts:1:1")).Should().Be(404);
    }

    // ---- 404: the caller cannot open the calendar -----------------------------------------------------------------------------------

    [Fact]
    public async Task ANote_OfACalendarTheCallerCannotOpen_Is404()
    {
        var id = Entry(W.Alice);

        // a Molecule 2 desk user asking for Molecule 1's calendars
        StatusOf(await GetBAsync(W.Dan, id, "shifts:1:1")).Should().Be(404);
        StatusOf(await GetBAsync(W.Dan, id, "overview:1")).Should().Be(404);
    }

    [Fact]
    public async Task AProject2Manager_CannotReadAProject1Note_AndTheReverse()
    {
        var p1 = Entry(W.Alice);
        var p2 = Entry(W.Pat, author: W.Pat);

        StatusOf(await GetBAsync(W.PP2Manager, p1, "shifts:1:1")).Should().Be(404);
        StatusOf(await GetBAsync(W.PP2Manager, p1, "shifts:4:3")).Should().Be(404, "Project 1's person is no row of Project 2's calendar");
        StatusOf(await GetBAsync(W.Owner, p2, "shifts:4:3")).Should().Be(404, "the resolver is Project-bounded, an Owner included");
        StatusOf(await GetBAsync(W.PP2Manager, p2, "shifts:4:3")).Should().Be(200);
    }

    [Fact]
    public async Task TheScopeIsResolvedForTheSwitchedDesk_NotTheHomeDesk()
    {
        // PMil: home Desk1 (Molecule 1), member of Desk3 (Molecule 2). Molecule 2's Shifts calendar is theirs to open only while
        // switched to Desk3 (CalendarHubJoinTests pins the same rule): the claim's desk alone would answer 404.
        var onDan = Entry(W.Dan);

        StatusOf(await GetBAsync(W.PMil, onDan, "shifts:2:1")).Should().Be(404, "at home, Desk1: Molecule 2's calendar is not theirs");
        StatusOf(await GetBAsync(W.PMil, onDan, "shifts:2:1", switchedDesk: W.Desk3)).Should().Be(200, "switched to Desk3 (Molecule 2)");
    }

    [Fact]
    public async Task ASwitchedMembers_HomeDesk_OpensAsTheTeamProjection_NotAs404()
    {
        // switched to Desk3, Desk1 is a Team-visible desk: its people's notes are readable (read-only), never a 404
        var onAlice = Entry(W.Alice, author: W.Carol);

        var result = await GetBAsync(W.PMil, onAlice, "overview:1", switchedDesk: W.Desk3);

        StatusOf(result).Should().Be(200);
        BodyOf(result).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeFalse("an Employee holds no assign-tier grant for Desk1, and the note is neither theirs nor on their row");
    }

    [Fact]
    public async Task ADirectorOfAnotherDesk_ReadsTheDesksNote_ThroughTheTeamProjection()
    {
        // the Desk2 director opens Desk1's Overview as a read-only projection (Team): the note of Desk1's person is readable
        var id = Entry(W.Alice);

        StatusOf(await GetBAsync(W.POtherDeskDirector, id, "overview:1")).Should().Be(200);
    }

    // ---- shape of the answer -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ADeletedAuthor_IsNamedByThePlaceholder()
    {
        var id = Entry(W.Alice, author: 9999);

        var body = BodyOf(await GetBAsync(W.PEmployee, id, "shifts:1:1"));

        body.GetProperty("authorDeleted").GetBoolean().Should().BeTrue();
        body.GetProperty("authorName").GetString().Should().Be("L:Calendar_DayNote_UnknownAuthor");
    }

    [Fact]
    public async Task ADeactivatedAuthor_IsStillNamed()
    {
        var id = Entry(W.Alice, author: W.Ina);

        var body = BodyOf(await GetBAsync(W.PEmployee, id, "shifts:1:1"));

        body.GetProperty("authorDeleted").GetBoolean().Should().BeFalse("a deactivated user still wrote the note");
        body.GetProperty("authorName").GetString().Should().Be("User 26");
    }

    [Fact]
    public async Task TheAuthorOfAnotherDesk_IsNamed_ThroughTheTenantFilter()
    {
        var id = Entry(W.Alice, author: W.Dan);   // Desk3's user wrote a note on Desk1's person

        BodyOf(await GetBAsync(W.PEmployee, id, "shifts:1:1")).GetProperty("authorName").GetString().Should().Be("User 23");
    }

    [Fact]
    public async Task TheResponse_IsOneCallersViewOfPrivateData_NotCached()
    {
        var id = Entry(W.Alice);
        using var caller = World.As(W.PEmployee);
        caller.Http.Request.QueryString = new Microsoft.AspNetCore.Http.QueryString("?type=B&id=" + id + "&scope=shifts%3A1%3A1");
        var services = _h.ServicesFor(caller);
        var model = Make(services);
        model.PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = caller.Http };

        var result = await model.OnGetAsync();

        StatusOf(result).Should().Be(200);
        caller.Http.Response.Headers.CacheControl.ToString().Should().Be("no-store");
    }

    [Fact]
    public async Task AReadWritesNothing_NoRow_NoAudit_NoEvent()
    {
        var id = Entry(W.Alice);
        var before = CountEntries();

        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:2:1")).Should().Be(404);

        CountEntries().Should().Be(before);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Fact]
    public async Task WhileTheSwitchIsOff_BIs404_LikeEverythingElse()
    {
        var id = Entry(W.Alice);
        _h.SwitchOn = false;

        StatusOf(await GetBAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(404);
    }

    [Fact]
    public async Task WithoutAUserInThePrincipal_Is401()
    {
        var id = Entry(W.Alice);

        var result = await _h.AnonymousAsync(null, "?type=B&id=" + id + "&scope=shifts%3A1%3A1", Make, m => m.OnGetAsync());

        StatusOf(result).Should().Be(401);
    }

    // ---- the action offered ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheOfferedDelete_FollowsOwnRowAuthorOrAssignTier()
    {
        var byCarol = Entry(W.Alice, author: W.Carol);
        var mine = Entry(W.Alice, author: W.PEmployee);
        var onMyRow = Entry(W.PEmployee, author: W.Carol);

        bool CanDelete(IActionResult r) => BodyOf(r).GetProperty("actions").GetProperty("canDelete").GetBoolean();

        // a plain employee: a note another colleague left on a colleague is not theirs to remove ...
        CanDelete(await GetBAsync(W.PEmployee, byCarol, "shifts:1:1")).Should().BeFalse();
        // ... their own note, and a note on their own row, are
        CanDelete(await GetBAsync(W.PEmployee, mine, "shifts:1:1")).Should().BeTrue();
        CanDelete(await GetBAsync(W.PEmployee, onMyRow, "overview:1")).Should().BeTrue();
        // the Lead template holds AssignShifts for the molecule: any note on Desk1's people
        CanDelete(await GetBAsync(W.PLead, byCarol, "shifts:1:1")).Should().BeTrue();
    }

    [Fact]
    public async Task AnAssignerMayRemove_ANoteOnADeactivatedPersonsRow()
    {
        var id = Entry(W.Ina, author: W.Carol);

        BodyOf(await GetBAsync(W.PLead, id, "overview:1")).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeTrue("DeleteTextEntry takes the row user's desk with no IsActive filter");
        BodyOf(await GetBAsync(W.PEmployee, id, "overview:1")).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeFalse();
    }

    [Fact]
    public async Task ACrossDeskViewer_ReadsButDeletesOnlyByTheRules()
    {
        // Desk2 and Desk1 are two desks of Molecule 1. The Director of Desk2 opens Desk1's Overview as a projection: reading is
        // open, and deleting is the assign tier of Desk1's molecule, which the Director template holds (the equivalence tests
        // pin this against DeleteTextEntry for every persona). A switched Employee holds none.
        var id = Entry(W.Alice, author: W.Carol);

        var director = await GetBAsync(W.POtherDeskDirector, id, "overview:1");
        StatusOf(director).Should().Be(200);
        BodyOf(director).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeTrue("the Director template's assign-tier grant spans the molecule, Desk1 included");

        var employee = await GetBAsync(W.PMil, id, "overview:1", switchedDesk: W.Desk3);
        StatusOf(employee).Should().Be(200);
        BodyOf(employee).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeFalse("a switched Employee holds no assign-tier grant for Desk1");
    }
}
