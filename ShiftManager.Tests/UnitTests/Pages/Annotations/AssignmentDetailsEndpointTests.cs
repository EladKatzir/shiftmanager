using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// EVT-04: <c>GET /Api/Calendar/Annotations/AssignmentDetails?type=shift|chore|duty&amp;scope=&amp;id=</c> (or
/// <c>&amp;user=&amp;date=</c> for an overlay chip that has no id of its own) answers the read-only details of one chip.
///
/// <para>Order of the checks, which is also what keeps the endpoint free of an existence oracle: switch off → 404
/// (even for a malformed request); the user from the principal (401); the request's own shape — the scope's spelling,
/// the type, the id or (user, date) — every check that does not look at stored data → 400; then the calendar
/// (<see cref="ICalendarScopeResolver"/>: not viewable, another Project, nonexistent → the same 404); then the chip
/// itself (not displayed on that level → the same 404), and finally the authorizer's read rule per item.</para>
///
/// <para>Real SQLite over <see cref="CalendarAnnotationWorld"/>: the real tenant resolver, grant service, scope
/// resolver, anchor validator and details service run per request; only the switch is a fake — and, where a test must
/// prove the service is NOT reached, a strict mock of the service.</para>
/// </summary>
public sealed class AssignmentDetailsEndpointTests : IDisposable
{
    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    // ---- harness ---------------------------------------------------------------------------------------------------

    private static IStringLocalizer<SharedResources> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer.Object;
    }

    private static AssignmentDetailsService RealService(W.Caller caller)
    {
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        return new AssignmentDetailsService(caller.Db, W.Validator(caller.Db), caller.Tenant, names.Object, Localizer());
    }

    private static AssignmentDetailsModel Model(W.Caller caller, bool switchOn = true,
        IAssignmentDetailsService? service = null, ICalendarAnnotationAuthorizer? authorizer = null)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        return new AssignmentDetailsModel(
            feature.Object,
            W.Resolver(caller),
            authorizer ?? W.Authorizer(caller),
            service ?? RealService(caller),
            NullLogger<AssignmentDetailsModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
    }

    /// <summary>A service that fails the test if it is asked anything: the checks before it must have refused.</summary>
    private static IAssignmentDetailsService NeverReached() =>
        new Mock<IAssignmentDetailsService>(MockBehavior.Strict).Object;

    private async Task<IActionResult> GetAsync(int actor, string? type, string? scope, string? id = null,
        string? user = null, string? date = null, bool switchOn = true, IAssignmentDetailsService? service = null,
        ICalendarAnnotationAuthorizer? authorizer = null)
    {
        using var caller = _world.As(actor);
        return await Model(caller, switchOn, service, authorizer).OnGetAsync(type, scope, id, user, date);
    }

    private static int StatusOf(IActionResult result) => result switch
    {
        NotFoundResult => 404,
        UnauthorizedResult => 401,
        JsonResult json => json.StatusCode ?? 200,
        StatusCodeResult status => status.StatusCode,
        _ => throw new InvalidOperationException($"Unexpected result {result.GetType().Name}")
    };

    private static string? ErrorOf(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        var element = JsonSerializer.SerializeToElement(json.Value);
        return element.TryGetProperty("error", out var error) ? error.GetString() : null;
    }

    private static JsonElement BodyOf(IActionResult result) =>
        JsonSerializer.SerializeToElement(result.Should().BeOfType<JsonResult>().Subject.Value);

    private int ShiftOf(int userId, int shiftTypeId, DateOnly date) =>
        _world.Db.ShiftAssignments
            .Where(a => a.UserId == userId && a.ShiftInstance.ShiftTypeId == shiftTypeId
                && a.ShiftInstance.WorkDate == date)
            .Select(a => a.Id)
            .Single();

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    private int Chore(int userId, string title, string? notes, int? molecule = W.Molecule1, TimeOnly? start = null)
    {
        var chore = new Chore
        {
            CompanyId = W.HomeDeskOf(userId), MoleculeId = molecule, UserId = userId, Date = W.D, Title = title,
            Notes = notes, StartTime = start, CreatedBy = W.Owner, CreatedAt = DateTime.UtcNow
        };
        _world.Db.Chores.Add(chore);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return chore.Id;
    }

    private int Duty(int userId, int type, string? notes)
    {
        var duty = new OnDuty { UserId = userId, Date = W.D, Type = (OnDutyType)type, Notes = notes, CreatedBy = W.Owner };
        _world.Db.OnDuties.Add(duty);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return duty.Id;
    }

    private void SetNote(int assignmentId, string? note)
    {
        _world.Db.ShiftAssignments.Single(a => a.Id == assignmentId).Note = note;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    // ---- the switch ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhileTheSwitchIsOff_EverythingIs404_EvenAMalformedRequest_AndTheServiceIsNeverReached()
    {
        var id = Id(ShiftOf(W.Bob, W.AlhutMorning, W.D));

        StatusOf(await GetAsync(W.Employee, "shift", "shifts:1:1", id, switchOn: false, service: NeverReached())).Should().Be(404);
        StatusOf(await GetAsync(W.Employee, "chore", "chores:1", id, switchOn: false, service: NeverReached())).Should().Be(404);
        StatusOf(await GetAsync(W.Employee, "nonsense", "not a scope", "x", switchOn: false, service: NeverReached())).Should().Be(404);
        StatusOf(await GetAsync(W.Employee, null, null, switchOn: false, service: NeverReached())).Should().Be(404);
    }

    [Fact]
    public async Task TheSwitchIsTurnedOnAgain_AndTheSameRequestAnswers()
    {
        var id = Id(ShiftOf(W.Bob, W.AlhutMorning, W.D));

        StatusOf(await GetAsync(W.Employee, "shift", "shifts:1:1", id, switchOn: false)).Should().Be(404);
        StatusOf(await GetAsync(W.Employee, "shift", "shifts:1:1", id, switchOn: true)).Should().Be(200);
    }

    // ---- who is asking ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    public async Task WithoutAUserInThePrincipal_Is401(string? claim)
    {
        using var caller = _world.As(W.Employee);
        caller.Http.User = claim is null
            ? new ClaimsPrincipal(new ClaimsIdentity("test"))
            : new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, claim) }, "test"));

        var result = await Model(caller, service: NeverReached()).OnGetAsync("shift", "shifts:1:1", "1", null, null);

        StatusOf(result).Should().Be(401);
    }

    // ---- the request's own shape: 400 before any lookup --------------------------------------------------------------

    public static TheoryData<string?, string?, string?, string?, string?, string> MalformedRequests => new()
    {
        // the scope
        { "shift", null, "1", null, null, "INVALID_SCOPE" },
        { "shift", "", "1", null, null, "INVALID_SCOPE" },
        { "shift", "shifts:1", "1", null, null, "INVALID_SCOPE" },
        { "shift", "shifts:01:1", "1", null, null, "INVALID_SCOPE" },
        { "shift", "shifts:1:1 ", "1", null, null, "INVALID_SCOPE" },
        { "shift", "SHIFTS:1:1", "1", null, null, "INVALID_SCOPE" },
        { "shift", "overview:0", "1", null, null, "INVALID_SCOPE" },
        { "shift", "team:1", "1", null, null, "INVALID_SCOPE" },
        // the type
        { null, "shifts:1:1", "1", null, null, "INVALID_REQUEST" },
        { "", "shifts:1:1", "1", null, null, "INVALID_REQUEST" },
        { "Shift", "shifts:1:1", "1", null, null, "INVALID_REQUEST" },
        { "note", "shifts:1:1", "1", null, null, "INVALID_REQUEST" },
        // the selector: neither, both, a bad id, a half pair, a bad date
        { "shift", "shifts:1:1", null, null, null, "INVALID_REQUEST" },
        { "shift", "shifts:1:1", "1", "20", "2026-12-13", "INVALID_REQUEST" },
        { "shift", "shifts:1:1", "0", null, null, "INVALID_REQUEST" },
        { "shift", "shifts:1:1", "-1", null, null, "INVALID_REQUEST" },
        { "shift", "shifts:1:1", "abc", null, null, "INVALID_REQUEST" },
        { "shift", "shifts:1:1", "1.5", null, null, "INVALID_REQUEST" },
        { "shift", "shifts:1:1", " 1", null, null, "INVALID_REQUEST" },
        { "shift", "shifts:1:1", "99999999999", null, null, "INVALID_REQUEST" },
        { "shift", "shifts:1:1", "", null, null, "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "20", null, "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, null, "2026-12-13", "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "0", "2026-12-13", "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "x", "2026-12-13", "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "20", "2026-12-32", "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "20", "13/12/2026", "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "20", "2026-1-5", "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "20", "20261213", "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "20", "2026-12-13T00:00:00", "INVALID_REQUEST" },
        { "chore", "shifts:1:1", null, "20", "", "INVALID_REQUEST" },
        // only ASCII digits spell a date
        { "chore", "shifts:1:1", null, "20", "٢٠٢٦-١٢-١٣", "INVALID_REQUEST" },
    };

    [Theory]
    [MemberData(nameof(MalformedRequests))]
    public async Task AMalformedRequest_Is400_WithItsCode_AndTheServiceIsNeverReached(string? type, string? scope,
        string? id, string? user, string? date, string error)
    {
        var result = await GetAsync(W.Employee, type, scope, id, user, date, service: NeverReached());

        StatusOf(result).Should().Be(400);
        ErrorOf(result).Should().Be(error);
    }

    // ---- the calendar: the same 404 for "not yours", "another Project" and "does not exist" ------------------------------

    [Theory]
    [InlineData(W.P2User, "shifts:1:1")]     // a Project 2 caller probing Project 1
    [InlineData(W.P2User, "chores:1")]
    [InlineData(W.P2User, "onduty:1")]
    [InlineData(W.Owner, "shifts:4:3")]      // an Owner probing Project 2 (annotations stay Project-isolated)
    [InlineData(W.Owner, "chores:4")]
    [InlineData(W.Employee, "shifts:99:1")]  // nonexistent
    [InlineData(W.Employee, "chores:99")]
    [InlineData(W.Employee, "onduty:99")]
    [InlineData(W.Employee, "shifts:1:99")]  // a job type the molecule does not resolve
    [InlineData(W.Employee, "shifts:2:1")]   // another molecule the caller has no view of
    [InlineData(W.Employee, "shifts:1:1:tab9")]
    public async Task ANotViewableOrNonexistentCalendar_Is404_AndTheServiceIsNeverReached(int actor, string scope)
    {
        foreach (var type in new[] { "shift", "chore", "duty" })
        {
            StatusOf(await GetAsync(actor, type, scope, "1", service: NeverReached())).Should().Be(404);
            StatusOf(await GetAsync(actor, type, scope, user: "20", date: "2026-12-13", service: NeverReached())).Should().Be(404);
        }
    }

    [Fact]
    public async Task AnOtherProjectsAssignment_IsTheSame404_WhateverTheCaller()
    {
        _world.AddAssignment(W.P2Shift, W.D, W.Desk4, W.Pat);
        var id = Id(ShiftOf(W.Pat, W.P2Shift, W.D));

        // On a Project 1 calendar the row is not displayed; on its own Project's calendar a Project 1 caller is refused.
        StatusOf(await GetAsync(W.Employee, "shift", "shifts:1:1", id)).Should().Be(404);
        StatusOf(await GetAsync(W.Owner, "shift", "shifts:1:1", id)).Should().Be(404);
        StatusOf(await GetAsync(W.Owner, "shift", "shifts:4:3", id)).Should().Be(404);
        StatusOf(await GetAsync(W.P2User, "shift", "shifts:4:3", id)).Should().Be(200, "the Project 2 user's own calendar");
    }

    // ---- the chip: displayed on that level ---------------------------------------------------------------------------

    [Fact]
    public async Task AShiftThatIsNotDisplayedOnTheLevel_Is404()
    {
        var evening = Id(ShiftOf(W.Frank, W.AlhutEvening, W.D));
        var morning = Id(ShiftOf(W.Bob, W.AlhutMorning, W.D));

        StatusOf(await GetAsync(W.Employee, "shift", "shifts:1:1:tab1", evening)).Should().Be(404);  // not on Geo
        StatusOf(await GetAsync(W.Employee, "shift", "shifts:1:2", morning)).Should().Be(404);        // the Text calendar
        StatusOf(await GetAsync(W.Employee, "shift", "chores:1", morning)).Should().Be(404);
        StatusOf(await GetAsync(W.Employee, "shift", "shifts:1:1", evening)).Should().Be(200);
        StatusOf(await GetAsync(W.Employee, "shift", "shifts:1:1:tab2", evening)).Should().Be(200);
    }

    [Fact]
    public async Task AChoreOfAnotherMolecule_Is404_OnTheChoresCalendar()
    {
        var other = Id(Chore(W.Dan, "m2 chore", "x", molecule: W.Molecule2));
        var own = Id(Chore(W.Alice, "own chore", "x"));

        StatusOf(await GetAsync(W.Employee, "chore", "chores:1", other)).Should().Be(404);
        StatusOf(await GetAsync(W.Employee, "chore", "chores:1", own)).Should().Be(200);
    }

    [Fact]
    public async Task ADutyOfAnotherArea_Is404_OnTheOnDutyCalendar()
    {
        var other = Id(Duty(W.OnCallEditor, 0, "x"));  // Desk7: Area 2
        var own = Id(Duty(W.Alice, 0, "x"));

        StatusOf(await GetAsync(W.Employee, "duty", "onduty:1", other)).Should().Be(404);
        StatusOf(await GetAsync(W.Employee, "duty", "onduty:1", own)).Should().Be(200);
    }

    // ---- what is returned --------------------------------------------------------------------------------------------

    [Fact]
    public async Task AShift_ReturnsItsFacts_AndTheNoteVerbatim_AsTextNeverAsMarkup()
    {
        const string note = "<img src=x onerror=alert(1)> & \"q\" 'a'\nשורה";
        var assignment = ShiftOf(W.Bob, W.AlhutMorning, W.D);
        SetNote(assignment, note);

        using var caller = _world.As(W.Employee);
        var result = await Model(caller).OnGetAsync("shift", "shifts:1:1", Id(assignment), null, null);

        StatusOf(result).Should().Be(200);
        var body = BodyOf(result);
        body.GetProperty("type").GetString().Should().Be("shift");
        var item = body.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("type").GetString().Should().Be("shift");
        item.GetProperty("id").GetInt32().Should().Be(assignment);
        item.GetProperty("title").GetString().Should().Be("FND_ALHUT_MORNING");
        item.GetProperty("typeName").ValueKind.Should().Be(JsonValueKind.Null);
        item.GetProperty("date").GetString().Should().Be("2026-12-13");
        item.GetProperty("startTime").GetString().Should().Be("07:00");
        item.GetProperty("endTime").GetString().Should().Be("15:00");
        item.GetProperty("assignee").GetString().Should().Be("User 21");
        item.GetProperty("trainee").ValueKind.Should().Be(JsonValueKind.Null);
        item.GetProperty("note").GetString().Should().Be(note);
        caller.Http.Response.Headers.CacheControl.ToString().Should().Contain("no-store",
            "the details are one caller's view of private data");
    }

    [Fact]
    public async Task AChore_ReturnsItsNotes_ByIdOnChores_AndByUserAndDateOnShifts()
    {
        var chore = Chore(W.Alice, "Mop", "<b>keys</b> & mop", start: new TimeOnly(9, 30));

        var byId = BodyOf(await GetAsync(W.Employee, "chore", "chores:1", Id(chore)));
        var overlay = BodyOf(await GetAsync(W.Employee, "chore", "shifts:1:1", user: Id(W.Alice), date: "2026-12-13"));

        foreach (var body in new[] { byId, overlay })
        {
            var item = body.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
            item.GetProperty("id").GetInt32().Should().Be(chore);
            item.GetProperty("title").GetString().Should().Be("Mop");
            item.GetProperty("startTime").GetString().Should().Be("09:30");
            item.GetProperty("endTime").ValueKind.Should().Be(JsonValueKind.Null);
            item.GetProperty("assignee").GetString().Should().Be("User 20");
            item.GetProperty("note").GetString().Should().Be("<b>keys</b> & mop");
        }
    }

    [Fact]
    public async Task ADuty_ReturnsItsNotesAsPlainText()
    {
        var duty = Duty(W.Alice, 5, "line 1\n<i>line</i> 2 & \"3\"");

        var body = BodyOf(await GetAsync(W.Employee, "duty", "onduty:1", Id(duty)));

        var item = body.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("type").GetString().Should().Be("duty");
        item.GetProperty("title").GetString().Should().Be("Katzin");
        item.GetProperty("startTime").ValueKind.Should().Be(JsonValueKind.Null);
        item.GetProperty("note").GetString().Should().Be("line 1\n<i>line</i> 2 & \"3\"");
    }

    [Fact]
    public async Task SeveralChipsOfOneCell_AreReturnedTogether_InOrder()
    {
        Chore(W.Alice, "Late", "second", start: new TimeOnly(15, 0));
        Chore(W.Alice, "Early", "first", start: new TimeOnly(8, 0));

        var body = BodyOf(await GetAsync(W.Employee, "chore", "shifts:1:1", user: Id(W.Alice), date: "2026-12-13"));

        body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString())
            .Should().Equal("Early", "Late");
    }

    [Fact]
    public async Task ADateIsReadWithTheInvariantCulture_WhateverTheRequestsCulture()
    {
        // The parse is what is under test, so the service is a spy: AppDbContext's own DateOnly converter formats with
        // the current culture (a pre-existing property of the data layer, harmless for the app's he-IL / en-US
        // Gregorian cultures), which would turn a Hijri-calendar request into a different row and hide this.
        var service = new Mock<IAssignmentDetailsService>();
        service
            .Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<DateOnly?>(), It.IsAny<CalendarContext>()))
            .ReturnsAsync(AssignmentDetailsResult.NotFound);
        var saved = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ar-SA");

            StatusOf(await GetAsync(W.Employee, "chore", "shifts:1:1", user: Id(W.Alice), date: "2026-12-13", service: service.Object))
                .Should().Be(404, "the spy answers not found");
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = saved;
        }

        service.Verify(s => s.GetAsync("chore", null, W.Alice, new DateOnly(2026, 12, 13), It.IsAny<CalendarContext>()), Times.Once);
    }

    // ---- the authorizer's read rule ----------------------------------------------------------------------------------

    [Fact]
    public async Task EveryItemIsFilteredThroughTheAuthorizersReadRule_AndNoneLeftIs404()
    {
        var id = Id(ShiftOf(W.Bob, W.AlhutMorning, W.D));
        var authorizer = new Mock<ICalendarAnnotationAuthorizer>();
        authorizer
            .Setup(a => a.GetPermissionsAsync(It.IsAny<CalendarContext>(), W.Employee))
            .ReturnsAsync(CalendarAnnotationPermissions.None(W.Employee));

        var result = await GetAsync(W.Employee, "shift", "shifts:1:1", id, authorizer: authorizer.Object);

        StatusOf(result).Should().Be(404, "the service found the chip, but the caller may not read its cell");
        authorizer.Verify(a => a.GetPermissionsAsync(
            It.Is<CalendarContext>(c => c.CanView && c.Ref!.ScopeKey == "shifts:1:1"), W.Employee), Times.Once);
    }

    // ---- the page itself ---------------------------------------------------------------------------------------------

    [Fact]
    public void TheEndpoint_IsGetOnly_Authorized_AndOutsideTheAntiforgeryCheck()
    {
        var type = typeof(AssignmentDetailsModel);

        type.GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull("an anonymous caller must never reach it");
        type.GetCustomAttribute<Microsoft.AspNetCore.Mvc.IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull(
            "a GET carries no token; nothing here writes");
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(m => m.Name)
            .Where(n => n.StartsWith("OnPost", StringComparison.Ordinal) || n.StartsWith("OnPut", StringComparison.Ordinal)
                || n.StartsWith("OnDelete", StringComparison.Ordinal) || n.StartsWith("OnPatch", StringComparison.Ordinal))
            .Should().BeEmpty("the details are read-only");
        type.GetMethod("OnGetAsync").Should().NotBeNull();
    }
}
