using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/FreeText</c> with <c>{ scope, kind, date, target, text, baseVersion }</c> (05 §6,
/// §8): 200 <c>{ version, savedAt }</c> · 200 <c>{ noChange: true }</c> · 409 <c>{ server }</c>. Empty text clears
/// (the row and its history are kept).
/// <para>Order: switch 404 → caller 401 → body / anchor 400 → <see cref="ICalendarAnnotationAuthorizer.AuthorizeWriteAsync"/>
/// (resolver 404, read-only level 403, validator 404/403/400) → <see cref="CalendarAnnotationPermissions.CanWriteFreeText"/>
/// with the validator's subject facts (403) → the service → audit (text length only) → the content-free event.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(TextBodyBytes)]
public class FreeTextModel : AnnotationEndpointModel
{
    public FreeTextModel(AnnotationEndpointServices services) : base(services) { }

    /// <summary>POST only: a page without a GET handler would answer 200 with an empty body.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var (body, bodyError) = await ReadBodyAsync<FreeTextRequest>();
        if (body is null)
            return bodyError!;
        if (body.Text is null || body.BaseVersion is not int baseVersion || baseVersion < 0)
            return BadRequestError("INVALID_REQUEST", "text and a non-negative baseVersion are required.");
        if (!TryParseAnchor(body.Scope, body.Kind, body.Date, body.Target, out var anchor, out var invalid))
            return invalid;

        var access = await Services.Authorizer.AuthorizeWriteAsync(anchor, userId);
        if (MapGate(access) is { } refused)
            return refused;
        if (!access.Permissions.CanWriteFreeText(anchor, access.SubjectFacts))
            return Forbidden();

        var result = await Services.Annotations.SaveFreeTextAsync(anchor, body.Text, baseVersion, userId);
        return await FreeTextResultAsync(anchor, result, restoredFromVersion: null);
    }

    private sealed class FreeTextRequest
    {
        public string? Scope { get; set; }
        public string? Kind { get; set; }
        public string? Date { get; set; }
        public int? Target { get; set; }
        public string? Text { get; set; }
        public int? BaseVersion { get; set; }
    }
}
