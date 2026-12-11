using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/Mode</c> with <c>{ "scope": …, "mode": … }</c> (05 §6): stores the caller's
/// interaction mode for one calendar and answers 204. <c>scope</c> is any ScopeKey of an annotation calendar (a
/// <c>:tab{id}</c> scope is stored under its calendar, PDR-13) or <c>team:{desk}</c> for the Team page; <c>mode</c> is
/// <c>"regular"</c>, <c>"quickEntry"</c> or <c>"freeText"</c> — Team offers the first two only.
///
/// <para>Order of the checks (FND-06, the row-id invariant's cousin for a scope): switch off → 404 for everything; no
/// user in the principal → 401 (the user is NEVER read from the body); the body, the scope's spelling, the mode's wire
/// name and whether that calendar offers the mode → 400 — none of these looks at stored data, so a 400 says nothing about
/// any calendar; then whether the caller may view the calendar → 404 (the same answer for "does not exist" and "not
/// yours", no oracle). A viewable calendar is not further gated: a mode is the caller's own preference, not a write to
/// shared data, so there is no 403.</para>
///
/// <para>Viewing: an annotation calendar goes through <see cref="ICalendarScopeResolver"/> (Project bound first, then the
/// per-kind rule of the page that renders it). <c>team:{desk}</c> follows the Team page's own picker rule
/// (Team.cshtml.cs:156-161): the desks the caller's ViewShifts / ViewAllShifts reach, plus the ACTIVE desk (switcher
/// aware). The Team rule has no Project bound on purpose: it is exactly what the page offers, and the key carries no
/// annotation.</para>
///
/// <para>Wire format: the mode is read as the exact string — no other case, no number — and the body is read with this
/// endpoint's own <see cref="JsonSerializerOptions"/>; no global converter is involved (05 §6). Covered by
/// ApiAuthenticationMiddleware's "/Api/Calendar" internal-web-UI prefix, so no separate whitelist entry is needed.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(ModeModel.MaxBodyBytes)]
public class ModeModel : PageModel
{
    /// <summary>The body is <c>{ scope, mode }</c>: well under 200 bytes. A few KB is generous and bounds what an
    /// authenticated caller can make the server read.</summary>
    public const int MaxBodyBytes = 4096;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IAnnotationFeature _feature;
    private readonly ICalendarScopeResolver _scopeResolver;
    private readonly IGrantService _grantService;
    private readonly ITenantResolver _tenantResolver;
    private readonly ICalendarModePreferenceService _preferences;
    private readonly ILogger<ModeModel> _logger;

    public ModeModel(
        IAnnotationFeature feature,
        ICalendarScopeResolver scopeResolver,
        IGrantService grantService,
        ITenantResolver tenantResolver,
        ICalendarModePreferenceService preferences,
        ILogger<ModeModel> logger)
    {
        _feature = feature;
        _scopeResolver = scopeResolver;
        _grantService = grantService;
        _tenantResolver = tenantResolver;
        _preferences = preferences;
        _logger = logger;
    }

    /// <summary>The endpoint takes POST only; a page with no GET handler would answer 200 with an empty body, even while
    /// the switch is off.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await _feature.IsEnabledAsync())
            return NotFound();

        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId)
            || userId <= 0)
        {
            return Unauthorized();
        }

        ModeRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<ModeRequest>(Request.Body, JsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Mode: malformed JSON body");
            return InvalidRequest("INVALID_REQUEST", "The body is not a JSON object.");
        }
        if (request is null)
            return InvalidRequest("INVALID_REQUEST", "The body is not a JSON object.");

        var scope = request.Scope.ValueKind == JsonValueKind.String ? request.Scope.GetString() : null;
        if (!CalendarModePreferenceService.TryNormalizeKey(scope, out var calendarKey))
            return InvalidRequest("INVALID_SCOPE", "scope must be a calendar scope key or team:{desk}.");

        var wireMode = request.Mode.ValueKind == JsonValueKind.String ? request.Mode.GetString() : null;
        if (!CalendarModePreferenceService.TryParseWireName(wireMode, out var mode))
            return InvalidRequest("INVALID_MODE", "mode must be \"regular\", \"quickEntry\" or \"freeText\".");

        if (!CalendarModePreferenceService.IsModeAvailable(calendarKey, mode))
            return InvalidRequest("MODE_UNAVAILABLE", "That calendar does not offer this mode.");

        // 404 before anything is stored: not viewable (or not existing) are one answer.
        if (!await CanViewAsync(userId, scope!, calendarKey))
            return NotFound();

        await _preferences.SetAsync(userId, calendarKey, mode);
        return new NoContentResult();
    }

    private async Task<bool> CanViewAsync(int userId, string scope, string calendarKey)
    {
        if (CalendarModePreferenceService.TryParseTeamKey(calendarKey, out var deskId))
            return await CanOpenTeamOfAsync(userId, deskId);

        return (await _scopeResolver.ResolveAsync(scope, userId)).CanView;
    }

    // The Team picker (Team.cshtml.cs:156-161): the shift-visible desks plus the caller's own — the ACTIVE — desk.
    private async Task<bool> CanOpenTeamOfAsync(int userId, int deskId)
    {
        if (deskId == _tenantResolver.GetCurrentTenantId())
            return true;
        return (await _grantService.GetShiftVisibleCompanyIdsAsync(userId)).Contains(deskId);
    }

    private static JsonResult InvalidRequest(string error, string message) =>
        new(new { error, message }) { StatusCode = StatusCodes.Status400BadRequest };

    // JsonElement fields: a missing field is ValueKind.Undefined and a number, null or array is just another kind, so
    // "not a string" is one answer per field instead of an unreadable body.
    private sealed class ModeRequest
    {
        public JsonElement Scope { get; set; }

        public JsonElement Mode { get; set; }
    }
}
