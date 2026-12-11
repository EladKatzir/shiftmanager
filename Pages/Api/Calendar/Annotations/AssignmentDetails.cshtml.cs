using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/AssignmentDetails?type=shift|chore|duty&amp;scope=…&amp;id=…</c> (D14, D43; AC 22):
/// the read-only details of one calendar chip and its assignment-specific note, as plain text. A chip without an id of
/// its own (an overlay: another calendar's assignment drawn on a person's day) is asked for by
/// <c>&amp;user=…&amp;date=yyyy-MM-dd</c> — the cell it sits in — and may answer with several items.
///
/// <para>Order of the checks, which is also what keeps the endpoint free of an existence oracle (05 §6, the row-id
/// invariant): switch off → 404 for everything, a malformed request included; no user in the principal → 401 (the user
/// is NEVER read from the query); the request's own shape — the scope's spelling, the type, exactly one selector, ASCII
/// ids and a <c>yyyy-MM-dd</c> date → 400, none of which looks at stored data; then the calendar:
/// <see cref="ICalendarScopeResolver"/> (nonexistent, another Project and "not yours" are ONE answer, 404, before any
/// row is touched); then the chip — it must be displayed on that level (<see cref="IAssignmentDetailsService"/>) — and
/// finally the authorizer's read rule per item (<see cref="CalendarAnnotationPermissions.CanRead"/>). Whatever is not
/// found is a plain 404, the same for a row that does not exist and one that is not shown there.</para>
///
/// <para>The response is one caller's view of private data: <c>Cache-Control: no-store</c>. Every text field is the
/// stored string, JSON-encoded and nothing more: the client renders it as text (<c>textContent</c>), never as markup.
/// Covered by ApiAuthenticationMiddleware's "/Api/Calendar" internal-web-UI prefix, so no separate whitelist entry is
/// needed. Nothing here writes.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class AssignmentDetailsModel : PageModel
{
    // Source-generated-style delegate (CA1848): "found but not readable" is a diagnostic, never part of the response.
    private static readonly Action<ILogger, int, int, string, Exception?> LogNothingReadable =
        LoggerMessage.Define<int, int, string>(LogLevel.Information, new EventId(1, nameof(LogNothingReadable)),
            "AssignmentDetails: {Count} item(s) found but none readable by user {UserId} on {Scope}");

    private readonly IAnnotationFeature _feature;
    private readonly ICalendarScopeResolver _scopeResolver;
    private readonly ICalendarAnnotationAuthorizer _authorizer;
    private readonly IAssignmentDetailsService _details;
    private readonly ILogger<AssignmentDetailsModel> _logger;

    public AssignmentDetailsModel(
        IAnnotationFeature feature,
        ICalendarScopeResolver scopeResolver,
        ICalendarAnnotationAuthorizer authorizer,
        IAssignmentDetailsService details,
        ILogger<AssignmentDetailsModel> logger)
    {
        _feature = feature;
        _scopeResolver = scopeResolver;
        _authorizer = authorizer;
        _details = details;
        _logger = logger;
    }

    /// <param name="type"><c>shift</c> | <c>chore</c> | <c>duty</c>.</param>
    /// <param name="scope">The calendar level's ScopeKey, e.g. <c>shifts:1:2:tab3</c>, <c>chores:1</c>, <c>onduty:4</c>.</param>
    /// <param name="id">The chip's assignment id (positive, ASCII digits).</param>
    /// <param name="user">An overlay chip's cell: the person (positive, ASCII digits); needs <paramref name="date"/>.</param>
    /// <param name="date">An overlay chip's cell: the day, <c>yyyy-MM-dd</c>.</param>
    public async Task<IActionResult> OnGetAsync(string? type, string? scope, string? id, string? user, string? date)
    {
        if (!await _feature.IsEnabledAsync())
            return NotFound();

        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId)
            || userId <= 0)
        {
            return Unauthorized();
        }

        // The request's own shape: nothing below looks at stored data.
        if (!CalendarRef.TryParse(scope, out _))
            return InvalidRequest("INVALID_SCOPE", "scope must be the scope key of a calendar.");
        if (!AssignmentDetailsTypes.IsKnown(type))
            return InvalidRequest("INVALID_REQUEST", "type must be \"shift\", \"chore\" or \"duty\".");

        var hasId = !string.IsNullOrEmpty(id);
        var hasCell = !string.IsNullOrEmpty(user) || !string.IsNullOrEmpty(date);
        if (hasId == hasCell)
            return InvalidRequest("INVALID_REQUEST", "Give either id, or user and date.");

        int? assignmentId = null;
        int? cellUserId = null;
        DateOnly? cellDate = null;
        if (hasId)
        {
            if (!TryParsePositiveId(id, out var parsedId))
                return InvalidRequest("INVALID_REQUEST", "id must be a positive integer.");
            assignmentId = parsedId;
        }
        else
        {
            if (!TryParsePositiveId(user, out var parsedUser))
                return InvalidRequest("INVALID_REQUEST", "user must be a positive integer.");
            if (!TryParseDate(date, out var parsedDate))
                return InvalidRequest("INVALID_REQUEST", "date must be yyyy-MM-dd.");
            cellUserId = parsedUser;
            cellDate = parsedDate;
        }

        // 404 before any row is read: not viewable, another Project and nonexistent are one answer.
        var context = await _scopeResolver.ResolveAsync(scope!, userId);
        if (!context.CanView)
            return NotFound();

        var result = await _details.GetAsync(type!, assignmentId, cellUserId, cellDate, context);
        switch (result.Status)
        {
            case AssignmentDetailsStatus.Ok:
                break;
            case AssignmentDetailsStatus.BadRequest:
                return InvalidRequest("INVALID_REQUEST", "The request is not a valid assignment lookup.");
            default:
                return NotFound();
        }

        var permissions = await _authorizer.GetPermissionsAsync(context, userId);
        var items = result.Items.Where(item => permissions.CanRead(item.Anchor)).ToList();
        if (items.Count == 0)
        {
            LogNothingReadable(_logger, result.Items.Count, userId, context.Ref.ScopeKey, null);
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new
        {
            type = type!,
            items = items.Select(item => new
            {
                type = item.Type,
                id = item.Id,
                title = item.Title,
                typeName = item.TypeName,
                date = item.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                startTime = FormatTime(item.StartTime),
                endTime = FormatTime(item.EndTime),
                assignee = item.AssigneeName,
                trainee = item.TraineeName,
                note = item.Note
            }).ToList()
        });
    }

    // ASCII digits only, no sign, no whitespace, within int; zero is not an id.
    private static bool TryParsePositiveId(string? text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    // The wire date is exactly yyyy-MM-dd with ASCII digits (the culture of the request must not matter).
    private static bool TryParseDate(string? text, out DateOnly value)
    {
        value = default;
        if (text is not { Length: 10 } || !text.All(c => c is '-' or (>= '0' and <= '9')))
            return false;
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    private static string? FormatTime(TimeOnly? time) =>
        time?.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static JsonResult InvalidRequest(string error, string message) =>
        new(new { error, message }) { StatusCode = StatusCodes.Status400BadRequest };
}
