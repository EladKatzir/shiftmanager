using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/CellLabels?scope&amp;kind&amp;date&amp;target</c> (UI-04): the owning calendar, the level,
/// the date and the row of a cell, in the caller's UI language — what the Cell Notes panel shows above the notes. Read-only,
/// no stored text of any note.
/// <para>Order exactly as <see cref="CellModel"/>: switch 404 → caller 401 → anchor 400 → resolver 404 (the read path's only
/// context source) → the caller may read the cell, else 404 (the same answer as a missing calendar: no title, no count). The
/// names come from <see cref="ICellLabelService"/>, which names a person or a shift only when the anchor validator accepts it.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class CellLabelsModel : AnnotationEndpointModel
{
    private readonly ICellLabelService _labels;

    public CellLabelsModel(AnnotationEndpointServices services, ICellLabelService labels) : base(services)
    {
        _labels = labels;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        if (!TryParseAnchor(Query("scope"), Query("kind"), Query("date"), QueryInt("target"), out var anchor, out var invalid))
            return invalid;

        var resolved = await ResolveForReadAsync(anchor.Calendar.ScopeKey, userId);
        if (resolved is not { } read || !read.Permissions.CanRead(anchor))
            return NotFound();

        var labels = await _labels.GetLabelsAsync(anchor, read.Context);
        return Json(new { calendar = labels.Calendar, level = labels.Level, date = labels.Date, row = labels.Row });
    }
}
