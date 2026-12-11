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
/// from a reload; JS only swaps it in. <c>version</c> is the viewed level's Free Text version (0 = none): the patcher drops
/// answers older than the element's <c>data-annot-v</c>.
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

        int? draftSessionId = null;
        if (Request.Query.ContainsKey("draftSessionId"))
        {
            if (QueryInt("draftSessionId") is not int sessionId || sessionId <= 0)
                return BadRequestError("INVALID_REQUEST", "draftSessionId must be a positive integer.");
            var staging = _staging
                ?? throw new InvalidOperationException("GET CellFragment with draftSessionId needs IDraftAnnotationStaging.");
            switch (await staging.CheckSessionAsync(sessionId, userId))
            {
                case DraftSessionAccess.NotFound:
                    return NotFound();
                case DraftSessionAccess.Inactive:
                    return Json(new
                    {
                        error = DraftAnnotationWire.DraftInactiveError,
                        message = Services.Localizer["Calendar_Error_DraftInactive"].Value
                    }, StatusCodes.Status409Conflict);
            }
            draftSessionId = sessionId;
        }

        var resolved = await ResolveForReadAsync(anchor.Calendar.ScopeKey, userId);
        if (resolved is not { } read || !read.Permissions.CanRead(anchor))
            return NotFound();
        var permissions = read.Permissions;

        // Write flags: the validator's facts (roster, desk of the subject) on a writable level, as GET Cell computes them.
        var writable = false;
        var subject = SubjectFacts.None;
        if (read.Context.ReadOnlyReason is null)
        {
            var validation = await Services.Validator.ValidateAsync(anchor);
            writable = validation.Ok;
            subject = validation.SubjectFacts;
        }

        // The same range read the grid uses (two annotation queries), narrowed to this one day and anchor.
        var range = await Services.Annotations.GetRangeAsync(anchor.Calendar, anchor.Date, anchor.Date);
        var canWrite = writable && permissions.CanWriteFreeText(anchor, subject);
        var canAddNote = writable && permissions.CanCreateNote(anchor);

        StagedFreeTextView? staged = null;
        if (draftSessionId is int draftId)
        {
            var last = (await _staging!.GetStagedAsync(draftId))
                .Where(v => v.Op == DraftAnnotationOp.FreeTextSet
                            && string.Equals(v.Anchor.Calendar.ScopeKey, anchor.Calendar.ScopeKey, StringComparison.Ordinal)
                            && v.Anchor.Kind == anchor.Kind && v.Anchor.Date == anchor.Date && v.Anchor.TargetId == anchor.TargetId)
                .LastOrDefault();
            if (last is not null)
                staged = new StagedFreeTextView(last.Text ?? string.Empty, last.ChangeId);
        }

        var culture = CultureInfo.CurrentUICulture;
        var summary = range.Cells.TryGetValue((anchor.Kind, anchor.Date, anchor.TargetId), out var found) ? found : null;
        var view = summary is null
            ? CalendarAnnotationGridBuilder.Blank(canWrite, canAddNote, staged)
            : CalendarAnnotationGridBuilder.From(summary, canWrite, canAddNote, culture, staged);

        var variant = anchor.Kind == AnnotationAnchorKind.DateHeader
            ? CellAnnotationVariant.Header
            : Query("compact") == "1" ? CellAnnotationVariant.Compact : CellAnnotationVariant.Cell;
        var html = await _renderer.RenderAsync(new CellAnnotationPartialModel(anchor.Kind, anchor.Date, anchor.TargetId, variant, view));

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
