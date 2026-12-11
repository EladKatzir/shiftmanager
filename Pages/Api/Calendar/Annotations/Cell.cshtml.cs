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
/// <c>POST NoteDelete</c> does not depend on the validator (R111). <c>draftSessionId</c> is FND-07's.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class CellModel : AnnotationEndpointModel
{
    public CellModel(AnnotationEndpointServices services) : base(services) { }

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
        var permissions = read.Permissions;

        // Write flags need the validator's facts (roster, desk of the subject); a read-only level never writes.
        var writable = false;
        var subject = SubjectFacts.None;
        if (read.Context.ReadOnlyReason is null)
        {
            var validation = await Services.Validator.ValidateAsync(anchor);
            writable = validation.Ok;
            subject = validation.SubjectFacts;
        }

        var cell = await Services.Annotations.GetCellAsync(anchor);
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
                canDelete = read.Context.ReadOnlyReason is null && permissions.CanDeleteNote(facts).Allowed,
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
        return Json(new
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
        });
    }
}
