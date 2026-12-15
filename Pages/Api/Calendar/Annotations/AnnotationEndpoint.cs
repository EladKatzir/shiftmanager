using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// FND-05: everything the annotation endpoints share, injected as one scoped bundle so the ten page models stay
/// small. Registered in Program.cs next to the annotation services.
/// </summary>
public sealed class AnnotationEndpointServices
{
    public AnnotationEndpointServices(
        IAnnotationFeature feature,
        ICalendarScopeResolver resolver,
        ICalendarAnnotationAuthorizer authorizer,
        ICalendarAnchorValidator validator,
        ICalendarAnnotationService annotations,
        ICalendarNotificationService notifications,
        IAuditLogService audit,
        ITeamProjectionRoster teamRoster,
        AppDbContext db,
        IStringLocalizer<SharedResources> localizer,
        ILogger<AnnotationEndpointServices> logger)
    {
        Feature = feature;
        Resolver = resolver;
        Authorizer = authorizer;
        Validator = validator;
        Annotations = annotations;
        Notifications = notifications;
        Audit = audit;
        TeamRoster = teamRoster ?? throw new ArgumentNullException(nameof(teamRoster));
        Db = db;
        Localizer = localizer;
        Logger = logger;
    }

    public IAnnotationFeature Feature { get; }
    public ICalendarScopeResolver Resolver { get; }
    public ICalendarAnnotationAuthorizer Authorizer { get; }
    public ICalendarAnchorValidator Validator { get; }
    public ICalendarAnnotationService Annotations { get; }
    public ICalendarNotificationService Notifications { get; }
    public IAuditLogService Audit { get; }

    /// <summary>SEC-1: the one gate that narrows a Team projection to the people the Team page lists. A person it hides is
    /// answered exactly as an unknown id (see <see cref="ITeamProjectionRoster"/>).</summary>
    public ITeamProjectionRoster TeamRoster { get; }

    public AppDbContext Db { get; }
    public IStringLocalizer<SharedResources> Localizer { get; }
    public ILogger<AnnotationEndpointServices> Logger { get; }
}

/// <summary>
/// FND-05: the base of the annotation endpoints under <c>/Api/Calendar/Annotations/</c> (05 §6). It holds the ONE
/// order every handler follows, so no endpoint can skip a step:
/// <list type="number">
/// <item>switch off → 404 for everything (the switch is no oracle for anything but itself);</item>
/// <item>no user in the principal → 401 — the user is never read from the request (int.TryParse of NameIdentifier);</item>
/// <item>the request itself (body, scope spelling, anchor kind for the calendar kind, date format, target shape, range
/// span) → 400 — none of these looks at stored data, so a 400 says nothing about any calendar;</item>
/// <item>reads: <see cref="ResolveForReadAsync"/> — the Project-bounded resolver, not viewable → 404; writes:
/// <see cref="ICalendarAnnotationAuthorizer.AuthorizeWriteAsync"/>, which resolves internally (404), refuses a
/// read-only level (403) and only then runs the anchor validator (404/403/400); a note id is loaded FIRST and its anchor
/// derived from the row (row-id invariant — an unknown or foreign id is 404, never 403);</item>
/// <item>the pure permission member for the action → 403;</item>
/// <item>the service (409 conflicts, 400 data rules) → audit (ids, kinds and text LENGTH, never text — DEF-AUDTXT) →
/// the content-free <see cref="CalendarAnnotationChangedEvent"/> → JSON.</item>
/// </list>
/// <para>Context provenance (FND-04 review M-6): a <see cref="CalendarContext"/> is only ever obtained from
/// <see cref="ICalendarScopeResolver.ResolveAsync"/> for the caller's own id — in <see cref="ResolveForReadAsync"/> or
/// inside <c>AuthorizeWriteAsync</c> — never built from client data, and no client permission flag is read.</para>
/// <para>Wire format: this endpoint family's own <see cref="JsonOptions"/> (camelCase names, camelCase string enums, every
/// DateTime as UTC with a trailing Z - <see cref="UtcDateTimeJsonConverter"/>); no global converter is involved.
/// Covered by ApiAuthenticationMiddleware's "/Api/Calendar" internal-web-UI prefix (CSRF = the X-Requested-With check), so no
/// separate whitelist entry is needed.</para>
/// </summary>
public abstract class AnnotationEndpointModel : PageModel
{
    /// <summary>Bodies without text: a few hundred bytes at most.</summary>
    public const int SmallBodyBytes = 4096;

    /// <summary>Bodies with text: a 2000-character note escaped as \uXXXX is 12 KB; 32 KB is generous.</summary>
    public const int TextBodyBytes = 32 * 1024;

    /// <summary>The widest range a <c>GET Range</c> may ask for, in days counted inclusively (05 §6, NT-69).</summary>
    public const int MaxRangeDays = 62;

    /// <summary>The annotation endpoints' own serializer options (05 §6): camelCase names and camelCase string enums
    /// for this endpoint family only.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new UtcDateTimeJsonConverter()
        }
    };

    protected AnnotationEndpointModel(AnnotationEndpointServices services)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
    }

    protected AnnotationEndpointServices Services { get; }

    // ---- steps 1 and 2 ---------------------------------------------------------------------------------------------

    /// <summary>Steps 1 and 2: the switch (404) and the caller (401). Error null = go on as <c>UserId</c>.</summary>
    protected async Task<(IActionResult? Error, int UserId)> BeginAsync()
    {
        if (!await Services.Feature.IsEnabledAsync())
            return (NotFound(), 0);
        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var userId) || userId <= 0)
            return (Unauthorized(), 0);
        return (null, userId);
    }

    // ---- step 3: the request ---------------------------------------------------------------------------------------

    /// <summary>Reads the JSON body as <typeparamref name="T"/> with <see cref="JsonOptions"/>; a malformed body, a
    /// wrong JSON type or no object is <c>INVALID_REQUEST</c>.</summary>
    protected async Task<(T? Body, IActionResult? Error)> ReadBodyAsync<T>() where T : class
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<T>(Request.Body, JsonOptions);
            return body is null
                ? (null, BadRequestError("INVALID_REQUEST", "The body is not a JSON object."))
                : (body, null);
        }
        catch (JsonException ex)
        {
            Services.Logger.LogWarning(ex, "Annotation endpoint {Path}: malformed JSON body", Request.Path.Value);
            return (null, BadRequestError("INVALID_REQUEST", "The body is not a JSON object of the expected shape."));
        }
    }

    /// <summary>Parses a cell from its wire parts: the scope spelling (<c>INVALID_SCOPE</c>), the anchor kind's wire
    /// name and whether the calendar kind has it, the target's shape for that kind (<c>ANNOTATION_INVALID_ANCHOR</c>),
    /// the date as <c>yyyy-MM-dd</c> (<c>INVALID_DATE</c>). Nothing here reads stored data.</summary>
    protected bool TryParseAnchor(string? scope, string? kind, string? date, int? target,
        [NotNullWhen(true)] out CellAnchor? anchor, [NotNullWhen(false)] out IActionResult? error)
    {
        anchor = null;
        if (!CalendarRef.TryParse(scope, out var calendar))
        {
            error = BadRequestError("INVALID_SCOPE", "scope must be a calendar scope key.");
            return false;
        }
        if (!AnnotationWire.TryParseAnchorKind(kind, out var anchorKind)
            || !CalendarAnchorValidator.IsAnchorKindOf(calendar.Kind, anchorKind))
        {
            error = AnnotationError(AnnotationErrorKeys.InvalidAnchor);
            return false;
        }
        if (!TryParseDate(date, out var day))
        {
            error = BadRequestError("INVALID_DATE", "date must be yyyy-MM-dd.");
            return false;
        }
        var targetOk = target is int t && anchorKind switch
        {
            AnnotationAnchorKind.DateHeader => t == 0,
            AnnotationAnchorKind.DutySlot => t >= 0,   // the built-in Hakam duty is TypeValue 0
            _ => t > 0
        };
        if (!targetOk)
        {
            error = AnnotationError(AnnotationErrorKeys.InvalidAnchor);
            return false;
        }

        anchor = new CellAnchor(calendar, anchorKind, day, target!.Value);
        error = null;
        return true;
    }

    /// <summary>A query value as given once (a repeated parameter is not one value).</summary>
    protected string? Query(string name)
    {
        var values = Request.Query[name];
        return values.Count == 1 ? values[0] : null;
    }

    /// <summary>A non-negative integer query value in invariant ASCII digits; null otherwise.</summary>
    protected int? QueryInt(string name) =>
        int.TryParse(Query(name), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    protected static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    // ---- step 4: who may see what ----------------------------------------------------------------------------------

    /// <summary>
    /// The read path's ONLY source of a <see cref="CalendarContext"/> (M-6): the Project-bounded resolver for the
    /// caller's own id, then the permissions of exactly that context. Null = not viewable → the caller answers 404.
    /// </summary>
    protected async Task<(CalendarContext Context, CalendarAnnotationPermissions Permissions)?> ResolveForReadAsync(
        string scopeKey, int userId)
    {
        var context = await Services.Resolver.ResolveAsync(scopeKey, userId);
        if (!context.CanView)
            return null;
        var permissions = await Services.Authorizer.GetPermissionsAsync(context, userId);
        return (context, permissions);
    }

    /// <summary>Maps the write gate's verdict: NotFound 404, Forbidden 403, Invalid 400; null when Ok.</summary>
    protected IActionResult? MapGate(AnnotationWriteAccess access) => access.Status switch
    {
        AnnotationAccessStatus.Ok => null,
        AnnotationAccessStatus.NotFound => NotFound(),
        AnnotationAccessStatus.Forbidden => Forbidden(),
        _ => AnnotationError(access.Rejection == AnchorRejection.DateOutOfRange
            ? AnnotationErrorKeys.DateOutOfRange
            : AnnotationErrorKeys.InvalidAnchor)
    };

    /// <summary>Loads a note by id and derives its anchor from the stored row (row-id invariant). Null = no such note
    /// → 404 (the same answer the resolver gives for a note the caller may not see).</summary>
    protected Task<NoteFacts?> LoadNoteAsync(int noteId) =>
        noteId > 0 ? Services.Annotations.GetNoteFactsAsync(noteId) : Task.FromResult<NoteFacts?>(null);

    // ---- shared by GET Cell and GET CellFragment (UI-02 fix round 1, review I-6) ------------------------------------

    /// <summary>
    /// The draft overlay's session gate of the two read endpoints (FND-07), run right after the anchor and BEFORE the
    /// resolver, ONCE for both so a later fix cannot miss one copy. No <c>draftSessionId</c> in the query: no error, no id.
    /// Otherwise: a malformed or non-positive id is 400 <c>INVALID_REQUEST</c>; the caller's own active session yields its
    /// id; an unknown or another user's session is 404 (no existence oracle); the caller's own session that is no longer
    /// active is 409 <c>DRAFT_INACTIVE</c>.
    /// </summary>
    /// <param name="staging">The draft overlay; a <c>draftSessionId</c> without it is a configuration error.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="endpoint">The endpoint's name, for the configuration error's message.</param>
    protected async Task<(IActionResult? Error, int? DraftSessionId)> CheckDraftSessionAsync(
        IDraftAnnotationStaging? staging, int userId, string endpoint)
    {
        if (!Request.Query.ContainsKey("draftSessionId"))
            return (null, null);
        if (QueryInt("draftSessionId") is not int sessionId || sessionId <= 0)
            return (BadRequestError("INVALID_REQUEST", "draftSessionId must be a positive integer."), null);
        var gate = staging
            ?? throw new InvalidOperationException($"GET {endpoint} with draftSessionId needs IDraftAnnotationStaging.");
        switch (await gate.CheckSessionAsync(sessionId, userId))
        {
            case DraftSessionAccess.NotFound:
                return (NotFound(), null);
            case DraftSessionAccess.Inactive:
                return (Json(new
                {
                    error = DraftAnnotationWire.DraftInactiveError,
                    message = Services.Localizer["Calendar_Error_DraftInactive"].Value
                }, StatusCodes.Status409Conflict), null);
        }
        return (null, sessionId);
    }

    /// <summary>
    /// The write facts of a cell the caller may read: the anchor validator's verdict and subject (roster, desk) — run only
    /// on a writable level (a read-only level never writes), exactly as the write endpoints decide. The pure permission
    /// members are then fed with the subject; <c>writable</c> false means every write flag is false.
    /// </summary>
    protected async Task<(bool Writable, SubjectFacts Subject)> WriteFactsAsync(CalendarContext context, CellAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ReadOnlyReason is not null)
            return (false, SubjectFacts.None);
        var validation = await Services.Validator.ValidateAsync(anchor);
        return (validation.Ok, validation.SubjectFacts);
    }

    /// <summary>The drafter's staged changes of exactly this level and cell (the draft is the caller's: the gate has
    /// run), oldest first — the overlay both read endpoints draw.</summary>
    protected static async Task<IReadOnlyList<StagedAnnotationView>> StagedForCellAsync(
        IDraftAnnotationStaging staging, int draftSessionId, CellAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(staging);
        ArgumentNullException.ThrowIfNull(anchor);
        var scopeKey = anchor.Calendar.ScopeKey;
        return (await staging.GetStagedAsync(draftSessionId))
            .Where(v => string.Equals(v.Anchor.Calendar.ScopeKey, scopeKey, StringComparison.Ordinal)
                        && v.Anchor.Kind == anchor.Kind && v.Anchor.Date == anchor.Date && v.Anchor.TargetId == anchor.TargetId)
            .ToList();
    }

    // ---- step 6: after a successful write --------------------------------------------------------------------------

    /// <summary>Publishes the content-free event to the calendar's existing group. The write is already stored: a
    /// failing broadcast is logged, not turned into an error (peers recover through the reconnect shadow refresh).</summary>
    protected async Task PublishAsync(CellAnchor anchor, string kind, int version, string changeType)
    {
        var evt = new CalendarAnnotationChangedEvent(anchor.Calendar.ScopeKey, anchor.Calendar.CalendarKey,
            anchor.Calendar.TabId, AnnotationWire.AnchorKindName(anchor.Kind), anchor.Date, anchor.TargetId, kind,
            version, changeType);
        try
        {
            await Services.Notifications.NotifyAnnotationChangedAsync(CalendarGroups.For(anchor.Calendar), evt);
        }
        catch (Exception ex)
        {
            Services.Logger.LogWarning(ex, "AnnotationChanged broadcast failed for {ScopeKey}", anchor.Calendar.ScopeKey);
        }
    }

    /// <summary>One audit row: the entity id, ids and kinds of the cell and the text LENGTH — never the text.</summary>
    protected Task AuditAsync(string action, string entityType, int entityId, CellAnchor anchor, int version,
        int? textLength, string? extra = null)
    {
        var description = string.Create(CultureInfo.InvariantCulture,
            $"{action}: scope={anchor.Calendar.ScopeKey} anchor={AnnotationWire.AnchorKindName(anchor.Kind)} date={anchor.Date:yyyy-MM-dd} target={anchor.TargetId} version={version}");
        if (textLength is int length)
            description += string.Create(CultureInfo.InvariantCulture, $" length={length}");
        if (!string.IsNullOrEmpty(extra))
            description += " " + extra;
        // PT-23: a Free Text row on a person's day is about that person (SubjectUserId = the anchor's target, never the text);
        // every other annotation row stays subject-less.
        int? subjectUserId = entityType == "CalendarFreeText" && anchor.Kind == AnnotationAnchorKind.PersonDay && anchor.TargetId > 0
            ? anchor.TargetId
            : null;
        return Services.Audit.LogAsync(new AuditEntry(action, entityType, entityId, description, SubjectUserId: subjectUserId));
    }

    /// <summary>The id and the stored text's length of the Free Text row of <paramref name="anchor"/>'s level (for the
    /// audit: the real entity id, and a length instead of the text).</summary>
    protected async Task<(int Id, int TextLength)> FreeTextRowAsync(CellAnchor anchor)
    {
        var scopeKey = anchor.Calendar.ScopeKey;
        var kind = anchor.Kind;
        var date = anchor.Date;
        var target = anchor.TargetId;
        // The annotation tables carry no tenant query filter (not IBelongsToCompany); no navigation is joined.
        var row = await Services.Db.CalendarFreeTexts.AsNoTracking()
            .Where(f => f.ScopeKey == scopeKey && f.AnchorKind == kind && f.Date == date && f.TargetId == target)
            .Select(f => new { f.Id, f.Text.Length })
            .FirstOrDefaultAsync();
        return row is null ? (0, 0) : (row.Id, row.Length);
    }

    /// <summary>The answer to a Free Text save or restore: 200 <c>{ version, savedAt }</c> (+ one audit row and one
    /// event), 200 <c>{ noChange }</c>, 409 <c>{ server }</c>, 400 data rule.</summary>
    protected async Task<IActionResult> FreeTextResultAsync(CellAnchor anchor, SaveResult result, int? restoredFromVersion)
    {
        switch (result)
        {
            case SaveResult.Saved saved:
            {
                var (rowId, length) = await FreeTextRowAsync(anchor);
                var changeType = restoredFromVersion.HasValue ? "restored" : length == 0 ? "cleared" : "saved";
                var action = changeType switch
                {
                    "restored" => "CalendarFreeTextRestored",
                    "cleared" => "CalendarFreeTextCleared",
                    _ => "CalendarFreeTextSaved"
                };
                await AuditAsync(action, "CalendarFreeText", rowId, anchor, saved.Version, length,
                    restoredFromVersion is int from ? string.Create(CultureInfo.InvariantCulture, $"restoredFrom={from}") : null);
                await PublishAsync(anchor, AnnotationWire.FreeTextKind, saved.Version, changeType);
                return Json(new { version = saved.Version, savedAt = saved.SavedAt });
            }

            case SaveResult.NoChange:
                return Json(new { noChange = true });

            case SaveResult.Conflict conflict:
                return Json(new { server = FreeTextJson(conflict.Server) }, StatusCodes.Status409Conflict);

            case SaveResult.Invalid invalid:
                return AnnotationError(invalid.ErrorKey);

            default:
                throw new InvalidOperationException($"Unknown save result {result.GetType().Name}.");
        }
    }

    /// <summary>The answer to a note write: <paramref name="savedStatus"/> <c>{ note }</c> (+ one audit row and one
    /// event; <paramref name="auditExtra"/> is appended to the audit description, <paramref name="shape"/> wraps the note JSON), 200 <c>{ noChange, note }</c>,
    /// 409 <c>{ server }</c>, 404 for a note that vanished meanwhile, 400 data rule.</summary>
    protected async Task<IActionResult> NoteResultAsync(CellAnchor anchor, NoteResult result, int userId, string action,
        string changeType, int savedStatus = StatusCodes.Status200OK, string? auditExtra = null,
        Func<object, object>? shape = null)
    {
        switch (result)
        {
            case NoteResult.Saved saved:
            {
                // A deleted note's text is withheld in the view (""), so the length comes from the stored row.
                var length = await NoteTextLengthAsync(saved.Note.Id);
                await AuditAsync(action, "CalendarCellNote", saved.Note.Id, anchor, saved.Note.Version, length, auditExtra);
                await PublishAsync(anchor, AnnotationWire.NoteKind, saved.Note.Version, changeType);
                var note = NoteJson(saved.Note, userId);
                return Json(shape is null ? new { note } : shape(note), savedStatus);
            }

            case NoteResult.NoChange same:
                return Json(new { noChange = true, note = NoteJson(same.Note, userId) });

            case NoteResult.Conflict conflict:
                return Json(new { server = NoteJson(conflict.Server, userId) }, StatusCodes.Status409Conflict);

            case NoteResult.Invalid { ErrorKey: AnnotationErrorKeys.NoteNotFound }:
                return NotFound();

            case NoteResult.Invalid invalid:
                return AnnotationError(invalid.ErrorKey);

            default:
                throw new InvalidOperationException($"Unknown note result {result.GetType().Name}.");
        }
    }

    private async Task<int> NoteTextLengthAsync(int noteId) =>
        // The annotation tables carry no tenant query filter (not IBelongsToCompany); no navigation is joined.
        await Services.Db.CalendarCellNotes.AsNoTracking()
            .Where(n => n.Id == noteId)
            .Select(n => n.Text.Length)
            .FirstOrDefaultAsync();

    protected static object NoteJson(CellNoteView note, int userId) => new
    {
        id = note.Id,
        authorName = note.AuthorName,
        mine = note.AuthorUserId == userId,
        text = note.Text,
        version = note.Version,
        createdAt = note.CreatedAt,
        updatedAt = note.UpdatedAt,
        deleted = note.Deleted
    };

    // ---- results ---------------------------------------------------------------------------------------------------

    protected static JsonResult Json(object value, int status = StatusCodes.Status200OK) =>
        new(value, JsonOptions) { StatusCode = status };

    protected static JsonResult BadRequestError(string error, string message) =>
        Json(new { error, message }, StatusCodes.Status400BadRequest);

    /// <summary>A refused data rule: its <see cref="AnnotationErrorKeys"/> key with the localized message.</summary>
    protected JsonResult AnnotationError(string key) =>
        BadRequestError(key, Services.Localizer[key].Value);

    protected static StatusCodeResult Forbidden() => new(StatusCodes.Status403Forbidden);

    protected static object FreeTextJson(ServerFreeText freeText) => new
    {
        text = freeText.Text,
        version = freeText.Version,
        updatedByName = freeText.UpdatedByName,
        updatedAt = freeText.UpdatedAt
    };

    /// <summary>The tab name in the request's UI language (Hebrew or English), falling back to the other one.</summary>
    protected static string? TabName(string? nameEn, string? nameHe) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "he" ? nameHe ?? nameEn : nameEn ?? nameHe;
}

/// <summary>The annotation wire names (05 §6): anchor kinds are strings, never integers.</summary>
public static class AnnotationWire
{
    public const string FreeTextKind = "freeText";
    public const string NoteKind = "note";

    public static string AnchorKindName(AnnotationAnchorKind kind) => kind switch
    {
        AnnotationAnchorKind.DateHeader => "header",
        AnnotationAnchorKind.PersonDay => "person",
        AnnotationAnchorKind.ShiftSlot => "slot",
        AnnotationAnchorKind.DutySlot => "duty",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown anchor kind.")
    };

    /// <summary>Exactly "header" | "person" | "slot" | "duty" — no other case, no number.</summary>
    public static bool TryParseAnchorKind(string? value, out AnnotationAnchorKind kind)
    {
        switch (value)
        {
            case "header": kind = AnnotationAnchorKind.DateHeader; return true;
            case "person": kind = AnnotationAnchorKind.PersonDay; return true;
            case "slot": kind = AnnotationAnchorKind.ShiftSlot; return true;
            case "duty": kind = AnnotationAnchorKind.DutySlot; return true;
            default: kind = default; return false;
        }
    }
}
