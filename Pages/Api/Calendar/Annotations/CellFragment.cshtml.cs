using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.ViewComponents;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/CellFragment?scope&amp;kind&amp;date&amp;target[&amp;draftSessionId][&amp;compact=1]</c>
/// (05 §6, UI-02): the server-rendered annotation layer of ONE anchor — <c>{ version, html, indicators:[{ rowId,
/// shiftTypeId?, hasAnnotations }] }</c>. <c>html</c> is exactly the <c>_CellAnnotation</c> partial the full grid render
/// uses, for both levels (the viewed level's text and notes, the other level read-only), so a live patch can never differ
/// from a reload; JS only swaps it in. <c>version</c> is the viewed level's Free Text version, kept while the text is
/// cleared (0 only when the level never had one): the patcher drops answers older than the element's <c>data-annot-v</c>.
/// <para>Same pipeline as <see cref="CellModel"/> (FND-05): switch 404 → caller 401 → anchor 400 → the draft gate (below)
/// → the Project-bounded resolver 404 (a calendar the caller may not view, another Project, another molecule — never a
/// 403). The write flags in the markup are the authorizer's pure members fed with the validator's facts, exactly as
/// <c>GET Cell</c> computes them.</para>
/// <para>FND-07 / UI-06: an optional <c>draftSessionId</c> (owner only; unknown or another user's session 404, the caller's
/// own inactive session 409 <c>DRAFT_INACTIVE</c>, a malformed id 400 — checked right after the anchor, before the
/// resolver, as <c>GET Cell</c> does) renders the drafter's staged Free Text for this level with a "draft" marker.
/// Without it a staged value is never drawn.</para>
/// <para><c>compact=1</c> (additive): the month-view variant (glyph and count only). A date header is always the header
/// variant.</para>
/// <para><b>html is empty</b> (with the stored <c>version</c>) for a cell the grid would draw no layer for: nothing to show (R116:
/// a writer's empty or cleared-only slot / person day has no per-cell controls). A date header keeps its container for a
/// writer, whatever it holds — exactly the grid's gate (UI-02-FX F3).</para>
/// <para><b>indicators</b> are the chip indicators this anchor drives: a shift slot lights the By Person chips of that
/// shift type on the date (<c>{ rowId:"shift-{type}", shiftTypeId }</c>), a person's day lights the By Shift chips of that
/// person (<c>{ rowId:"user-{id}" }</c>); a header or duty slot drives none. <c>hasAnnotations</c> = the viewed level has
/// Free Text or a live note there (inherited and staged values do not count).</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class CellFragmentModel : AnnotationEndpointModel
{
    private readonly ICellAnnotationHtmlRenderer _renderer;
    private readonly IDraftAnnotationStaging? _staging;

    /// <param name="services">The shared endpoint bundle.</param>
    /// <param name="renderer">Renders the shared partial.</param>
    /// <param name="staging">FND-07: the draft overlay (always injected in the app; a <c>draftSessionId</c> without it is a
    /// configuration error).</param>
    public CellFragmentModel(AnnotationEndpointServices services, ICellAnnotationHtmlRenderer renderer,
        IDraftAnnotationStaging? staging = null) : base(services)
    {
        _renderer = renderer;
        _staging = staging;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        if (!TryParseAnchor(Query("scope"), Query("kind"), Query("date"), QueryInt("target"), out var anchor, out var invalid))
            return invalid;

        var (draftError, draftSessionId) = await CheckDraftSessionAsync(_staging, userId, "CellFragment");
        if (draftError != null)
            return draftError;

        var resolved = await ResolveForReadAsync(anchor.Calendar.ScopeKey, userId);
        if (resolved is not { } read || !read.Permissions.CanRead(anchor))
            return NotFound();
        var permissions = read.Permissions;

        // Write flags: the validator's facts (roster, desk of the subject) on a writable level, as GET Cell computes them.
        var (writable, subject) = await WriteFactsAsync(read.Context, anchor);

        // The same range read the grid uses (two annotation queries), narrowed to this one day and anchor.
        // SEC-1: a person the Team page does not list is a person with nothing stored, as an unknown id is answered.
        // The staged overlay below follows the same gate (TM-01, carried from the OV-01 re-review): a hidden person is an
        // unknown id, staged values included.
        var hidden = await Services.TeamRoster.HidesAsync(read.Context, anchor);
        var range = hidden
            ? AnnotationRange.Empty
            : await Services.Annotations.GetRangeAsync(anchor.Calendar, anchor.Date, anchor.Date);
        var canWrite = writable && permissions.CanWriteFreeText(anchor, subject);
        var canAddNote = writable && permissions.CanCreateNote(anchor);

        var culture = CultureInfo.CurrentUICulture;
        var summary = range.Cells.TryGetValue((anchor.Kind, anchor.Date, anchor.TargetId), out var found) ? found : null;
        var liveVersion = summary?.FreeTextVersion ?? range.ClearedVersion(anchor.Kind, anchor.Date, anchor.TargetId);

        // UI-06: the drafter's overlay of this cell, grouped and drawn by the grid's own code (staged Free Text with its
        // "changed live" flag when the live version moved under it; staged note changes only mark the cell as draft).
        StagedFreeTextView? staged = null;
        var stagedNoteChanges = 0;
        if (draftSessionId is int draftId && !hidden)
        {
            var stagedCells = CalendarAnnotationGridBuilder.GroupStaged(
                await StagedForCellAsync(_staging!, draftId, anchor), anchor.Calendar.ScopeKey);
            if (stagedCells.TryGetValue((anchor.Kind, anchor.Date, anchor.TargetId), out var stagedHere))
            {
                staged = CalendarAnnotationGridBuilder.StagedView(stagedHere, liveVersion);
                stagedNoteChanges = stagedHere.NoteChanges;
            }
        }

        var view = summary is null
            ? CalendarAnnotationGridBuilder.Blank(canWrite, canAddNote, staged, liveVersion, stagedNoteChanges)
            : CalendarAnnotationGridBuilder.From(summary, canWrite, canAddNote, culture, staged, stagedNoteChanges);

        // UI-02-FX F3: the grid's own gate (Default.cshtml for a header, _CalendarRow.cshtml for a cell). A cell has a layer only when
        // there is something to show (own text, a live note, an inherited level, a staged value): a writer's EMPTY or cleared-only
        // cell has none (R116), so the fragment answers an empty html (and still the stored version). A date header is drawn when
        // it has something OR the caller writes headers (the grid's HeaderWritable: permissions alone, no date window), as a blank
        // view with the stored cleared version, built exactly as the grid builds it.
        var drawn = view.HasAnything;
        if (!drawn && anchor.Kind == AnnotationAnchorKind.DateHeader
            && permissions.CanWriteFreeText(new CellAnchor(anchor.Calendar, AnnotationAnchorKind.DateHeader, anchor.Date, 0), SubjectFacts.None))
        {
            view = CalendarAnnotationGridBuilder.Blank(canWrite: true, canAddNote: false, version: view.Version);
            drawn = true;
        }

        var variant = anchor.Kind == AnnotationAnchorKind.DateHeader
            ? CellAnnotationVariant.Header
            : Query("compact") == "1" ? CellAnnotationVariant.Compact : CellAnnotationVariant.Cell;
        var html = drawn
            ? await _renderer.RenderAsync(new CellAnnotationPartialModel(anchor.Kind, anchor.Date, anchor.TargetId, variant, view))
            : string.Empty;

        var hasAnnotations = view.HasOwnContent;
        var indicators = new List<object>();
        switch (anchor.Kind)
        {
            case AnnotationAnchorKind.ShiftSlot:
                indicators.Add(new
                {
                    rowId = string.Create(CultureInfo.InvariantCulture, $"shift-{anchor.TargetId}"),
                    shiftTypeId = anchor.TargetId,
                    hasAnnotations
                });
                break;
            case AnnotationAnchorKind.PersonDay:
                indicators.Add(new
                {
                    rowId = string.Create(CultureInfo.InvariantCulture, $"user-{anchor.TargetId}"),
                    hasAnnotations
                });
                break;
        }

        return Json(new { version = view.Version, html, indicators });
    }
}
