using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>POST /Api/Calendar/Annotations/Note</c> with <c>{ scope, kind, date, target, text }</c> (05 §6): adds a Cell Note
/// — V ∧ N on a writable level (<see cref="CalendarAnnotationPermissions.CanCreateNote"/>) → 201 <c>{ note }</c>.
/// Order: switch 404 → caller 401 → body / anchor 400 → the write gate (404 / 403 / 400) → the rule (403) → the service
/// (400 empty / too long) → audit (text length only) → the content-free event.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RequestSizeLimit(TextBodyBytes)]
public class NoteModel : AnnotationEndpointModel
{
    public NoteModel(AnnotationEndpointServices services) : base(services) { }

    /// <summary>POST only.</summary>
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var (body, bodyError) = await ReadBodyAsync<NoteRequest>();
        if (body is null)
            return bodyError!;
        if (body.Text is null)
            return BadRequestError("INVALID_REQUEST", "text is required.");
        if (!TryParseAnchor(body.Scope, body.Kind, body.Date, body.Target, out var anchor, out var invalid))
            return invalid;

        var access = await Services.Authorizer.AuthorizeWriteAsync(anchor, userId);
        if (MapGate(access) is { } refused)
            return refused;
        if (!access.Permissions.CanCreateNote(anchor))
            return Forbidden();

        var result = await Services.Annotations.CreateNoteAsync(anchor, body.Text, userId);
        return await NoteResultAsync(anchor, result, userId, "CalendarCellNoteCreated", "created",
            StatusCodes.Status201Created);
    }

    private sealed class NoteRequest
    {
        public string? Scope { get; set; }
        public string? Kind { get; set; }
        public string? Date { get; set; }
        public int? Target { get; set; }
        public string? Text { get; set; }
    }
}
