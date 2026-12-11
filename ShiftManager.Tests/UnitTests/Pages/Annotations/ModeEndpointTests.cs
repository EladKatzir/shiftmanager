using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models.Annotations;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// FND-06: <c>POST /Api/Calendar/Annotations/Mode</c> with <c>{ scope, mode }</c> stores the caller's interaction mode
/// under the NORMALIZED key (a <c>:tab{id}</c> scope collapses to its calendar — PDR-13) and answers 204.
///
/// <para>Order of the checks, which is also what keeps the endpoint free of an existence oracle: switch off → 404;
/// the user from the principal (401); the body, the scope's spelling, the mode's wire name and whether the calendar
/// offers the mode — every check that does not look at stored data → 400; only then viewability → 404.
/// Viewing: an annotation calendar goes through the Project-bounded resolver of FND-01; <c>team:{desk}</c> follows the
/// Team page's own picker rule (the caller's shift-visible desks plus the active desk).</para>
///
/// <para>Real SQLite over <see cref="CalendarAnnotationWorld"/>: the real tenant resolver, grant service, scope
/// resolver and preference service run per request; only the switch is a fake.</para>
/// </summary>
public sealed class ModeEndpointTests : IDisposable
{
    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    // ---- harness ---------------------------------------------------------------------------------------------------

    private static ModeModel Model(W.Caller caller, string body, bool switchOn)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        caller.Http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        caller.Http.Request.ContentType = "application/json";
        return new ModeModel(
            feature.Object,
            W.Resolver(caller),
            caller.Grants,
            caller.Tenant,
            new CalendarModePreferenceService(caller.Db, TimeProvider.System),
            NullLogger<ModeModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
    }

    private async Task<IActionResult> PostAsync(int userId, string body, bool switchOn = true, int? switchedDesk = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        return await Model(caller, body, switchOn).OnPostAsync();
    }

    private Task<IActionResult> PostAsync(int userId, string scope, string wireMode, bool switchOn = true, int? switchedDesk = null) =>
        PostAsync(userId, Json(scope, wireMode), switchOn, switchedDesk);

    private static string Json(string scope, string wireMode) =>
        JsonSerializer.Serialize(new { scope, mode = wireMode });

    private async Task<List<(int UserId, string Key, CalendarInteractionMode Mode)>> StoredAsync()
    {
        _world.Db.ChangeTracker.Clear();
        var rows = await _world.Db.UserCalendarModePreferences.AsNoTracking()
            .OrderBy(p => p.UserId).ThenBy(p => p.CalendarKey).ToListAsync();
        return rows.Select(p => (p.UserId, p.CalendarKey, p.Mode)).ToList();
    }

    private async Task<CalendarInteractionMode> ModeOfAsync(int userId, string key)
    {
        using var caller = _world.As(userId);
        return await new CalendarModePreferenceService(caller.Db, TimeProvider.System).GetAsync(userId, key);
    }

    private static int StatusOf(IActionResult result) => result switch
    {
        NoContentResult => 204,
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

    private async Task ShouldBeBadRequestAsync(IActionResult result, string error)
    {
        StatusOf(result).Should().Be(400);
        ErrorOf(result).Should().Be(error);
        (await StoredAsync()).Should().BeEmpty("a refused request stores nothing");
    }

    // ---- the switch ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhileTheSwitchIsOff_EverythingIs404_AndNothingIsStored()
    {
        StatusOf(await PostAsync(W.Employee, "shifts:1:1", "freeText", switchOn: false)).Should().Be(404);
        StatusOf(await PostAsync(W.Employee, "team:1", "quickEntry", switchOn: false)).Should().Be(404);
        // a malformed request is 404 too: the switch is not an oracle for anything but itself
        StatusOf(await PostAsync(W.Employee, "{not json", switchOn: false)).Should().Be(404);
        StatusOf(await PostAsync(W.Employee, "shifts:2:1", "turbo", switchOn: false)).Should().Be(404);

        (await StoredAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task TheSwitchIsTurnedOnAgain_AndTheSameRequestIsStored()
    {
        StatusOf(await PostAsync(W.Employee, "shifts:1:1", "freeText", switchOn: false)).Should().Be(404);
        StatusOf(await PostAsync(W.Employee, "shifts:1:1", "freeText", switchOn: true)).Should().Be(204);

        (await StoredAsync()).Should().Equal((W.Employee, "shifts:1:1", CalendarInteractionMode.FreeText));
    }

    [Fact]
    public void AGet_IsNotAFeature()
    {
        using var caller = _world.As(W.Employee);

        Model(caller, "", switchOn: true).OnGet().Should().BeOfType<NotFoundResult>();
    }

    [Fact]
    public void TheEndpoint_IsAuthorized_AndSkipsAntiforgery_LikeEveryInternalCalendarApi()
    {
        // The CSRF barrier of /Api/Calendar is the X-Requested-With check of ApiAuthenticationMiddleware; the page itself
        // needs [Authorize] (cookie auth) and [IgnoreAntiforgeryToken] (JSON from fetch carries no antiforgery token).
        typeof(ModeModel).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(ModeModel).GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>().Should().NotBeNull();
    }

    [Fact]
    public void TheBodyIsTiny_SoTheRequestSizeIsCapped()
    {
        // { scope, mode } is under 150 bytes (the longest scope key is 42 characters); nothing needs more than a few KB.
        typeof(ModeModel).GetCustomAttribute<RequestSizeLimitAttribute>().Should().NotBeNull();
        ModeModel.MaxBodyBytes.Should().BeInRange(1024, 8192);
    }

    // ---- viewable scopes -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Employee, "shifts:1:1", "freeText", "shifts:1:1")]
    [InlineData(W.Employee, "shifts:1:1", "quickEntry", "shifts:1:1")]
    [InlineData(W.Employee, "shifts:1:1", "regular", "shifts:1:1")]
    [InlineData(W.Employee, "shifts:1:1:tab1", "freeText", "shifts:1:1")]      // a tab scope collapses to its calendar
    [InlineData(W.Employee, "shifts:1:2:tab4", "quickEntry", "shifts:1:2")]
    [InlineData(W.Employee, "shifts:1:1:tab3", "freeText", "shifts:1:1")]      // an inactive tab is readable, so viewable
    [InlineData(W.Employee, "chores:1", "quickEntry", "chores:1")]
    [InlineData(W.Employee, "onduty:1", "freeText", "onduty:1")]
    [InlineData(W.Employee, "overview:1", "freeText", "overview:1")]
    [InlineData(W.Owner, "shifts:6:tech:tab5", "freeText", "shifts:6:tech")]
    [InlineData(W.Owner, "shifts:6:tech", "quickEntry", "shifts:6:tech")]
    [InlineData(W.Lead, "overview:2", "quickEntry", "overview:2")]            // a Team-visible desk's Overview is viewable (read-only)
    public async Task AViewableScope_IsStoredUnderItsNormalizedKey_And204(int userId, string scope, string mode, string expectedKey)
    {
        var result = await PostAsync(userId, scope, mode);

        result.Should().BeOfType<NoContentResult>();
        var expectedMode = CalendarModePreferenceService.TryParseWireName(mode, out var parsed) ? parsed : throw new InvalidOperationException();
        (await StoredAsync()).Should().Equal((userId, expectedKey, expectedMode));
    }

    [Fact]
    public async Task FreeTextOnAll_ReadsBackOnAllEveryTabAndByPerson_AndAnotherJobTypeStaysRegular()
    {
        // Happy path of FND-06 (AC 2, PDR-13): set Free Text on a tab, read it on All, on another tab and (By Person
        // shares the calendar) — the sibling job type is its own calendar.
        StatusOf(await PostAsync(W.Employee, "shifts:1:1:tab1", "freeText")).Should().Be(204);

        (await ModeOfAsync(W.Employee, "shifts:1:1")).Should().Be(CalendarInteractionMode.FreeText);
        (await ModeOfAsync(W.Employee, "shifts:1:1:tab2")).Should().Be(CalendarInteractionMode.FreeText);
        (await ModeOfAsync(W.Employee, "shifts:1:1:tab3")).Should().Be(CalendarInteractionMode.FreeText);
        (await ModeOfAsync(W.Employee, "shifts:1:2")).Should().Be(CalendarInteractionMode.Regular);
        (await ModeOfAsync(W.Employee, "chores:1")).Should().Be(CalendarInteractionMode.Regular);
    }

    [Fact]
    public async Task ASecondSet_ReplacesTheFirst_LastWriteWins()
    {
        StatusOf(await PostAsync(W.Employee, "chores:1", "freeText")).Should().Be(204);
        StatusOf(await PostAsync(W.Employee, "chores:1", "quickEntry")).Should().Be(204);
        StatusOf(await PostAsync(W.Employee, "chores:1", "regular")).Should().Be(204);

        (await StoredAsync()).Should().Equal((W.Employee, "chores:1", CalendarInteractionMode.Regular));
    }

    [Fact]
    public async Task TheUserIsTheCaller_NeverTheBody()
    {
        // The body names another user (the way a forged request would); the row belongs to the authenticated caller.
        var body = $$"""{"scope":"chores:1","mode":"freeText","userId":{{W.Bob}},"UserId":{{W.Bob}}}""";

        StatusOf(await PostAsync(W.Employee, body)).Should().Be(204);

        (await StoredAsync()).Should().Equal((W.Employee, "chores:1", CalendarInteractionMode.FreeText));
    }

    [Fact]
    public async Task TwoUsers_AreIsolated()
    {
        StatusOf(await PostAsync(W.Employee, "overview:1", "freeText")).Should().Be(204);
        StatusOf(await PostAsync(W.Lead, "overview:1", "quickEntry")).Should().Be(204);

        (await ModeOfAsync(W.Employee, "overview:1")).Should().Be(CalendarInteractionMode.FreeText);
        (await ModeOfAsync(W.Lead, "overview:1")).Should().Be(CalendarInteractionMode.QuickEntry);
        (await ModeOfAsync(W.Owner, "overview:1")).Should().Be(CalendarInteractionMode.Regular);
    }

    [Fact]
    public async Task APropertyNameInAnotherCase_IsStillRead()
    {
        // Like the other internal calendar endpoints, property names are case-insensitive; the mode VALUE is exact.
        StatusOf(await PostAsync(W.Employee, """{"Scope":"chores:1","MODE":"quickEntry"}""")).Should().Be(204);

        (await StoredAsync()).Should().Equal((W.Employee, "chores:1", CalendarInteractionMode.QuickEntry));
    }

    // ---- not viewable → 404 ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Employee, "shifts:2:1")]         // another molecule, no ViewShifts there
    [InlineData(W.Employee, "shifts:6:tech")]
    [InlineData(W.Employee, "shifts:99:1")]        // no such molecule
    [InlineData(W.Employee, "shifts:1:3")]         // a job type the molecule cannot resolve
    [InlineData(W.Employee, "shifts:1:1:tab99")]   // no such tab
    [InlineData(W.Employee, "shifts:1:1:tab4")]    // a tab of another calendar (Text)
    [InlineData(W.Employee, "chores:2")]
    [InlineData(W.Employee, "onduty:2")]
    [InlineData(W.Employee, "overview:2")]         // another desk the caller cannot open on Team
    [InlineData(W.Employee, "overview:99")]
    [InlineData(W.Owner, "shifts:4:3")]            // Project 2, even for an Owner holding Project-scoped grants there
    [InlineData(W.Owner, "chores:4")]
    [InlineData(W.Owner, "onduty:3")]
    [InlineData(W.Owner, "overview:4")]
    [InlineData(W.P2User, "shifts:1:1")]           // Project 1 for a Project 2 user
    [InlineData(W.P2User, "overview:1")]
    public async Task ANonViewableCalendar_Is404_AndStoresNothing(int userId, string scope)
    {
        StatusOf(await PostAsync(userId, scope, "freeText")).Should().Be(404);
        StatusOf(await PostAsync(userId, scope, "regular")).Should().Be(404);

        (await StoredAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task TheDeskIsTheActiveOne_NotTheHomeOne()
    {
        // MultiDesk (home Desk1, member of Desk7) switched to Desk7: their calendars are Desk7's.
        StatusOf(await PostAsync(W.MultiDesk, "overview:7", "freeText", switchedDesk: W.Desk7)).Should().Be(204);
        StatusOf(await PostAsync(W.MultiDesk, "overview:1", "freeText", switchedDesk: W.Desk7)).Should().Be(404);

        (await StoredAsync()).Should().Equal((W.MultiDesk, "overview:7", CalendarInteractionMode.FreeText));
    }

    // ---- Team ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("regular")]
    [InlineData("quickEntry")]
    public async Task Team_StoresRegularAndQuickEntry_UnderTheModeOnlyKey(string mode)
    {
        StatusOf(await PostAsync(W.Employee, "team:1", mode)).Should().Be(204);

        var expected = mode == "regular" ? CalendarInteractionMode.Regular : CalendarInteractionMode.QuickEntry;
        (await StoredAsync()).Should().Equal((W.Employee, "team:1", expected));
        (await ModeOfAsync(W.Employee, "overview:1")).Should().Be(CalendarInteractionMode.Regular, "Team's key is its own");
    }

    [Theory]
    [InlineData(W.Employee, "team:1")]      // no grant: the active desk is always on the picker
    [InlineData(W.Lead, "team:1")]          // active desk
    [InlineData(W.Lead, "team:2")]          // ViewAllShifts at Molecule 1 reaches Desk2
    [InlineData(W.Owner, "team:1")]
    [InlineData(W.Owner, "team:4")]         // the picker offers it (Project-scoped ViewShifts there): a mode flag has no Project bound
    public async Task Team_OfADeskThePickerOffers_IsStored(int userId, string scope)
    {
        StatusOf(await PostAsync(userId, scope, "quickEntry")).Should().Be(204);

        (await StoredAsync()).Should().Equal((userId, scope, CalendarInteractionMode.QuickEntry));
    }

    [Theory]
    [InlineData(W.Employee, "team:2")]      // no grant reaches Desk2
    [InlineData(W.Employee, "team:99")]     // no such desk
    [InlineData(W.Lead, "team:3")]          // Desk3 is in Molecule 2, outside the Lead's ViewAllShifts
    [InlineData(W.Lead, "team:4")]          // Project 2
    [InlineData(W.P2User, "team:1")]
    public async Task Team_OfADeskThePickerDoesNotOffer_Is404(int userId, string scope)
    {
        StatusOf(await PostAsync(userId, scope, "quickEntry")).Should().Be(404);

        (await StoredAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Team_FollowsTheActiveDesk_ExactlyLikeThePage()
    {
        // The Team page adds `_tenantResolver.GetCurrentTenantId()` (the ACTIVE desk) to the picker, not the home desk.
        StatusOf(await PostAsync(W.MultiDesk, "team:7", "quickEntry", switchedDesk: W.Desk7)).Should().Be(204);
        StatusOf(await PostAsync(W.MultiDesk, "team:1", "quickEntry", switchedDesk: W.Desk7)).Should().Be(404);

        (await StoredAsync()).Should().Equal((W.MultiDesk, "team:7", CalendarInteractionMode.QuickEntry));
    }

    [Theory]
    [InlineData(W.Employee, "team:1")]
    [InlineData(W.Employee, "team:99")]     // not a desk the caller can open: still 400, not 404 — the check ignores data
    [InlineData(W.P2User, "team:1")]
    public async Task FreeTextOnTeam_Is400_WhateverTheDesk(int userId, string scope)
    {
        var result = await PostAsync(userId, scope, "freeText");

        await ShouldBeBadRequestAsync(result, "MODE_UNAVAILABLE");
    }

    // ---- 400: the request itself is wrong -------------------------------------------------------------------------

    [Theory]
    [InlineData("""{"scope":"chores:1","mode":"turbo"}""")]
    [InlineData("""{"scope":"chores:1","mode":"Regular"}""")]       // the wire names are exact
    [InlineData("""{"scope":"chores:1","mode":"FREETEXT"}""")]
    [InlineData("""{"scope":"chores:1","mode":"quick_entry"}""")]
    [InlineData("""{"scope":"chores:1","mode":""}""")]
    [InlineData("""{"scope":"chores:1","mode":" regular"}""")]
    [InlineData("""{"scope":"chores:1","mode":"1"}""")]             // never a number, neither as a string ...
    [InlineData("""{"scope":"chores:1","mode":1}""")]               // ... nor as a JSON number
    [InlineData("""{"scope":"chores:1","mode":0}""")]
    [InlineData("""{"scope":"chores:1","mode":7}""")]
    [InlineData("""{"scope":"chores:1","mode":true}""")]
    [InlineData("""{"scope":"chores:1","mode":{}}""")]
    [InlineData("""{"scope":"chores:1","mode":["regular"]}""")]
    [InlineData("""{"scope":"chores:1","mode":null}""")]
    [InlineData("""{"scope":"chores:1"}""")]                         // a missing mode is not "regular"
    [InlineData("""{"scope":"team:1","mode":"turbo"}""")]
    public async Task AnInvalidMode_Is400(string body)
    {
        var result = await PostAsync(W.Employee, body);

        await ShouldBeBadRequestAsync(result, "INVALID_MODE");
    }

    [Fact]
    public async Task AnInvalidMode_On_ANonViewableScope_IsStill400_NotAnOracle()
    {
        var result = await PostAsync(W.Employee, Json("shifts:2:1", "turbo"));

        await ShouldBeBadRequestAsync(result, "INVALID_MODE");
    }

    public static TheoryData<string> MalformedScopes => new()
    {
        "", " ", "garbage", "shifts", "shifts:1", "shifts:01:1", "shifts:1:0", "shifts:1:1:tab", "shifts:1:1:tab0",
        "shifts:1:1:tab1:tab2", "shifts:1:1 ", " shifts:1:1", "SHIFTS:1:1", "shifts:1:Tech", "chores:1:1", "overview:0",
        "onduty:-1", "team", "team:", "team:0", "team:01", "team:-1", "team:abc", "team:1:2", "team:1 ", "TEAM:1",
        "team:2147483648", "overview:1;DROP TABLE Users", new string('x', 3000)
    };

    [Theory]
    [MemberData(nameof(MalformedScopes))]
    public async Task AMalformedScope_Is400(string scope)
    {
        var result = await PostAsync(W.Employee, Json(scope, "regular"));

        await ShouldBeBadRequestAsync(result, "INVALID_SCOPE");
    }

    [Theory]
    [InlineData("""{"mode":"regular"}""")]
    [InlineData("""{"scope":null,"mode":"regular"}""")]
    [InlineData("""{"scope":1,"mode":"regular"}""")]
    [InlineData("""{"scope":["chores:1"],"mode":"regular"}""")]
    public async Task AMissingOrWronglyTypedScope_Is400(string body)
    {
        var result = await PostAsync(W.Employee, body);

        // not a string (a number, an array, null) is a bad scope, not an unreadable body: the field is read as JSON
        await ShouldBeBadRequestAsync(result, "INVALID_SCOPE");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not json")]
    [InlineData("{\"scope\":\"chores:1\",")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"chores:1\"")]
    [InlineData("123")]
    public async Task AnUnreadableBody_Is400(string body)
    {
        var result = await PostAsync(W.Employee, body);

        await ShouldBeBadRequestAsync(result, "INVALID_REQUEST");
    }

    // ---- 401 -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-number")]
    [InlineData("0")]
    [InlineData("-3")]
    public async Task WithoutAUsableUserIdClaim_Is401(string? claim)
    {
        using var caller = _world.As(W.Employee);
        var identity = new ClaimsIdentity("test");
        if (claim != null)
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, claim));
        caller.Http.User = new ClaimsPrincipal(identity);

        var result = await Model(caller, Json("chores:1", "regular"), switchOn: true).OnPostAsync();

        StatusOf(result).Should().Be(401);
        (await StoredAsync()).Should().BeEmpty();
    }
}
