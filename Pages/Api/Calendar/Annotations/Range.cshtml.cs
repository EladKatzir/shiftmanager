using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/Range?scope&amp;from&amp;to</c> (05 §6): the viewed level's Free Text previews and
/// live note counts over [from, to] — at most <see cref="AnnotationEndpointModel.MaxRangeDays"/> days counted
/// inclusively (NT-69) — with the other level(s) read-only (PDR-01). Cleared Free Text is left out (W2: base versions
/// come from <c>GET Cell</c>). Order: switch 404 → caller 401 → scope / dates / span 400 → resolver 404.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class RangeModel : AnnotationEndpointModel
{
    public RangeModel(AnnotationEndpointServices services) : base(services) { }

    public async Task<IActionResult> OnGetAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        var scope = Query("scope");
        if (!CalendarRef.TryParse(scope, out _))
            return BadRequestError("INVALID_SCOPE", "scope must be a calendar scope key.");
        if (!TryParseDate(Query("from"), out var from) || !TryParseDate(Query("to"), out var to))
            return BadRequestError("INVALID_DATE", "from and to must be yyyy-MM-dd.");
        if (to < from || to.DayNumber - from.DayNumber + 1 > MaxRangeDays)
            return BadRequestError("INVALID_RANGE", $"to must not be before from, and the range spans at most {MaxRangeDays} days.");

        var resolved = await ResolveForReadAsync(scope, userId);
        if (resolved is not { } read)
            return NotFound();

        var range = await Services.Annotations.GetRangeAsync(read.Context.Ref!, from, to);
        // SEC-1: a Team projection lists the cells of the people the Team page lists only (null = no narrowing); a person it does
        // not list has no cell here, as a person with nothing stored has none.
        var listed = await Services.TeamRoster.ListedPeopleAsync(read.Context, read.Context.Ref!);
        var cells = range.Cells
            .Where(c => listed is null || c.Key.Kind != AnnotationAnchorKind.PersonDay || listed.Contains(c.Key.Target))
            .OrderBy(c => c.Key.Date).ThenBy(c => c.Key.Kind).ThenBy(c => c.Key.Target)
            .Select(c => new
            {
                kind = AnnotationWire.AnchorKindName(c.Key.Kind),
                date = c.Key.Date,
                target = c.Key.Target,
                freeText = c.Value.FreeTextPreview is null
                    ? null
                    : new { preview = c.Value.FreeTextPreview, hasMore = c.Value.FreeTextHasMore, version = c.Value.FreeTextVersion },
                noteCount = c.Value.NoteCount,
                inherited = c.Value.Inherited.Select(l => new
                {
                    level = l.Level,
                    tabId = l.TabId,
                    tabName = TabName(l.TabNameEn, l.TabNameHe),
                    removed = l.Removed,
                    preview = l.Preview,
                    hasMore = l.HasMore,
                    noteCount = l.NoteCount
                })
            });
        return Json(new { scope = read.Context.Ref!.ScopeKey, cells });
    }
}
