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
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// FND-05: drives the annotation endpoints over the REAL SQLite <see cref="CalendarAnnotationWorld"/> with its FND-04
/// personas. Per request the real tenant resolver, grant service, scope resolver, authorizer (with the real P0-09 and
/// P0-07 checks), anchor validator, annotation service and AUDIT service run; only the switch and the realtime
/// publisher are fakes — every published event is recorded in <see cref="Events"/>.
/// </summary>
public sealed class AnnotationEndpointHarness : IDisposable
{
    public static readonly CalendarRef ShiftsM1 = CalendarRef.Shifts(W.Molecule1, W.Alhut);
    public static readonly CalendarRef OverviewDesk1 = CalendarRef.Overview(W.Desk1);

    private readonly Mock<ICalendarNotificationService> _notifications = new();
    private readonly Mock<IStringLocalizer<SharedResources>> _localizer = new();

    private AnnotationEndpointHarness(W world)
    {
        World = world;
        _notifications
            .Setup(n => n.NotifyAnnotationChangedAsync(It.IsAny<string>(), It.IsAny<CalendarAnnotationChangedEvent>()))
            .Callback<string, CalendarAnnotationChangedEvent>((group, evt) => Events.Add((group, evt)))
            .Returns(Task.CompletedTask);
        _localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(key => new LocalizedString(key, "L:" + key));
    }

    public W World { get; }

    /// <summary>The switch the endpoints read (FF_CALENDAR_ANNOTATIONS).</summary>
    public bool SwitchOn { get; set; } = true;

    /// <summary>Every AnnotationChanged event published, with its group.</summary>
    public List<(string Group, CalendarAnnotationChangedEvent Event)> Events { get; } = new();

    public Mock<ICalendarNotificationService> Notifications => _notifications;

    public static async Task<AnnotationEndpointHarness> CreateAsync()
    {
        var world = W.Create();
        await world.SeedPersonasAsync();
        return new AnnotationEndpointHarness(world);
    }

    public void Dispose() => World.Dispose();

    // ---- anchors ---------------------------------------------------------------------------------------------------

    public static CellAnchor Header(CalendarRef calendar, DateOnly? date = null) =>
        new(calendar, AnnotationAnchorKind.DateHeader, date ?? W.D, 0);

    public static CellAnchor Person(CalendarRef calendar, int userId, DateOnly? date = null) =>
        new(calendar, AnnotationAnchorKind.PersonDay, date ?? W.D, userId);

    public static CellAnchor Slot(CalendarRef calendar, int shiftTypeId, DateOnly? date = null) =>
        new(calendar, AnnotationAnchorKind.ShiftSlot, date ?? W.D, shiftTypeId);

    public static string Wire(AnnotationAnchorKind kind) => AnnotationWire.AnchorKindName(kind);

    /// <summary>The query string of a cell: <c>scope, kind, date, target</c>.</summary>
    public static string CellQuery(CellAnchor a) => string.Create(CultureInfo.InvariantCulture,
        $"?scope={Uri.EscapeDataString(a.Calendar.ScopeKey)}&kind={Wire(a.Kind)}&date={a.Date:yyyy-MM-dd}&target={a.TargetId}");

    /// <summary>The anchor part of a JSON body.</summary>
    public static Dictionary<string, object?> AnchorBody(CellAnchor a) => new()
    {
        ["scope"] = a.Calendar.ScopeKey,
        ["kind"] = Wire(a.Kind),
        ["date"] = a.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["target"] = a.TargetId
    };

    public static Dictionary<string, object?> With(Dictionary<string, object?> body, string key, object? value)
    {
        body[key] = value;
        return body;
    }

    // ---- requests --------------------------------------------------------------------------------------------------

    public AnnotationEndpointServices ServicesFor(W.Caller caller)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(() => SwitchOn);
        var accessor = new HttpContextAccessor { HttpContext = caller.Http };
        return new AnnotationEndpointServices(
            feature.Object,
            W.Resolver(caller),
            W.Authorizer(caller),
            W.Validator(caller.Db),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)),
            _notifications.Object,
            new AuditLogService(caller.Db, caller.Tenant, accessor, NullLogger<AuditLogService>.Instance),
            new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)),
            caller.Db,
            _localizer.Object,
            NullLogger<AnnotationEndpointServices>.Instance);
    }

    /// <summary>A GET as <paramref name="userId"/> with <paramref name="query"/> (starting with '?').</summary>
    public async Task<IActionResult> GetAsync<TModel>(int userId, string query,
        Func<AnnotationEndpointServices, TModel> make, Func<TModel, Task<IActionResult>> handler, int? switchedDesk = null)
        where TModel : PageModel
    {
        using var caller = World.As(userId, switchedDesk);
        caller.Http.Request.Method = "GET";
        caller.Http.Request.QueryString = new QueryString(query);
        var page = make(ServicesFor(caller));
        page.PageContext = new PageContext { HttpContext = caller.Http };
        return await handler(page);
    }

    /// <summary>A POST as <paramref name="userId"/> with a raw JSON body.</summary>
    public async Task<IActionResult> PostRawAsync<TModel>(int userId, string body,
        Func<AnnotationEndpointServices, TModel> make, Func<TModel, Task<IActionResult>> handler, int? switchedDesk = null)
        where TModel : PageModel
    {
        using var caller = World.As(userId, switchedDesk);
        caller.Http.Request.Method = "POST";
        caller.Http.Request.ContentType = "application/json";
        caller.Http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        var page = make(ServicesFor(caller));
        page.PageContext = new PageContext { HttpContext = caller.Http };
        return await handler(page);
    }

    public Task<IActionResult> PostAsync<TModel>(int userId, object body,
        Func<AnnotationEndpointServices, TModel> make, Func<TModel, Task<IActionResult>> handler, int? switchedDesk = null)
        where TModel : PageModel =>
        PostRawAsync(userId, JsonSerializer.Serialize(body), make, handler, switchedDesk);

    /// <summary>A request whose principal has no user id (NameIdentifier missing).</summary>
    public async Task<IActionResult> AnonymousAsync<TModel>(string? body, string? query,
        Func<AnnotationEndpointServices, TModel> make, Func<TModel, Task<IActionResult>> handler)
        where TModel : PageModel
    {
        using var caller = World.As(W.PEmployee);
        caller.Http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim("CompanyId", "1") }, "fnd05-test"));
        if (query != null)
            caller.Http.Request.QueryString = new QueryString(query);
        if (body != null)
            caller.Http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        var page = make(ServicesFor(caller));
        page.PageContext = new PageContext { HttpContext = caller.Http };
        return await handler(page);
    }

    // ---- seeding through the real service --------------------------------------------------------------------------

    public CalendarAnnotationService Service() => new(World.Db, new W.FixedTime(W.D));

    public async Task<int> SaveFreeTextAsync(CellAnchor a, string text, int baseVersion, int editor)
    {
        var result = await Service().SaveFreeTextAsync(a, text, baseVersion, editor);
        World.Db.ChangeTracker.Clear();
        return result.Should().BeOfType<SaveResult.Saved>().Subject.Version;
    }

    public async Task<int> CreateNoteAsync(CellAnchor a, string text, int author)
    {
        var result = await Service().CreateNoteAsync(a, text, author);
        World.Db.ChangeTracker.Clear();
        return result.Should().BeOfType<NoteResult.Saved>().Subject.Note.Id;
    }

    public async Task EditNoteAsync(int noteId, string text, int baseVersion, int author)
    {
        (await Service().EditNoteAsync(noteId, text, baseVersion, author)).Should().BeOfType<NoteResult.Saved>();
        World.Db.ChangeTracker.Clear();
    }

    public async Task DeleteNoteAsync(int noteId, int userId, bool asModerator)
    {
        (await Service().DeleteNoteAsync(noteId, userId, asModerator)).Should().BeOfType<NoteResult.Saved>();
        World.Db.ChangeTracker.Clear();
    }

    // ---- assertions ------------------------------------------------------------------------------------------------

    public static int StatusOf(IActionResult result) => result switch
    {
        NotFoundResult => 404,
        UnauthorizedResult => 401,
        NoContentResult => 204,
        JsonResult json => json.StatusCode ?? 200,
        StatusCodeResult status => status.StatusCode,
        _ => throw new InvalidOperationException($"Unexpected result {result.GetType().Name}")
    };

    /// <summary>The JSON a result would send, serialized with the endpoints' own options.</summary>
    public static JsonElement JsonOf(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        var options = json.SerializerSettings as JsonSerializerOptions ?? AnnotationEndpointModel.JsonOptions;
        return JsonSerializer.SerializeToElement(json.Value, options);
    }

    public static string? ErrorOf(IActionResult result) =>
        JsonOf(result).TryGetProperty("error", out var error) ? error.GetString() : null;

    public static void ShouldBeBadRequest(IActionResult result, string error)
    {
        StatusOf(result).Should().Be(400);
        ErrorOf(result).Should().Be(error);
    }

    public async Task<List<AuditLog>> AuditRowsAsync()
    {
        World.Db.ChangeTracker.Clear();
        return await World.Db.AuditLogs.IgnoreQueryFilters().AsNoTracking().OrderBy(a => a.Id).ToListAsync();
    }

    public async Task<int> FreeTextCountAsync()
    {
        World.Db.ChangeTracker.Clear();
        return await World.Db.CalendarFreeTexts.CountAsync();
    }

    public async Task<int> NoteCountAsync()
    {
        World.Db.ChangeTracker.Clear();
        return await World.Db.CalendarCellNotes.CountAsync();
    }

    /// <summary>The single event of a successful write: content-free and on the calendar's own group.</summary>
    public CalendarAnnotationChangedEvent SingleEvent(CalendarRef calendar, params string[] forbiddenTexts)
    {
        Events.Should().ContainSingle("a successful write publishes exactly one AnnotationChanged event");
        var (group, evt) = Events[0];
        group.Should().Be(CalendarGroups.For(calendar));
        // Content-free (05 §10, NT-27): the serialized frame names no text, author or editor.
        var frame = JsonSerializer.Serialize(evt);
        foreach (var text in forbiddenTexts)
            frame.Should().NotContain(text, "an AnnotationChanged frame carries no annotation text");
        typeof(CalendarAnnotationChangedEvent).GetProperties().Select(p => p.Name).Should().BeEquivalentTo(
            new[] { "ScopeKey", "CalendarKey", "TabId", "AnchorKind", "Date", "TargetId", "Kind", "Version", "ChangeType" },
            "the event record is exactly 05 §10's — no text, no author");
        return evt;
    }

    /// <summary>The single audit row of a successful write: the real entity id, and the text never.</summary>
    public async Task<AuditLog> SingleAuditAsync(string action, string entityType, int entityId, params string[] forbiddenTexts)
    {
        var rows = await AuditRowsAsync();
        rows.Should().ContainSingle("a successful write writes exactly one audit row");
        var row = rows[0];
        row.Action.Should().Be(action);
        row.EntityType.Should().Be(entityType);
        row.EntityId.Should().Be(entityId).And.BeGreaterThan(0);
        foreach (var text in forbiddenTexts)
        {
            row.Description.Should().NotContain(text, "audit rows hold ids, kinds and length — never the text (DEF-AUDTXT)");
            (row.Details ?? "").Should().NotContain(text);
        }
        row.Description.Should().Contain("length=");
        return row;
    }

    public async Task ShouldHaveNoSideEffectsAsync()
    {
        Events.Should().BeEmpty("a refused or no-op request publishes nothing");
        (await AuditRowsAsync()).Should().BeEmpty("a refused or no-op request audits nothing");
    }
}
