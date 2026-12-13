using System.Globalization;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Pages.Api.Calendar;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// LEG-01: <c>GET /Api/Calendar/Annotations/LegacyNote?type=A|B|C&amp;id=&amp;scope=</c> — the details of one note of the
/// legacy systems and what the caller may do with it. LEG-01 builds the scaffold (the order of the checks, the
/// per-type dispatch) and the A branch (day notes); C (LEG-02) answers 404 until its task adds a branch. B (LEG-03) has
/// its branch since LEG-03: its tests are <see cref="LegacyNoteTypeBEndpointTests"/>.
///
/// <para>Order — which is also what keeps the endpoint free of an existence oracle (05 §6, the row-id invariant): switch
/// off → 404 for everything, a malformed request included; no user in the principal → 401; the request's own shape
/// (type, id, the scope's spelling) → 400, none of which looks at stored data; then the row is loaded and the scope it
/// belongs to is derived FROM THE ROW; the given scope must display it and the caller must be able to view that scope
/// (the Project-bounded <see cref="ICalendarScopeResolver"/>) — an unknown id, a note of another calendar, molecule or
/// Project and "not yours" are ONE answer, 404, never 403.</para>
///
/// <para>Owner decision C6: day notes are MOLECULE-scoped (no desk-level filter), and <c>JobTypeId IS NULL</c> is the
/// Tech calendar, not "unkeyed". The delete action offered is exactly what <c>DeleteDayNote</c> would allow
/// (<see cref="TheOfferedDelete_IsWhatDeleteDayNoteWouldAnswer_ForEveryPersona"/>); there is no edit.</para>
///
/// <para>Real SQLite over <see cref="CalendarAnnotationWorld"/>: the real tenant resolver, grant service, scope resolver
/// and day-note service run per request; only the switch is a fake.</para>
/// </summary>
public sealed class LegacyNoteEndpointTests : IAsyncLifetime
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

    // ---- seeding -------------------------------------------------------------------------------------------------------

    private int Seed(int? molecule, int? jobType, int? tab, string text = "Gate closed", int? author = W.Alice,
        int desk = W.Desk1, DateOnly? date = null)
    {
        var note = new CalendarDayNote
        {
            Date = date ?? D, Text = text, CompanyId = desk, MoleculeId = molecule, JobTypeId = jobType, TabId = tab,
            CreatedByUserId = author, CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc)
        };
        World.Db.CalendarDayNotes.Add(note);
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        return note.Id;
    }

    private int M1Note(int? tab = null, string text = "Gate closed", int? author = W.Alice, int desk = W.Desk1) =>
        Seed(W.Molecule1, W.Alhut, tab, text, author, desk);

    private int CountNotes() => World.Db.CalendarDayNotes.IgnoreQueryFilters().Count();

    // ---- requests ------------------------------------------------------------------------------------------------------

    private static LegacyNoteModel Make(AnnotationEndpointServices services) =>
        new(services, new CalendarDayNoteService(services.Db),
            new GrantService(services.Db, new HierarchyService(services.Db), Mock.Of<IAuditLogService>()),
            new CalendarTextEntryService(services.Db));

    private static string Q(string? type, object? id, string? scope)
    {
        var parts = new List<string>();
        if (type != null) parts.Add("type=" + Uri.EscapeDataString(type));
        if (id != null) parts.Add("id=" + Uri.EscapeDataString(Convert.ToString(id, CultureInfo.InvariantCulture)!));
        if (scope != null) parts.Add("scope=" + Uri.EscapeDataString(scope));
        return "?" + string.Join("&", parts);
    }

    private Task<IActionResult> GetAsync(int actor, string query, int? switchedDesk = null) =>
        _h.GetAsync(actor, query, Make, m => m.OnGetAsync(), switchedDesk);

    private Task<IActionResult> GetAAsync(int actor, int id, string scope, int? switchedDesk = null) =>
        GetAsync(actor, Q("A", id, scope), switchedDesk);

    private static int StatusOf(IActionResult r) => AnnotationEndpointHarness.StatusOf(r);

    private static JsonElement BodyOf(IActionResult r) => AnnotationEndpointHarness.JsonOf(r);

    // ---- the switch and the caller ---------------------------------------------------------------------------------------

    [Fact]
    public async Task WhileTheSwitchIsOff_EverythingIs404_EvenAMalformedRequest()
    {
        var id = M1Note();
        _h.SwitchOn = false;

        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(404);
        StatusOf(await GetAsync(W.PEmployee, Q("nonsense", "x", "not a scope"))).Should().Be(404);
        StatusOf(await GetAsync(W.PEmployee, "")).Should().Be(404);
    }

    [Fact]
    public async Task TheSwitchIsTurnedOnAgain_AndTheSameRequestAnswers()
    {
        var id = M1Note();

        _h.SwitchOn = false;
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(404);
        _h.SwitchOn = true;
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
    }

    [Fact]
    public async Task WithoutAUserInThePrincipal_Is401()
    {
        var id = M1Note();

        var result = await _h.AnonymousAsync(null, Q("A", id, "shifts:1:1"), Make, m => m.OnGetAsync());

        StatusOf(result).Should().Be(401);
    }

    // ---- the request's own shape: 400 before any lookup ----------------------------------------------------------------------

    public static TheoryData<string?, string?, string?, string> MalformedRequests => new()
    {
        // the scope
        { "A", "1", null, "INVALID_SCOPE" },
        { "A", "1", "", "INVALID_SCOPE" },
        { "A", "1", "shifts:1", "INVALID_SCOPE" },
        { "A", "1", "shifts:01:1", "INVALID_SCOPE" },
        { "A", "1", "shifts:1:1 ", "INVALID_SCOPE" },
        { "A", "1", "SHIFTS:1:1", "INVALID_SCOPE" },
        { "A", "1", "team:1", "INVALID_SCOPE" },
        // On-Call "all areas" names the grid-level key onduty:all on its page (LEG-03); it is NOT a calendar scope: only digits follow onduty:
        { "A", "1", "onduty:all", "INVALID_SCOPE" },
        { "B", "1", "onduty:all", "INVALID_SCOPE" },
        { "B", "1", "onduty:", "INVALID_SCOPE" },
        { "B", "1", "onduty:01", "INVALID_SCOPE" },
        // the type: exactly A | B | C
        { null, "1", "shifts:1:1", "INVALID_REQUEST" },
        { "", "1", "shifts:1:1", "INVALID_REQUEST" },
        { "D", "1", "shifts:1:1", "INVALID_REQUEST" },
        { "a", "1", "shifts:1:1", "INVALID_REQUEST" },
        { "AB", "1", "shifts:1:1", "INVALID_REQUEST" },
        { " A", "1", "shifts:1:1", "INVALID_REQUEST" },
        { "0", "1", "shifts:1:1", "INVALID_REQUEST" },
        // the id: a positive integer in ASCII digits
        { "A", null, "shifts:1:1", "INVALID_REQUEST" },
        { "A", "", "shifts:1:1", "INVALID_REQUEST" },
        { "A", "0", "shifts:1:1", "INVALID_REQUEST" },
        { "A", "-3", "shifts:1:1", "INVALID_REQUEST" },
        { "A", "abc", "shifts:1:1", "INVALID_REQUEST" },
        { "A", "1 ", "shifts:1:1", "INVALID_REQUEST" },
        { "A", "1.5", "shifts:1:1", "INVALID_REQUEST" },
        { "A", "99999999999", "shifts:1:1", "INVALID_REQUEST" },
        { "A", "١", "shifts:1:1", "INVALID_REQUEST" }
    };

    [Theory]
    [MemberData(nameof(MalformedRequests))]
    public async Task AMalformedRequest_Is400_BeforeAnythingIsLooked_Up(string? type, string? id, string? scope, string error)
    {
        using var caller = World.As(W.PEmployee);
        caller.Http.Request.QueryString = new QueryString(Q(type, id, scope));
        var model = ModelWith(caller, resolver: Strict<ICalendarScopeResolver>(), dayNotes: Strict<ICalendarDayNoteService>(),
            grants: Strict<IGrantService>());

        var result = await model.OnGetAsync();

        AnnotationEndpointHarness.ShouldBeBadRequest(result, error);
    }

    [Fact]
    public async Task ARepeatedParameter_Is400()
    {
        var id = M1Note();

        AnnotationEndpointHarness.ShouldBeBadRequest(
            await GetAsync(W.PEmployee, Q("A", id, "shifts:1:1") + "&id=" + id), "INVALID_REQUEST");
        AnnotationEndpointHarness.ShouldBeBadRequest(
            await GetAsync(W.PEmployee, Q("A", id, "shifts:1:1") + "&type=A"), "INVALID_REQUEST");
        AnnotationEndpointHarness.ShouldBeBadRequest(
            await GetAsync(W.PEmployee, Q("A", id, "shifts:1:1") + "&scope=shifts:1:1"), "INVALID_SCOPE");
    }

    private static T Strict<T>() where T : class => new Mock<T>(MockBehavior.Strict).Object;

    /// <summary>A model over the real world with chosen collaborators — a strict mock proves a collaborator is not reached.</summary>
    private LegacyNoteModel ModelWith(W.Caller caller, ICalendarScopeResolver? resolver = null,
        ICalendarDayNoteService? dayNotes = null, IGrantService? grants = null)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(key => new LocalizedString(key, "L:" + key));
        var notifications = new Mock<ICalendarNotificationService>();
        var services = new AnnotationEndpointServices(
            feature.Object,
            resolver ?? W.Resolver(caller),
            W.Authorizer(caller),
            W.Validator(caller.Db),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)),
            notifications.Object,
            Mock.Of<IAuditLogService>(),
            new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)),
            caller.Db,
            localizer.Object,
            NullLogger<AnnotationEndpointServices>.Instance);
        return new LegacyNoteModel(services, dayNotes ?? new CalendarDayNoteService(caller.Db), grants ?? caller.Grants,
            new CalendarTextEntryService(caller.Db))
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
    }

    // ---- A: a viewable calendar answers 200 ------------------------------------------------------------------------------

    [Fact]
    public async Task ADayNoteOfAViewableCalendar_Is200_WithItsDetailsAndTheAllowedActions()
    {
        var id = M1Note(text: "Gate closed <b>x</b>", author: W.Alice);

        var result = await GetAAsync(W.PEmployee, id, "shifts:1:1");

        StatusOf(result).Should().Be(200);
        var body = BodyOf(result);
        body.GetProperty("type").GetString().Should().Be("A");
        body.GetProperty("id").GetInt32().Should().Be(id);
        body.GetProperty("scope").GetString().Should().Be("shifts:1:1");
        body.GetProperty("date").GetString().Should().Be("2026-12-13");
        body.GetProperty("text").GetString().Should().Be("Gate closed <b>x</b>", "the stored text, JSON-encoded and nothing more");
        body.GetProperty("authorName").GetString().Should().Be("User 20");
        body.GetProperty("authorDeleted").GetBoolean().Should().BeFalse();
        body.GetProperty("createdAt").GetDateTime().Should().Be(new DateTime(2026, 12, 12, 9, 30, 0));
        body.GetProperty("tab").ValueKind.Should().Be(JsonValueKind.Null, "an All-level note has no tab");
        body.GetProperty("actions").GetProperty("canEdit").GetBoolean().Should().BeFalse("legacy day notes are never edited");
        body.GetProperty("actions").GetProperty("canDelete").ValueKind.Should().BeOneOf(JsonValueKind.True, JsonValueKind.False);
    }

    [Fact]
    public async Task TheNoteOfAnotherDesk_IsReadable_ByAnyoneWhoCanOpenTheCalendar()
    {
        // written from Desk2 (a different desk of the same molecule): the calendar is the scope, not the desk (C6)
        var id = M1Note(author: W.Bob, desk: W.Desk2);

        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetAAsync(W.PLead, id, "shifts:1:1")).Should().Be(200);
    }

    [Fact]
    public async Task ANoteWhoseAuthorWasDeleted_NamesTheLocalizedPlaceholder()
    {
        var id = M1Note(author: null);

        var body = BodyOf(await GetAAsync(W.PEmployee, id, "shifts:1:1"));

        body.GetProperty("authorDeleted").GetBoolean().Should().BeTrue();
        body.GetProperty("authorName").GetString().Should().Be("L:Calendar_DayNote_UnknownAuthor");
    }

    [Fact]
    public async Task TheResponse_IsOneCallersViewOfPrivateData_NotCached()
    {
        var id = M1Note();
        using var caller = World.As(W.PEmployee);
        caller.Http.Request.QueryString = new QueryString(Q("A", id, "shifts:1:1"));

        var result = await ModelWith(caller).OnGetAsync();

        StatusOf(result).Should().Be(200);
        caller.Http.Response.Headers.CacheControl.ToString().Should().Be("no-store");
    }

    [Fact]
    public async Task AReadWritesNothing_NoRow_NoAudit_NoEvent()
    {
        var id = M1Note();
        var before = CountNotes();

        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:2:1")).Should().Be(404);

        CountNotes().Should().Be(before);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    // ---- A: tab semantics of the calendar --------------------------------------------------------------------------------------

    [Fact]
    public async Task ATabNote_IsShownByTheAllLevelAndByItsOwnTab_NotByAnotherTab()
    {
        var id = M1Note(tab: W.TabGeo);

        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1:tab1")).Should().Be(200);
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1:tab2")).Should().Be(404, "Tacti shows only its own notes");
    }

    [Fact]
    public async Task AnAllLevelNote_IsNotShownByARealTab()
    {
        var id = M1Note(tab: null);

        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1:tab1")).Should().Be(404, "a note written on All does not appear on a real tab");
    }

    [Fact]
    public async Task ATabNote_NamesItsTab_InTheRequestLanguage()
    {
        var id = M1Note(tab: W.TabGeo);
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var english = BodyOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).GetProperty("tab");
            english.GetProperty("id").GetInt32().Should().Be(W.TabGeo);
            english.GetProperty("name").GetString().Should().Be("Geo");
            english.GetProperty("active").GetBoolean().Should().BeTrue();

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("he-IL");
            BodyOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).GetProperty("tab").GetProperty("name").GetString()
                .Should().Be("Geo he");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public async Task ANoteOfADeactivatedTab_IsStillReadable_AndSaysTheTabIsInactive()
    {
        var id = M1Note(tab: W.TabOldInactive);

        foreach (var scope in new[] { "shifts:1:1", "shifts:1:1:tab3" })
        {
            var result = await GetAAsync(W.PEmployee, id, scope);
            StatusOf(result).Should().Be(200, scope);
            BodyOf(result).GetProperty("tab").GetProperty("active").GetBoolean().Should().BeFalse(scope);
        }
    }

    // ---- A: job types and the Tech calendar (NULL is a value, not "unkeyed") -------------------------------------------------------

    [Fact]
    public async Task ANote_IsNotShownByAnotherJobTypeOfTheSameMolecule()
    {
        var id = M1Note();

        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:2")).Should().Be(404);
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:2:tab4")).Should().Be(404);
    }

    [Fact]
    public async Task ATechNote_IsTheTechCalendarsNote_NotEveryCalendarsNote()
    {
        var id = Seed(W.Molecule6Tech, jobType: null, tab: null, author: W.Tom, desk: W.Desk6);

        StatusOf(await GetAAsync(W.PTechEmployee, id, "shifts:6:tech")).Should().Be(200);
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:6:tech")).Should().Be(404, "a Desk1 user cannot open the Tech molecule's calendar");
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1")).Should().Be(404, "NULL job type is not 'any job type'");
        StatusOf(await GetAAsync(W.PTechEmployee, id, "shifts:6:1")).Should().Be(404, "a Tech molecule names no job type");
    }

    [Fact]
    public async Task ANoteWithoutAJobType_OfAMoleculeThatIsNotTech_BelongsToNoCalendar()
    {
        // (M7, NULL, NULL): M7 is a Workforce molecule whose area has no job type — its calendar cannot be addressed
        var id = Seed(W.Molecule7NoJobTypes, jobType: null, tab: null, author: W.OnCallEditor, desk: W.Desk7);

        StatusOf(await GetAAsync(W.OnCallEditor, id, "shifts:7:tech")).Should().Be(404);
    }

    // ---- A: another molecule, another Project, nothing: always 404 --------------------------------------------------------------

    [Fact]
    public async Task ANote_OfAMoleculeTheCallerCannotOpen_Is404()
    {
        var id = M1Note();

        // a Molecule2 desk user asking for Molecule1's calendar and note
        StatusOf(await GetAAsync(W.Dan, id, "shifts:1:1")).Should().Be(404);
    }

    [Fact]
    public async Task ANote_AskedThroughAnotherCalendar_Is404_EvenForACallerWhoCanOpenBoth()
    {
        // the Owner can open Molecule 1 and Molecule 2 of Project 1; "a chip id from another calendar" is no detail there
        var id = M1Note();

        StatusOf(await GetAAsync(W.Owner, id, "shifts:1:1")).Should().Be(200);
        StatusOf(await GetAAsync(W.Owner, id, "shifts:2:1")).Should().Be(404);
    }

    [Fact]
    public async Task AProject2Note_IsNotReadableFromProject1_NotEvenByAnOwnerWithGrantsInBothProjects()
    {
        var p2 = Seed(W.Molecule4, W.P2Job, tab: null, author: W.Pat, desk: W.Desk4);
        var p1 = M1Note();

        // the Project-2 manager reads it; the Project-1 Owner (grants in both Projects) does not: the resolver is Project-bounded
        StatusOf(await GetAAsync(W.PP2Manager, p2, "shifts:4:3")).Should().Be(200);
        StatusOf(await GetAAsync(W.Owner, p2, "shifts:4:3")).Should().Be(404);
        StatusOf(await GetAAsync(W.POwner, p2, "shifts:4:3")).Should().Be(404);
        // and the other way round
        StatusOf(await GetAAsync(W.PP2Manager, p1, "shifts:1:1")).Should().Be(404);
        StatusOf(await GetAAsync(W.PP2Manager, p1, "shifts:4:3")).Should().Be(404, "Project 1's note is no row of Project 2's calendar");
    }

    [Fact]
    public async Task AnUnknownId_Is404_AndSoIsAnIdOfNoCalendar()
    {
        M1Note();
        var unkeyed = Seed(molecule: null, jobType: null, tab: null);   // a legacy row the molecule backfill could not key

        StatusOf(await GetAAsync(W.PEmployee, 99999, "shifts:1:1")).Should().Be(404);
        StatusOf(await GetAAsync(W.PEmployee, unkeyed, "shifts:1:1")).Should().Be(404);
        StatusOf(await GetAAsync(W.Owner, unkeyed, "shifts:6:tech")).Should().Be(404);
    }

    [Theory]
    [InlineData("chores:1")]
    [InlineData("onduty:1")]
    [InlineData("overview:1")]
    public async Task ADayNote_IsNoDetailOfAnotherKindOfCalendar(string scope)
    {
        var id = M1Note();

        StatusOf(await GetAAsync(W.PEmployee, id, scope)).Should().Be(404);
    }

    [Fact]
    public async Task ANote_OfACalendarThatDoesNotExist_Is404()
    {
        var id = M1Note();

        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:9999:1")).Should().Be(404);
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:9999")).Should().Be(404);
        StatusOf(await GetAAsync(W.PEmployee, id, "shifts:1:1:tab9999")).Should().Be(404);
    }

    // ---- the dispatch: C (LEG-02: LegacyNoteTypeCEndpointTests) answers 404 for an id that is not an overview note ---------------------

    [Theory]
    [InlineData("C")]
    public async Task TypeC_Answers404_ForADayNotesId_OrAnUnknownId_WhateverTheScope(string type)
    {
        var id = M1Note();

        StatusOf(await GetAsync(W.PEmployee, Q(type, id, "shifts:1:1"))).Should().Be(404);
        StatusOf(await GetAsync(W.PEmployee, Q(type, 1, "overview:1"))).Should().Be(404);
        StatusOf(await GetAsync(W.PEmployee, Q(type, id, "shifts:2:1"))).Should().Be(404);
    }

    [Theory]
    [InlineData("B")]
    [InlineData("C")]
    public async Task TheTypesOfTheNextTasks_AreStillShapeChecked(string type)
    {
        AnnotationEndpointHarness.ShouldBeBadRequest(await GetAsync(W.PEmployee, Q(type, 0, "shifts:1:1")), "INVALID_REQUEST");
        AnnotationEndpointHarness.ShouldBeBadRequest(await GetAsync(W.PEmployee, Q(type, 1, "nope")), "INVALID_SCOPE");
        (await _h.AnonymousAsync(null, Q(type, 1, "shifts:1:1"), Make, m => m.OnGetAsync())).Should().BeOfType<UnauthorizedResult>();
    }

    // ---- the action offered: exactly what DeleteDayNote would answer -----------------------------------------------------------------

    private async Task<int> DeleteStatusAsync(int actor, int noteId)
    {
        using var caller = World.As(actor);
        caller.Http.Request.Method = "POST";
        caller.Http.Request.ContentType = "application/json";
        caller.Http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { noteId })));
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var page = new DeleteDayNoteModel(caller.Db, new CalendarDayNoteService(caller.Db), Mock.Of<IAuditLogService>(),
            caller.Grants, Mock.Of<ICalendarNotificationService>(), caller.Tenant, NullLogger<DeleteDayNoteModel>.Instance,
            localizer.Object)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        return StatusOf(await page.OnPostAsync());
    }

    public static TheoryData<int> Personas => new()
    {
        W.PEmployee, W.PLead, W.PBRDirector, W.PMoleculeAdmin, W.PAssigner, W.PTrainee, W.PGroupUser, W.PMil, W.PTemplateless,
        W.POnDutyManager, W.POwner, W.POtherMoleculeAdmin, W.POtherDeskDirector, W.PP2Manager, W.PSiblingAssigner,
        W.PTechAdmin, W.PTechEmployee, W.Owner, W.Employee, W.Lead
    };

    [Theory]
    [MemberData(nameof(Personas))]
    public async Task TheOfferedDelete_IsWhatDeleteDayNoteWouldAnswer_ForEveryPersona(int persona)
    {
        // one note by someone else, one the persona wrote, on Molecule 1 / Alhut (the calendar the day-note endpoints key by)
        var others = M1Note(author: W.Alice, text: "someone else's");
        var own = M1Note(author: persona, text: "my own");

        foreach (var (noteId, label) in new[] { (others, "another author's note"), (own, "their own note") })
        {
            var detail = await GetAAsync(persona, noteId, "shifts:1:1");
            var deleted = await DeleteStatusAsync(persona, noteId);   // removes the note when allowed: read first

            if (StatusOf(detail) == 404)
            {
                deleted.Should().NotBe(200, $"{label}: a caller who cannot open the calendar is refused by DeleteDayNote too");
                continue;
            }

            StatusOf(detail).Should().Be(200, label);
            var offered = BodyOf(detail).GetProperty("actions").GetProperty("canDelete").GetBoolean();
            offered.Should().Be(deleted == 200, $"{label}: the offered delete must equal DeleteDayNote's verdict (it answered {deleted})");
        }
    }

    [Fact]
    public async Task TheOfferedDelete_FollowsAuthorOrAssignTier()
    {
        var byAlice = M1Note(author: W.Alice);

        // a plain employee is Alice's colleague, not Alice; the Lead template holds AssignShifts for the molecule (the
        // Assigner template, despite its name, does not hold the unified AssignShifts grant)
        BodyOf(await GetAAsync(W.PEmployee, byAlice, "shifts:1:1")).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeFalse("a notes-only employee may delete only their own note");
        BodyOf(await GetAAsync(W.PLead, byAlice, "shifts:1:1")).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeTrue("a holder of AssignShifts for the calendar may delete any note on it");

        var mine = M1Note(author: W.PEmployee);
        BodyOf(await GetAAsync(W.PEmployee, mine, "shifts:1:1")).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeTrue("the author may delete their own note");
    }

    [Fact]
    public async Task AnOrphanedNote_IsDeletableOnlyByAHolderOfAssignShifts()
    {
        var orphan = M1Note(author: null);

        BodyOf(await GetAAsync(W.PEmployee, orphan, "shifts:1:1")).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeFalse("a null author satisfies nobody's ownership claim");
        BodyOf(await GetAAsync(W.PLead, orphan, "shifts:1:1")).GetProperty("actions").GetProperty("canDelete").GetBoolean()
            .Should().BeTrue();
    }
}
