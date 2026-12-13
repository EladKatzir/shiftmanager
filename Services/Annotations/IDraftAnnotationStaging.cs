using ShiftManager.Models;
using ShiftManager.Models.Annotations;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// FND-07 (PDR-05): annotation edits made in Draft Mode. They are staged as <see cref="DraftAnnotationChange"/> rows
/// inside the caller's own active <see cref="DraftSession"/>, are visible only to the drafter, and are published or
/// dropped with the draft (05 §4, §5, §6, §8).
/// <para><b>Staging</b> applies the live write's rules (FND-01/03 validation, FND-04 authorization, in the same order:
/// session → resolver 404 → read-only 403 → validator → the pure rule 403 → data rules 400) and adds two of its own:
/// the session must be the caller's (unknown or another user's → <see cref="StageResult.NotFound"/>, the caller's own
/// session that is no longer active → <see cref="StageResult.Inactive"/>), and the cell must lie on the draft's
/// calendar (its calendar level or one of its tabs) inside the draft's week (→ <see cref="StageResult.Invalid"/>).
/// Nothing live is written and no realtime event is sent.</para>
/// <para><b>Commit</b> (<see cref="ApplyAsync"/>) runs inside <c>DraftLifecycle.CommitAsync</c>'s transaction: it
/// re-authorizes every change, re-checks versions, refuses to apply anything while a clash has no resolution
/// (<see cref="AnnotationClashException"/> → the caller rolls back → 409 <c>ANNOTATION_CLASHES</c>), applies the rest
/// as ordinary revisions carrying <c>ViaDraftSessionId</c> and deletes the session's staged rows. Events and audit rows
/// are written by <see cref="PublishAsync"/> only after the transaction committed.</para>
/// </summary>
public interface IDraftAnnotationStaging
{
    /// <summary>Whether <paramref name="draftSessionId"/> is <paramref name="userId"/>'s session, and active. Unknown
    /// and other users' sessions are the same answer (<see cref="DraftSessionAccess.NotFound"/>, no oracle).</summary>
    Task<DraftSessionAccess> CheckSessionAsync(int draftSessionId, int userId);

    /// <summary>Stages the Free Text of <paramref name="a"/>'s level (one change per anchor and draft: staging again
    /// replaces the text and keeps the first <c>BaseVersion</c>). Empty text stages a clear.
    /// <para><paramref name="baseVersion"/> is the version the drafter's editor was opened on (0 = no Free Text), as on
    /// the live save (R139). After every gate: at the first staging, a <paramref name="baseVersion"/> lower than the
    /// live version read there → <see cref="StageResult.FreeTextConflict"/> and nothing is staged; otherwise that same
    /// read is recorded as the change's <c>BaseVersion</c>, so a later live write still clashes at commit. Staging
    /// again: a <paramref name="baseVersion"/> lower than the recorded <c>BaseVersion</c> (an editor opened before the
    /// first staging) is the same conflict; the recorded base is never moved.</para></summary>
    Task<StageResult> StageFreeTextAsync(int draftSessionId, CellAnchor a, string text, int userId, int baseVersion);

    /// <summary>Stages a new Cell Note on <paramref name="a"/> (identified inside the draft by a new
    /// <c>StagedNoteKey</c>).</summary>
    Task<StageResult> StageNoteAddAsync(int draftSessionId, CellAnchor a, string text, int userId);

    /// <summary>Stages an edit of the live note <paramref name="cellNoteId"/> (one staged edit or delete per note and
    /// draft; the anchor comes from the stored note — row-id invariant).
    /// <para><paramref name="baseVersion"/> is the note version the drafter's editor was opened on, as on the live edit
    /// (R139). The version is compared only after every gate (an unknown, unreadable, hidden, deleted or foreign note
    /// is answered exactly as before — never by a version answer): lower than the live version read at the first
    /// staging, or lower than the recorded <c>BaseVersion</c> when staging again →
    /// <see cref="StageResult.NoteConflict"/>, nothing staged or replaced.</para></summary>
    Task<StageResult> StageNoteEditAsync(int draftSessionId, int cellNoteId, string text, int userId, int baseVersion);

    /// <summary>Stages the deletion of the live note <paramref name="cellNoteId"/>. Like the live delete (R111) the
    /// anchor validator is not re-run.</summary>
    Task<StageResult> StageNoteDeleteAsync(int draftSessionId, int cellNoteId, int userId);

    /// <summary>The session's staged changes (for the drafter's overlay), oldest first. The caller has checked that
    /// the session is the requester's.</summary>
    Task<IReadOnlyList<StagedAnnotationView>> GetStagedAsync(int draftSessionId);

    /// <summary>Whether the session has any staged change (an existence check: no row is loaded). The caller has
    /// checked that the session is the requester's.</summary>
    Task<bool> HasStagedAsync(int draftSessionId);

    /// <summary>What the commit would ask about now: the clashes of the session's changes that its owner may still
    /// apply (a change the owner may no longer write is reported at commit as unauthorized, not as a clash). A clash
    /// is a Free Text whose live version is not the staged base version, or a staged note edit/delete whose note
    /// changed, was deleted or vanished. Note adds never clash. The caller has checked the session's owner.</summary>
    Task<IReadOnlyList<AnnotationClash>> PreviewClashesAsync(int draftSessionId);

    /// <summary>
    /// The annotation pass of a draft commit. MUST run inside the commit transaction (enlists in
    /// <c>Database.CurrentTransaction</c>, never opens one; throws <see cref="InvalidOperationException"/> without one)
    /// and never catches <see cref="Microsoft.EntityFrameworkCore.DbUpdateException"/>. Order: resolutions naming a
    /// change outside the session, or a <c>useDraft</c> without its <see cref="AnnotationResolution.LiveVersion"/>
    /// (R113) → <see cref="AnnotationResolutionException"/>; re-authorize each change (refusals are reported, not
    /// applied); clashes among the rest — any without an allowed resolution (none, <c>useDraft</c> on a keep-live-only
    /// clash, or <c>useDraft</c> whose live version is no longer the current one) → <see cref="AnnotationClashException"/>
    /// before anything is written; apply; delete the session's staged rows.
    /// </summary>
    Task<AnnotationApplyResult> ApplyAsync(DraftSession session, IReadOnlyList<AnnotationResolution> resolutions,
        int actingUserId);

    /// <summary>The switch-off path of a commit: deletes the session's staged rows (inside the caller's transaction)
    /// and returns how many there were — reported as <c>annotationsNotPublished</c>.</summary>
    Task<int> DropStagedAsync(DraftSession session);

    /// <summary>After the commit transaction committed: one audit row per applied change (ids, kinds and text length
    /// only) and the content-free realtime events — one per applied anchor, or one
    /// <c>AnnotationsBulkChanged(CalendarKey, From, To)</c> for a calendar with more than
    /// <see cref="DraftAnnotationStaging.BulkThreshold"/> applied changes. Best effort: failures are logged.</summary>
    Task PublishAsync(AnnotationApplyResult result);
}

/// <summary>The answer of <see cref="IDraftAnnotationStaging.CheckSessionAsync"/>.</summary>
public enum DraftSessionAccess
{
    /// <summary>The caller's own active session.</summary>
    Active = 0,

    /// <summary>No such session, or another user's (404 — no existence oracle).</summary>
    NotFound = 1,

    /// <summary>The caller's own session, committed or discarded meanwhile (409 <c>DRAFT_INACTIVE</c>).</summary>
    Inactive = 2
}

/// <summary>The error keys of staging refusals that the live write has no key for. Each one is also a key of
/// SharedResources.resx and SharedResources.he-IL.resx.</summary>
public static class DraftAnnotationErrorKeys
{
    /// <summary>The cell is not on the draft's calendar (its calendar level or a tab of it), or its date is outside the
    /// draft's week; also every cell of a draft that has no annotation calendar (an on-call draft without an area).</summary>
    public const string OutsideDraft = "ANNOTATION_OUTSIDE_DRAFT";
}

/// <summary>The outcome of a staging call.</summary>
public abstract record StageResult
{
    private StageResult() { }

    /// <summary>Staged as change <paramref name="ChangeId"/> (no live write, no event).</summary>
    public sealed record Staged(int ChangeId) : StageResult;

    /// <summary>404: unknown or another user's session; a cell or note the caller cannot see.</summary>
    public sealed record NotFound : StageResult;

    /// <summary>409 <c>DRAFT_INACTIVE</c>: the caller's own session is no longer active.</summary>
    public sealed record Inactive : StageResult;

    /// <summary>403: readable but not writable by the caller.</summary>
    public sealed record Forbidden : StageResult;

    /// <summary>400: <paramref name="ErrorKey"/> is one of <see cref="AnnotationErrorKeys"/> or
    /// <see cref="DraftAnnotationErrorKeys"/>.</summary>
    public sealed record Invalid(string ErrorKey) : StageResult;

    /// <summary>409 <c>{ server }</c>, as the live Free Text save answers a stale editor (R139): the editor was opened
    /// on an older version than <paramref name="Server"/>. Nothing was staged.</summary>
    public sealed record FreeTextConflict(ServerFreeText Server) : StageResult;

    /// <summary>409 <c>{ server }</c>, as the live note edit answers a stale editor (R139). Nothing was staged.</summary>
    public sealed record NoteConflict(CellNoteView Server) : StageResult;
}

/// <summary>One staged change as the drafter's overlay shows it. <paramref name="Text"/> is null for a delete.</summary>
public sealed record StagedAnnotationView(
    int ChangeId,
    DraftAnnotationOp Op,
    CellAnchor Anchor,
    int? CellNoteId,
    Guid? StagedNoteKey,
    string? Text,
    int BaseVersion,
    DateTime UpdatedAt);

/// <summary>The live side of a clash. For a note, <paramref name="Text"/> is "" when it is deleted (the text of a
/// deleted note is never shown here — PDR-15), and the editor is the author of its latest revision.</summary>
public sealed record AnnotationLiveState(
    string Text,
    int Version,
    string? UpdatedByName,
    DateTime UpdatedAt,
    bool Deleted);

/// <summary>A staged change the live state moved away from. <paramref name="Live"/> is null for a vanished note.
/// <paramref name="KeepLiveOnly"/>: the draft side cannot be applied (the note vanished or was deleted), so
/// <see cref="AnnotationResolutionChoice.KeepLive"/> is the only allowed answer.</summary>
public sealed record AnnotationClash(
    int ChangeId,
    DraftAnnotationOp Op,
    CellAnchor Anchor,
    AnnotationLiveState? Live,
    string? DraftText,
    bool KeepLiveOnly);

/// <summary>How the drafter resolved one clash. Wire: <c>"keepLive"</c> | <c>"useDraft"</c>.</summary>
public enum AnnotationResolutionChoice
{
    KeepLive = 1,
    UseDraft = 2
}

/// <summary>
/// One entry of a commit request's <c>annotationResolutions</c>. Wire (05 §6, additive field per R113):
/// <c>{ changeId: int, choice: "keepLive" | "useDraft", liveVersion?: int }</c>.
/// <para><see cref="LiveVersion"/> is the live version the drafter saw in the clash dialog and chose to override. It
/// is REQUIRED for <c>useDraft</c> (missing → 400 <c>INVALID_ANNOTATION_RESOLUTIONS</c>); when it differs from the
/// live version read inside the commit transaction, the clash moved again after the preview, so the resolution counts
/// as unresolved and the commit answers 409 <c>ANNOTATION_CLASHES</c> with the fresh clash (05 §8 step 3) — a newer
/// live edit is never overwritten without asking. <c>keepLive</c> needs no version (ignored if sent).</para>
/// </summary>
public sealed record AnnotationResolution(int ChangeId, AnnotationResolutionChoice Choice, int? LiveVersion = null);

/// <summary>A change the commit did not apply because the drafter may no longer write it (grant removed, tab
/// deactivated or deleted, calendar no longer viewable) or because a data rule refused it.
/// <paramref name="Reason"/>: <c>"unauthorized"</c> or an error key.</summary>
public sealed record RefusedAnnotation(int ChangeId, DraftAnnotationOp Op, CellAnchor Anchor, string Reason);

/// <summary>A change the commit applied: <paramref name="EntityId"/> is the Free Text or note row,
/// <paramref name="Version"/> its new version, <paramref name="Kind"/> <c>"freeText"</c> | <c>"note"</c>,
/// <paramref name="ChangeType"/> as on the live event (<c>saved</c>, <c>cleared</c>, <c>created</c>, <c>edited</c>,
/// <c>deleted</c>).</summary>
public sealed record AppliedAnnotation(
    int ChangeId,
    DraftAnnotationOp Op,
    CellAnchor Anchor,
    int EntityId,
    int Version,
    string Kind,
    string ChangeType,
    int TextLength);

/// <summary>The outcome of <see cref="IDraftAnnotationStaging.ApplyAsync"/>. <paramref name="Unchanged"/> counts
/// changes whose text already equalled the live text (nothing written, no event).</summary>
public sealed record AnnotationApplyResult(
    int DraftSessionId,
    IReadOnlyList<AppliedAnnotation> Applied,
    IReadOnlyList<int> KeptLive,
    IReadOnlyList<RefusedAnnotation> Unauthorized,
    IReadOnlyList<RefusedAnnotation> Rejected,
    int Unchanged);

/// <summary>The annotation part of a draft commit result (05 §6: <c>annotationsApplied</c>,
/// <c>annotationsNotPublished</c>).</summary>
public sealed record DraftAnnotationCommitSummary(
    int Applied,
    int NotPublished,
    IReadOnlyList<int> KeptLive,
    IReadOnlyList<RefusedAnnotation> Unauthorized,
    IReadOnlyList<RefusedAnnotation> Rejected);

/// <summary>A clash had no (allowed) resolution at commit: nothing was applied — the caller rolls the whole commit
/// back, scheduling cells included — and answers 409 <c>ANNOTATION_CLASHES</c> with <see cref="Clashes"/>, the
/// current clash list, so the dialog can ask again.</summary>
public sealed class AnnotationClashException : Exception
{
    public AnnotationClashException(IReadOnlyList<AnnotationClash> clashes)
        : base("The draft has annotation clashes without a resolution.")
    {
        Clashes = clashes ?? throw new ArgumentNullException(nameof(clashes));
    }

    public AnnotationClashException() : this(Array.Empty<AnnotationClash>()) { }

    public AnnotationClashException(string message) : base(message)
    {
        Clashes = Array.Empty<AnnotationClash>();
    }

    public AnnotationClashException(string message, Exception innerException) : base(message, innerException)
    {
        Clashes = Array.Empty<AnnotationClash>();
    }

    public IReadOnlyList<AnnotationClash> Clashes { get; }
}

/// <summary>A commit request's <c>annotationResolutions</c> names a change that is not in the session (or names one
/// twice): nothing is applied — the caller rolls back and answers 400.</summary>
public sealed class AnnotationResolutionException : Exception
{
    public AnnotationResolutionException(IReadOnlyList<int> changeIds)
        : base("annotationResolutions names changes that are not in this draft session.")
    {
        ChangeIds = changeIds ?? throw new ArgumentNullException(nameof(changeIds));
    }

    public AnnotationResolutionException() : this(Array.Empty<int>()) { }

    public AnnotationResolutionException(string message) : base(message)
    {
        ChangeIds = Array.Empty<int>();
    }

    public AnnotationResolutionException(string message, Exception innerException) : base(message, innerException)
    {
        ChangeIds = Array.Empty<int>();
    }

    public IReadOnlyList<int> ChangeIds { get; }
}
