using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// FND-07 (PDR-05): see <see cref="IDraftAnnotationStaging"/> for the contract. The remarks here are about how it is
/// kept.
/// <para><b>No query filters apply</b> to <c>DraftSessions</c> (sandboxes keyed by OwnerUserId, see
/// <c>DraftLifecycle</c>) or to <c>DraftAnnotationChanges</c> / the annotation tables (not IBelongsToCompany, by
/// design). Isolation is the session owner check here plus the Project-bounded resolver and the authorizer, which run
/// for every staged change at staging time and again at commit.</para>
/// <para><b>Transactions.</b> Staging writes one row in one SaveChanges. <see cref="ApplyAsync"/> never opens a
/// transaction: it runs inside <c>DraftLifecycle.CommitAsync</c>'s (BEGIN IMMEDIATE on SQLite, so no other writer can
/// move a version between the clash check and the write), and every exception — an unresolved clash, a foreign
/// resolution, any <see cref="DbUpdateException"/> — propagates so that the caller's transaction rolls back.</para>
/// </summary>
public sealed class DraftAnnotationStaging : IDraftAnnotationStaging
{
    /// <summary>More applied changes than this on one calendar → one <c>AnnotationsBulkChanged</c> instead of one
    /// event per anchor (05 §8, §10).</summary>
    public const int BulkThreshold = 20;

    private const string UnauthorizedReason = "unauthorized";
    private const string FreeTextKind = "freeText";
    private const string NoteKind = "note";
    private const int SqliteConstraint = 19;
    private const int SqliteConstraintUnique = 2067;

    private readonly AppDbContext _db;
    private readonly ICalendarScopeResolver _resolver;
    private readonly ICalendarAnnotationAuthorizer _authorizer;
    private readonly ICalendarAnnotationService _annotations;
    private readonly ICalendarNotificationService _notifications;
    private readonly IAuditLogService _audit;
    private readonly ITeamProjectionRoster _teamRoster;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DraftAnnotationStaging> _logger;
    private readonly IDraftSessionRequestCache? _sessionCache;

    /// <param name="db">The scoped database context (the staged rows and the draft sessions).</param>
    /// <param name="resolver">Resolves an anchor into the calendar scope it belongs to.</param>
    /// <param name="authorizer">What the drafter may write, checked at staging and again at commit.</param>
    /// <param name="annotations">The live annotation service the commit applies the staged changes through.</param>
    /// <param name="notifications">Content-free live events after a commit.</param>
    /// <param name="audit">The audit log (ids, kinds and lengths only, never the text).</param>
    /// <param name="teamRoster">The Team projection roster gate.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="sessionCache">FX-5 (R143): the request's draft-session cache (registered scoped). Only
    /// <see cref="CheckSessionAsync"/> uses it, the read-only gate of a render and of an annotation endpoint; staging,
    /// commit and discard read the session themselves. Without it (built by hand) <see cref="CheckSessionAsync"/> reads the row, as before.</param>
    public DraftAnnotationStaging(
        AppDbContext db,
        ICalendarScopeResolver resolver,
        ICalendarAnnotationAuthorizer authorizer,
        ICalendarAnnotationService annotations,
        ICalendarNotificationService notifications,
        IAuditLogService audit,
        ITeamProjectionRoster teamRoster,
        TimeProvider timeProvider,
        ILogger<DraftAnnotationStaging> logger,
        IDraftSessionRequestCache? sessionCache = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
        _annotations = annotations ?? throw new ArgumentNullException(nameof(annotations));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _teamRoster = teamRoster ?? throw new ArgumentNullException(nameof(teamRoster));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _sessionCache = sessionCache;
    }

    // =================================================================================================================
    // Session
    // =================================================================================================================

    public async Task<DraftSessionAccess> CheckSessionAsync(int draftSessionId, int userId)
    {
        // FX-5 (R143): the gate of a render (the grid builder, the Draft-commit hook) and of an annotation endpoint. The page
        // has usually read this very session already: from the request's cache, no second read. The write paths below
        // (BeginStageAsync, ApplyAsync, DropStagedAsync) keep reading the row themselves.
        var session = _sessionCache is not null
            ? await _sessionCache.GetAsync(draftSessionId)
            : await LoadSessionAsync(draftSessionId);
        return Access(session, userId);
    }

    private Task<DraftSession?> LoadSessionAsync(int draftSessionId) =>
        draftSessionId <= 0
            ? Task.FromResult<DraftSession?>(null)
            // DraftSessions carry no tenant query filter (sandboxes keyed by OwnerUserId); the owner is checked next.
            : _db.DraftSessions.AsNoTracking().FirstOrDefaultAsync(d => d.Id == draftSessionId);

    private static DraftSessionAccess Access(DraftSession? session, int userId)
    {
        // Precedent OnCall.cshtml.cs OwnsActiveDraftAsync: owner == caller. Another user's session is the same 404 as
        // an unknown id; only the caller's own session may say "no longer active".
        if (session is null || userId <= 0 || session.OwnerUserId != userId)
            return DraftSessionAccess.NotFound;
        return session.Status == DraftSessionStatus.Active ? DraftSessionAccess.Active : DraftSessionAccess.Inactive;
    }

    /// <summary>The annotation calendar a draft covers (its calendar level; its tabs share the CalendarKey). Null when
    /// the draft has none (an on-call draft without an area). Overview has no draft.</summary>
    internal static CalendarRef? DraftCalendarOf(DraftSession session) => session.Surface switch
    {
        DraftSurface.Shifts when session.MoleculeId is > 0 && session.JobTypeId is null or > 0 =>
            CalendarRef.Shifts(session.MoleculeId.Value, session.JobTypeId),
        DraftSurface.Chores when session.MoleculeId is > 0 => CalendarRef.Chores(session.MoleculeId.Value),
        DraftSurface.OnCall when session.AreaId is > 0 => CalendarRef.OnDuty(session.AreaId.Value),
        _ => null
    };

    private static bool IsInDraft(DraftSession session, CellAnchor anchor)
    {
        var calendar = DraftCalendarOf(session);
        return calendar is not null
            && string.Equals(anchor.Calendar.CalendarKey, calendar.CalendarKey, StringComparison.Ordinal)
            && anchor.Date >= session.WeekStart
            && anchor.Date <= session.WeekEnd;
    }

    /// <summary>The steps every staging call shares before the cell: the session (404 / 409).</summary>
    private async Task<(DraftSession? Session, StageResult? Refusal)> BeginStageAsync(int draftSessionId, int userId)
    {
        var session = await LoadSessionAsync(draftSessionId);
        return Access(session, userId) switch
        {
            DraftSessionAccess.NotFound => (null, new StageResult.NotFound()),
            DraftSessionAccess.Inactive => (null, new StageResult.Inactive()),
            _ => (session, null)
        };
    }

    private static StageResult? MapGate(AnnotationWriteAccess access) => access.Status switch
    {
        AnnotationAccessStatus.Ok => null,
        AnnotationAccessStatus.NotFound => new StageResult.NotFound(),
        AnnotationAccessStatus.Forbidden => new StageResult.Forbidden(),
        _ => new StageResult.Invalid(GateErrorKey(access))
    };

    private static string GateErrorKey(AnnotationWriteAccess access) =>
        access.Rejection == AnchorRejection.DateOutOfRange
            ? AnnotationErrorKeys.DateOutOfRange
            : AnnotationErrorKeys.InvalidAnchor;

    // =================================================================================================================
    // Staging
    // =================================================================================================================

    public async Task<StageResult> StageFreeTextAsync(int draftSessionId, CellAnchor a, string text, int userId,
        int baseVersion)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(text);
        var (session, refusal) = await BeginStageAsync(draftSessionId, userId);
        if (refusal is not null)
            return refusal;
        // Request vs the caller's own session only — says nothing about any calendar the caller cannot see.
        if (!IsInDraft(session!, a))
            return new StageResult.Invalid(DraftAnnotationErrorKeys.OutsideDraft);

        var access = await _authorizer.AuthorizeWriteAsync(a, userId);
        if (MapGate(access) is { } gate)
            return gate;
        if (!access.Permissions.CanWriteFreeText(a, access.SubjectFacts))
            return new StageResult.Forbidden();

        var normalized = AnnotationTextNormalizer.Normalize(text);
        if (normalized.Length > AnnotationTextNormalizer.FreeTextMaxLength)
            return new StageResult.Invalid(AnnotationErrorKeys.TooLong);

        var scopeKey = a.Calendar.ScopeKey;
        var kind = a.Kind;
        var date = a.Date;
        var target = a.TargetId;
        var existing = await _db.DraftAnnotationChanges.FirstOrDefaultAsync(c =>
            c.DraftSessionId == draftSessionId && c.Op == DraftAnnotationOp.FreeTextSet && c.ScopeKey == scopeKey
            && c.AnchorKind == kind && c.Date == date && c.TargetId == target);
        if (existing is not null)
        {
            // R139: an editor opened before the staged change's base must not replace the staged text.
            if (baseVersion < existing.BaseVersion)
                return new StageResult.FreeTextConflict(ServerFreeTextOf(await ReadLiveFreeTextAsync(a)));
            // One change per anchor and draft; the base version stays the one of the FIRST staging (05 §8).
            existing.Text = normalized;
            existing.UpdatedAt = UtcNow();
            await _db.SaveChangesAsync();
            return new StageResult.Staged(existing.Id);
        }

        // R139: ONE read is both compared with the editor's version and recorded as the base — a stale editor is
        // answered like the live save (409 { server }, nothing staged) and a later live write still clashes at commit.
        var live = await ReadLiveFreeTextAsync(a);
        var liveVersion = live?.Version ?? 0;
        if (baseVersion < liveVersion)
            return new StageResult.FreeTextConflict(ServerFreeTextOf(live));
        var change = await NewChangeAsync(draftSessionId, a, DraftAnnotationOp.FreeTextSet);
        change.Text = normalized;
        change.BaseVersion = liveVersion;
        _db.DraftAnnotationChanges.Add(change);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // The same drafter staged this anchor twice at once (double click): the other request won; take its row.
            _db.Entry(change).State = EntityState.Detached;
            var winner = await _db.DraftAnnotationChanges.FirstAsync(c =>
                c.DraftSessionId == draftSessionId && c.Op == DraftAnnotationOp.FreeTextSet && c.ScopeKey == scopeKey
                && c.AnchorKind == kind && c.Date == date && c.TargetId == target);
            // R139: the winner may have been staged on a newer live version than this editor was opened on (another
            // tab): the same rule as staging again — its text is not replaced, the live value is answered.
            if (baseVersion < winner.BaseVersion)
                return new StageResult.FreeTextConflict(ServerFreeTextOf(await ReadLiveFreeTextAsync(a)));
            winner.Text = normalized;
            winner.UpdatedAt = UtcNow();
            await _db.SaveChangesAsync();
            return new StageResult.Staged(winner.Id);
        }
        return new StageResult.Staged(change.Id);
    }

    public async Task<StageResult> StageNoteAddAsync(int draftSessionId, CellAnchor a, string text, int userId)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(text);
        var (session, refusal) = await BeginStageAsync(draftSessionId, userId);
        if (refusal is not null)
            return refusal;
        if (!IsInDraft(session!, a))
            return new StageResult.Invalid(DraftAnnotationErrorKeys.OutsideDraft);

        var access = await _authorizer.AuthorizeWriteAsync(a, userId);
        if (MapGate(access) is { } gate)
            return gate;
        if (!access.Permissions.CanCreateNote(a))
            return new StageResult.Forbidden();

        if (CheckNoteText(text, out var normalized) is { } textError)
            return new StageResult.Invalid(textError);

        var change = await NewChangeAsync(draftSessionId, a, DraftAnnotationOp.NoteAdd);
        change.Text = normalized;
        change.StagedNoteKey = Guid.NewGuid();
        change.BaseVersion = 0;
        _db.DraftAnnotationChanges.Add(change);
        await _db.SaveChangesAsync();
        return new StageResult.Staged(change.Id);
    }

    public async Task<StageResult> StageNoteEditAsync(int draftSessionId, int cellNoteId, string text, int userId,
        int baseVersion)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (session, refusal) = await BeginStageAsync(draftSessionId, userId);
        if (refusal is not null)
            return refusal;

        // Row-id invariant: the anchor comes from the stored note, never from the request.
        var note = cellNoteId > 0 ? await _annotations.GetNoteFactsAsync(cellNoteId) : null;
        if (note is null)
            return new StageResult.NotFound();
        var access = await _authorizer.AuthorizeWriteAsync(note.Anchor, userId);
        // SEC-1: before the read-only 403 — a note on a person the Team page does not list is the answer for an unknown id.
        if (await _teamRoster.HidesAsync(access.Context, note.Anchor))
            return new StageResult.NotFound();
        if (MapGate(access) is { } gate)
            return gate;
        if (note.IsDeleted)
            return new StageResult.NotFound(); // as the live edit of a deleted note (NOTE_NOT_FOUND → 404)
        if (!access.Permissions.CanEditNote(note))
            return new StageResult.Forbidden();
        if (!IsInDraft(session!, note.Anchor))
            return new StageResult.Invalid(DraftAnnotationErrorKeys.OutsideDraft);

        if (CheckNoteText(text, out var normalized) is { } textError)
            return new StageResult.Invalid(textError);

        // R139: the version is compared last, after every gate above (no version answer for a note the caller may
        // not edit, see or know of).
        return await UpsertNoteChangeAsync(draftSessionId, note, DraftAnnotationOp.NoteEdit, normalized, baseVersion);
    }

    public async Task<StageResult> StageNoteDeleteAsync(int draftSessionId, int cellNoteId, int userId)
    {
        var (session, refusal) = await BeginStageAsync(draftSessionId, userId);
        if (refusal is not null)
            return refusal;

        var note = cellNoteId > 0 ? await _annotations.GetNoteFactsAsync(cellNoteId) : null;
        if (note is null)
            return new StageResult.NotFound();
        // R111: like the live delete, the anchor validator is not re-run — the row's scope is resolved (404), a
        // read-only level refuses (403), then the delete rule (403).
        var (verdict, _) = await AuthorizeDeleteAsync(note, userId);
        if (verdict is not null)
            return verdict;
        if (!IsInDraft(session!, note.Anchor))
            return new StageResult.Invalid(DraftAnnotationErrorKeys.OutsideDraft);

        return await UpsertNoteChangeAsync(draftSessionId, note, DraftAnnotationOp.NoteDelete, text: null);
    }

    /// <summary>The live delete's checks (NoteDelete endpoint, R111): resolver 404 → read 404 → read-only 403 → the
    /// delete rule 403 (deleted note → 404, as there is nothing to delete). Null = allowed.</summary>
    private async Task<(StageResult? Refusal, bool AsModerator)> AuthorizeDeleteAsync(NoteFacts note, int userId)
    {
        var context = await _resolver.ResolveAsync(note.Anchor.Calendar.ScopeKey, userId);
        if (!context.CanView)
            return (new StageResult.NotFound(), false);
        var permissions = await _authorizer.GetPermissionsAsync(context, userId);
        if (!permissions.CanRead(note.Anchor))
            return (new StageResult.NotFound(), false);
        // SEC-1: before the read-only 403 — a note on a person the Team page does not list is the answer for an unknown id.
        if (await _teamRoster.HidesAsync(context, note.Anchor))
            return (new StageResult.NotFound(), false);
        if (context.ReadOnlyReason is not null)
            return (new StageResult.Forbidden(), false);
        if (note.IsDeleted)
            return (new StageResult.NotFound(), false);
        var (allowed, asModerator) = permissions.CanDeleteNote(note);
        return allowed ? (null, asModerator) : (new StageResult.Forbidden(), false);
    }

    private async Task<StageResult> UpsertNoteChangeAsync(int draftSessionId, NoteFacts note, DraftAnnotationOp op,
        string? text, int? editorVersion = null)
    {
        var noteId = note.NoteId;
        // One staged edit OR delete per live note and draft: a later one replaces the earlier (05 §4 index).
        var existing = await _db.DraftAnnotationChanges.FirstOrDefaultAsync(c =>
            c.DraftSessionId == draftSessionId && c.CellNoteId == noteId
            && (c.Op == DraftAnnotationOp.NoteEdit || c.Op == DraftAnnotationOp.NoteDelete));
        if (existing is not null)
        {
            // R139: an editor opened before the staged change's base must not replace it.
            if (editorVersion < existing.BaseVersion)
                return await ReadNoteViewAsync(noteId) is { } server ? new StageResult.NoteConflict(server) : new StageResult.NotFound();
            existing.Op = op;
            existing.Text = text;
            existing.UpdatedAt = UtcNow();
            await _db.SaveChangesAsync();
            return new StageResult.Staged(existing.Id);
        }

        var change = await NewChangeAsync(draftSessionId, note.Anchor, op);
        change.CellNoteId = noteId;
        change.Text = text;
        // R139: ONE read is both compared with the editor's version and recorded as the base (a delete carries no
        // editor version and is not compared).
        var liveNote = await ReadNoteViewAsync(noteId);
        if (liveNote is null)
            return new StageResult.NotFound(); // vanished since the gates read it
        if (editorVersion < liveNote.Version)
            return new StageResult.NoteConflict(liveNote);
        change.BaseVersion = liveNote.Version;
        _db.DraftAnnotationChanges.Add(change);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            _db.Entry(change).State = EntityState.Detached;
            var winner = await _db.DraftAnnotationChanges.FirstAsync(c =>
                c.DraftSessionId == draftSessionId && c.CellNoteId == noteId
                && (c.Op == DraftAnnotationOp.NoteEdit || c.Op == DraftAnnotationOp.NoteDelete));
            // R139: as staging again — an editor opened before the winner's base does not replace the winner.
            if (editorVersion < winner.BaseVersion)
                return await ReadNoteViewAsync(noteId) is { } server ? new StageResult.NoteConflict(server) : new StageResult.NotFound();
            winner.Op = op;
            winner.Text = text;
            winner.UpdatedAt = UtcNow();
            await _db.SaveChangesAsync();
            return new StageResult.Staged(winner.Id);
        }
        return new StageResult.Staged(change.Id);
    }

    /// <summary>A new staged row with the anchor block written exactly as on the live rows (R103).</summary>
    private async Task<DraftAnnotationChange> NewChangeAsync(int draftSessionId, CellAnchor a, DraftAnnotationOp op)
    {
        var calendar = a.Calendar;
        var (tabNameEn, tabNameHe) = await TabNamesAsync(calendar);
        return new DraftAnnotationChange
        {
            DraftSessionId = draftSessionId,
            Op = op,
            ScopeKey = calendar.ScopeKey,
            CalendarKey = calendar.CalendarKey,
            TabId = calendar.TabId,
            TabNameEn = tabNameEn,
            TabNameHe = tabNameHe,
            CalendarKind = calendar.Kind,
            MoleculeId = calendar.MoleculeId,
            JobTypeId = calendar.JobTypeId,
            AreaId = calendar.AreaId,
            DeskCompanyId = calendar.DeskCompanyId,
            AnchorKind = a.Kind,
            Date = a.Date,
            TargetId = a.TargetId,
            SubjectUserId = a.Kind == AnnotationAnchorKind.PersonDay ? a.TargetId : null,
            ShiftTypeId = a.Kind == AnnotationAnchorKind.ShiftSlot ? a.TargetId : null,
            UpdatedAt = UtcNow()
        };
    }

    // =================================================================================================================
    // Overlay and preview
    // =================================================================================================================

    public Task<bool> HasStagedAsync(int draftSessionId) =>
        // DraftAnnotationChanges carry no query filter; scope = one session whose owner the caller checked.
        _db.DraftAnnotationChanges.AsNoTracking().AnyAsync(c => c.DraftSessionId == draftSessionId);

    public async Task<IReadOnlyList<StagedAnnotationView>> GetStagedAsync(int draftSessionId)
    {
        // DraftAnnotationChanges carry no query filter; scope = one session whose owner the caller checked.
        var rows = await _db.DraftAnnotationChanges.AsNoTracking()
            .Where(c => c.DraftSessionId == draftSessionId)
            .OrderBy(c => c.Id)
            .ToListAsync();
        var views = new List<StagedAnnotationView>(rows.Count);
        foreach (var row in rows)
        {
            if (AnchorOf(row) is { } anchor)
                views.Add(new StagedAnnotationView(row.Id, row.Op, anchor, row.CellNoteId, row.StagedNoteKey, row.Text,
                    row.BaseVersion, row.UpdatedAt));
        }
        return views;
    }

    public async Task<IReadOnlyList<AnnotationClash>> PreviewClashesAsync(int draftSessionId)
    {
        var session = await LoadSessionAsync(draftSessionId);
        if (session is null)
            return Array.Empty<AnnotationClash>();
        var changes = await _db.DraftAnnotationChanges.AsNoTracking()
            .Where(c => c.DraftSessionId == draftSessionId)
            .OrderBy(c => c.Id)
            .ToListAsync();
        var evaluations = await EvaluateAsync(changes, session.OwnerUserId);
        return evaluations.Where(e => e.Clash is not null).Select(e => e.Clash!).ToList();
    }

    // =================================================================================================================
    // Commit
    // =================================================================================================================

    public async Task<AnnotationApplyResult> ApplyAsync(DraftSession session, IReadOnlyList<AnnotationResolution> resolutions,
        int actingUserId)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(resolutions);
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException(
                "The annotation pass must run inside the draft commit transaction; it never opens its own.");

        var sessionId = session.Id;
        // Tracked: these rows are deleted at the end of the pass, inside the same transaction.
        var changes = await _db.DraftAnnotationChanges
            .Where(c => c.DraftSessionId == sessionId)
            .OrderBy(c => c.Id)
            .ToListAsync();

        // (1) Every resolution must name a change of THIS session, once (05 §6: a foreign changeId → 400, nothing
        // applied), and a useDraft must carry the live version it overrides (R113). Checked before anything else so
        // that nothing is evaluated for a malformed request.
        var ids = changes.Select(c => c.Id).ToHashSet();
        var foreign = resolutions.Select(r => r.ChangeId).Where(id => !ids.Contains(id))
            .Concat(resolutions.GroupBy(r => r.ChangeId).Where(g => g.Count() > 1).Select(g => g.Key))
            .Concat(resolutions.Where(r => r.Choice == AnnotationResolutionChoice.UseDraft && r.LiveVersion is not >= 0)
                .Select(r => r.ChangeId))
            .Distinct().ToList();
        if (foreign.Count > 0)
            throw new AnnotationResolutionException(foreign);
        var resolutionOf = resolutions.ToDictionary(r => r.ChangeId);
        var choiceOf = resolutions.ToDictionary(r => r.ChangeId, r => r.Choice);

        // (2) Re-authorize and (3) re-check versions — nothing is written yet.
        var evaluations = await EvaluateAsync(changes, actingUserId);

        // (4) Every clash needs an allowed resolution, else nothing at all is applied (the caller rolls back).
        var clashes = evaluations.Where(e => e.Clash is not null).Select(e => e.Clash!).ToList();
        // R113: a useDraft overrides exactly the live version the drafter saw; if live moved again since (the version
        // read here, inside the transaction, differs), the resolution is stale → unresolved → 409 with this fresh clash.
        var unresolved = clashes.Any(c => !resolutionOf.TryGetValue(c.ChangeId, out var resolution)
            || !Enum.IsDefined(resolution.Choice)
            || (resolution.Choice == AnnotationResolutionChoice.UseDraft
                && (c.KeepLiveOnly || c.Live is null || resolution.LiveVersion != c.Live.Version)));
        if (unresolved)
            throw new AnnotationClashException(clashes);

        // (5) Apply.
        var applied = new List<AppliedAnnotation>();
        var keptLive = new List<int>();
        var unauthorized = new List<RefusedAnnotation>();
        var rejected = new List<RefusedAnnotation>();
        var unchanged = 0;
        foreach (var e in evaluations)
        {
            var change = e.Change;
            switch (e.Verdict)
            {
                case Verdict.Unauthorized:
                    unauthorized.Add(new RefusedAnnotation(change.Id, change.Op, e.Anchor, UnauthorizedReason));
                    continue;
                case Verdict.Rejected:
                    rejected.Add(new RefusedAnnotation(change.Id, change.Op, e.Anchor, e.Reason!));
                    continue;
            }

            if (e.Clash is not null && choiceOf[change.Id] == AnnotationResolutionChoice.KeepLive)
            {
                keptLive.Add(change.Id);
                continue;
            }
            // No clash → the staged base version is the live one; UseDraft → write over the live version just read.
            var baseVersion = e.Clash is not null ? e.LiveVersion : change.BaseVersion;

            switch (change.Op)
            {
                case DraftAnnotationOp.FreeTextSet:
                {
                    var text = change.Text ?? string.Empty;
                    var result = await _annotations.SaveFreeTextAsync(e.Anchor, text, baseVersion, actingUserId, sessionId);
                    switch (result)
                    {
                        case SaveResult.Saved saved:
                            var rowId = await FreeTextRowIdAsync(e.Anchor);
                            applied.Add(new AppliedAnnotation(change.Id, change.Op, e.Anchor, rowId, saved.Version,
                                FreeTextKind, text.Length == 0 ? "cleared" : "saved", text.Length));
                            break;
                        case SaveResult.NoChange:
                            unchanged++;
                            break;
                        case SaveResult.Conflict:
                            // Cannot happen under the commit transaction's write lock; if it does, it is a clash that
                            // appeared after the evaluation — refuse the whole commit rather than guess.
                            throw new AnnotationClashException(await CurrentClashesAsync(changes, actingUserId));
                        case SaveResult.Invalid invalid:
                            rejected.Add(new RefusedAnnotation(change.Id, change.Op, e.Anchor, invalid.ErrorKey));
                            break;
                    }
                    break;
                }

                case DraftAnnotationOp.NoteAdd:
                {
                    var result = await _annotations.CreateNoteAsync(e.Anchor, change.Text ?? string.Empty, actingUserId,
                        sessionId);
                    RecordNote(result, change, e.Anchor, "created", applied, rejected, ref unchanged);
                    break;
                }

                case DraftAnnotationOp.NoteEdit:
                {
                    var result = await _annotations.EditNoteAsync(change.CellNoteId!.Value, change.Text ?? string.Empty,
                        baseVersion, actingUserId, sessionId);
                    if (result is NoteResult.Conflict)
                        throw new AnnotationClashException(await CurrentClashesAsync(changes, actingUserId));
                    RecordNote(result, change, e.Anchor, "edited", applied, rejected, ref unchanged);
                    break;
                }

                case DraftAnnotationOp.NoteDelete:
                {
                    var result = await _annotations.DeleteNoteAsync(change.CellNoteId!.Value, actingUserId, e.AsModerator,
                        sessionId);
                    if (result is NoteResult.Conflict)
                        throw new AnnotationClashException(await CurrentClashesAsync(changes, actingUserId));
                    RecordNote(result, change, e.Anchor, "deleted", applied, rejected, ref unchanged);
                    break;
                }

                default:
                    throw new InvalidOperationException($"Unknown staged annotation op {change.Op}.");
            }
        }

        // (6) Staged rows never outlive their session's commit: deleted inside the commit transaction.
        _db.DraftAnnotationChanges.RemoveRange(changes);
        await _db.SaveChangesAsync();

        return new AnnotationApplyResult(sessionId, applied, keptLive, unauthorized, rejected, unchanged);
    }

    private static void RecordNote(NoteResult result, DraftAnnotationChange change, CellAnchor anchor, string changeType,
        List<AppliedAnnotation> applied, List<RefusedAnnotation> rejected, ref int unchanged)
    {
        switch (result)
        {
            case NoteResult.Saved saved:
                applied.Add(new AppliedAnnotation(change.Id, change.Op, anchor, saved.Note.Id, saved.Note.Version, NoteKind,
                    changeType, change.Text?.Length ?? 0));
                break;
            case NoteResult.NoChange:
                unchanged++;
                break;
            case NoteResult.Invalid invalid:
                rejected.Add(new RefusedAnnotation(change.Id, change.Op, anchor, invalid.ErrorKey));
                break;
            default:
                throw new InvalidOperationException($"Unexpected note result {result.GetType().Name}.");
        }
    }

    private async Task<IReadOnlyList<AnnotationClash>> CurrentClashesAsync(IReadOnlyList<DraftAnnotationChange> changes,
        int userId)
    {
        var evaluations = await EvaluateAsync(changes, userId);
        return evaluations.Where(e => e.Clash is not null).Select(e => e.Clash!).ToList();
    }

    public async Task<int> DropStagedAsync(DraftSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var sessionId = session.Id;
        var rows = await _db.DraftAnnotationChanges.Where(c => c.DraftSessionId == sessionId).ToListAsync();
        if (rows.Count == 0)
            return 0;
        _db.DraftAnnotationChanges.RemoveRange(rows);
        await _db.SaveChangesAsync();
        return rows.Count;
    }

    public async Task PublishAsync(AnnotationApplyResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        foreach (var a in result.Applied)
        {
            var action = (a.Kind, a.ChangeType) switch
            {
                (FreeTextKind, "cleared") => "CalendarFreeTextCleared",
                (FreeTextKind, _) => "CalendarFreeTextSaved",
                (_, "created") => "CalendarCellNoteCreated",
                (_, "edited") => "CalendarCellNoteEdited",
                _ => "CalendarCellNoteDeleted"
            };
            // DEF-AUDTXT: ids, kinds and the text LENGTH — never the text. AuditLogService never throws.
            var description = string.Create(CultureInfo.InvariantCulture,
                $"{action}: scope={a.Anchor.Calendar.ScopeKey} anchor={AnchorKindName(a.Anchor.Kind)} date={a.Anchor.Date:yyyy-MM-dd} target={a.Anchor.TargetId} version={a.Version} length={a.TextLength} draft={result.DraftSessionId}");
            await _audit.LogAsync(action, a.Kind == FreeTextKind ? "CalendarFreeText" : "CalendarCellNote", a.EntityId,
                description);
        }

        foreach (var calendar in result.Applied.GroupBy(a => a.Anchor.Calendar.CalendarKey, StringComparer.Ordinal))
        {
            var group = CalendarGroups.For(calendar.First().Anchor.Calendar);
            try
            {
                if (calendar.Count() > BulkThreshold)
                {
                    await _notifications.NotifyAnnotationsBulkChangedAsync(group, new AnnotationsBulkChangedEvent(
                        calendar.Key, calendar.Min(a => a.Anchor.Date), calendar.Max(a => a.Anchor.Date)));
                    continue;
                }
                // One event per applied anchor (and kind): the last applied change of it carries the final version.
                var perAnchor = calendar
                    .GroupBy(a => (a.Anchor.AnchorKey, a.Kind))
                    .Select(g => g.Last());
                foreach (var a in perAnchor)
                {
                    var cal = a.Anchor.Calendar;
                    await _notifications.NotifyAnnotationChangedAsync(group, new CalendarAnnotationChangedEvent(
                        cal.ScopeKey, cal.CalendarKey, cal.TabId, AnchorKindName(a.Anchor.Kind), a.Anchor.Date,
                        a.Anchor.TargetId, a.Kind, a.Version, a.ChangeType));
                }
            }
            catch (Exception ex)
            {
                // The changes are committed: a failed broadcast must not fail the commit (peers recover through the
                // reconnect shadow refresh), as for the live writes.
                _logger.LogWarning(ex, "Annotation broadcast after draft commit {DraftSessionId} failed for {CalendarKey}",
                    result.DraftSessionId, calendar.Key);
            }
        }
    }

    // =================================================================================================================
    // Evaluation (shared by the preview and the commit)
    // =================================================================================================================

    private enum Verdict
    {
        Ok = 0,
        Unauthorized = 1,
        Rejected = 2
    }

    private sealed record Evaluation(
        DraftAnnotationChange Change,
        CellAnchor Anchor,
        Verdict Verdict,
        string? Reason,
        AnnotationClash? Clash,
        int LiveVersion,
        bool AsModerator);

    /// <summary>For each change, in order: re-authorize it for <paramref name="userId"/> exactly as the live write
    /// would (a refusal is final — no clash is reported for it), then compare the live version with the staged base
    /// version. A staged note edit/delete whose note vanished or was deleted is a keep-live-only clash.</summary>
    private async Task<List<Evaluation>> EvaluateAsync(IReadOnlyList<DraftAnnotationChange> changes, int userId)
    {
        var evaluations = new List<Evaluation>(changes.Count);
        foreach (var change in changes)
        {
            var stagedAnchor = AnchorOf(change);
            if (stagedAnchor is null)
            {
                // Written by this service from a CalendarRef, so it always parses; corrupt data is refused, not guessed.
                evaluations.Add(new Evaluation(change, FallbackAnchor(change), Verdict.Rejected,
                    AnnotationErrorKeys.InvalidAnchor, null, 0, false));
                continue;
            }

            switch (change.Op)
            {
                case DraftAnnotationOp.FreeTextSet:
                {
                    var access = await _authorizer.AuthorizeWriteAsync(stagedAnchor, userId);
                    if (Refuse(change, stagedAnchor, access) is { } refused)
                    {
                        evaluations.Add(refused);
                        continue;
                    }
                    if (!access.Permissions.CanWriteFreeText(stagedAnchor, access.SubjectFacts))
                    {
                        evaluations.Add(new Evaluation(change, stagedAnchor, Verdict.Unauthorized, null, null, 0, false));
                        continue;
                    }
                    var live = await ReadLiveFreeTextAsync(stagedAnchor);
                    var liveVersion = live?.Version ?? 0;
                    var clash = liveVersion == change.BaseVersion
                        ? null
                        : new AnnotationClash(change.Id, change.Op, stagedAnchor,
                            live ?? new AnnotationLiveState(string.Empty, 0, null, default, false), change.Text,
                            KeepLiveOnly: false);
                    evaluations.Add(new Evaluation(change, stagedAnchor, Verdict.Ok, null, clash, liveVersion, false));
                    break;
                }

                case DraftAnnotationOp.NoteAdd:
                {
                    var access = await _authorizer.AuthorizeWriteAsync(stagedAnchor, userId);
                    if (Refuse(change, stagedAnchor, access) is { } refused)
                    {
                        evaluations.Add(refused);
                        continue;
                    }
                    var verdict = access.Permissions.CanCreateNote(stagedAnchor) ? Verdict.Ok : Verdict.Unauthorized;
                    // Note adds never clash (05 §8).
                    evaluations.Add(new Evaluation(change, stagedAnchor, verdict, null, null, 0, false));
                    break;
                }

                case DraftAnnotationOp.NoteEdit:
                case DraftAnnotationOp.NoteDelete:
                    evaluations.Add(await EvaluateNoteChangeAsync(change, stagedAnchor, userId));
                    break;

                default:
                    throw new InvalidOperationException($"Unknown staged annotation op {change.Op}.");
            }
        }
        return evaluations;
    }

    private async Task<Evaluation> EvaluateNoteChangeAsync(DraftAnnotationChange change, CellAnchor stagedAnchor, int userId)
    {
        // A vanished note (CellNoteId nulled by SetNull, or no row): a clash with only "keep live".
        var facts = change.CellNoteId is int noteId ? await _annotations.GetNoteFactsAsync(noteId) : null;
        if (facts is null)
            return new Evaluation(change, stagedAnchor, Verdict.Ok, null,
                new AnnotationClash(change.Id, change.Op, stagedAnchor, null, change.Text, KeepLiveOnly: true), 0, false);

        var live = await ReadLiveNoteAsync(facts.NoteId);
        // A note deleted meanwhile: the draft side cannot be applied (an edit of a deleted note does not exist; a delete
        // has nothing left to do) — a keep-live-only clash. Its text is withheld (PDR-15).
        if (facts.IsDeleted)
            return new Evaluation(change, facts.Anchor, Verdict.Ok, null,
                new AnnotationClash(change.Id, change.Op, facts.Anchor, live, change.Text, KeepLiveOnly: true),
                live.Version, false);

        // Row-id invariant at commit: the anchor of the stored note, resolved and authorized for the committer now.
        var asModerator = false;
        if (change.Op == DraftAnnotationOp.NoteEdit)
        {
            var access = await _authorizer.AuthorizeWriteAsync(facts.Anchor, userId);
            if (Refuse(change, facts.Anchor, access) is { } refused)
                return refused;
            if (!access.Permissions.CanEditNote(facts))
                return new Evaluation(change, facts.Anchor, Verdict.Unauthorized, null, null, 0, false);
        }
        else
        {
            var (refusal, moderator) = await AuthorizeDeleteAsync(facts, userId);
            if (refusal is not null)
                return new Evaluation(change, facts.Anchor, Verdict.Unauthorized, null, null, 0, false);
            asModerator = moderator;
        }

        var clash = live.Version == change.BaseVersion
            ? null
            : new AnnotationClash(change.Id, change.Op, facts.Anchor, live, change.Text, KeepLiveOnly: false);
        return new Evaluation(change, facts.Anchor, Verdict.Ok, null, clash, live.Version, asModerator);
    }

    /// <summary>The write gate's refusal as an evaluation: not viewable / read-only (tab deactivated or deleted, Team
    /// projection) / cell no longer valid for the caller → unauthorized; a malformed or out-of-window cell → rejected.
    /// Null when the gate said Ok.</summary>
    private static Evaluation? Refuse(DraftAnnotationChange change, CellAnchor anchor, AnnotationWriteAccess access) =>
        access.Status switch
        {
            AnnotationAccessStatus.Ok => null,
            AnnotationAccessStatus.Invalid => new Evaluation(change, anchor, Verdict.Rejected, GateErrorKey(access), null,
                0, false),
            _ => new Evaluation(change, anchor, Verdict.Unauthorized, null, null, 0, false)
        };

    // =================================================================================================================
    // Reads
    // =================================================================================================================

    private Task<AnnotationLiveState?> ReadLiveFreeTextAsync(CellAnchor a)
    {
        var scopeKey = a.Calendar.ScopeKey;
        var kind = a.Kind;
        var date = a.Date;
        var target = a.TargetId;
        // SECURITY-AUDITED: the annotation table has no query filter; IgnoreQueryFilters keeps the joined Users (the
        // editor's name, of any desk) filter-free. Scope = one unique anchor of a calendar the caller was just
        // resolved and authorized for (staging and commit both run the write gate first).
        return _db.CalendarFreeTexts.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.ScopeKey == scopeKey && f.AnchorKind == kind && f.Date == date && f.TargetId == target)
            .Select(f => new AnnotationLiveState(f.Text, f.Version,
                f.UpdatedByUser != null ? f.UpdatedByUser.DisplayName : null, f.UpdatedAt, false))
            .FirstOrDefaultAsync();
    }

    private async Task<AnnotationLiveState> ReadLiveNoteAsync(int noteId)
    {
        // SECURITY-AUDITED: the note tables have no query filter; IgnoreQueryFilters keeps the joined Users (the last
        // editor's name, of any desk) filter-free. Scope = one note the drafter staged a change for; a deleted note's
        // text is withheld here (PDR-15).
        var note = await _db.CalendarCellNotes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.Id == noteId)
            .Select(n => new { n.Text, n.Version, n.UpdatedAt, Deleted = n.DeletedAt != null })
            .FirstAsync();
        // SECURITY-AUDITED: as above (the latest revision of the same note).
        var editor = await _db.CalendarCellNoteRevisions.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.CellNoteId == noteId)
            .OrderByDescending(r => r.Version)
            .Select(r => r.EditorUser != null ? r.EditorUser.DisplayName : null)
            .FirstOrDefaultAsync();
        return new AnnotationLiveState(note.Deleted ? string.Empty : note.Text, note.Version, editor, note.UpdatedAt,
            note.Deleted);
    }

    /// <summary>The live note as the live edit's conflict answer shows it (a deleted note's text is withheld).</summary>
    private Task<CellNoteView?> ReadNoteViewAsync(int noteId) =>
        // SECURITY-AUDITED: the note table has no query filter; IgnoreQueryFilters keeps the joined Users (the author's
        // name, of any desk) filter-free. Scope = one note id the caller was just resolved and authorized for (every
        // staging gate ran before this read; row-id invariant).
        _db.CalendarCellNotes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.Id == noteId)
            .Select(n => new CellNoteView(n.Id, n.AuthorUserId, n.AuthorUser != null ? n.AuthorUser.DisplayName : null,
                n.DeletedAt != null ? "" : n.Text, n.Version, n.CreatedAt, n.UpdatedAt, n.DeletedAt != null,
                n.DeletionKind, n.DeletedByUserId))
            .FirstOrDefaultAsync();

    /// <summary>The live Free Text in the live save's conflict shape (no row = the empty version 0). The editor's id
    /// is not read here and not sent.</summary>
    private static ServerFreeText ServerFreeTextOf(AnnotationLiveState? live) =>
        live is null
            ? new ServerFreeText(string.Empty, 0, null, null, default)
            : new ServerFreeText(live.Text, live.Version, null, live.UpdatedByName, live.UpdatedAt);

    private async Task<int> FreeTextRowIdAsync(CellAnchor a)
    {
        var scopeKey = a.Calendar.ScopeKey;
        var kind = a.Kind;
        var date = a.Date;
        var target = a.TargetId;
        // The annotation table carries no query filter (not IBelongsToCompany); no navigation is joined.
        return await _db.CalendarFreeTexts.AsNoTracking()
            .Where(f => f.ScopeKey == scopeKey && f.AnchorKind == kind && f.Date == date && f.TargetId == target)
            .Select(f => f.Id)
            .FirstAsync();
    }

    /// <summary>The tab's current names for the snapshot columns (as on the live rows).</summary>
    private async Task<(string? En, string? He)> TabNamesAsync(CalendarRef calendar)
    {
        if (!calendar.TabId.HasValue)
            return (null, null);
        var tabId = calendar.TabId.Value;
        // SECURITY-AUDITED: reads only the two display names of the tab the caller was just authorized to write on.
        var tab = await _db.ShiftTabs.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.Id == tabId)
            .Select(t => new { t.NameEn, t.NameHe })
            .FirstOrDefaultAsync();
        return (tab?.NameEn, tab?.NameHe);
    }

    // =================================================================================================================
    // Helpers
    // =================================================================================================================

    private static CellAnchor? AnchorOf(DraftAnnotationChange change) =>
        CalendarRef.TryParse(change.ScopeKey, out var calendar)
            ? new CellAnchor(calendar, change.AnchorKind, change.Date, change.TargetId)
            : null;

    /// <summary>A placeholder anchor for a corrupt row's report only (never written to).</summary>
    private static CellAnchor FallbackAnchor(DraftAnnotationChange change) =>
        new(CalendarRef.Overview(int.MaxValue), change.AnchorKind, change.Date, change.TargetId);

    private static string? CheckNoteText(string text, out string normalized)
    {
        normalized = AnnotationTextNormalizer.Normalize(text);
        if (normalized.Length == 0)
            return AnnotationErrorKeys.Empty;
        return normalized.Length > AnnotationTextNormalizer.CellNoteMaxLength ? AnnotationErrorKeys.TooLong : null;
    }

    private static string AnchorKindName(AnnotationAnchorKind kind) => kind switch
    {
        AnnotationAnchorKind.DateHeader => "header",
        AnnotationAnchorKind.PersonDay => "person",
        AnnotationAnchorKind.ShiftSlot => "slot",
        AnnotationAnchorKind.DutySlot => "duty",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown anchor kind.")
    };

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraint, SqliteExtendedErrorCode: SqliteConstraintUnique };

    private DateTime UtcNow() => _timeProvider.GetUtcNow().UtcDateTime;
}
