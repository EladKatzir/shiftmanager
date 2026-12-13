using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Calendar;

/// <summary>
/// LEG-04: the link of a "Notify relevant people" notification — <c>/Calendar/NoteLink?note={id}</c> or
/// <c>?freeText={id}</c>. The notification and the mail carry only this id; the page authorizes whoever follows the link
/// (not whoever was notified) and then sends them to the cell's notes page
/// (<c>/Calendar/Notes?scope…&amp;kind…&amp;date…&amp;target…</c>), which authorizes again and shows what that reader may see.
/// <para>Row-id invariant: the row is loaded first and the cell is derived FROM THE ROW; then the Project-bounded resolver
/// for the caller, the caller's read permission, and the SEC-1 Team-projection gate. Every refusal — the switch off, a
/// malformed or repeated query value, an unknown id, a calendar the caller cannot view, a cell they may not read, a
/// person the Team page hides from them — is the same bare 404. A GET writes nothing; the answer is <c>no-store</c>.</para>
/// </summary>
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class NoteLinkModel : PageModel
{
    private readonly IAnnotationFeature _feature;
    private readonly ICalendarScopeResolver _resolver;
    private readonly ICalendarAnnotationAuthorizer _authorizer;
    private readonly ITeamProjectionRoster _teamRoster;
    private readonly AppDbContext _db;

    public NoteLinkModel(IAnnotationFeature feature, ICalendarScopeResolver resolver, ICalendarAnnotationAuthorizer authorizer,
        ITeamProjectionRoster teamRoster, AppDbContext db)
    {
        _feature = feature;
        _resolver = resolver;
        _authorizer = authorizer;
        _teamRoster = teamRoster ?? throw new ArgumentNullException(nameof(teamRoster));
        _db = db;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await _feature.IsEnabledAsync())
            return NotFound();
        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            || userId <= 0)
            return NotFound();

        // Exactly one of note / freeText, given once, a positive integer in ASCII digits.
        var hasNote = Request.Query.ContainsKey("note");
        var hasFreeText = Request.Query.ContainsKey("freeText");
        if (hasNote == hasFreeText)
            return NotFound();
        var values = Request.Query[hasNote ? "note" : "freeText"];
        if (values.Count != 1 || !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            return NotFound();

        // The row first; its own columns say which cell it is (never the request). The annotation tables carry no tenant
        // query filter (not IBelongsToCompany); nothing but the anchor columns is read - no text, no author.
        var row = hasNote
            ? await _db.CalendarCellNotes.AsNoTracking().Where(n => n.Id == id)
                .Select(n => new AnchorRow(n.ScopeKey, n.AnchorKind, n.Date, n.TargetId)).FirstOrDefaultAsync()
            : await _db.CalendarFreeTexts.AsNoTracking().Where(f => f.Id == id)
                .Select(f => new AnchorRow(f.ScopeKey, f.AnchorKind, f.Date, f.TargetId)).FirstOrDefaultAsync();
        if (row is null || !CalendarRef.TryParse(row.ScopeKey, out var calendar)
            || !CalendarAnchorValidator.IsAnchorKindOf(calendar.Kind, row.AnchorKind))
            return NotFound();
        var anchor = new CellAnchor(calendar, row.AnchorKind, row.Date, row.TargetId);

        var context = await _resolver.ResolveAsync(calendar.ScopeKey, userId);
        if (!context.CanView)
            return NotFound();
        var permissions = await _authorizer.GetPermissionsAsync(context, userId);
        if (!permissions.CanRead(anchor))
            return NotFound();
        // SEC-1: a person the Team page does not list is answered as an id that does not exist.
        if (await _teamRoster.HidesAsync(context, anchor))
            return NotFound();

        return LocalRedirect(string.Create(CultureInfo.InvariantCulture,
            $"/Calendar/Notes?scope={Uri.EscapeDataString(calendar.ScopeKey)}&kind={AnnotationWire.AnchorKindName(anchor.Kind)}&date={anchor.Date:yyyy-MM-dd}&target={anchor.TargetId}"));
    }

    private sealed record AnchorRow(string ScopeKey, AnnotationAnchorKind AnchorKind, DateOnly Date, int TargetId);
}
