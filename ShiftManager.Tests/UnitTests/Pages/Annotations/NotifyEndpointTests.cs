using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// LEG-04: <c>GET NotifyPreview</c>, <c>POST Notify</c> and the notification's link page <c>/Calendar/NoteLink</c>, over
/// the real SQLite world with the real notify service (mail = the kit's in-memory double).
/// </summary>
public sealed class NotifyEndpointTests : IAsyncLifetime
{
    private const int Sender = W.PLead;
    private const string Secret = "SECRET-NOTE-TEXT-LEG04";

    private H _h = null!;
    private AnnotationNotifyTestKit _kit = null!;
    private CellAnchor _slot = null!;
    private int _noteId;

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        _kit = new AnnotationNotifyTestKit();
        _h.World.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.Alice);   // Bob (Desk2) is seeded on it
        _slot = H.Slot(H.ShiftsM1, W.AlhutMorning);
        _noteId = await _h.CreateNoteAsync(_slot, Secret, Sender);
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private AnnotationNotifyService NotifyFor(AnnotationEndpointServices s) =>
        _kit.Build(s.Db, s.Authorizer, s.Audit, new W.FixedTenant(W.Desk1));

    private Task<IActionResult> PreviewAsync(int userId, string query) =>
        _h.GetAsync(userId, query, s => new NotifyPreviewModel(s, NotifyFor(s)), m => m.OnGetAsync());

    private Task<IActionResult> PreviewAsync(int userId, CellAnchor anchor, int? noteId = null) =>
        PreviewAsync(userId, H.CellQuery(anchor)
            + (noteId is int id ? string.Create(CultureInfo.InvariantCulture, $"&noteId={id}") : ""));

    private Task<IActionResult> SendAsync(int userId, object body) =>
        _h.PostAsync(userId, body, s => new NotifyModel(s, NotifyFor(s)), m => m.OnPostAsync());

    private async Task<string> TokenAsync()
    {
        var preview = await PreviewAsync(Sender, _slot, _noteId);
        H.StatusOf(preview).Should().Be(200);
        return H.JsonOf(preview).GetProperty("token").GetString()!;
    }

    private int StoredCount() => _h.World.Db.UserNotifications.IgnoreQueryFilters().AsNoTracking()
        .Count(n => n.Type == NotificationType.CalendarNoteNotify);

    // ---- GET NotifyPreview ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_AnswersTheRecipientsTheTokenAndTheChannels_AndNoText()
    {
        _h.World.AddAssignment(W.AlhutMorning, W.D, W.Desk3, W.Dan);   // another molecule: cannot see the cell

        var result = await PreviewAsync(Sender, _slot, _noteId);

        H.StatusOf(result).Should().Be(200);
        var json = H.JsonOf(result);
        json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("recipients", "cannotSee", "token", "expiresAt", "channels");
        json.GetProperty("recipients").EnumerateArray().Select(r => (r.GetProperty("id").GetInt32(), r.GetProperty("name").GetString()))
            .Should().Equal((W.Alice, "User 20"), (W.Bob, "User 21"));
        json.GetProperty("cannotSee").EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).Should().Equal(W.Dan);
        json.GetProperty("token").GetString().Should().NotBeNullOrEmpty();
        json.GetProperty("expiresAt").GetString().Should().EndWith("Z");
        json.GetProperty("channels").EnumerateArray().Select(c => c.GetString()).Should().Equal("inApp", "email");
        json.GetRawText().Should().NotContain("SECRET");
        StoredCount().Should().Be(0);
        _kit.Mail.Should().BeEmpty();
        (await _h.AuditRowsAsync()).Should().BeEmpty("a preview changes nothing");
    }

    [Fact]
    public async Task Preview_WithNobodyToNotify_Is200_WithANullToken()
    {
        var own = H.Person(H.ShiftsM1, Sender);
        await _h.CreateNoteAsync(own, "mine", Sender);

        var json = H.JsonOf(await PreviewAsync(Sender, own));

        json.GetProperty("recipients").GetArrayLength().Should().Be(0);
        json.GetProperty("token").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Preview_Refusals()
    {
        H.ShouldBeBadRequest(await PreviewAsync(Sender, H.Header(H.ShiftsM1)), AnnotationNotifyErrorKeys.NotOffered);
        H.ShouldBeBadRequest(await PreviewAsync(Sender, H.Slot(H.ShiftsM1, W.AlhutEvening)), AnnotationNotifyErrorKeys.Nothing);
        H.ShouldBeBadRequest(await PreviewAsync(Sender, H.CellQuery(_slot) + "&noteId=abc"), "INVALID_REQUEST");
        H.ShouldBeBadRequest(await PreviewAsync(Sender, H.CellQuery(_slot) + "&noteId=0"), "INVALID_REQUEST");
        H.ShouldBeBadRequest(await PreviewAsync(Sender, "?scope=nonsense&kind=slot&date=2026-12-13&target=100"), "INVALID_SCOPE");
        H.ShouldBeBadRequest(await PreviewAsync(Sender, H.Slot(H.ShiftsM1, W.M2Alhut), _noteId), AnnotationErrorKeys.InvalidAnchor);
        (await PreviewAsync(Sender, _slot, 987654)).Should().BeOfType<NotFoundResult>();
        (await PreviewAsync(W.PP2Manager, _slot, _noteId)).Should().BeOfType<NotFoundResult>("another Project: not viewable");
        H.StatusOf(await PreviewAsync(W.Employee, _slot, _noteId)).Should().Be(403, "no note permission");
        (await _h.AnonymousAsync<NotifyPreviewModel>(null, H.CellQuery(_slot), s => new NotifyPreviewModel(s, NotifyFor(s)), m => m.OnGetAsync()))
            .Should().BeOfType<UnauthorizedResult>();
    }

    // ---- POST Notify --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Send_WithThePreviewsToken_Notifies_AndARepeatNotifiesNobodyTwice()
    {
        var token = await TokenAsync();

        var first = await SendAsync(Sender, new { token });
        H.StatusOf(first).Should().Be(200);
        H.JsonOf(first).GetRawText().Should().Be("{\"sent\":2,\"alreadyNotified\":0,\"failed\":0}");

        var second = await SendAsync(Sender, new { token });
        H.JsonOf(second).GetRawText().Should().Be("{\"sent\":0,\"alreadyNotified\":2,\"failed\":0}");

        StoredCount().Should().Be(2);
        _kit.Mail.Should().HaveCount(2).And.OnlyContain(m => !m.Html.Contains("SECRET", StringComparison.Ordinal));
        (await _h.AuditRowsAsync()).Where(a => a.Action == "CalendarAnnotationNotifySent").Should().ContainSingle();
    }

    [Fact]
    public async Task Send_Refusals()
    {
        var token = await TokenAsync();

        H.ShouldBeBadRequest(await SendAsync(Sender, new { }), AnnotationNotifyErrorKeys.InvalidToken);
        H.ShouldBeBadRequest(await SendAsync(Sender, new { token = "garbage" }), AnnotationNotifyErrorKeys.InvalidToken);
        H.ShouldBeBadRequest(await SendAsync(W.PMoleculeAdmin, new { token }), AnnotationNotifyErrorKeys.InvalidToken);
        H.ShouldBeBadRequest(await _h.PostRawAsync(Sender, "[1,2", s => new NotifyModel(s, NotifyFor(s)), m => m.OnPostAsync()), "INVALID_REQUEST");
        StoredCount().Should().Be(0);

        _h.World.AddAssignment(W.AlhutMorning, W.D, W.Desk1, W.PEmployee);
        var stale = await SendAsync(Sender, new { token });
        H.StatusOf(stale).Should().Be(409);
        H.ErrorOf(stale).Should().Be(AnnotationNotifyErrorKeys.Stale);
        StoredCount().Should().Be(0);

        var fresh = await TokenAsync();
        for (var i = 0; i < AnnotationNotifyRateLimiter.MaxSendsPerHour; i++)
            _kit.Limiter.TryAcquire(Sender);
        var limited = await SendAsync(Sender, new { token = fresh });
        H.StatusOf(limited).Should().Be(429);
        H.ErrorOf(limited).Should().Be(AnnotationNotifyErrorKeys.RateLimited);
        StoredCount().Should().Be(0);
        _kit.Mail.Should().BeEmpty();
    }

    // ---- the switch -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithTheSwitchOff_EveryLeg04RouteIsThe404OfARouteThatDoesNotExist_AndNothingIsSent()
    {
        var token = await TokenAsync();
        _h.SwitchOn = false;

        (await PreviewAsync(Sender, _slot, _noteId)).Should().BeOfType<NotFoundResult>();
        (await SendAsync(Sender, new { token })).Should().BeOfType<NotFoundResult>();
        (await LinkAsync(W.Alice, string.Create(CultureInfo.InvariantCulture, $"?note={_noteId}"))).Should().BeOfType<NotFoundResult>();
        StoredCount().Should().Be(0);
        _kit.Mail.Should().BeEmpty();
    }

    [Fact]
    public async Task TheWrongVerb_Is404()
    {
        using var caller = _h.World.As(Sender);
        var services = _h.ServicesFor(caller);
        new NotifyPreviewModel(services, NotifyFor(services)).OnPost().Should().BeOfType<NotFoundResult>();
        new NotifyModel(services, NotifyFor(services)).OnGet().Should().BeOfType<NotFoundResult>();
        await Task.CompletedTask;
    }

    // ---- /Calendar/NoteLink: the link of a notification re-authorizes its reader -------------------------------------

    private async Task<IActionResult> LinkAsync(int userId, string query)
    {
        using var caller = _h.World.As(userId);
        caller.Http.Request.Method = "GET";
        caller.Http.Request.QueryString = new QueryString(query);
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(() => _h.SwitchOn);
        var model = new NoteLinkModel(feature.Object, W.Resolver(caller), W.Authorizer(caller),
            new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)), caller.Db)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        return await model.OnGetAsync();
    }

    private static string NotesUrl(CellAnchor a) => "/Calendar/Notes" + H.CellQuery(a);

    [Fact]
    public async Task TheLink_TakesAReaderToTheCellsNotesPage()
    {
        var query = string.Create(CultureInfo.InvariantCulture, $"?note={_noteId}");

        foreach (var reader in new[] { W.Alice, W.Bob, Sender })
            (await LinkAsync(reader, query)).Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be(NotesUrl(_slot));
    }

    [Fact]
    public async Task TheLink_OfAFreeText_TakesAReaderToTheCell()
    {
        var anchor = H.Person(H.ShiftsM1, W.Alice);
        await _h.SaveFreeTextAsync(anchor, Secret, 0, Sender);
        var id = _h.World.Db.CalendarFreeTexts.AsNoTracking().Single().Id;

        (await LinkAsync(W.Alice, string.Create(CultureInfo.InvariantCulture, $"?freeText={id}")))
            .Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be(NotesUrl(anchor));
    }

    [Fact]
    public async Task TheLink_IsThe404OfAnUnknownId_ForAnyoneWhoCannotReadTheCell()
    {
        var query = string.Create(CultureInfo.InvariantCulture, $"?note={_noteId}");

        (await LinkAsync(W.Dan, query)).Should().BeOfType<NotFoundResult>("another molecule");
        (await LinkAsync(W.PP2Manager, query)).Should().BeOfType<NotFoundResult>("another Project");
        (await LinkAsync(Sender, "?note=987654")).Should().BeOfType<NotFoundResult>();
        (await LinkAsync(Sender, "?freeText=987654")).Should().BeOfType<NotFoundResult>();
        foreach (var malformed in new[] { "", "?note=abc", "?note=0", "?note=-1", "?note=1&note=2", "?note=1&freeText=1", "?freeText=", "?other=1" })
            (await LinkAsync(Sender, malformed)).Should().BeOfType<NotFoundResult>(malformed);
    }

    [Fact]
    public async Task TheLink_HidesFromATeamOnlyViewer_TheNoteOfAPersonTheTeamPageDoesNotList()
    {
        // Overview Desk1 is a Team projection for the Desk2 Director: Alice is listed, Ina (inactive) and Rina (no job type) are not.
        var listed = await _h.CreateNoteAsync(H.Person(H.OverviewDesk1, W.Alice), "a", Sender);
        var inactive = await _h.CreateNoteAsync(H.Person(H.OverviewDesk1, W.Ina), "b", Sender);
        var noJobType = await _h.CreateNoteAsync(H.Person(H.OverviewDesk1, W.Rina), "c", Sender);
        string Q(int id) => string.Create(CultureInfo.InvariantCulture, $"?note={id}");

        (await LinkAsync(W.POtherDeskDirector, Q(listed))).Should().BeOfType<LocalRedirectResult>();
        (await LinkAsync(W.POtherDeskDirector, Q(inactive))).Should().BeOfType<NotFoundResult>();
        (await LinkAsync(W.POtherDeskDirector, Q(noJobType))).Should().BeOfType<NotFoundResult>();
        // The desk's own member is not narrowed.
        (await LinkAsync(W.PEmployee, Q(inactive))).Should().BeOfType<LocalRedirectResult>();
        (await LinkAsync(W.PEmployee, Q(noJobType))).Should().BeOfType<LocalRedirectResult>();
    }
}
