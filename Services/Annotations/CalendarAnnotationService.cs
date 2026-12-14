using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Annotations;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// FND-03: Free Text, Cell Notes and their history (05 §5, §8). See <see cref="ICalendarAnnotationService"/> for the
/// contract; the remarks here are about how it is kept.
/// <para><b>Concurrency.</b> <c>Version</c> is the EF concurrency token of both tables, so an UPDATE runs as
/// <c>… WHERE Id = @id AND Version = @loaded</c> and a writer that lost the race gets a
/// <see cref="DbUpdateConcurrencyException"/>. Two first saves of the same Free Text anchor race on the UNIQUE index
/// (ScopeKey, AnchorKind, Date, TargetId): the loser's INSERT fails with SQLITE_CONSTRAINT_UNIQUE. Both become a
/// Conflict carrying the winner's state, after the loser's entities are detached so the request's context stays usable
/// (nothing else in it is cleared). The row and its revision go in ONE SaveChanges, so they commit or fail together
/// (inside a caller's transaction EF wraps the save in a savepoint).</para>
/// <para><b>No query filters apply</b> to the annotation tables (not IBelongsToCompany, by design — see
/// <see cref="CalendarFreeText"/>). Every read still calls <c>IgnoreQueryFilters()</c> because the projections join
/// <c>Users</c> (names) and <c>ShiftTabs</c> (tab state), whose filters would otherwise drop rows of other desks from
/// a calendar the caller is allowed to read. Isolation is the caller's: the scope resolver's Project bound runs before
/// any call here.</para>
/// </summary>
public sealed class CalendarAnnotationService : ICalendarAnnotationService
{
    private const string CalendarLevelName = "calendar";
    private const string TabLevelName = "tab";
    private const int SqliteConstraint = 19;
    private const int SqliteConstraintUnique = 2067;

    private readonly AppDbContext _db;
    private readonly TimeProvider _timeProvider;

    public CalendarAnnotationService(AppDbContext db, TimeProvider timeProvider)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    // =================================================================================================================
    // Reads
    // =================================================================================================================

    public async Task<AnnotationRange> GetRangeAsync(CalendarRef cal, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(cal);
        if (to < from)
            throw new ArgumentOutOfRangeException(nameof(to), to, "The range ends before it starts.");

        var scopeKey = cal.ScopeKey;
        var calendarKey = cal.CalendarKey;
        // On a tab the other level is the calendar level only; on All (or any non-Shifts calendar, where ScopeKey ==
        // CalendarKey) every row of the calendar is either the own level or a tab level.
        var onTab = cal.TabId.HasValue;

        // SECURITY-AUDITED: the annotation tables have no query filter; IgnoreQueryFilters only keeps the joined
        // ShiftTabs filter-free so tab state is read for every tab of the calendar. Scope = this CalendarKey, which the
        // caller resolved (Project bound + viewability) before calling.
        // UI-02 fix round 1 (I-4): the VIEWED level's cleared rows (text "") are read too, for their version only; another
        // level's cleared row is never read (it is nothing to show there, and never this level's version).
        var texts = await _db.CalendarFreeTexts.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.CalendarKey == calendarKey && f.Date >= from && f.Date <= to
                        && (f.Text != "" || f.ScopeKey == scopeKey)
                        && (!onTab || f.ScopeKey == scopeKey || f.ScopeKey == calendarKey))
            .Select(f => new RangeRow(f.ScopeKey, f.TabId, f.TabNameEn, f.TabNameHe,
                f.Tab != null, f.Tab != null ? f.Tab.NameEn : null, f.Tab != null ? f.Tab.NameHe : null,
                f.Tab != null && f.Tab.IsActive, f.Tab != null ? f.Tab.Color : null, f.AnchorKind, f.Date, f.TargetId, f.Text, f.Version))
            .ToListAsync();

        // SECURITY-AUDITED: as above (same CalendarKey scope; live notes only).
        var notes = await _db.CalendarCellNotes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.CalendarKey == calendarKey && n.Date >= from && n.Date <= to && n.DeletedAt == null
                        && (!onTab || n.ScopeKey == scopeKey || n.ScopeKey == calendarKey))
            .Select(n => new RangeRow(n.ScopeKey, n.TabId, n.TabNameEn, n.TabNameHe,
                n.Tab != null, n.Tab != null ? n.Tab.NameEn : null, n.Tab != null ? n.Tab.NameHe : null,
                n.Tab != null && n.Tab.IsActive, n.Tab != null ? n.Tab.Color : null, n.AnchorKind, n.Date, n.TargetId, null, 0))
            .ToListAsync();

        var cells = new Dictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), Dictionary<string, LevelAccumulator>>();
        LevelAccumulator Level(RangeRow row)
        {
            var key = (row.Kind, row.Date, row.TargetId);
            if (!cells.TryGetValue(key, out var levels))
                cells[key] = levels = new Dictionary<string, LevelAccumulator>(StringComparer.Ordinal);
            if (!levels.TryGetValue(row.ScopeKey, out var level))
                levels[row.ScopeKey] = level = new LevelAccumulator(Describe(row.ScopeKey, calendarKey, row.Tab));
            return level;
        }

        // A cleared row keeps its version: recorded by cell, and put into the cell's summary below only when the cell
        // exists for another reason (notes, another level) — a cleared-only cell stays out of Cells (W2).
        var cleared = new Dictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), int>();
        foreach (var row in texts)
        {
            if (row.Text!.Length == 0)
            {
                cleared[(row.Kind, row.Date, row.TargetId)] = row.Version;
                continue;
            }
            var level = Level(row);
            (level.Preview, level.HasMore) = AnnotationTextNormalizer.BuildPreview(row.Text!);
            level.Version = row.Version;
        }
        foreach (var row in notes)
            Level(row).NoteCount++;

        var result = new Dictionary<(AnnotationAnchorKind Kind, DateOnly Date, int Target), CellAnnotationSummary>(cells.Count);
        foreach (var (key, levels) in cells)
        {
            levels.TryGetValue(scopeKey, out var own);
            var inherited = levels
                .Where(l => !string.Equals(l.Key, scopeKey, StringComparison.Ordinal))
                .Select(l => l.Value)
                .OrderBy(l => l.Info.Level == CalendarLevelName ? 0 : 1)
                .ThenBy(l => l.Info.TabId ?? 0)
                .Select(l => new InheritedLevelSummary(l.Info.Level, l.Info.TabId, l.Info.TabNameEn, l.Info.TabNameHe,
                    l.Info.Removed, l.Preview, l.HasMore, l.NoteCount, l.Info.TabColor))
                .ToList();
            var ownVersion = own?.Version ?? 0;
            if (ownVersion == 0 && cleared.TryGetValue(key, out var clearedVersion))
                ownVersion = clearedVersion;
            result[key] = new CellAnnotationSummary(own?.Preview, own?.HasMore ?? false, ownVersion,
                own?.NoteCount ?? 0, inherited);
        }
        return new AnnotationRange(result, cleared);
    }

    public async Task<CellAnnotationDetail> GetCellAsync(CellAnchor a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var scopeKey = a.Calendar.ScopeKey;
        var calendarKey = a.Calendar.CalendarKey;
        var onTab = a.Calendar.TabId.HasValue;
        var kind = a.Kind;
        var date = a.Date;
        var target = a.TargetId;

        // SECURITY-AUDITED: no filter on the annotation tables; IgnoreQueryFilters keeps the joined Users (author and
        // editor names of any desk) and ShiftTabs filter-free. Scope = this one cell of a calendar the caller resolved.
        var texts = await _db.CalendarFreeTexts.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.CalendarKey == calendarKey && f.Date == date && f.AnchorKind == kind && f.TargetId == target
                        && (!onTab || f.ScopeKey == scopeKey || f.ScopeKey == calendarKey))
            .Select(f => new
            {
                f.ScopeKey,
                Tab = new TabState(f.TabId, f.TabNameEn, f.TabNameHe, f.Tab != null,
                    f.Tab != null ? f.Tab.NameEn : null, f.Tab != null ? f.Tab.NameHe : null, f.Tab != null && f.Tab.IsActive, null),
                Server = new ServerFreeText(f.Text, f.Version, f.UpdatedByUserId,
                    f.UpdatedByUser != null ? f.UpdatedByUser.DisplayName : null, f.UpdatedAt)
            })
            .ToListAsync();

        // SECURITY-AUDITED: as above. The own level's deleted notes are listed too (R106, 05 §6 notes[].deleted), so
        // the panel can open their history and the author can restore them — with their text withheld ("", the same
        // rule as ReadNoteViewAsync; the text stays reachable only through the history with includeDeletedText).
        // Inherited levels stay live-only: they are read-only, 05 §6 gives them no deleted flag, and nothing can be
        // restored from there. Counts (range, badges) stay live-only.
        var notes = await _db.CalendarCellNotes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.CalendarKey == calendarKey && n.Date == date && n.AnchorKind == kind && n.TargetId == target
                        && (n.DeletedAt == null || n.ScopeKey == scopeKey)
                        && (!onTab || n.ScopeKey == scopeKey || n.ScopeKey == calendarKey))
            .OrderBy(n => n.CreatedAt).ThenBy(n => n.Id)
            .Select(n => new
            {
                n.ScopeKey,
                Tab = new TabState(n.TabId, n.TabNameEn, n.TabNameHe, n.Tab != null,
                    n.Tab != null ? n.Tab.NameEn : null, n.Tab != null ? n.Tab.NameHe : null, n.Tab != null && n.Tab.IsActive, null),
                Note = new CellNoteView(n.Id, n.AuthorUserId, n.AuthorUser != null ? n.AuthorUser.DisplayName : null,
                    n.DeletedAt != null ? "" : n.Text, n.Version, n.CreatedAt, n.UpdatedAt, n.DeletedAt != null,
                    n.DeletionKind, n.DeletedByUserId)
            })
            .ToListAsync();

        var own = texts.FirstOrDefault(t => string.Equals(t.ScopeKey, scopeKey, StringComparison.Ordinal))?.Server;
        var ownNotes = notes.Where(n => string.Equals(n.ScopeKey, scopeKey, StringComparison.Ordinal))
            .Select(n => n.Note).ToList();

        var otherScopes = texts.Select(t => (t.ScopeKey, t.Tab))
            .Concat(notes.Select(n => (n.ScopeKey, n.Tab)))
            .Where(s => !string.Equals(s.ScopeKey, scopeKey, StringComparison.Ordinal))
            .GroupBy(s => s.ScopeKey, StringComparer.Ordinal)
            .Select(g => (ScopeKey: g.Key, Info: Describe(g.Key, calendarKey, g.First().Tab)))
            .OrderBy(s => s.Info.Level == CalendarLevelName ? 0 : 1)
            .ThenBy(s => s.Info.TabId ?? 0);

        var inherited = new List<InheritedLevelDetail>();
        foreach (var (otherScope, info) in otherScopes)
        {
            var freeText = texts.FirstOrDefault(t => string.Equals(t.ScopeKey, otherScope, StringComparison.Ordinal))?.Server;
            if (freeText is { Text.Length: 0 })
                freeText = null; // a cleared inherited level shows nothing
            var levelNotes = notes.Where(n => string.Equals(n.ScopeKey, otherScope, StringComparison.Ordinal))
                .Select(n => n.Note).ToList();
            if (freeText is null && levelNotes.Count == 0)
                continue;
            inherited.Add(new InheritedLevelDetail(info.Level, info.TabId, info.TabNameEn, info.TabNameHe, info.Removed,
                freeText, levelNotes));
        }

        return new CellAnnotationDetail(a, own, ownNotes, inherited);
    }

    public async Task<IReadOnlyList<FreeTextRevisionView>> GetFreeTextHistoryAsync(CellAnchor a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var scopeKey = a.Calendar.ScopeKey;
        var kind = a.Kind;
        var date = a.Date;
        var target = a.TargetId;

        // SECURITY-AUDITED: no filter on the revision table; IgnoreQueryFilters keeps the joined Users (editor names of
        // any desk) filter-free. Scope = this one cell's Free Text (unique anchor), resolved by the caller.
        return await _db.CalendarFreeTextRevisions.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.FreeText.ScopeKey == scopeKey && r.FreeText.AnchorKind == kind && r.FreeText.Date == date
                        && r.FreeText.TargetId == target)
            .OrderByDescending(r => r.Version)
            .Select(r => new FreeTextRevisionView(r.Version, r.Text, r.ChangeKind, r.EditorUserId,
                r.EditorUser != null ? r.EditorUser.DisplayName : null, r.EditedAt, r.RestoredFromVersion,
                r.ViaDraftSessionId))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<NoteRevisionView>?> GetNoteHistoryAsync(int noteId, bool includeDeletedText)
    {
        // SECURITY-AUDITED: no filter on the note table. Scope = one note id; the caller derived and authorized its
        // anchor from GetNoteFactsAsync first (row-id invariant).
        var note = await _db.CalendarCellNotes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.Id == noteId)
            .Select(n => new { Deleted = n.DeletedAt != null })
            .FirstOrDefaultAsync();
        if (note is null)
            return null;

        var hideText = note.Deleted && !includeDeletedText;
        // SECURITY-AUDITED: as above; IgnoreQueryFilters keeps the joined Users (editor names of any desk) filter-free.
        var revisions = await _db.CalendarCellNoteRevisions.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.CellNoteId == noteId)
            .OrderByDescending(r => r.Version)
            .Select(r => new NoteRevisionView(r.Version, r.Text, r.ChangeKind, r.EditorUserId,
                r.EditorUser != null ? r.EditorUser.DisplayName : null, r.EditedAt, r.ViaDraftSessionId))
            .ToListAsync();
        // PDR-15: the text of a deleted note, in EVERY one of its revisions, only for author and moderators.
        return hideText ? revisions.Select(r => r with { Text = null }).ToList() : revisions;
    }

    public async Task<NoteFacts?> GetNoteFactsAsync(int noteId)
    {
        // SECURITY-AUDITED: no filter on the note table. Returns only the facts the row-id invariant needs; the caller
        // resolves and authorizes the anchor derived here before anything else happens.
        var row = await _db.CalendarCellNotes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.Id == noteId)
            .Select(n => new
            {
                n.Id, n.ScopeKey, n.AnchorKind, n.Date, n.TargetId, n.AuthorUserId, Deleted = n.DeletedAt != null,
                n.DeletionKind
            })
            .FirstOrDefaultAsync();
        if (row is null)
            return null;

        // The service wrote this ScopeKey from a CalendarRef, so it always parses; a row that does not is corrupt data,
        // surfaced rather than guessed at.
        if (!CalendarRef.TryParse(row.ScopeKey, out var calendar))
            throw new InvalidOperationException($"Cell note {row.Id} has an unparseable scope key.");
        // DeletionKind feeds R107 (only a moderator undoes a moderator deletion); null for a live note.
        return new NoteFacts(row.Id, row.AuthorUserId, row.Deleted,
            new CellAnchor(calendar, row.AnchorKind, row.Date, row.TargetId), row.Deleted ? row.DeletionKind : null);
    }

    // =================================================================================================================
    // Free Text writes
    // =================================================================================================================

    public async Task<SaveResult> SaveFreeTextAsync(CellAnchor a, string text, int baseVersion, int editorUserId,
        int? viaDraftSessionId = null)
    {
        ArgumentNullException.ThrowIfNull(a);
        var anchorError = CheckAnchor(a);
        if (anchorError != null)
            return new SaveResult.Invalid(anchorError);
        var normalized = AnnotationTextNormalizer.Normalize(text);
        if (normalized.Length > AnnotationTextNormalizer.FreeTextMaxLength)
            return new SaveResult.Invalid(AnnotationErrorKeys.TooLong);

        var row = await FindFreeTextAsync(a);
        if (row is null)
        {
            if (baseVersion != 0)
                return new SaveResult.Conflict(NoServerFreeText);
            if (normalized.Length == 0)
                return new SaveResult.NoChange(); // nothing to clear
            return await InsertFreeTextAsync(a, normalized, editorUserId, viaDraftSessionId);
        }

        if (row.Version != baseVersion)
            return new SaveResult.Conflict(await ReadServerFreeTextAsync(a) ?? NoServerFreeText);
        if (string.Equals(row.Text, normalized, StringComparison.Ordinal))
            return new SaveResult.NoChange(); // blur must not spam history

        var kind = normalized.Length == 0 ? AnnotationChangeKind.Cleared : AnnotationChangeKind.Edited;
        return await UpdateFreeTextAsync(a, row, normalized, kind, restoredFromVersion: null, editorUserId, viaDraftSessionId);
    }

    public async Task<SaveResult> RestoreFreeTextAsync(CellAnchor a, int version, int baseVersion, int userId)
    {
        ArgumentNullException.ThrowIfNull(a);
        var anchorError = CheckAnchor(a);
        if (anchorError != null)
            return new SaveResult.Invalid(anchorError);

        var row = await FindFreeTextAsync(a);
        if (row is null)
            return new SaveResult.Invalid(AnnotationErrorKeys.VersionNotFound);
        // SECURITY-AUDITED: no filter on the revision table. Scope = the row just found for this anchor.
        var revision = await _db.CalendarFreeTextRevisions.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.FreeTextId == row.Id && r.Version == version)
            .Select(r => new { r.Text })
            .FirstOrDefaultAsync();
        if (revision is null)
            return new SaveResult.Invalid(AnnotationErrorKeys.VersionNotFound);

        if (row.Version != baseVersion)
            return new SaveResult.Conflict(await ReadServerFreeTextAsync(a) ?? NoServerFreeText);
        if (string.Equals(row.Text, revision.Text, StringComparison.Ordinal))
            return new SaveResult.NoChange();

        return await UpdateFreeTextAsync(a, row, revision.Text, AnnotationChangeKind.Restored, version, userId);
    }

    private async Task<SaveResult> InsertFreeTextAsync(CellAnchor a, string normalized, int editorUserId,
        int? viaDraftSessionId)
    {
        var now = UtcNow();
        var (tabNameEn, tabNameHe) = await TabNamesAsync(a.Calendar);
        var calendar = a.Calendar;
        var row = new CalendarFreeText
        {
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
            SubjectUserId = SubjectOf(a),
            ShiftTypeId = ShiftTypeOf(a),
            Text = normalized,
            Version = 1,
            CreatedAt = now,
            CreatedByUserId = editorUserId,
            UpdatedAt = now,
            UpdatedByUserId = editorUserId
        };
        var revision = new CalendarFreeTextRevision
        {
            FreeText = row,
            Version = 1,
            Text = normalized,
            ChangeKind = AnnotationChangeKind.Created,
            ViaDraftSessionId = viaDraftSessionId,
            EditorUserId = editorUserId,
            EditedAt = now
        };
        _db.CalendarFreeTexts.Add(row);
        _db.CalendarFreeTextRevisions.Add(revision);

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Lost the insert race: another request created this anchor's row between our read and our insert.
            Detach(row, revision);
            var winner = await ReadServerFreeTextAsync(a);
            if (winner is null)
                throw; // a unique violation without a winning row is not a race — do not disguise it
            return new SaveResult.Conflict(winner);
        }
        return new SaveResult.Saved(1) { SavedAt = now };
    }

    private async Task<SaveResult> UpdateFreeTextAsync(CellAnchor a, CalendarFreeText row, string text,
        AnnotationChangeKind kind, int? restoredFromVersion, int editorUserId, int? viaDraftSessionId = null)
    {
        var now = UtcNow();
        if (row.TabId.HasValue)
        {
            var (tabNameEn, tabNameHe) = await TabNamesAsync(a.Calendar);
            if (tabNameEn != null)
            {
                row.TabNameEn = tabNameEn;
                row.TabNameHe = tabNameHe;
            }
        }
        row.Text = text;
        row.Version++;
        row.UpdatedAt = now;
        row.UpdatedByUserId = editorUserId;
        var revision = new CalendarFreeTextRevision
        {
            FreeTextId = row.Id,
            Version = row.Version,
            Text = text,
            ChangeKind = kind,
            RestoredFromVersion = restoredFromVersion,
            ViaDraftSessionId = viaDraftSessionId,
            EditorUserId = editorUserId,
            EditedAt = now
        };
        _db.CalendarFreeTextRevisions.Add(revision);

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || IsUniqueViolation(ex))
        {
            // Another writer saved this row after we read it: the UPDATE matched no row (Version moved on), or its
            // revision number was taken first.
            Detach(row, revision);
            var server = await ReadServerFreeTextAsync(a);
            if (server is null)
                throw;
            return new SaveResult.Conflict(server);
        }
        return new SaveResult.Saved(row.Version) { SavedAt = now };
    }

    private Task<CalendarFreeText?> FindFreeTextAsync(CellAnchor a)
    {
        var scopeKey = a.Calendar.ScopeKey;
        var kind = a.Kind;
        var date = a.Date;
        var target = a.TargetId;
        // SECURITY-AUDITED: no filter on the table (not IBelongsToCompany, by design). Scope = one unique anchor of a
        // calendar the caller resolved and authorized. Tracked: this is the row the save updates.
        return _db.CalendarFreeTexts.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.ScopeKey == scopeKey && f.AnchorKind == kind && f.Date == date && f.TargetId == target);
    }

    private Task<ServerFreeText?> ReadServerFreeTextAsync(CellAnchor a)
    {
        var scopeKey = a.Calendar.ScopeKey;
        var kind = a.Kind;
        var date = a.Date;
        var target = a.TargetId;
        // SECURITY-AUDITED: as FindFreeTextAsync; IgnoreQueryFilters also keeps the joined Users (the editor's name, of
        // any desk) filter-free. Untracked: a fresh read of what the database holds now.
        return _db.CalendarFreeTexts.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.ScopeKey == scopeKey && f.AnchorKind == kind && f.Date == date && f.TargetId == target)
            .Select(f => new ServerFreeText(f.Text, f.Version, f.UpdatedByUserId,
                f.UpdatedByUser != null ? f.UpdatedByUser.DisplayName : null, f.UpdatedAt))
            .FirstOrDefaultAsync();
    }

    /// <summary>The server state of an anchor that has no row: version 0, no text.</summary>
    private static ServerFreeText NoServerFreeText { get; } = new(string.Empty, 0, null, null, default);

    // =================================================================================================================
    // Cell Note writes
    // =================================================================================================================

    public async Task<NoteResult> CreateNoteAsync(CellAnchor a, string text, int authorId, int? viaDraftSessionId = null)
    {
        ArgumentNullException.ThrowIfNull(a);
        var anchorError = CheckAnchor(a);
        if (anchorError != null)
            return new NoteResult.Invalid(anchorError);
        var textError = CheckNoteText(text, out var normalized);
        if (textError != null)
            return new NoteResult.Invalid(textError);

        var now = UtcNow();
        var (tabNameEn, tabNameHe) = await TabNamesAsync(a.Calendar);
        var calendar = a.Calendar;
        var note = new CalendarCellNote
        {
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
            SubjectUserId = SubjectOf(a),
            ShiftTypeId = ShiftTypeOf(a),
            AuthorUserId = authorId,
            Text = normalized,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.CalendarCellNotes.Add(note);
        _db.CalendarCellNoteRevisions.Add(new CalendarCellNoteRevision
        {
            CellNote = note,
            Version = 1,
            Text = normalized,
            ChangeKind = AnnotationChangeKind.Created,
            ViaDraftSessionId = viaDraftSessionId,
            EditorUserId = authorId,
            EditedAt = now
        });
        await _db.SaveChangesAsync(); // creating never conflicts: the anchor index is deliberately not unique
        return new NoteResult.Saved(await ReadNoteViewAsync(note.Id));
    }

    public async Task<NoteResult> EditNoteAsync(int noteId, string text, int baseVersion, int userId,
        int? viaDraftSessionId = null)
    {
        var textError = CheckNoteText(text, out var normalized);
        if (textError != null)
            return new NoteResult.Invalid(textError);

        var note = await FindNoteAsync(noteId);
        if (note is null || note.DeletedAt != null)
            return new NoteResult.Invalid(AnnotationErrorKeys.NoteNotFound);
        if (note.Version != baseVersion)
            return new NoteResult.Conflict(await ReadNoteViewAsync(noteId));
        if (string.Equals(note.Text, normalized, StringComparison.Ordinal))
            return new NoteResult.NoChange(await ReadNoteViewAsync(noteId));

        note.Text = normalized;
        return await SaveNoteChangeAsync(note, AnnotationChangeKind.Edited, userId, viaDraftSessionId);
    }

    public async Task<NoteResult> DeleteNoteAsync(int noteId, int userId, bool asModerator,
        int? viaDraftSessionId = null)
    {
        var note = await FindNoteAsync(noteId);
        if (note is null)
            return new NoteResult.Invalid(AnnotationErrorKeys.NoteNotFound);
        if (note.DeletedAt != null)
            return new NoteResult.NoChange(await ReadNoteViewAsync(noteId));

        // Soft delete. The text is never altered — also not by a moderator (D11, "no silent rewrite").
        note.DeletedAt = UtcNow();
        note.DeletedByUserId = userId;
        note.DeletionKind = asModerator ? NoteDeletionKind.Moderator : NoteDeletionKind.Author;
        return await SaveNoteChangeAsync(note,
            asModerator ? AnnotationChangeKind.ModeratorDeleted : AnnotationChangeKind.Deleted, userId, viaDraftSessionId);
    }

    public async Task<NoteResult> RestoreNoteAsync(int noteId, int version, int userId, int? baseVersion = null)
    {
        var note = await FindNoteAsync(noteId);
        if (note is null)
            return new NoteResult.Invalid(AnnotationErrorKeys.NoteNotFound);
        // FX-FINAL (final server review M-2): the restore is checked against the version the history panel was showing,
        // exactly as an edit is checked against its base version and the Free Text restore against its base. A panel that
        // went stale (another tab or person saved meanwhile) gets the edit path's conflict — the stored note — and nothing
        // is written. null = a caller without a panel (in-process); the NoteRestore endpoint always supplies it.
        // Checked BEFORE the R110 rule below: a moderator whose panel went stale would otherwise hit R110's VERSION_NOT_FOUND
        // (the version the panel names is no longer the current one) instead of the same 409 everybody else gets.
        if (baseVersion is int expected && note.Version != expected)
            return new NoteResult.Conflict(await ReadNoteViewAsync(noteId));
        // R110: anyone but the author (a moderator undoing a moderator deletion, R107) only undeletes. The latest
        // revision is the deletion revision, which holds the unchanged text, so the current version brings back exactly
        // what was deleted; an older version would rewrite another person's note (05 §7, NT-44) and is refused without
        // writing anything. A note without an author (AuthorUserId null) has no author, so the rule applies to all.
        if (note.DeletedAt != null && note.AuthorUserId != userId && version != note.Version)
            return new NoteResult.Invalid(AnnotationErrorKeys.VersionNotFound);
        // SECURITY-AUDITED: no filter on the revision table. Scope = the note just found by id.
        var revision = await _db.CalendarCellNoteRevisions.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.CellNoteId == noteId && r.Version == version)
            .Select(r => new { r.Text })
            .FirstOrDefaultAsync();
        if (revision is null)
            return new NoteResult.Invalid(AnnotationErrorKeys.VersionNotFound);
        if (note.DeletedAt is null && string.Equals(note.Text, revision.Text, StringComparison.Ordinal))
            return new NoteResult.NoChange(await ReadNoteViewAsync(noteId));

        note.Text = revision.Text;
        note.DeletedAt = null;
        note.DeletedByUserId = null;
        note.DeletionKind = null;
        return await SaveNoteChangeAsync(note, AnnotationChangeKind.Restored, userId);
    }

    /// <summary>Bumps the version, records the revision (with the note's text as it now is) and saves; a concurrent
    /// change → Conflict with the stored note.</summary>
    private async Task<NoteResult> SaveNoteChangeAsync(CalendarCellNote note, AnnotationChangeKind kind, int userId,
        int? viaDraftSessionId = null)
    {
        var now = UtcNow();
        note.Version++;
        note.UpdatedAt = now;
        var revision = new CalendarCellNoteRevision
        {
            CellNoteId = note.Id,
            Version = note.Version,
            Text = note.Text,
            ChangeKind = kind,
            ViaDraftSessionId = viaDraftSessionId,
            EditorUserId = userId,
            EditedAt = now
        };
        _db.CalendarCellNoteRevisions.Add(revision);

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another writer changed (or deleted) the note after we read it: the UPDATE matched no row.
            Detach(note, revision);
            return new NoteResult.Conflict(await ReadNoteViewAsync(note.Id));
        }
        return new NoteResult.Saved(await ReadNoteViewAsync(note.Id));
    }

    private Task<CalendarCellNote?> FindNoteAsync(int noteId) =>
        // SECURITY-AUDITED: no filter on the note table. Scope = one note id the caller already resolved and
        // authorized through GetNoteFactsAsync (row-id invariant). Tracked: this is the row the change updates.
        _db.CalendarCellNotes.IgnoreQueryFilters().FirstOrDefaultAsync(n => n.Id == noteId);

    private async Task<CellNoteView> ReadNoteViewAsync(int noteId)
    {
        // SECURITY-AUDITED: as FindNoteAsync; IgnoreQueryFilters also keeps the joined Users (the author's name, of any
        // desk) filter-free. A deleted note's text is withheld here: who may see it is decided per request (PDR-15)
        // and read through GetNoteHistoryAsync.
        var view = await _db.CalendarCellNotes.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.Id == noteId)
            .Select(n => new CellNoteView(n.Id, n.AuthorUserId, n.AuthorUser != null ? n.AuthorUser.DisplayName : null,
                n.DeletedAt != null ? "" : n.Text, n.Version, n.CreatedAt, n.UpdatedAt, n.DeletedAt != null,
                n.DeletionKind, n.DeletedByUserId))
            .FirstAsync();
        return view;
    }

    private static string? CheckNoteText(string text, out string normalized)
    {
        normalized = AnnotationTextNormalizer.Normalize(text);
        if (normalized.Length == 0)
            return AnnotationErrorKeys.Empty;
        return normalized.Length > AnnotationTextNormalizer.CellNoteMaxLength ? AnnotationErrorKeys.TooLong : null;
    }

    // =================================================================================================================
    // Shared helpers
    // =================================================================================================================

    /// <summary>The data rules of an anchor every write asserts (the full cell validation — roster, shift type, tab
    /// map, duty type — is <see cref="ICalendarAnchorValidator"/>'s, run by the caller's authorizer): the anchor kind
    /// belongs to the calendar kind (the validator's own table), the target id is possible for the kind, and the date
    /// is inside the validator's window, with "today" read the same way.</summary>
    private string? CheckAnchor(CellAnchor a)
    {
        if (!CalendarAnchorValidator.IsAnchorKindOf(a.Calendar.Kind, a.Kind))
            return AnnotationErrorKeys.InvalidAnchor;
        var targetPossible = a.Kind switch
        {
            AnnotationAnchorKind.DateHeader => a.TargetId == 0,
            AnnotationAnchorKind.DutySlot => a.TargetId >= 0, // a duty TypeValue; 0 is the built-in Hakam
            _ => a.TargetId > 0                               // a user id or a shift type id
        };
        if (!targetPossible)
            return AnnotationErrorKeys.InvalidAnchor;

        var today = DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);
        if (a.Date < CalendarAnchorValidator.MinDate || a.Date > today.AddYears(CalendarAnchorValidator.MaxYearsAhead))
            return AnnotationErrorKeys.DateOutOfRange;
        return null;
    }

    private static int? SubjectOf(CellAnchor a) => a.Kind == AnnotationAnchorKind.PersonDay ? a.TargetId : null;

    private static int? ShiftTypeOf(CellAnchor a) => a.Kind == AnnotationAnchorKind.ShiftSlot ? a.TargetId : null;

    /// <summary>The tab's current names for the snapshot columns (labels "(removed tab)" once the tab is gone).</summary>
    private async Task<(string? En, string? He)> TabNamesAsync(CalendarRef calendar)
    {
        if (!calendar.TabId.HasValue)
            return (null, null);
        var tabId = calendar.TabId.Value;
        // SECURITY-AUDITED: reads only the two display names of the tab the caller resolved and validated.
        var tab = await _db.ShiftTabs.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.Id == tabId)
            .Select(t => new { t.NameEn, t.NameHe })
            .FirstOrDefaultAsync();
        return (tab?.NameEn, tab?.NameHe);
    }

    /// <summary>Which level a stored row is on, as the viewer of <paramref name="calendarKey"/> labels it.</summary>
    private static LevelInfo Describe(string rowScopeKey, string calendarKey, TabState tab)
    {
        if (string.Equals(rowScopeKey, calendarKey, StringComparison.Ordinal))
            return new LevelInfo(CalendarLevelName, null, null, null, false, null);
        // A deleted tab nulled TabId (SetNull); the ScopeKey still names it.
        var tabId = tab.TabId ?? (CalendarRef.TryParse(rowScopeKey, out var parsed) ? parsed.TabId : null);
        return tab.Exists
            ? new LevelInfo(TabLevelName, tabId, tab.LiveNameEn, tab.LiveNameHe, !tab.Active, tab.LiveColor)
            : new LevelInfo(TabLevelName, tabId, tab.SnapshotNameEn, tab.SnapshotNameHe, true, null);
    }

    private void Detach(params object[] entities)
    {
        foreach (var entity in entities)
            _db.Entry(entity).State = EntityState.Detached;
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraint, SqliteExtendedErrorCode: SqliteConstraintUnique };

    private DateTime UtcNow() => _timeProvider.GetUtcNow().UtcDateTime;

    private sealed record TabState(int? TabId, string? SnapshotNameEn, string? SnapshotNameHe, bool Exists,
        string? LiveNameEn, string? LiveNameHe, bool Active, string? LiveColor);

    private sealed record RangeRow(string ScopeKey, TabState Tab, AnnotationAnchorKind Kind, DateOnly Date, int TargetId,
        string? Text, int Version)
    {
        public RangeRow(string scopeKey, int? tabId, string? snapshotNameEn, string? snapshotNameHe, bool tabExists,
            string? liveNameEn, string? liveNameHe, bool tabActive, string? liveColor, AnnotationAnchorKind kind, DateOnly date, int targetId,
            string? text, int version)
            : this(scopeKey, new TabState(tabId, snapshotNameEn, snapshotNameHe, tabExists, liveNameEn, liveNameHe, tabActive, liveColor),
                kind, date, targetId, text, version)
        {
        }
    }

    private sealed record LevelInfo(string Level, int? TabId, string? TabNameEn, string? TabNameHe, bool Removed, string? TabColor);

    private sealed class LevelAccumulator
    {
        public LevelAccumulator(LevelInfo info) => Info = info;

        public LevelInfo Info { get; }
        public string? Preview { get; set; }
        public bool HasMore { get; set; }
        public int Version { get; set; }
        public int NoteCount { get; set; }
    }
}
