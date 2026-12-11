using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/FreeTextRestore</c> with <c>{ scope, kind, date, target, version, baseVersion }</c>
/// (05 §6, §8): writes <c>version</c>'s text as a NEW revision; answers as <c>POST FreeText</c>. The rule is the Free
/// Text write rule (<see cref="CalendarAnnotationPermissions.CanRestoreFreeText"/>); the order is FreeText's.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(SmallBodyBytes)]
public class FreeTextRestoreModel : AnnotationEndpointModel
{
    public FreeTextRestoreModel(AnnotationEndpointServices services) : base(services) { }

    /// <summary>POST only.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var (body, bodyError) = await ReadBodyAsync<RestoreRequest>();
        if (body is null)
            return bodyError!;
        if (body.Version is not int version || version <= 0 || body.BaseVersion is not int baseVersion || baseVersion < 0)
            return BadRequestError("INVALID_REQUEST", "a positive version and a non-negative baseVersion are required.");
        if (!TryParseAnchor(body.Scope, body.Kind, body.Date, body.Target, out var anchor, out var invalid))
            return invalid;

        var access = await Services.Authorizer.AuthorizeWriteAsync(anchor, userId);
        if (MapGate(access) is { } refused)
            return refused;
        if (!access.Permissions.CanRestoreFreeText(anchor, access.SubjectFacts))
            return Forbidden();

        var result = await Services.Annotations.RestoreFreeTextAsync(anchor, version, baseVersion, userId);
        return await FreeTextResultAsync(anchor, result, restoredFromVersion: version);
    }

    private sealed class RestoreRequest
    {
        public string? Scope { get; set; }
        public string? Kind { get; set; }
        public string? Date { get; set; }
        public int? Target { get; set; }
        public int? Version { get; set; }
        public int? BaseVersion { get; set; }
    }
}
