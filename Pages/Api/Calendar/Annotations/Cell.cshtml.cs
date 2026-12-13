using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// <c>GET /Api/Calendar/Annotations/Cell?scope&amp;kind&amp;date&amp;target</c> (05 §6): one cell — the viewed level's Free
/// Text (also when cleared, so the editor has its base version — W2), its notes (deleted ones flagged, text withheld —
/// R106), the other level(s) read-only, and the caller's permission flags.
/// <para>Order: switch 404 → caller 401 → anchor 400 → resolver 404 (the read path's only context source, M-6). The
/// write flags are then the pure members of the caller's permissions, fed with the anchor validator's facts — the
/// validator runs only after the resolver, and only on a writable level; a cell it refuses is readable but takes no
/// write (every write flag false, as the write endpoints would answer) — except <c>canDelete</c>, which like
/// <c>POST NoteDelete</c> does not depend on the validator (R111).</para>
/// <para>FND-07: an optional <c>draftSessionId</c> (owner only) adds <c>staged</c> — the drafter's staged values for this
/// cell's level: <c>{ freeText:{ changeId, text, baseVersion } | null, notes:[{ changeId, op, noteId, stagedNoteKey,
/// text }] }</c>. An unknown or another user's session is 404, the caller's own inactive session 409
/// <c>DRAFT_INACTIVE</c>, a malformed id 400 — checked right after the anchor, before the resolver. Without
/// <c>draftSessionId</c> the answer is exactly FND-05's.</para>
/// <para>TM-01: <c>surface=team</c> (exactly one such parameter, no other value) is what the Team page's read-only panel
/// asks with. It only narrows the answer — every write flag false, <c>canDelete</c> too, notes not editable or restorable —
/// and never widens it; <c>canOpenSource</c> is the same as without it. A person the Team page does not list has no staged
/// overlay either (SEC-1): with a <c>draftSessionId</c> the answer is the one for an unknown id.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class CellModel : AnnotationEndpointModel
{
    private readonly IDraftAnnotationStaging? _staging;

    /// <param name="services">The shared endpoint bundle.</param>
    /// <param name="staging">FND-07: the draft overlay (always injected in the app; optional so FND-05's constructions
    /// stay valid — a <c>draftSessionId</c> without it is a configuration error).</param>
    public CellModel(AnnotationEndpointServices services, IDraftAnnotationStaging? staging = null) : base(services)
    {
        _staging = staging;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var (error, userId) = await BeginAsync();
        if (error != null)
            return error;

        if (!TryParseAnchor(Query("scope"), Query("kind"), Query("date"), QueryInt("target"), out var anchor, out var invalid))
            return invalid;

        // FND-07: the draft overlay's session gate (owner only; 404 / 409), before anything about the calendar is read.
        var (draftError, draftSessionId) = await CheckDraftSessionAsync(_staging, userId, "Cell");
        if (draftError != null)
            return draftError;

        var resolved = await ResolveForReadAsync(anchor.Calendar.ScopeKey, userId);
        if (resolved is not { } read || !read.Permissions.CanRead(anchor))
            return NotFound();
        var permissions = read.Permissions;

        // Write flags need the validator's facts (roster, desk of the subject); a read-only level never writes.
        var (writable, subject) = await WriteFactsAsync(read.Context, anchor);

        // TM-01: the Team page's read-only panel asks with surface=team (exactly one such parameter). It can only NARROW the answer:
        // on the viewer's own desk the scope is writable for them (their Overview), but a Team surface has no write path, so
        // no write flag is offered (canOpenSource is not touched). Any other value, or a repeated one, is ignored.
        var teamSurface = Query("surface") == "team";
        if (teamSurface)
            (writable, subject) = (false, SubjectFacts.None);

        // SEC-1: a person the Team page does not list is a person with nothing stored, as an unknown id is answered.
        // The staged overlay below follows the same gate (TM-01, carried from the OV-01 re-review): a hidden person is an
        // unknown id, staged values included.
        var hidden = await Services.TeamRoster.HidesAsync(read.Context, anchor);
        var cell = hidden
            ? CellAnnotationDetail.Empty(anchor)
            : await Services.Annotations.GetCellAsync(anchor);
        var notes = cell.Notes.Select(n =>
        {
            var facts = new NoteFacts(n.Id, n.AuthorUserId, n.Deleted, anchor, n.Deleted ? n.DeletionKind : null);
            return new
            {
                id = n.Id,
                authorName = n.AuthorName,
                mine = n.AuthorUserId == userId,
                text = n.Text,
                version = n.Version,
                createdAt = n.CreatedAt,
                updatedAt = n.UpdatedAt,
                deleted = n.Deleted,
                canEdit = writable && permissions.CanEditNote(facts),
                // R111: delete needs no valid cell (as POST NoteDelete) — only a writable level and the delete rule.
                canDelete = !teamSurface && read.Context.ReadOnlyReason is null && permissions.CanDeleteNote(facts).Allowed,
                canRestore = writable && permissions.CanRestoreNote(facts)
            };
        });
        var inherited = cell.Inherited.Select(l => new
        {
            level = l.Level,
            tabId = l.TabId,
            tabName = TabName(l.TabNameEn, l.TabNameHe),
            removed = l.Removed,
            freeText = l.FreeText is null ? null : FreeTextJson(l.FreeText),
            notes = l.Notes.Select(n => new
            {
                id = n.Id,
                authorName = n.AuthorName,
                mine = n.AuthorUserId == userId,
                text = n.Text,
                version = n.Version,
                createdAt = n.CreatedAt,
                updatedAt = n.UpdatedAt
            })
        });

        var canAddNote = writable && permissions.CanCreateNote(anchor);
        var body = new
        {
            anchor = new
            {
                scope = anchor.Calendar.ScopeKey,
                kind = AnnotationWire.AnchorKindName(anchor.Kind),
                date = anchor.Date,
                target = anchor.TargetId
            },
            level = anchor.Calendar.TabId.HasValue ? "tab" : "calendar",
            freeText = cell.FreeText is null ? null : FreeTextJson(cell.FreeText),
            notes,
            inherited,
            permissions = new
            {
                canWriteFreeText = writable && permissions.CanWriteFreeText(anchor, subject),
                canAddNote,
                canNotify = writable && permissions.CanNotify(anchor),
                // "Open in Overview" (UI-03): not for a Team projection — that desk is not the caller's active desk.
                canOpenSource = read.Context.ReadOnlyReason != CalendarReadOnlyReason.TeamProjection
            }
        };
        if (draftSessionId is not int draftId)
            return Json(body);

        // The drafter's staged values for exactly this level and cell (UI-02's CellFragment reuses this overlay).
        // A person the Team page does not list has no staged overlay either (SEC-1): the answer of an unknown id.
        var staged = hidden
            ? Array.Empty<StagedAnnotationView>()
            : await StagedForCellAsync(_staging!, draftId, anchor);
        var stagedFreeText = staged.LastOrDefault(v => v.Op == ShiftManager.Models.Annotations.DraftAnnotationOp.FreeTextSet);
        return Json(new
        {
            body.anchor,
            body.level,
            body.freeText,
            body.notes,
            body.inherited,
            body.permissions,
            staged = new
            {
                freeText = stagedFreeText is null
                    ? null
                    : new { changeId = stagedFreeText.ChangeId, text = stagedFreeText.Text, baseVersion = stagedFreeText.BaseVersion },
                notes = staged.Where(v => v.Op != ShiftManager.Models.Annotations.DraftAnnotationOp.FreeTextSet)
                    .Select(v => new { changeId = v.ChangeId, op = v.Op, noteId = v.CellNoteId, stagedNoteKey = v.StagedNoteKey, text = v.Text })
            }
        });
    }
}
