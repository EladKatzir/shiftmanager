/**
 * Cell Notes panel (UI-04; D10-D12, D24-D26, D37; AC 17-18).
 *
 * Two surfaces, one module:
 *   - desktop: a NON-MODAL pinned <aside> on <body> (inline-end side, so it is the left edge in RTL), above the sticky grid
 *     headers and below every dialog. It survives a grid refresh, stays pinned while ordinary cells are selected and only
 *     moves when the user opens another cell's notes;
 *   - narrow screens: the full-screen page /Calendar/Notes?scope=&kind=&date=&target= (Pages/Calendar/Notes.cshtml), which
 *     runs this same module in page mode.
 *
 * Everything the panel shows and every action it offers comes from the server: GET /Api/Calendar/Annotations/Cell (notes,
 * the per-note flags canEdit / canDelete / canRestore, permissions.canAddNote / canOpenSource), GET CellLabels (the owning
 * calendar, level, date and row), GET NoteHistory / FreeTextHistory. The client never decides who may edit or delete; it
 * renders the flags. Text of notes, authors and labels only ever reaches the DOM through textContent (the panel is built by
 * a data tree and a mount function that has no innerHTML anywhere) and the markup budget of the grid is untouched: the
 * server-rendered marker (button.cal-notes-marker, UI-02) is the entry point.
 *
 * Layout of this file:
 *   1. the DOM-free core (deep link, decisions, grouping, history rows, Escape order, focus return) and the view trees;
 *   2. the controller (state machine over an injected transport; protects unsaved note text, handles 409 / 404 / 400 / 401
 *      without ever dropping the text, registers its editor with CalendarEditGuard as kind 'note');
 *   3. the browser wiring (mount, events, deep link, page mode, window.CalendarCellNotes).
 * The core and the controller are exported to Node (tests/js/cell-notes-*.test.js) behind the module guard.
 *
 * Public API (browser, switch on): window.CalendarCellNotes = { openPanel(anchor, opts), addNote(anchor, opts), closePanel(),
 *   isOpen(), isDirty(), setDraftHook(hook) }. opts = { pendingText?, identity?, opener? }.
 * UI-06 hook: setDraftHook({ isActive(): boolean, write(op, payload): Promise<{status, body}>, cellParams?(): object }) - while
 *   isActive() is true every write (op 'create' | 'edit' | 'delete' | 'restore', payload = the live endpoint's JSON body) goes
 *   through write() instead of the live endpoints; cellParams() adds query parameters (the draftSessionId) to GET Cell.
 * Events: dispatches document 'calendar:cell-notes-opened' / 'calendar:cell-notes-closed' with { detail: { anchor } }.
 */
(function () {
    'use strict';

    // =================================================================================================================
    // 1. DOM-free core
    // =================================================================================================================

    var KINDS = { header: true, person: true, slot: true, duty: true };
    var NARROW_MAX = 768;                // the grid's compact layout is max-width: 768px (calendar-annotations.css, --breakpoint-md): up to and including it
                                         // the viewport is "narrow" here too - ONE boundary for the grid and the panel (a test reads both)
    var NOTE_MAX_LENGTH = 2000;          // AnnotationTextNormalizer.CellNoteMaxLength (a xUnit test pins the two together)
    var COUNTER_FROM = 0.9;              // the live counter appears at 90 % of the limit (as UI-03b's Free Text editor)
    var NOTES_PATH = '/Calendar/Notes';

    function has(obj, name) {
        return obj !== null && typeof obj === 'object' && Object.prototype.hasOwnProperty.call(obj, name);
    }

    function pick(obj, name) {
        if (obj === null || typeof obj !== 'object') return undefined;
        if (has(obj, name)) return obj[name];
        var pascal = name.charAt(0).toUpperCase() + name.slice(1);
        return has(obj, pascal) ? obj[pascal] : undefined;
    }

    function isRealDate(value) {
        if (typeof value !== 'string' || !/^[0-9]{4}-[0-9]{2}-[0-9]{2}$/.test(value)) return false;
        var y = parseInt(value.slice(0, 4), 10);
        var m = parseInt(value.slice(5, 7), 10);
        var d = parseInt(value.slice(8, 10), 10);
        if (y < 1 || m < 1 || m > 12 || d < 1) return false;
        var probe = new Date(0);
        probe.setUTCFullYear(y, m, 0);               // day 0 of the next month = the last day of this one
        return d <= probe.getUTCDate();
    }

    /** Whether a target id is possible for the anchor kind: header 0; duty >= 0 (Hakam is TypeValue 0); person / slot >= 1. */
    function validTarget(kind, target) {
        if (typeof target !== 'number' || !isFinite(target) || Math.floor(target) !== target || target < 0) return false;
        if (kind === 'header') return target === 0;
        if (kind === 'duty') return true;
        return target >= 1;
    }

    /** "{kind}:{yyyy-MM-dd}:{target}" -> { kind, date, target } or null. Canonical spelling only. */
    function parseNotesLink(value) {
        if (typeof value !== 'string' || value.length > 40) return null;
        var parts = value.split(':');
        if (parts.length !== 3) return null;
        var kind = parts[0];
        if (!has(KINDS, kind)) return null;
        if (!isRealDate(parts[1])) return null;
        if (!/^(0|[1-9][0-9]{0,8})$/.test(parts[2])) return null;
        var target = parseInt(parts[2], 10);
        return validTarget(kind, target) ? { kind: kind, date: parts[1], target: target } : null;
    }

    function targetNumber(value) {
        if (typeof value === 'number') return value;
        if (typeof value === 'string' && /^(0|[1-9][0-9]{0,8})$/.test(value)) return parseInt(value, 10);
        return NaN;
    }

    /** { kind, date, target } -> "kind:date:target", or null when it would not parse back. */
    function formatNotesLink(anchor) {
        if (!anchor || typeof anchor !== 'object') return null;
        var text = String(anchor.kind) + ':' + String(anchor.date) + ':' + String(targetNumber(anchor.target));
        return parseNotesLink(text) ? text : null;
    }

    /** Exactly one ?notes= in a query string, parsed; anything else (none, two, malformed) is null. */
    function readNotesParam(search) {
        if (typeof search !== 'string' || search === '') return null;
        var values = new URLSearchParams(search).getAll('notes');
        return values.length === 1 ? parseNotesLink(values[0]) : null;
    }

    function splitHref(href) {
        var text = String(href);
        var hashAt = text.indexOf('#');
        var hash = hashAt >= 0 ? text.slice(hashAt) : '';
        var rest = hashAt >= 0 ? text.slice(0, hashAt) : text;
        var queryAt = rest.indexOf('?');
        return { path: queryAt >= 0 ? rest.slice(0, queryAt) : rest, query: queryAt >= 0 ? rest.slice(queryAt + 1) : '', hash: hash };
    }

    function otherParams(query) {
        return query.split('&').filter(function (pair) { return pair !== '' && pair.split('=')[0] !== 'notes'; });
    }

    function joinHref(parts, pairs) {
        return parts.path + (pairs.length ? '?' + pairs.join('&') : '') + parts.hash;
    }

    /** The address with ?notes= set to the anchor (the other parameters and the hash kept). */
    function withNotesParam(href, anchor) {
        var parts = splitHref(href);
        var pairs = otherParams(parts.query);
        var link = formatNotesLink(anchor);
        if (link) pairs.push('notes=' + link);
        return joinHref(parts, pairs);
    }

    function withoutNotesParam(href) {
        var parts = splitHref(href);
        return joinHref(parts, otherParams(parts.query));
    }

    /** The full-screen page of an anchor: { scope, kind, date, target } -> /Calendar/Notes?... (null when the anchor is bad). */
    function notesPageUrl(anchor, opts) {
        if (!anchor || typeof anchor.scope !== 'string' || anchor.scope === '' || !formatNotesLink(anchor)) return null;
        var url = NOTES_PATH + '?scope=' + encodeURIComponent(anchor.scope) + '&kind=' + anchor.kind + '&date=' + anchor.date
            + '&target=' + targetNumber(anchor.target);
        if (opts && opts.add) url += '&add=1';
        // TM-01: a cell of the Team grid opens its notes read-only; the page learns it from surface=team (exactly this value).
        if (opts && normalizeSurface(opts.surface)) {
            url += '&surface=team';
            // The Team page's own job type, view mode and period, so that Back returns to the same Team page (the server re-checks each value).
            var back = opts.back || {};
            if (typeof back.jobType === 'string' && /^[1-9][0-9]{0,9}$/.test(back.jobType)) url += '&teamJobType=' + back.jobType;
            if (TEAM_VIEWS.indexOf(back.view) !== -1) url += '&teamView=' + back.view;
            if (typeof back.start === 'string' && isRealDate(back.start)) url += '&teamStart=' + back.start;
        }
        return url;
    }

    var TEAM_VIEWS = ['week', 'next7', '2weeks', 'month'];

    /** The Team page's address (its query string) -> { jobType, view, start }, each only when it is of the right shape and given once. */
    function teamBackContext(search) {
        var out = {};
        if (typeof search !== 'string' || search === '') return out;
        var params;
        try { params = new URLSearchParams(search); } catch (e) { return out; }
        function once(name) { var all = params.getAll(name); return all.length === 1 ? all[0] : null; }
        var jobType = once('SelectedJobTypeId');
        if (jobType !== null && /^[1-9][0-9]{0,9}$/.test(jobType)) out.jobType = jobType;
        var view = once('ViewMode');
        if (view !== null && TEAM_VIEWS.indexOf(view) !== -1) out.view = view;
        var start = once('Start');
        if (start !== null && isRealDate(start)) out.start = start;
        return out;
    }

    /** TM-01: the only surface a caller may name is 'team' (the Team grid's read-only panel); anything else is none (null). */
    function normalizeSurface(value) {
        return value === 'team' ? 'team' : null;
    }

    /**
     * An ISO timestamp with a zone designator: the server stores UTC, and a value that reaches the browser without a Z or an
     * offset (a DateTime of Kind Unspecified, however it was serialised) is UTC - new Date() would read it as LOCAL time.
     * Anything that is not a string is ''; a string that is not an ISO timestamp is returned as it came.
     */
    function utcIso(value) {
        if (typeof value !== 'string') return '';
        return /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?$/.test(value) ? value + 'Z' : value;
    }

    /** The Date of a server timestamp (zone-less = UTC), or null when it is not a time. */
    function parseTimestamp(value) {
        var text = utcIso(value);
        if (text === '') return null;
        var date = new Date(text);
        return isNaN(date.getTime()) ? null : date;
    }

    /** 'page' (the full-screen Notes page) on a narrow screen, else 'aside'. An unknown width is not narrow. */
    function surfaceFor(width) {
        return typeof width === 'number' && width > 0 && width <= NARROW_MAX ? 'page' : 'aside';
    }

    /** "shifts:1:2:tab5" -> "shifts:1:2" (the calendar key of events); null for a non-string. */
    function calendarKeyOfScope(scope) {
        if (typeof scope !== 'string') return null;
        return scope.replace(/:tab[1-9][0-9]*$/, '');
    }

    /** Does a realtime event concern the cell the panel shows? Any level of the same calendar: the panel lists the others. */
    function eventMatchesAnchor(anchor, evt) {
        if (!anchor || typeof anchor.scope !== 'string' || !evt || typeof evt !== 'object') return false;
        var calendarKey = pick(evt, 'calendarKey');
        if (typeof calendarKey !== 'string' || calendarKey !== calendarKeyOfScope(anchor.scope)) return false;
        var date = pick(evt, 'date');
        return pick(evt, 'anchorKind') === anchor.kind
            && typeof date === 'string' && date.slice(0, 10) === anchor.date
            && Number(pick(evt, 'targetId')) === Number(anchor.target);
    }

    /**
     * The actions of one note, from the server's flags ONLY (GET Cell: canEdit / canDelete / canRestore). A deleted note offers
     * Restore (when the server says so) and History, never Edit or Delete; a note of another level is read-only. History is a
     * read every reader of the cell has.
     */
    function noteActions(note, opts) {
        var actions = [];
        if (!note || typeof note !== 'object') return actions;
        if (note.staged === 'add') return actions;               // UI-06: a note that exists only in the draft has no id to act on
        if (opts && opts.readOnlyLevel) return ['history'];
        if (note.deleted === true) {
            if (note.canRestore === true) actions.push('restore');
            actions.push('history');
            return actions;
        }
        if (note.canEdit === true) actions.push('edit');
        if (note.canDelete === true) actions.push('delete');
        actions.push('history');
        return actions;
    }

    function nonEmptyFreeText(freeText) {
        return freeText && typeof freeText === 'object' && typeof freeText.text === 'string' && freeText.text !== '' ? freeText : null;
    }

    /** GET Cell -> what the panel lists: this level (live notes, deleted notes apart, Free Text) and the other levels. */
    function groupCell(cell) {
        var body = cell && typeof cell === 'object' ? cell : {};
        var notes = Array.isArray(body.notes) ? body.notes.filter(function (n) { return n && typeof n === 'object'; }) : [];
        var permissions = body.permissions && typeof body.permissions === 'object' ? body.permissions : {};
        var others = (Array.isArray(body.inherited) ? body.inherited : []).filter(function (l) { return l && typeof l === 'object'; })
            .map(function (l) {
                return {
                    kind: l.level === 'tab' ? 'tab' : 'calendar',
                    tabId: l.tabId === undefined ? null : l.tabId,
                    tabName: typeof l.tabName === 'string' ? l.tabName : null,
                    removed: l.removed === true,
                    freeText: nonEmptyFreeText(l.freeText),
                    notes: Array.isArray(l.notes) ? l.notes.filter(function (n) { return n && typeof n === 'object'; }) : []
                };
            })
            .filter(function (l) { return l.freeText !== null || l.notes.length > 0; });
        var actionable = notes.some(function (n) { return n.canEdit === true || n.canDelete === true || n.canRestore === true; });
        return {
            level: body.level === 'tab' ? 'tab' : 'calendar',
            freeText: nonEmptyFreeText(body.freeText),
            live: notes.filter(function (n) { return n.deleted !== true; }),
            deleted: notes.filter(function (n) { return n.deleted === true; }),
            others: others,
            canAddNote: permissions.canAddNote === true,
            canNotify: permissions.canNotify === true,   // LEG-04: the explicit "Notify relevant people"
            canOpenSource: permissions.canOpenSource === true,
            readOnlyHint: permissions.canAddNote !== true && !actionable
        };
    }

    var HISTORY_KINDS = { created: true, edited: true, deleted: true, moderatorDeleted: true, restored: true, cleared: true };

    /** NoteHistory / FreeTextHistory answers -> rows. text null = the server withheld it (a deleted note's text, PDR-15). */
    function historyRows(revisions) {
        if (!Array.isArray(revisions)) return [];
        return revisions.filter(function (r) { return r && typeof r === 'object'; }).map(function (r) {
            var kind = typeof r.changeKind === 'string' && has(HISTORY_KINDS, r.changeKind) ? r.changeKind : 'unknown';
            var text = typeof r.text === 'string' ? r.text : null;
            return {
                version: r.version,
                kind: kind,
                text: text,
                textHidden: text === null,
                editorName: typeof r.editorName === 'string' ? r.editorName : null,
                editedAt: typeof r.editedAt === 'string' ? r.editedAt : null,
                restoredFromVersion: typeof r.restoredFromVersion === 'number' ? r.restoredFromVersion : null
            };
        });
    }

    /** Leaving the shown cell (another anchor, closing): ask only when something unsaved would be thrown away. */
    function decideLeave(state) {
        if (!state || state.open !== true || state.sameAnchor === true) return 'proceed';
        return state.dirty === true ? 'confirm' : 'proceed';
    }

    /**
     * Whether the keyboard focus has to be given back to the panel (UI-04 fix round). Pure: <c>info</c> = { hasActive, isBody,
     * insideRoot, hidden }. Lost = nothing has it, the body has it, or it sits on an element OUTSIDE the panel that is no longer
     * shown - the FeedbackModal hides its dialog when it is answered but the browser moves the focus off the hidden button only at
     * its next focus fixup, so at the moment the answer arrives the active element is that hidden button, not the body.
     * An element inside the panel, or a visible one elsewhere (the user moved on), is not lost.
     */
    function focusLost(info) {
        if (!info || info.hasActive !== true || info.isBody === true) return true;
        return info.insideRoot !== true && info.hidden === true;
    }

    /**
     * What Escape does (05 §9: modal dialogs -> bottom sheet -> expand popover -> editor -> notes aside). Every upper layer
     * keeps Escape for itself; the aside acts only while focus is inside it (a pinned panel must not close because the user
     * pressed Escape in the grid), innermost first: a conflict notice, the history view, the note editor, the panel.
     */
    function escapeTarget(layers) {
        if (!layers || typeof layers !== 'object') return 'ignore';
        if (layers.modalOpen || layers.sheetOpen || layers.popoverOpen || layers.freeTextEditorOpen) return 'ignore';
        if (!layers.focusInPanel) return 'ignore';
        if (layers.conflictOpen) return 'keepEditing';
        if (layers.historyOpen) return 'closeHistory';
        if (layers.editorOpen) return 'cancelEditor';
        return 'closePanel';
    }

    /**
     * Where focus goes when the panel closes (EVT-04-FX conventions): the opener, then the same control found again after a
     * grid refresh, then the cell, then the grid root - and never away from where the user's own press moved it ('kept').
     */
    function chooseFocusReturn(candidates) {
        if (!candidates || typeof candidates !== 'object') return 'none';
        if (candidates.activeLost === false) return 'kept';
        if (candidates.opener) return 'opener';
        if (candidates.control) return 'control';
        if (candidates.cell) return 'cell';
        if (candidates.grid) return 'grid';
        return 'none';
    }

    /** A cell address with exactly the four fields the endpoints take (and nothing from the DOM), or null when it is not one. */
    function normalizeAnchor(anchor) {
        if (!anchor || typeof anchor !== 'object') return null;
        var target = targetNumber(anchor.target);
        if (typeof anchor.scope !== 'string' || anchor.scope === '' || !has(KINDS, anchor.kind)
            || !isRealDate(anchor.date) || !validTarget(anchor.kind, target)) return null;
        return { scope: anchor.scope, kind: anchor.kind, date: anchor.date, target: target };
    }

    function sameAnchor(a, b) {
        return !!a && !!b && a.scope === b.scope && a.kind === b.kind && a.date === b.date && a.target === b.target;
    }

    // =================================================================================================================
    // 2. The controller: a state machine over an injected transport
    // =================================================================================================================

    var API = '/Api/Calendar/Annotations/';
    var ROUTES = { create: 'Note', edit: 'NoteEdit', 'delete': 'NoteDelete', restore: 'NoteRestore' };

    function anchorQuery(anchor) {
        return 'scope=' + encodeURIComponent(anchor.scope) + '&kind=' + anchor.kind + '&date=' + anchor.date + '&target=' + anchor.target;
    }

    function transportResult(result) {
        var status = result && typeof result.status === 'number' ? result.status : 0;
        return { status: status, body: result && result.body !== undefined ? result.body : null };
    }

    /** The server's labels -> { calendar, level, date, row } strings (anything else is dropped), or null. */
    function pickIdentity(body) {
        if (!body || typeof body !== 'object') return null;
        var identity = {};
        ['calendar', 'level', 'date', 'row'].forEach(function (name) {
            identity[name] = typeof body[name] === 'string' ? body[name] : '';
        });
        return identity;
    }

    /** The server's normalisation (AnnotationTextNormalizer.Normalize): CRLF and CR -> LF, C0 controls except LF and TAB removed, trimmed. */
    function normalizeText(text) {
        if (text === null || text === undefined) return '';
        return String(text).replace(/\r\n?/g, '\n').replace(/[\u0000-\u0008\u000B-\u001F]/g, '').trim();
    }

    function noteIsDirty(editor) {
        if (!editor) return false;
        return editor.mode === 'new' ? editor.text.trim() !== '' : editor.text !== editor.original;
    }

    /**
     * The panel's state machine. Nothing here touches the DOM: the shell gives it
     *   fetchJson(method, url, body) -> Promise<{status, body}>   (rejects or answers status 0 when the network is gone)
     *   confirm(kind, detail)        -> Promise<boolean>          ('discard' | 'delete'; FeedbackModal in the browser)
     *   guard                        -> CalendarEditGuard (register / unregister)
     *   toast(kind, key), render(), onOpened(anchor), onClosed(anchor), onBlocked()
     * and reads getState() after every render() call. The state is plain data (JSON-safe) and is never mutated by the shell.
     *
     * Rules that cannot change without losing a user's text: a save that fails leaves the editor and its text exactly as they
     * were; a refresh never touches the text of an open editor; switching or closing with unsaved text asks first; a note
     * is never posted by anything but the user's own Save.
     */
    function createController(deps) {
        deps = deps || {};
        var hook = null;
        var state = freshState();
        var guardInput = null;
        var seq = 0;
        var refreshing = null;
        var refreshAgain = false;
        var saving = null;
        var queuedAdd = null;
        var surface = null;               // TM-01: 'team' while the open cell came from the Team grid (GET Cell then carries surface=team)
        var announces = 0;

        function freshState() {
            return {
                open: false, load: 'idle', failedStatus: null, stale: false, anchor: null, identity: null, cell: null,
                groups: groupCell(null), editor: null, history: null, announce: null, leftoverText: null, notice: null
            };
        }

        function changed() {
            state.groups = groupCell(state.cell);
            if (typeof deps.render === 'function') deps.render();
        }

        function say(key) {
            announces += 1;
            state.announce = { key: key, n: announces };
        }

        function ask(kind, detail) {
            try {
                return Promise.resolve(deps.confirm ? deps.confirm(kind, detail) : false).then(function (answer) { return answer === true; }, function () { return false; });
            } catch (e) {
                return Promise.resolve(false);
            }
        }

        function toast(kind, key) {
            if (typeof deps.toast === 'function') deps.toast(kind, key);
        }

        function blocked() {
            if (typeof deps.onBlocked === 'function') deps.onBlocked();
        }

        // ---- transport ----------------------------------------------------------------------------------------------

        function drafting() {
            try { return !!(hook && hook.isActive()); } catch (e) { return false; }
        }

        function cellUrl(anchor) {
            var url = API + 'Cell?' + anchorQuery(anchor);
            if (surface === 'team') url += '&surface=team';
            if (drafting() && typeof hook.cellParams === 'function') {
                var extra = {};
                try { extra = hook.cellParams() || {}; } catch (e) { extra = {}; }
                Object.keys(extra).forEach(function (key) { url += '&' + encodeURIComponent(key) + '=' + encodeURIComponent(extra[key]); });
            }
            return url;
        }

        async function read(url) {
            try {
                return transportResult(await deps.fetchJson('GET', url));
            } catch (e) {
                return { status: 0, body: null };
            }
        }

        /** Every write: through the UI-06 draft hook while a draft is active, else the live endpoint. */
        async function write(op, payload) {
            try {
                if (drafting()) return transportResult(await hook.write(op, payload));
                return transportResult(await deps.fetchJson('POST', API + ROUTES[op], payload));
            } catch (e) {
                return { status: 0, body: null };
            }
        }

        // ---- the edit guard -----------------------------------------------------------------------------------------

        function registerEditor() {
            if (guardInput || !deps.guard || typeof deps.guard.register !== 'function') return;
            guardInput = deps.guard.register({
                name: 'cellNoteEditor',
                kind: 'note',
                anchor: function () { return state.anchor; },
                isDirty: function () { return noteIsDirty(state.editor); },
                isComposing: function () { return !!(state.editor && state.editor.composing); },
                // A note is never auto-posted: an unsaved note makes the guard refuse (navigate, mode switch) and point at it.
                saveIfDirty: function () {
                    if (!noteIsDirty(state.editor)) return Promise.resolve(true);
                    blocked();
                    return Promise.resolve(false);
                }
            }) || null;
        }

        function unregisterEditor() {
            if (guardInput && deps.guard && typeof deps.guard.unregister === 'function') deps.guard.unregister(guardInput);
            guardInput = null;
        }

        function setEditor(editor) {
            state.editor = editor;
            if (editor) registerEditor(); else unregisterEditor();
        }

        function newEditor(fields) {
            return Object.assign({ mode: 'new', noteId: null, baseVersion: null, text: '', original: '', busy: false, error: null, conflict: null, gone: false, changedElsewhere: false, composing: false }, fields);
        }

        // ---- loading ------------------------------------------------------------------------------------------------

        function findNote(id) {
            var notes = state.cell && Array.isArray(state.cell.notes) ? state.cell.notes : [];
            for (var i = 0; i < notes.length; i++) if (notes[i] && notes[i].id === id) return notes[i];
            return null;
        }

        /** A refresh never touches the text of an open editor: it adopts a newer version only into a clean one. */
        function reconcileEditor() {
            var editor = state.editor;
            if (!editor || editor.mode !== 'edit') return;
            var note = findNote(editor.noteId);
            if (!note || note.deleted === true) { editor.gone = true; return; }
            if (typeof note.version === 'number' && note.version > editor.baseVersion) {
                if (editor.text === editor.original) {
                    editor.text = note.text; editor.original = note.text; editor.baseVersion = note.version; editor.changedElsewhere = false;
                } else {
                    editor.changedElsewhere = true;
                }
            }
        }

        function applyCell(result) {
            if (result.status === 200 && result.body && typeof result.body === 'object') {
                // UI-06: in a draft the hook lays the staged changes over the live answer (what the drafter sees).
                state.cell = drafting() && typeof hook.cellView === 'function' ? (hook.cellView(result.body) || result.body) : result.body;
                state.load = 'ready'; state.failedStatus = null; state.stale = false;
                state.groups = groupCell(state.cell);            // startAdd below reads canAddNote
                reconcileEditor();
                if (queuedAdd) {
                    var queued = queuedAdd;
                    queuedAdd = null;
                    startAdd(queued.text);
                }
            } else if (result.status === 404) {
                if (noteIsDirty(state.editor)) {
                    state.notice = 'cellGone'; state.stale = true;     // the typed text stays; the cell it belonged to is gone
                } else {
                    setEditor(null); state.cell = null; state.load = 'unavailable'; state.history = null;
                }
            } else if (state.cell === null) {
                state.load = 'failed'; state.failedStatus = result.status;
            } else {
                state.stale = true;                                      // keep showing the last good list
            }
            changed();
        }

        function refresh() {
            if (!state.open || !state.anchor) return Promise.resolve();
            if (refreshing && refreshing.seq === seq) { refreshAgain = true; return refreshing.promise; }
            var mine = { seq: seq, promise: null };
            mine.promise = (async function () {
                try {
                    do {
                        refreshAgain = false;
                        var result = await read(cellUrl(state.anchor));
                        if (mine.seq !== seq || !state.open) return;
                        applyCell(result);
                    } while (refreshAgain && mine.seq === seq);
                } finally {
                    if (refreshing === mine) refreshing = null;
                }
            })();
            refreshing = mine;
            return mine.promise;
        }

        async function open(anchor, opts) {
            opts = opts || {};
            var next = normalizeAnchor(anchor);
            if (!next) return false;
            var pending = typeof opts.pendingText === 'string' ? opts.pendingText : '';
            var wantAdd = opts.startAdd === true || pending !== '';
            if (state.open && sameAnchor(state.anchor, next)) {
                surface = normalizeSurface(opts.surface);
                if (opts.identity) state.identity = opts.identity;
                if (wantAdd) {
                    if (state.load === 'ready') startAdd(pending); else queuedAdd = { text: pending };
                }
                changed();
                await refresh();
                return true;
            }
            if (decideLeave({ open: state.open, sameAnchor: false, dirty: noteIsDirty(state.editor) }) === 'confirm') {
                if (!(await ask('discard', { text: state.editor.text }))) return false;
            }
            var mySeq = ++seq;
            surface = normalizeSurface(opts.surface);
            unregisterEditor();
            state = freshState();
            state.open = true; state.anchor = next; state.identity = opts.identity || null; state.load = 'loading';
            queuedAdd = wantAdd ? { text: pending } : null;
            saving = null;
            if (typeof deps.onOpened === 'function') deps.onOpened(next);
            changed();
            // The labels (owning calendar, level, date, row) are derived on the server from the same scope the cell is read in;
            // the Notes page renders them itself and passes them in. A cell the viewer cannot see answers 404 to both.
            var both = await Promise.all([read(cellUrl(next)), opts.identity ? null : read(API + 'CellLabels?' + anchorQuery(next))]);
            if (mySeq !== seq || !state.open) return true;
            if (both[1] && both[1].status === 200 && both[0].status === 200) state.identity = pickIdentity(both[1].body);
            applyCell(both[0]);
            return true;
        }

        async function close() {
            if (!state.open) return true;
            if (decideLeave({ open: true, sameAnchor: false, dirty: noteIsDirty(state.editor), closing: true }) === 'confirm') {
                if (!(await ask('discard', { text: state.editor.text }))) return false;
            }
            var anchor = state.anchor;
            seq += 1;
            unregisterEditor();
            state = freshState();
            queuedAdd = null;
            saving = null;
            if (typeof deps.onClosed === 'function') deps.onClosed(anchor);
            changed();
            return true;
        }

        function onRemoteEvent(evt) {
            if (!state.open || !state.anchor || !eventMatchesAnchor(state.anchor, evt)) return;
            refresh();
        }

        // ---- the note editor ----------------------------------------------------------------------------------------

        function startAdd(text) {
            var extra = typeof text === 'string' ? text : '';
            if (!state.open || !state.groups.canAddNote) {
                state.notice = 'cannotAdd';
                if (extra) state.leftoverText = state.leftoverText ? state.leftoverText + '\n' + extra : extra;   // never dropped
                changed();
                return false;
            }
            var editor = state.editor;
            if (editor && editor.mode === 'new') {
                if (extra) editor.text = editor.text ? editor.text + '\n' + extra : extra;
                changed();
                return true;
            }
            if (editor && noteIsDirty(editor)) {
                if (extra) state.leftoverText = state.leftoverText ? state.leftoverText + '\n' + extra : extra;
                blocked();
                changed();
                return false;
            }
            state.notice = null;
            setEditor(newEditor({ text: extra }));
            changed();
            return true;
        }

        function startEdit(noteId) {
            var note = findNote(noteId);
            if (!note || noteActions(note).indexOf('edit') < 0) return false;
            if (state.editor && noteIsDirty(state.editor)) { blocked(); return false; }
            setEditor(newEditor({ mode: 'edit', noteId: note.id, baseVersion: note.version, text: note.text, original: note.text }));
            changed();
            return true;
        }

        function setText(text) {
            if (!state.editor) return;
            state.editor.text = String(text);
            state.editor.error = null;
            changed();
        }

        function setComposing(on) {
            if (state.editor) state.editor.composing = on === true;
        }

        function saveEditor() {
            var editor = state.editor;
            if (!editor) return Promise.resolve({ ok: false, reason: 'none' });
            if (saving) return saving;
            if (editor.mode === 'edit' && editor.gone) return Promise.resolve({ ok: false, reason: 'gone' });
            if (editor.text.trim() === '') {
                editor.error = { kind: 'empty' };
                changed();
                return Promise.resolve({ ok: false, reason: 'empty' });
            }
            if (editor.mode === 'edit' && editor.text === editor.original) {
                setEditor(null);
                changed();
                return Promise.resolve({ ok: true, noChange: true });
            }
            if (normalizeText(editor.text).length > NOTE_MAX_LENGTH) {          // the server would answer 400: say so without a round trip
                editor.error = { kind: 'tooLong' };
                changed();
                return Promise.resolve({ ok: false, reason: 'tooLong' });
            }
            editor.busy = true; editor.error = null;
            changed();
            var running = doSave(editor).then(function (result) { if (saving === running) saving = null; return result; });
            saving = running;
            return running;
        }

        async function doSave(editor) {
            var isNew = editor.mode === 'new';
            var anchor = state.anchor;
            var payload = isNew
                ? { scope: anchor.scope, kind: anchor.kind, date: anchor.date, target: anchor.target, text: editor.text }
                : { noteId: editor.noteId, text: editor.text, baseVersion: editor.baseVersion };
            var result = await write(isNew ? 'create' : 'edit', payload);
            var live = state.editor === editor;
            if (live) editor.busy = false;
            var body = result.body && typeof result.body === 'object' ? result.body : null;
            if ((result.status === 200 || result.status === 201) && body) {
                if (live) {
                    setEditor(null);
                    if (body.noChange !== true) say('saved');
                    changed();
                }
                await refresh();
                return { ok: true, note: body.note || null };
            }
            if (!live) return { ok: false, reason: 'abandoned' };
            var reason = 'failed';
            editor.error = null;
            if (result.status === 409 && body && body.server && typeof body.server === 'object') {
                editor.conflict = { server: body.server };
                reason = 'conflict';
            } else if (result.status === 404) {
                if (isNew) { editor.error = { kind: 'unavailable' }; reason = 'unavailable'; } else { editor.gone = true; reason = 'gone'; }
            } else if (result.status === 400) {
                editor.error = { kind: 'invalid', message: body && typeof body.message === 'string' ? body.message : null, code: body && typeof body.error === 'string' ? body.error : null };
                reason = 'invalid';
            } else if (result.status === 413) {
                editor.error = { kind: 'tooLong' }; reason = 'tooLong';          // a paste past the request size limit
            } else if (result.status === 401) {
                editor.error = { kind: 'signedOut' }; reason = 'signedOut';
            } else if (result.status === 403) {
                editor.error = { kind: 'forbidden' }; reason = 'forbidden';
            } else {
                editor.error = { kind: 'failed', status: result.status }; reason = 'failed';
            }
            changed();
            if (movedOn(result.status)) {
                // The server's refusal may only mean the note is not what this list says any more: the real endpoints answer 403 for an
                // edit of a note deleted meanwhile. Look again; if the note is gone, the typed text is offered as a new note.
                await refresh();
                if (state.editor === editor && !isNew && editor.gone) { editor.error = null; editor.conflict = null; reason = 'gone'; }
                changed();
            }
            return { ok: false, reason: reason };
        }

        function resolveConflict(choice) {
            var editor = state.editor;
            if (!editor || !editor.conflict) return Promise.resolve({ ok: false, reason: 'none' });
            var server = editor.conflict.server;
            if (choice === 'overwrite') {
                editor.baseVersion = server.version;
                editor.conflict = null;
                return saveEditor();
            }
            if (choice === 'useTheirs') {
                var theirs = typeof server.text === 'string' ? server.text : '';
                editor.text = theirs; editor.original = theirs; editor.baseVersion = server.version;
                editor.changedElsewhere = false; editor.error = null;
            }
            editor.conflict = null;                                       // 'keepEditing' (and anything unknown): the text and base stay
            changed();
            return Promise.resolve({ ok: true });
        }

        /** The edited note was deleted meanwhile: the typed text becomes a new note, on the user's say-so. */
        function addAsNew() {
            var editor = state.editor;
            if (!editor || editor.gone !== true) return false;
            editor.mode = 'new'; editor.noteId = null; editor.baseVersion = null; editor.original = '';
            editor.gone = false; editor.error = null; editor.conflict = null; editor.changedElsewhere = false;
            changed();
            return true;
        }

        async function cancelEditor() {
            if (!state.editor) return true;
            if (noteIsDirty(state.editor) && !(await ask('discard', { text: state.editor.text }))) return false;
            setEditor(null);
            changed();
            return true;
        }

        // ---- note actions -------------------------------------------------------------------------------------------

        /** Statuses that can mean "what the list shows is no longer what the server has": the cell is read again. 401, 5xx and a dead network say nothing about it. */
        function movedOn(status) {
            return status === 400 || status === 403 || status === 404 || status === 409;
        }

        function failToast(status, key) {
            if (status === 401) toast('error', 'signedOut');
            else if (status === 403) toast('error', 'forbidden');
            else if (status === 404) toast('info', 'alreadyGone');
            else toast('error', key);
        }

        async function requestDelete(noteId) {
            var note = findNote(noteId);
            if (!note || noteActions(note).indexOf('delete') < 0) return false;
            if (!(await ask('delete', { mine: note.mine === true }))) return false;
            var result = await write('delete', { noteId: noteId });
            if (result.status !== 200) {
                if (movedOn(result.status)) {
                    await refresh();                                     // a stale delete just refreshes: the note may be gone already
                    var now = findNote(noteId);
                    if (!now || now.deleted === true) { toast('info', 'alreadyGone'); return false; }
                }
                failToast(result.status, 'deleteFailed');
                return false;
            }
            if (state.editor && state.editor.noteId === noteId) {
                if (noteIsDirty(state.editor)) state.editor.gone = true; else setEditor(null);
            }
            say('deleted');
            changed();
            await refresh();
            return true;
        }

        async function restore(noteId) {
            var note = findNote(noteId);
            if (!note || noteActions(note).indexOf('restore') < 0) return false;
            // FX-FINAL (review M-2): baseVersion = the version this tab shows; a note another tab already moved on is refused (409).
            var result = await write('restore', { noteId: noteId, version: note.version, baseVersion: note.version });
            if (result.status !== 200) {
                failToast(result.status, 'restoreFailed');
                if (movedOn(result.status)) await refresh();
                return false;
            }
            say('restored');
            changed();
            await refresh();
            return true;
        }

        // ---- history ------------------------------------------------------------------------------------------------

        async function loadHistory(history, url) {
            state.history = history;
            changed();
            var result = await read(url);
            if (state.history !== history) return false;
            if (result.status === 200 && Array.isArray(result.body)) {
                history.rows = historyRows(result.body); history.load = 'ready';
            } else {
                history.load = result.status === 404 ? 'unavailable' : 'failed';
            }
            changed();
            return history.load === 'ready';
        }

        function showHistory(noteId) {
            var note = findNote(noteId);
            var history = { kind: 'note', noteId: noteId, rows: [], load: 'loading', canRestore: !!note && note.deleted !== true && note.canEdit === true, currentVersion: note ? note.version : null };
            return loadHistory(history, API + 'NoteHistory?noteId=' + encodeURIComponent(noteId));
        }

        function showFreeTextHistory() {
            if (!state.open || !state.anchor) return Promise.resolve(false);
            return loadHistory({ kind: 'freeText', noteId: null, rows: [], load: 'loading', canRestore: false, currentVersion: null }, API + 'FreeTextHistory?' + anchorQuery(state.anchor));
        }

        function hideHistory() {
            state.history = null;
            changed();
        }

        /** Restore an older revision of MY note: a new revision with that text (R110). Not offered for anyone else's note. */
        async function restoreRevision(noteId, version) {
            var note = findNote(noteId);
            if (!note || note.deleted === true || note.canEdit !== true) return false;
            // FX-FINAL (review M-2): the restore is checked against the version the HISTORY PANEL was showing (it can lag behind the
            // note when another tab saved meanwhile): a stale panel is refused with 409 and nothing is written. The panel is then
            // reloaded, so the next click starts from what is stored.
            var history = state.history;
            var shown = history && history.kind === 'note' && history.noteId === noteId && typeof history.currentVersion === 'number'
                ? history.currentVersion : note.version;
            var result = await write('restore', { noteId: noteId, version: version, baseVersion: shown });
            if (result.status !== 200) {
                failToast(result.status, 'restoreFailed');
                if (movedOn(result.status)) await refresh();
                if (result.status === 409 && state.history && state.history.kind === 'note' && state.history.noteId === noteId) await showHistory(noteId);
                return false;
            }
            say('restored');
            changed();
            await refresh();
            await showHistory(noteId);
            return true;
        }

        return {
            getState: function () { return state; },
            isDirty: function () { return noteIsDirty(state.editor); },
            setDraftHook: function (next) { hook = next && typeof next.isActive === 'function' && typeof next.write === 'function' ? next : null; },
            open: open, close: close, refresh: refresh, onRemoteEvent: onRemoteEvent,
            startAdd: startAdd, startEdit: startEdit, setText: setText, setComposing: setComposing,
            saveEditor: saveEditor, resolveConflict: resolveConflict, addAsNew: addAsNew, cancelEditor: cancelEditor,
            requestDelete: requestDelete, restore: restore,
            showHistory: showHistory, showFreeTextHistory: showFreeTextHistory, hideHistory: hideHistory, restoreRevision: restoreRevision
        };
    }

    // =================================================================================================================
    // 3. The panel as data, and the mount
    // =================================================================================================================

    // ---- strings (looked up at call time: the localizer may arrive after this file) ----------------------------------

    function labels() {
        var L;
        try { L = window.AppLocalizer || {}; } catch (e) { L = {}; }
        return {
            title: L.CellNotes_Title || 'Notes',
            close: L.CellNotes_Close || 'Close notes',
            loading: L.CellNotes_Loading || 'Loading notes...',
            unavailable: L.CellNotes_Unavailable || 'These notes are not available.',
            loadFailed: L.CellNotes_LoadFailed || 'The notes could not be loaded.',
            signedOut: L.CellNotes_SignedOut || 'Your session has ended. Sign in again to continue.',
            retry: L.CellNotes_Retry || 'Try again',
            stale: L.CellNotes_Stale || 'The notes could not be refreshed. What you see may be out of date.',
            readOnly: L.CellNotes_ReadOnly || 'You can read these notes but not change them here.',
            cannotAdd: L.CellNotes_CannotAdd || 'You cannot add notes to this cell.',
            leftover: L.CellNotes_Leftover || 'Your text was not saved:',
            thisAll: L.CellNotes_ThisAll || 'Notes on All',
            thisTab: L.CellNotes_ThisTab || 'Notes on this tab',
            fromAll: L.CellNotes_FromAll || 'From All (read only)',
            fromTab: L.CellNotes_FromTab || 'From tab {0} (read only)',
            fromRemovedTab: L.CellNotes_FromRemovedTab || 'From a removed tab (read only)',
            freeText: L.CellNotes_FreeText || 'Free Text',
            noNotes: L.CellNotes_NoNotes || 'No notes yet.',
            deletedNotes: L.CellNotes_DeletedNotes || 'Deleted notes',
            addNote: L.CellNotes_AddNote || 'Add note',
            notify: L.CalendarNotify_Action || 'Notify relevant people',
            newNote: L.CellNotes_NewNote || 'New note',
            editNote: L.CellNotes_EditNote || 'Edit note',
            save: L.CellNotes_Save || 'Save',
            cancel: L.CellNotes_Cancel || 'Cancel',
            edit: L.CellNotes_Edit || 'Edit',
            del: L.CellNotes_Delete || 'Delete',
            restore: L.CellNotes_Restore || 'Restore',
            history: L.CellNotes_History || 'History',
            hideHistory: L.CellNotes_HideHistory || 'Hide history',
            you: L.CellNotes_You || '(you)',
            edited: L.CellNotes_Edited || 'edited',
            deletedNote: L.CellNotes_DeletedNote || 'Deleted note',
            draftAdd: L.CellNotes_DraftAdd || 'Draft: new note',
            draftEdit: L.CellNotes_DraftEdit || 'Draft: edited',
            draftDelete: L.CellNotes_DraftDelete || 'Draft: will be deleted',
            deletedHidden: L.CellNotes_DeletedHidden || 'The text of a deleted note is visible only to its author and to moderators. Open its history to read it.',
            historyTitle: L.CellNotes_HistoryTitle || 'History',
            revCreated: L.CellNotes_RevCreated || 'Created',
            revEdited: L.CellNotes_RevEdited || 'Edited',
            revDeleted: L.CellNotes_RevDeleted || 'Deleted',
            revModeratorDeleted: L.CellNotes_RevModeratorDeleted || 'Deleted by a moderator',
            revRestored: L.CellNotes_RevRestored || 'Restored',
            revCleared: L.CellNotes_RevCleared || 'Cleared',
            revUnknown: L.CellNotes_RevUnknown || 'Changed',
            ftRevCreated: L.CellNotes_FtRevCreated || 'Created',
            ftRevEdited: L.CellNotes_FtRevEdited || 'Edited',
            ftRevCleared: L.CellNotes_FtRevCleared || 'Cleared',
            ftRevRestored: L.CellNotes_FtRevRestored || 'Restored',
            ftRevUnknown: L.CellNotes_FtRevUnknown || 'Changed',
            textHidden: L.CellNotes_TextHidden || 'Text hidden',
            restoreVersion: L.CellNotes_RestoreVersion || 'Restore this version',
            errEmpty: L.CellNotes_ErrEmpty || 'A note cannot be empty.',
            errInvalid: L.CellNotes_ErrInvalid || 'The note could not be saved.',
            errSignedOut: L.CellNotes_ErrSignedOut || 'Your session has ended. Your text is kept; sign in again and save.',
            errForbidden: L.CellNotes_ErrForbidden || 'You are not allowed to save this note. Your text is kept.',
            errFailed: L.CellNotes_ErrFailed || 'The note could not be saved. Your text is kept; try again.',
            errUnavailable: L.CellNotes_ErrUnavailable || 'This cell is no longer available. Your text is kept.',
            errTooLong: L.CellNotes_ErrTooLong || 'The note is longer than {0} characters. Shorten it to save.',
            conflictTitle: L.CellNotes_ConflictTitle || 'This note was changed by someone else.',
            conflictTheirs: L.CellNotes_ConflictTheirs || 'Their version:',
            overwrite: L.CellNotes_Overwrite || 'Overwrite with mine',
            useTheirs: L.CellNotes_UseTheirs || 'Use their version',
            keepEditing: L.CellNotes_KeepEditing || 'Keep editing',
            gone: L.CellNotes_Gone || 'This note was deleted while you were editing. Your text is kept.',
            addAsNew: L.CellNotes_AddAsNew || 'Save as a new note',
            changedElsewhere: L.CellNotes_ChangedElsewhere || 'This note changed elsewhere while you were editing. If you save, you will be asked how to combine the two.',
            cellGone: L.CellNotes_CellGone || 'This cell is no longer available. Copy your text before you close the panel.',
            saved: L.CellNotes_Saved || 'Note saved.',
            deletedAnnounce: L.CellNotes_DeletedAnnounce || 'Note deleted.',
            restoredAnnounce: L.CellNotes_RestoredAnnounce || 'Note restored.',
            openInOverview: L.CellNotes_OpenInOverview || 'Open in Overview',
            confirmDeleteTitle: L.CellNotes_ConfirmDeleteTitle || 'Delete this note?',
            confirmDeleteOwn: L.CellNotes_ConfirmDeleteOwn || 'The note stays in its history and you can restore it.',
            confirmDeleteOther: L.CellNotes_ConfirmDeleteOther || 'This note was written by someone else. After you delete it, only its author and moderators can read its text or restore it.',
            confirmDiscardTitle: L.CellNotes_ConfirmDiscardTitle || 'Discard the unsaved note?',
            confirmDiscardMessage: L.CellNotes_ConfirmDiscardMessage || 'The text you typed has not been saved. If you continue it is lost.',
            discard: L.CellNotes_Discard || 'Discard',
            toastDeleteFailed: L.CellNotes_ToastDeleteFailed || 'The note could not be deleted.',
            toastRestoreFailed: L.CellNotes_ToastRestoreFailed || 'The note could not be restored.',
            toastSignedOut: L.CellNotes_ToastSignedOut || 'Your session has ended. Sign in again.',
            toastForbidden: L.CellNotes_ToastForbidden || 'You are not allowed to do that.',
            toastAlreadyGone: L.CellNotes_ToastAlreadyGone || 'The note was already changed. The list is refreshed.'
        };
    }

    function fmt(template, value) {
        var text = String(value);
        return String(template).replace('{0}', function () { return text; });      // a function: $&, $' and $$ in a name are text, not patterns
    }

    // ---- actions -----------------------------------------------------------------------------------------------

    var SIMPLE_ACTIONS = { close: true, retry: true, add: true, save: true, cancel: true, addAsNew: true, closeHistory: true, freeTextHistory: true, notify: true };
    var ID_ACTIONS = { edit: true, 'delete': true, restore: true, history: true };
    var CHOICES = { overwrite: true, useTheirs: true, keepEditing: true };

    function positiveInt(text) {
        return /^[1-9][0-9]{0,9}$/.test(text) ? parseInt(text, 10) : null;
    }

    /** The value of a data-act attribute -> { type, id?, version?, choice? }, or null when it is not one the tree writes. */
    function parseAction(text) {
        if (typeof text !== 'string' || text.length > 60) return null;
        var parts = text.split(':');
        var type = parts[0];
        if (parts.length === 1) return has(SIMPLE_ACTIONS, type) ? { type: type } : null;
        if (parts.length === 2 && has(ID_ACTIONS, type)) {
            var id = positiveInt(parts[1]);
            return id === null ? null : { type: type, id: id };
        }
        if (parts.length === 3 && type === 'restoreRev') {
            var noteId = positiveInt(parts[1]);
            var version = positiveInt(parts[2]);
            return noteId === null || version === null ? null : { type: type, id: noteId, version: version };
        }
        if (parts.length === 2 && type === 'conflict' && has(CHOICES, parts[1])) return { type: type, choice: parts[1] };
        return null;
    }

    // ---- the tree ----------------------------------------------------------------------------------------------

    /** One node. `attrs` may carry key / value / composing, which belong to the node, not to the element's attributes. */
    function h(tag, attrs, content) {
        var node = { tag: tag };
        var clean = {};
        var names = attrs ? Object.keys(attrs) : [];
        for (var i = 0; i < names.length; i++) {
            var name = names[i];
            var value = attrs[name];
            if (name === 'key' || name === 'value' || name === 'composing') { node[name] = value; continue; }
            if (value === false || value === null || value === undefined) continue;
            clean[name] = value;
        }
        node.attrs = clean;
        if (typeof content === 'string') node.text = content;
        else if (Array.isArray(content)) node.children = content.filter(function (c) { return !!c; });
        else node.children = [];
        return node;
    }

    function safeLocalHref(href) {
        return typeof href === 'string' && /^\/[A-Za-z]/.test(href) && href.indexOf('//') !== 0;
    }

    function defaultFormatTime(iso) {
        return typeof iso === 'string' ? iso.replace('T', ' ').slice(0, 16) : '';
    }

    /** The label of a revision. A Free Text is not a note: in Hebrew its verbs agree with "text" (masculine), a note's with "note". */
    function revisionLabel(t, kind, freeText) {
        if (freeText) {
            switch (kind) {
                case 'created': return t.ftRevCreated;
                case 'edited': return t.ftRevEdited;
                case 'cleared': return t.ftRevCleared;
                case 'restored': return t.ftRevRestored;
                default: return t.ftRevUnknown;
            }
        }
        switch (kind) {
            case 'created': return t.revCreated;
            case 'edited': return t.revEdited;
            case 'deleted': return t.revDeleted;
            case 'moderatorDeleted': return t.revModeratorDeleted;
            case 'restored': return t.revRestored;
            case 'cleared': return t.revCleared;
            default: return t.revUnknown;
        }
    }

    function actionButton(t, act, label, describedBy, extra) {
        return h('button', Object.assign({ type: 'button', class: 'cal-notes-btn', 'data-act': act, 'data-fk': act, 'aria-describedby': describedBy }, extra || {}), label);
    }

    function banner(text, role, extraClass) {
        return h('p', { class: 'cal-notes-banner' + (extraClass ? ' ' + extraClass : ''), role: role || 'status' }, text);
    }

    function noteMeta(note, c) {
        var t = c.t;
        var when = c.formatTime;
        var parts = [h('bdi', { class: 'cal-note__author' }, typeof note.authorName === 'string' ? note.authorName : '')];
        if (note.mine === true) parts.push(h('span', { class: 'cal-note__you' }, t.you));
        // UI-06: a change that is only staged in the caller's draft says so (text label, not colour alone).
        var draftText = note.staged === 'add' ? t.draftAdd : note.staged === 'edit' ? t.draftEdit : note.staged === 'delete' ? t.draftDelete : null;
        if (draftText) parts.push(h('span', { class: 'cal-note__draft' }, draftText));
        if (note.staged === 'add') return h('div', { class: 'cal-note__meta', id: 'calNoteMeta-' + note.id }, parts);
        parts.push(h('time', { class: 'cal-note__time', datetime: typeof note.createdAt === 'string' ? utcIso(note.createdAt) : false }, when(note.createdAt)));
        if (typeof note.updatedAt === 'string' && note.updatedAt !== note.createdAt && note.deleted !== true) {
            parts.push(h('span', { class: 'cal-note__edited' }, t.edited + ' ' + when(note.updatedAt)));
        }
        return h('div', { class: 'cal-note__meta', id: 'calNoteMeta-' + note.id }, parts);
    }

    function editorBlock(state, c) {
        var t = c.t;
        var e = state.editor;
        var messageId = 'calNoteMessage';
        var parts = [];
        parts.push(h('label', { class: 'cal-note-editor__label', for: 'calNoteText' }, e.mode === 'edit' ? t.editNote : t.newNote));
        var invalid = !!e.error && (e.error.kind === 'empty' || e.error.kind === 'invalid' || e.error.kind === 'tooLong');
        parts.push(h('textarea', {
            key: 'composer-text', id: 'calNoteText', class: 'cal-note-editor__text', rows: '5', dir: 'auto', 'data-fk': 'composer',
            'aria-invalid': invalid ? 'true' : false, 'aria-describedby': e.error ? messageId : false, readonly: e.busy ? true : false,
            maxlength: String(NOTE_MAX_LENGTH), value: e.text, composing: e.composing === true
        }, []));
        var length = normalizeText(e.text).length;                 // the server's count; a quiet counter until the limit is near (no live region: it would speak on every key)
        if (length >= Math.floor(NOTE_MAX_LENGTH * COUNTER_FROM)) {
            parts.push(h('span', { class: 'cal-note-editor__counter' + (length > NOTE_MAX_LENGTH ? ' cal-note-editor__counter--over' : ''), dir: 'ltr' }, length + ' / ' + NOTE_MAX_LENGTH));
        }
        if (e.error) {
            var message;
            switch (e.error.kind) {
                case 'empty': message = t.errEmpty; break;
                case 'invalid': message = e.error.message || t.errInvalid; break;
                case 'signedOut': message = t.errSignedOut; break;
                case 'forbidden': message = t.errForbidden; break;
                case 'unavailable': message = t.errUnavailable; break;
                case 'tooLong': message = fmt(t.errTooLong, NOTE_MAX_LENGTH); break;
                default: message = t.errFailed;
            }
            parts.push(h('p', { class: 'cal-note-editor__error', id: messageId, role: 'alert' }, message));
        }
        if (e.conflict) {
            var theirs = e.conflict.server && typeof e.conflict.server.text === 'string' ? e.conflict.server.text : '';
            parts.push(h('div', { class: 'cal-note-conflict', role: 'alert' }, [
                h('p', { class: 'cal-note-conflict__title' }, t.conflictTitle),
                h('p', { class: 'cal-note-conflict__label' }, t.conflictTheirs),
                h('p', { class: 'cal-note-conflict__text', dir: 'auto' }, theirs),
                h('div', { class: 'cal-note-conflict__actions' }, [
                    actionButton(t, 'conflict:overwrite', t.overwrite, false),
                    actionButton(t, 'conflict:useTheirs', t.useTheirs, false),
                    actionButton(t, 'conflict:keepEditing', t.keepEditing, false)
                ])
            ]));
        }
        if (e.gone) {
            parts.push(h('div', { class: 'cal-note-gone', role: 'alert' }, [
                h('p', {}, t.gone),
                actionButton(t, 'addAsNew', t.addAsNew, false)
            ]));
        }
        if (e.changedElsewhere && !e.conflict) parts.push(h('p', { class: 'cal-note-editor__changed' }, t.changedElsewhere));
        parts.push(h('div', { class: 'cal-note-editor__actions' }, [
            actionButton(t, 'save', t.save, false, { class: 'cal-notes-btn cal-notes-btn--primary', disabled: e.busy || e.conflict || e.gone ? true : false }),
            actionButton(t, 'cancel', t.cancel, false)
        ]));
        return h('div', { key: 'editor', class: 'cal-note-editor', role: 'group', 'data-editor-mode': e.mode }, parts);
    }

    function noteItem(note, c, opts) {
        opts = opts || {};
        var t = c.t;
        var keyPrefix = opts.readOnlyLevel ? 'other-' : 'note-';
        var metaId = 'calNoteMeta-' + note.id;
        var editing = !opts.readOnlyLevel && c.state.editor && c.state.editor.mode === 'edit' && c.state.editor.noteId === note.id;
        var kids = [noteMeta(note, c)];
        if (editing) {
            kids.push(editorBlock(c.state, c));
        } else {
            if (note.deleted === true) {
                kids.push(h('p', { class: 'cal-note__deleted' }, t.deletedNote));
                kids.push(h('p', { class: 'cal-note__hidden' }, t.deletedHidden));
            } else {
                kids.push(h('p', { class: 'cal-note__text', dir: 'auto' }, typeof note.text === 'string' ? note.text : ''));
            }
            var buttons = noteActions(note, { readOnlyLevel: opts.readOnlyLevel === true }).map(function (action) {
                var label = action === 'edit' ? t.edit : action === 'delete' ? t.del : action === 'restore' ? t.restore : t.history;
                return actionButton(t, action + ':' + note.id, label, metaId, action === 'delete' ? { class: 'cal-notes-btn cal-notes-btn--danger' } : null);
            });
            kids.push(h('div', { class: 'cal-note__actions' }, buttons));
        }
        var cls = 'cal-note' + (note.mine === true ? ' cal-note--mine' : '') + (note.deleted === true ? ' cal-note--deleted' : '') + (opts.readOnlyLevel ? ' cal-note--other' : '');
        return h('li', { key: keyPrefix + note.id, class: cls, 'data-note-id': String(note.id) }, kids);
    }

    function historyBlock(state, c) {
        var t = c.t;
        var hs = state.history;
        var title = hs.kind === 'freeText' ? t.freeText + ' - ' + t.historyTitle : t.historyTitle;
        var kids = [h('div', { class: 'cal-notes-history__head' }, [
            h('h' + (c.hl + 1), { id: 'calNotesHistoryTitle', class: 'cal-notes-history__title' }, title),
            actionButton(t, 'closeHistory', t.hideHistory, false, { 'data-fk': 'history-close' })
        ])];
        if (hs.load === 'loading') {
            kids.push(h('p', { class: 'cal-notes-history__state' }, t.loading));
        } else if (hs.load === 'unavailable') {
            kids.push(h('p', { class: 'cal-notes-history__state' }, t.unavailable));
        } else if (hs.load !== 'ready') {
            kids.push(h('p', { class: 'cal-notes-history__state', role: 'alert' }, t.loadFailed));
        } else {
            kids.push(h('ol', { class: 'cal-notes-history__list' }, hs.rows.map(function (row) {
                var rowKids = [h('div', { class: 'cal-rev__meta' }, [
                    h('span', { class: 'cal-rev__kind' }, revisionLabel(t, row.kind, hs.kind === 'freeText')),
                    h('bdi', { class: 'cal-rev__editor' }, row.editorName || ''),
                    h('time', { class: 'cal-rev__time', datetime: row.editedAt ? utcIso(row.editedAt) : false }, c.formatTime(row.editedAt))
                ])];
                if (row.textHidden) rowKids.push(h('p', { class: 'cal-rev__hidden' }, t.textHidden));
                else if (row.text !== '') rowKids.push(h('p', { class: 'cal-rev__text', dir: 'auto' }, row.text));
                var restorable = hs.canRestore === true && hs.noteId !== null && !row.textHidden && row.text !== '' && row.version !== hs.currentVersion
                    && (row.kind === 'created' || row.kind === 'edited' || row.kind === 'restored');
                if (restorable) rowKids.push(actionButton(t, 'restoreRev:' + hs.noteId + ':' + row.version, t.restoreVersion, false));
                return h('li', { key: 'rev-' + row.version, class: 'cal-rev cal-rev--' + row.kind, 'data-version': String(row.version) }, rowKids);
            })));
        }
        return h('section', { key: 'history', class: 'cal-notes-history', 'aria-labelledby': 'calNotesHistoryTitle' }, kids);
    }

    function freeTextBlock(freeText, t, withHistory, idSuffix, level) {
        var titleId = 'calNotesFreeText' + idSuffix;
        var kids = [
            h('h' + level, { class: 'cal-notes-freetext__title', id: titleId }, t.freeText),
            h('p', { class: 'cal-notes-freetext__text', dir: 'auto' }, freeText.text)
        ];
        if (withHistory) kids.push(actionButton(t, 'freeTextHistory', t.history, titleId));
        return h('div', { class: 'cal-notes-freetext' }, kids);
    }

    function ownSection(state, c) {
        var t = c.t;
        var g = state.groups;
        var e = state.editor;
        var kids = [h('h' + c.hl, { class: 'cal-notes-section__title' }, g.level === 'tab' ? t.thisTab : t.thisAll)];
        if (g.freeText) kids.push(freeTextBlock(g.freeText, t, true, 'Own', c.hl + 1));
        var editInPlace = !!e && e.mode === 'edit' && g.live.some(function (n) { return n.id === e.noteId; });
        if (e && !editInPlace) kids.push(editorBlock(state, c));
        else if (!e && g.canAddNote) kids.push(h('div', { class: 'cal-notes-addrow' }, [actionButton(t, 'add', t.addNote, false, { class: 'cal-notes-btn cal-notes-btn--primary' })]));
        if (g.live.length > 0) kids.push(h('ul', { class: 'cal-notes-list' }, g.live.map(function (n) { return noteItem(n, c, {}); })));
        else if (!e) kids.push(h('p', { class: 'cal-notes-empty' }, t.noNotes));
        if (g.deleted.length > 0) {
            kids.push(h('h' + (c.hl + 1), { class: 'cal-notes-section__subtitle' }, t.deletedNotes));
            kids.push(h('ul', { class: 'cal-notes-list cal-notes-list--deleted' }, g.deleted.map(function (n) { return noteItem(n, c, {}); })));
        }
        if (state.history) kids.push(historyBlock(state, c));
        // LEG-04: nothing is sent by a save; this button opens the preview of who would be notified. Only when the server allows
        // it, never for a date header, never while editing, and only when the cell has something stored to point at.
        if (!e && g.canNotify === true && state.anchor && state.anchor.kind !== 'header' && (g.freeText || g.live.length > 0)) {
            kids.push(h('div', { class: 'cal-notes-addrow' }, [actionButton(t, 'notify', t.notify, false)]));
        }
        return h('section', { key: 'own', class: 'cal-notes-section cal-notes-section--own' }, kids);
    }

    function otherSection(level, index, c) {
        var t = c.t;
        var heading;
        var extra = [];
        if (level.kind === 'calendar') {
            heading = h('h' + c.hl, { class: 'cal-notes-section__title' }, t.fromAll);
        } else if (level.removed) {
            heading = h('h' + c.hl, { class: 'cal-notes-section__title' }, t.fromRemovedTab);
            if (level.tabName) extra.push(h('p', { class: 'cal-notes-section__tab', dir: 'auto' }, level.tabName));
        } else {
            heading = h('h' + c.hl, { class: 'cal-notes-section__title', dir: 'auto' }, fmt(t.fromTab, level.tabName || ''));
        }
        var kids = [heading].concat(extra);
        if (level.freeText) kids.push(freeTextBlock(level.freeText, t, false, 'Other' + index, c.hl + 1));
        if (level.notes.length > 0) kids.push(h('ul', { class: 'cal-notes-list' }, level.notes.map(function (n) { return noteItem(n, c, { readOnlyLevel: true }); })));
        return h('section', { key: 'other-' + index, class: 'cal-notes-section cal-notes-section--other' }, kids);
    }

    function announceText(announce, t) {
        if (!announce || typeof announce !== 'object') return '';
        var text = announce.key === 'saved' ? t.saved : announce.key === 'deleted' ? t.deletedAnnounce : announce.key === 'restored' ? t.restoredAnnounce : '';
        return text && announce.n % 2 === 0 ? text + ' ' : text;   // a repeated message still changes the live region
    }

    /**
     * The whole panel as a tree. ctx = { t: labels(), surface: 'aside' | 'page', head?: false, identity?: false, readOnlyBanner?: false,
     * formatTime?(iso), sourceHref? } (the page renders the identity block and, for a read-only calendar, the banner itself).
     * Pure: the same state always gives the same tree, and no user string becomes anything but a node's text or an
     * attribute VALUE (see the whitelist test in tests/js/cell-notes-view.test.js).
     */
    function buildPanel(state, ctx) {
        // Heading levels: the aside has its own h2 (the title), the page has the server's h1 and no h2 - so the sections are h3 / h2.
        var c = { t: (ctx && ctx.t) || labels(), surface: ctx && ctx.surface, formatTime: (ctx && ctx.formatTime) || defaultFormatTime, state: state, hl: ctx && ctx.surface === 'page' ? 2 : 3 };
        var t = c.t;
        var kids = [];
        if (!ctx || ctx.head !== false) {
            kids.push(h('header', { class: 'cal-notes-panel__head' }, [
                h('h2', { id: 'calCellNotesTitle', class: 'cal-notes-panel__title' }, t.title),
                h('button', { type: 'button', class: 'cal-notes-panel__close', 'data-act': 'close', 'data-fk': 'close', 'aria-label': t.close }, '×')
            ]));
        }
        var identity = state.identity;
        if (state.load !== 'unavailable' && state.load !== 'failed' && !(ctx && ctx.identity === false)) {
            var idKids = [];
            if (identity && identity.calendar) idKids.push(h('p', { class: 'cal-notes-panel__calendar', dir: 'auto' }, identity.calendar));
            if (identity && identity.level) idKids.push(h('p', { class: 'cal-notes-panel__level', dir: 'auto' }, identity.level));
            var cellLine = identity && identity.date ? identity.date : (state.anchor ? state.anchor.date : '');
            idKids.push(h('p', { class: 'cal-notes-panel__date', dir: 'auto' }, cellLine));
            if (identity && identity.row) idKids.push(h('p', { class: 'cal-notes-panel__row', dir: 'auto' }, identity.row));
            kids.push(h('div', { key: 'identity', id: 'calCellNotesIdentity', class: 'cal-notes-panel__identity' }, idKids));
        }
        var status = announceText(state.announce, t);
        // Always in the tree and keyed (a live region that is added together with its message is often not announced); empty = visually hidden, not display:none.
        kids.push(h('div', { key: 'status', class: 'cal-notes-status', role: 'status', 'aria-live': 'polite' }, status));

        var body = [];
        if (state.load === 'loading' || state.load === 'idle') {
            body.push(h('p', { class: 'cal-notes-state' }, t.loading));
        } else if (state.load === 'unavailable') {
            body.push(h('p', { class: 'cal-notes-state' }, t.unavailable));
        } else if (state.load === 'failed') {
            body.push(h('p', { class: 'cal-notes-state', role: 'alert' }, state.failedStatus === 401 ? t.signedOut : t.loadFailed));
            if (state.failedStatus !== 401) body.push(actionButton(t, 'retry', t.retry, false));
        } else {
            var g = state.groups;
            if (state.stale) body.push(banner(t.stale));
            if (state.notice === 'cellGone') body.push(banner(t.cellGone, 'alert'));
            if (state.notice === 'cannotAdd') body.push(banner(t.cannotAdd));
            else if (g.readOnlyHint && !(ctx && ctx.readOnlyBanner === false)) body.push(banner(t.readOnly));
            if (state.leftoverText) {
                body.push(h('div', { class: 'cal-notes-leftover' }, [
                    h('p', {}, t.leftover),
                    h('pre', { class: 'cal-notes-leftover__text', dir: 'auto', tabindex: '0' }, state.leftoverText)
                ]));
            }
            body.push(ownSection(state, c));
            g.others.forEach(function (level, index) { body.push(otherSection(level, index, c)); });
            if (g.canOpenSource && safeLocalHref(ctx && ctx.sourceHref)) {
                body.push(h('a', { class: 'cal-notes-source', href: ctx.sourceHref }, t.openInOverview));
            }
        }
        kids.push(h('div', { key: 'body', class: 'cal-notes-panel__body' }, body));
        return h('section', { key: 'content', class: 'cal-notes-panel__content', 'data-surface': c.surface === 'page' ? 'page' : 'aside' }, kids);
    }

    // ---- the mount: a keyed patch of the tree into the DOM (no markup strings anywhere) -----------------------------

    function createMount(root, doc) {
        var handler = null;

        function sameKind(el, node) {
            return el.nodeType === 1 && el.tagName.toLowerCase() === node.tag && (el.getAttribute('data-k') || '') === (node.key || '');
        }

        function syncAttributes(el, node) {
            var want = node.attrs || {};
            var have = el.getAttributeNames();
            for (var i = 0; i < have.length; i++) {
                if (have[i] !== 'data-k' && !Object.prototype.hasOwnProperty.call(want, have[i])) el.removeAttribute(have[i]);
            }
            var names = Object.keys(want);
            for (var j = 0; j < names.length; j++) {
                var value = want[names[j]] === true ? '' : String(want[names[j]]);
                if (el.getAttribute(names[j]) !== value) el.setAttribute(names[j], value);
            }
            if (node.key) { if (el.getAttribute('data-k') !== node.key) el.setAttribute('data-k', node.key); } else el.removeAttribute('data-k');
        }

        function patch(el, node) {
            syncAttributes(el, node);
            if (node.tag === 'textarea' && typeof node.value === 'string' && node.composing !== true && el.value !== node.value) el.value = node.value;
            if (typeof node.text === 'string') {
                if (el.textContent !== node.text) el.textContent = node.text;
            } else {
                patchChildren(el, node.children || []);
            }
        }

        function patchChildren(parent, nodes) {
            var kids = Array.prototype.slice.call(parent.childNodes);
            if (kids.some(function (k) { return k.nodeType !== 1; })) { parent.textContent = ''; kids = []; }
            for (var i = 0; i < nodes.length; i++) {
                var node = nodes[i];
                var current = kids[i];
                if (current && sameKind(current, node)) { patch(current, node); continue; }
                var found = null;
                if (node.key) {
                    for (var k = i + 1; k < kids.length; k++) if (sameKind(kids[k], node)) { found = kids[k]; break; }
                }
                var el = found || doc.createElement(node.tag);
                parent.insertBefore(el, current || null);
                patch(el, node);
                kids = Array.prototype.slice.call(parent.childNodes);
            }
            for (var r = kids.length - 1; r >= nodes.length; r--) parent.removeChild(kids[r]);
        }

        function findByFocusKey(key) {
            var found = null;
            (function walkDom(node) {
                var children = node.childNodes;
                for (var i = 0; i < children.length && !found; i++) {
                    var child = children[i];
                    if (child.nodeType !== 1) continue;
                    if (child.getAttribute('data-fk') === key) { found = child; return; }
                    walkDom(child);
                }
            })(root);
            return found;
        }

        function render(tree) {
            var active = doc.activeElement;
            var inside = !!active && active !== root && root.contains(active);
            var key = inside ? active.getAttribute('data-fk') : null;
            patchChildren(root, [tree]);
            var lost = !doc.activeElement || doc.activeElement === doc.body || !root.contains(doc.activeElement);
            if (inside && lost) {
                var target = key ? findByFocusKey(key) : null;
                (target || root).focus();
            }
        }

        function focusKey(key) {
            var target = findByFocusKey(key);
            if (!target) return false;
            target.focus();
            return true;
        }

        function actionElementOf(target) {
            for (var n = target; n && n !== root; n = n.parentNode) {
                if (n.nodeType === 1 && n.hasAttribute('data-act')) return n;
            }
            return null;
        }

        root.addEventListener('click', function (event) {
            var el = actionElementOf(event.target);
            if (!el || el.hasAttribute('disabled')) return;
            var action = parseAction(el.getAttribute('data-act'));
            if (!action || typeof handler !== 'function') return;
            event.preventDefault();
            handler(action, el, event);
        });

        return {
            render: render,
            focusKey: focusKey,
            onAction: function (fn) { handler = fn; },
            root: root
        };
    }

    var core = {
        labels: labels,
        parseAction: parseAction,
        buildPanel: buildPanel,
        createMount: createMount,
        normalizeAnchor: normalizeAnchor,
        createController: createController,
        parseNotesLink: parseNotesLink,
        formatNotesLink: formatNotesLink,
        readNotesParam: readNotesParam,
        withNotesParam: withNotesParam,
        withoutNotesParam: withoutNotesParam,
        notesPageUrl: notesPageUrl,
        surfaceFor: surfaceFor,
        normalizeSurface: normalizeSurface,
        teamBackContext: teamBackContext,
        calendarKeyOfScope: calendarKeyOfScope,
        eventMatchesAnchor: eventMatchesAnchor,
        noteActions: noteActions,
        groupCell: groupCell,
        historyRows: historyRows,
        decideLeave: decideLeave,
        NARROW_MAX: NARROW_MAX,
        utcIso: utcIso,
        parseTimestamp: parseTimestamp,
        NOTE_MAX_LENGTH: NOTE_MAX_LENGTH,
        COUNTER_FROM: COUNTER_FROM,
        normalizeText: normalizeText,
        escapeTarget: escapeTarget,
        focusLost: focusLost,
        chooseFocusReturn: chooseFocusReturn
    };

    // ---- text that has to cross a page load (a narrow screen opens the Notes page) -----------------------------------

    var PENDING_MAX_AGE_MS = 10 * 60 * 1000;

    function anchorKeyOf(anchor) {
        return anchor ? anchor.scope + '|' + anchor.kind + '|' + anchor.date + '|' + anchor.target : '';
    }

    /** What is stored in sessionStorage (never in the URL) for the page that opens next. */
    function encodePending(anchor, text, now) {
        var a = normalizeAnchor(anchor);
        if (!a || typeof text !== 'string' || text === '') return null;
        return JSON.stringify({ k: anchorKeyOf(a), t: text, at: now });
    }

    /** The stored text when it is for THIS anchor and fresh, else null. */
    function decodePending(raw, anchor, now) {
        var a = normalizeAnchor(anchor);
        if (!a || typeof raw !== 'string') return null;
        var data;
        try { data = JSON.parse(raw); } catch (e) { return null; }
        if (!data || typeof data !== 'object' || data.k !== anchorKeyOf(a) || typeof data.t !== 'string' || data.t === '') return null;
        if (typeof data.at !== 'number' || now - data.at < 0 || now - data.at > PENDING_MAX_AGE_MS) return null;
        return data.t;
    }

    core.encodePending = encodePending;
    core.decodePending = decodePending;

    // ---- Node guard (unit tests); the browser part below never runs there ------------------------------------------
    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') {
        return;
    }

    // =================================================================================================================
    // 4. Browser wiring (only with the switch on: <html data-calendar-modes="on">)
    // =================================================================================================================

    if (document.documentElement.getAttribute('data-calendar-modes') !== 'on') {
        return;
    }

    var ASIDE_ID = 'calCellNotesAside';
    var PENDING_KEY = 'calCellNotes.pending';
    var shell = null;              // { controller, mount, root, surface, wantComposer }
    var opener = null;
    var draftHook = null;
    var lastUrlAnchor = null;

    function annotations() { return window.CalendarAnnotations || null; }
    function editGuard() { return window.CalendarEditGuard || null; }

    function warn(message, error) {
        if (window.Logger && typeof window.Logger.warn === 'function') window.Logger.warn('CalendarCellNotes', message, error);
    }

    // ---- transport, dialogs, toasts ----------------------------------------------------------------------------

    function transport(method, url, body) {
        // UI-06: on a page in the caller's Draft session every note write goes through the draft hook (staged). A write
        // that reaches this live transport there (the hook is missing) is refused, never sent to the calendar.
        if (method === 'POST') {
            var modes = window.CalendarModes;
            var modeConfig = modes && typeof modes.config === 'function' ? modes.config() : null;
            if (modeConfig && modeConfig.draftSessionId) return Promise.resolve({ status: 409, body: { error: 'DRAFT_STAGING_UNAVAILABLE' } });
        }
        var init = { method: method, credentials: 'same-origin', cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest', 'Accept': 'application/json' } };
        if (method === 'POST') {
            init.headers['Content-Type'] = 'application/json';
            init.body = JSON.stringify(body);
        }
        return fetch(url, init).then(function (response) {
            return response.text().then(function (text) {
                var parsed = null;
                if (text) { try { parsed = JSON.parse(text); } catch (e) { parsed = null; } }
                return { status: response.status, body: parsed };
            });
        });
    }

    /** FeedbackModal only (no native dialogs). Without it nothing is discarded or deleted: the answer is "no". */
    function confirmDialog(kind, detail) {
        var t = labels();
        var modal = window.FeedbackModal;
        if (!modal || typeof modal.confirm !== 'function') return Promise.resolve(false);
        if (kind === 'delete') {
            return modal.confirm('warning', {
                title: t.confirmDeleteTitle, message: detail && detail.mine ? t.confirmDeleteOwn : t.confirmDeleteOther,
                okLabel: t.del, cancelLabel: t.cancel, destructiveOk: true
            });
        }
        return modal.confirm('warning', { title: t.confirmDiscardTitle, message: t.confirmDiscardMessage, okLabel: t.discard, cancelLabel: t.keepEditing });
    }

    function toast(kind, key) {
        var t = labels();
        var messages = { deleteFailed: t.toastDeleteFailed, restoreFailed: t.toastRestoreFailed, signedOut: t.toastSignedOut, forbidden: t.toastForbidden, alreadyGone: t.toastAlreadyGone };
        var message = messages[key];
        if (!message) return;
        if (window.Toast && typeof window.Toast[kind] === 'function') window.Toast[kind](message);
        else if (typeof window.showToast === 'function') window.showToast(message, kind);
    }

    function formatTime(iso) {
        if (typeof iso !== 'string' || iso === '') return '';
        try {
            var date = parseTimestamp(iso);
            if (!date) return defaultFormatTime(iso);
            return new Intl.DateTimeFormat(document.documentElement.lang || undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(date);
        } catch (e) {
            return defaultFormatTime(iso);
        }
    }

    // ---- finding things in the grid ----------------------------------------------------------------------------

    function gridFor(scope) {
        var grids = document.querySelectorAll('.excel-calendar[data-annotations-enabled]');
        for (var i = 0; i < grids.length; i++) if (grids[i].getAttribute('data-annotation-scope') === scope) return grids[i];
        return null;
    }

    /** The cell element of an anchor (the same contract anchorOf reads: UI-02 DOM), or null when it is not on this page. */
    function findCell(anchor) {
        var grid = gridFor(anchor.scope);
        if (!grid) return null;
        var i;
        if (anchor.kind === 'header') {
            var heads = grid.querySelectorAll('th.excel-calendar__header-day[data-date]');
            for (i = 0; i < heads.length; i++) if (heads[i].getAttribute('data-date') === anchor.date) return heads[i];
            return null;
        }
        var rows = grid.querySelectorAll('tr[data-anchor-kind]');
        for (i = 0; i < rows.length; i++) {
            if (rows[i].getAttribute('data-anchor-kind') !== anchor.kind || rows[i].getAttribute('data-anchor-target') !== String(anchor.target)) continue;
            var cells = rows[i].querySelectorAll('td[data-date]');
            for (var j = 0; j < cells.length; j++) if (cells[j].getAttribute('data-date') === anchor.date) return cells[j];
        }
        return null;
    }

    function markerOf(cell) {
        return cell ? cell.querySelector('.cal-notes-marker') : null;
    }

    function connected(el) {
        return !!el && el.isConnected !== false && document.documentElement.contains(el);
    }

    /** Focus an element that may not be a tab stop (a cell, the grid root): a temporary tabindex that goes on blur. */
    function giveFocus(el) {
        if (!el) return false;
        var temporary = !el.hasAttribute('tabindex') && !/^(BUTTON|A|INPUT|TEXTAREA|SELECT)$/.test(el.tagName);
        if (temporary) {
            el.setAttribute('tabindex', '-1');
            el.addEventListener('blur', function onBlur() { el.removeEventListener('blur', onBlur); el.removeAttribute('tabindex'); });
        }
        el.focus();
        return document.activeElement === el;
    }

    // ---- the shell: one controller, one mount ------------------------------------------------------------------

    function guardProxy() {
        return {
            register: function (input) { var g = editGuard(); return g && typeof g.register === 'function' ? g.register(input) : null; },
            unregister: function (input) { var g = editGuard(); if (g && typeof g.unregister === 'function') g.unregister(input); }
        };
    }

    function layersOf(state, focusInPanel) {
        var expand = window.CalendarAnnotationExpand;
        var textEditor = window.CalendarFreeTextEditor;
        return {
            modalOpen: !!document.querySelector('.modal.is-open'),
            sheetOpen: document.body.classList.contains('bottom-sheet-open'),
            popoverOpen: !!(expand && typeof expand.isOpen === 'function' && expand.isOpen()),
            freeTextEditorOpen: !!(textEditor && typeof textEditor.isOpen === 'function' && textEditor.isOpen()),
            focusInPanel: focusInPanel,
            conflictOpen: !!(state.editor && state.editor.conflict),
            historyOpen: !!state.history,
            editorOpen: !!state.editor
        };
    }

    function sourceHrefOf(state) {
        if (!state.anchor || state.anchor.scope.indexOf('overview:') !== 0) return null;
        if (document.getElementById('calNotesPage')) return document.getElementById('calNotesPage').getAttribute('data-source-href');
        return /^\/Calendar\/Overview/i.test(window.location.pathname) ? null : '/Calendar/Overview';
    }

    function renderShell() {
        if (!shell) return;
        var state = shell.controller.getState();
        var pageMode = shell.surface === 'page';
        var pageEl = pageMode ? document.getElementById('calNotesPage') : null;
        shell.mount.render(core.buildPanel(state, {
            t: labels(), surface: shell.surface, head: !pageMode, identity: !pageMode, formatTime: formatTime, sourceHref: sourceHrefOf(state),
            // the server already printed the banner of a read-only calendar on the page (data-read-only): not twice
            readOnlyBanner: !(pageEl && pageEl.getAttribute('data-read-only') === '1')
        }));
        if (shell.wantComposer && state.editor) {
            shell.wantComposer = false;
            shell.mount.focusKey('composer');
        }
    }

    function asideElement() {
        var aside = document.getElementById(ASIDE_ID);
        if (aside) return aside;
        aside = document.createElement('aside');
        aside.id = ASIDE_ID;
        aside.className = 'cal-notes-panel cal-notes-panel--aside';
        aside.setAttribute('aria-labelledby', 'calCellNotesTitle');
        aside.setAttribute('aria-describedby', 'calCellNotesIdentity');      // the cell label (calendar, level, date, row) is the description
        aside.setAttribute('tabindex', '-1');
        aside.hidden = true;
        document.body.appendChild(aside);
        return aside;
    }

    function focusInside(root) {
        return !!document.activeElement && root.contains(document.activeElement);
    }

    function syncUrl(anchor) {
        if (!window.history || typeof window.history.replaceState !== 'function' || shell.surface !== 'aside') return;
        var current = window.location.pathname + window.location.search + window.location.hash;
        var next = anchor ? withNotesParam(current, anchor) : withoutNotesParam(current);
        if (next !== current) {
            try { window.history.replaceState(window.history.state, '', next); } catch (e) { warn('replaceState failed', e); }
        }
        lastUrlAnchor = anchor;
    }

    function returnFocus(anchor, activeLost) {
        var cell = findCell(anchor);
        var control = markerOf(cell);
        var grid = gridFor(anchor.scope);
        var pick = chooseFocusReturn({
            activeLost: activeLost, opener: connected(opener), control: connected(control), cell: connected(cell), grid: connected(grid)
        });
        if (pick === 'opener') giveFocus(opener);
        else if (pick === 'control') giveFocus(control);
        else if (pick === 'cell') giveFocus(cell);
        else if (pick === 'grid') giveFocus(grid);
        opener = null;
    }

    function ensureShell() {
        if (shell) return shell;
        var pageEl = document.getElementById('calNotesPageRoot');
        var rootEl = pageEl || asideElement();
        var surface = pageEl ? 'page' : 'aside';
        var mount = createMount(rootEl, document);
        var controller = createController({
            fetchJson: transport,
            confirm: confirmDialog,
            guard: guardProxy(),
            toast: toast,
            render: renderShell,
            onOpened: function (anchor) {
                if (shell.surface === 'aside') {
                    shell.root.hidden = false;
                    document.body.classList.add('cal-notes-open');
                    syncUrl(anchor);
                }
                try { document.dispatchEvent(new CustomEvent('calendar:cell-notes-opened', { detail: { anchor: anchor } })); } catch (e) { warn('event failed', e); }
            },
            onClosed: function (anchor) {
                var activeLost = !document.activeElement || document.activeElement === document.body || focusInside(shell.root);
                if (shell.surface === 'aside') {
                    shell.root.hidden = true;
                    document.body.classList.remove('cal-notes-open');
                    syncUrl(null);
                    returnFocus(anchor, activeLost);
                }
                try { document.dispatchEvent(new CustomEvent('calendar:cell-notes-closed', { detail: { anchor: anchor } })); } catch (e) { warn('event failed', e); }
            },
            onBlocked: function () {
                if (shell && shell.root.hidden === false) shell.mount.focusKey('composer');
            }
        });
        if (draftHook) controller.setDraftHook(draftHook);
        shell = { controller: controller, mount: mount, root: rootEl, surface: surface, wantComposer: false };
        wireShell(shell);
        return shell;
    }

    /** LEG-04: the preview-and-confirm of calendar-annotation-notify.js (looked up at call time) for the panel's cell. */
    function openNotify(controller) {
        var notify = window.CalendarAnnotationNotify;
        var state = controller.getState();
        if (!notify || typeof notify.open !== 'function' || !state || !state.anchor) return;
        notify.open(state.anchor);
    }

    function wireShell(s) {
        var controller = s.controller;
        s.mount.onAction(function (action, el) {
            s.lastAction = el || null;
            switch (action.type) {
                case 'close': closePanel(); break;
                case 'retry': controller.refresh(); break;
                case 'add': s.wantComposer = true; controller.startAdd(); break;
                case 'edit': s.wantComposer = true; if (!controller.startEdit(action.id)) s.wantComposer = false; break;
                case 'save': controller.saveEditor().then(afterWrite); break;
                case 'cancel': controller.cancelEditor().then(function (ok) { if (ok) afterWrite(); else refocusEditor(s); }); break;
                case 'addAsNew': s.wantComposer = true; controller.addAsNew(); break;
                case 'conflict': controller.resolveConflict(action.choice).then(afterWrite); break;
                case 'delete': controller.requestDelete(action.id).then(afterWrite); break;
                case 'restore': controller.restore(action.id).then(afterWrite); break;
                case 'history': controller.showHistory(action.id).then(function () { s.mount.focusKey('history-close'); }); break;
                case 'freeTextHistory': controller.showFreeTextHistory().then(function () { s.mount.focusKey('history-close'); }); break;
                case 'closeHistory': closeHistoryAndFocus(s); break;
                case 'restoreRev': controller.restoreRevision(action.id, action.version).then(afterWrite); break;
                case 'notify': openNotify(controller); break;
                default: break;
            }
        });
        s.root.addEventListener('input', function (event) {
            if (event.target && event.target.id === 'calNoteText') controller.setText(event.target.value);
        });
        s.root.addEventListener('compositionstart', function () { controller.setComposing(true); });
        s.root.addEventListener('compositionend', function (event) {
            controller.setComposing(false);
            if (event.target && event.target.id === 'calNoteText') controller.setText(event.target.value);
        });
        s.root.addEventListener('keydown', function (event) {
            if (event.isComposing) return;
            if (event.key === 'Enter' && (event.ctrlKey || event.metaKey) && event.target && event.target.id === 'calNoteText') {
                event.preventDefault();
                controller.saveEditor().then(afterWrite);
                return;
            }
            if (event.key !== 'Escape') return;
            var state = controller.getState();
            var what = escapeTarget(layersOf(state, true));
            if (what === 'ignore') return;
            event.preventDefault();
            event.stopPropagation();
            if (what === 'keepEditing') { controller.resolveConflict('keepEditing'); s.mount.focusKey('composer'); }
            else if (what === 'closeHistory') { closeHistoryAndFocus(s); }
            else if (what === 'cancelEditor') { controller.cancelEditor().then(function (ok) { if (ok) afterWrite(); else refocusEditor(s); }); }
            else if (what === 'closePanel' && s.surface === 'aside') { closePanel(); }
        });
    }

    /** True when the element, or an ancestor, is not shown: a dialog without is-open, a hidden attribute, or (a real browser) no box. */
    function notShown(el) {
        for (var n = el; n && n.nodeType === 1; n = n.parentNode) {
            if (n.hidden === true) return true;
            if (/(^|\s)modal(\s|$)/.test(n.className || '') && !/(^|\s)is-open(\s|$)/.test(n.className || '')) return true;
        }
        return typeof el.getClientRects === 'function' && connected(el) && el.getClientRects().length === 0;
    }

    function focusIsLost(s) {
        var active = document.activeElement;
        return core.focusLost({
            hasActive: !!active,
            isBody: !!active && active === document.body,
            insideRoot: !!active && !!s && s.root.contains(active),
            hidden: !!active && notShown(active)
        });
    }

    /** The FeedbackModal gives the focus back to nobody: after "Keep editing" the text the user was typing in gets it. */
    function refocusEditor(s) {
        if (s && s.root.hidden !== true && focusIsLost(s) && s.controller.getState().editor) s.mount.focusKey('composer');
    }

    /**
     * After a write the control that was pressed is usually gone and the mount has moved the focus; this handles "nothing has it"
     * (a dialog was answered "no"): the control that was pressed if it is still there, else the editor, else the panel itself.
     */
    function afterWrite() {
        if (!shell || shell.root.hidden === true || !focusIsLost(shell)) return;
        var last = shell.lastAction;
        if (last && shell.root.contains(last) && connected(last)) { giveFocus(last); return; }
        if (shell.controller.getState().editor && shell.mount.focusKey('composer')) return;
        shell.root.focus();
    }

    /** Closing the history puts the focus back on the History button that opened it (it is still in the list). */
    function closeHistoryAndFocus(s) {
        var history = s.controller.getState().history;
        var key = history ? (history.kind === 'freeText' ? 'freeTextHistory' : 'history:' + history.noteId) : null;
        s.controller.hideHistory();
        if (key) s.mount.focusKey(key);
    }

    // ---- public API ------------------------------------------------------------------------------------------------

    function goToPage(anchor, opts) {
        var teamSurface = normalizeSurface(opts && opts.surface);
        var url = notesPageUrl(anchor, {
            add: opts && opts.startAdd === true, surface: teamSurface,
            back: teamSurface ? teamBackContext(window.location.search) : null
        });
        if (!url) return Promise.resolve(false);
        var pending = opts && typeof opts.pendingText === 'string' ? encodePending(anchor, opts.pendingText, Date.now()) : null;
        if (pending) {
            try { window.sessionStorage.setItem(PENDING_KEY, pending); } catch (e) { warn('pending text could not be stored', e); return Promise.resolve(false); }
        }
        var guard = editGuard();
        var go = function () {
            if (opts && opts.replace === true) window.location.replace(url);   // a deep link: the Notes page's Back must not return to a URL that redirects again
            else window.location.assign(url);
        };
        if (guard && typeof guard.navigate === 'function') return Promise.resolve(guard.navigate(go));
        go();
        return Promise.resolve(true);
    }

    /** TM-01: 'team' when the grid that holds the anchor's scope says data-calendar-surface="team" (the Team page's grid), else null. */
    function surfaceOfGrid(anchor) {
        var grid = gridFor(anchor.scope);
        return grid ? normalizeSurface(grid.getAttribute('data-calendar-surface')) : null;
    }

    function openPanel(anchor, opts) {
        opts = opts || {};
        var a = normalizeAnchor(anchor);
        if (!a) return Promise.resolve(false);
        var panelSurface = opts.surface !== undefined ? normalizeSurface(opts.surface) : surfaceOfGrid(a);
        if (!document.getElementById('calNotesPageRoot') && surfaceFor(window.innerWidth) === 'page') return goToPage(a, Object.assign({}, opts, { surface: panelSurface }));
        var s = ensureShell();
        var candidate = opts.opener || document.activeElement;
        if (candidate && candidate !== document.body && !s.root.contains(candidate)) opener = candidate;
        s.wantComposer = opts.startAdd === true || (typeof opts.pendingText === 'string' && opts.pendingText !== '');
        return s.controller.open(a, { startAdd: opts.startAdd, pendingText: opts.pendingText, identity: opts.identity, surface: panelSurface }).then(function (ok) {
            // A viewer who may not add notes gets no editor: stop waiting for one, and put the focus into the panel instead.
            if (s.wantComposer && !s.controller.getState().editor) s.wantComposer = false;
            if (!ok) { refocusEditor(s); return ok; }                     // "keep editing" was answered: the dialog gave the focus back to nobody
            if (s.surface === 'aside' && !s.wantComposer && !focusInside(s.root)) s.root.focus();
            return ok;
        });
    }

    function closePanel() {
        if (!shell) return Promise.resolve(true);
        var s = shell;
        return s.controller.close().then(function (closed) {
            if (!closed) refocusEditor(s);                                // "keep editing"
            return closed;
        });
    }

    var api = window.CalendarCellNotes || {};
    api.openPanel = openPanel;
    api.addNote = function (anchor, opts) { return openPanel(anchor, Object.assign({}, opts || {}, { startAdd: true })); };
    api.closePanel = closePanel;
    api.isOpen = function () { return !!shell && shell.controller.getState().open && shell.root.hidden !== true; };
    api.isDirty = function () { return !!shell && shell.controller.isDirty(); };
    /** UI-06: while hook.isActive() the note writes go through hook.write(op, payload) and GET Cell carries hook.cellParams(). */
    api.setDraftHook = function (hook) {
        draftHook = hook || null;
        if (shell) shell.controller.setDraftHook(draftHook);
    };
    window.CalendarCellNotes = api;

    // ---- entry points: the marker, Shift+F2, the deep link, realtime ---------------------------------------------

    // Window capture runs before the expand script's document capture handler, which would open its text popover for a marker.
    window.addEventListener('click', function (event) {
        var target = event.target;
        var marker = target && typeof target.closest === 'function' ? target.closest('.cal-notes-marker') : null;
        if (!marker) return;
        var service = annotations();
        var anchor = service && typeof service.anchorOf === 'function' ? service.anchorOf(marker) : null;
        if (!anchor) return;
        event.preventDefault();
        event.stopPropagation();
        var expand = window.CalendarAnnotationExpand;
        if (expand && typeof expand.isOpen === 'function' && expand.isOpen() && typeof expand.close === 'function') expand.close();
        openPanel(anchor, { opener: marker });
    }, true);

    // Shift+F2 (Add note). KEY OWNERSHIP: once UI-03b is merged its window-capture handler (calendar-freetext-editor.js) owns the key on
    // a grid cell - it calls CalendarCellNotes.addNote(anchor), prevents the default and stops the event, so this bubbling listener
    // never sees it. This listener is the fallback for a page without that module, and it does nothing for an event somebody
    // already handled (defaultPrevented): at most one handler ever opens the panel for a key press, and addNote() on the cell that
    // is already open adds no second panel (the same anchor is not opened twice).
    document.addEventListener('keydown', function (event) {
        if (event.key !== 'F2' || !event.shiftKey || event.ctrlKey || event.altKey || event.metaKey || event.isComposing) return;
        if (event.defaultPrevented) return;
        var textEditor = window.CalendarFreeTextEditor;
        if (textEditor && typeof textEditor.isOpen === 'function' && textEditor.isOpen()) return;   // the editor owns its keys
        var service = annotations();
        var anchor = service && typeof service.anchorOf === 'function' ? service.anchorOf(event.target) : null;
        if (!anchor) return;
        event.preventDefault();
        api.addNote(anchor, { opener: event.target });
    });

    document.addEventListener('calendar:annotation-changed', function (event) {
        if (shell && shell.controller.getState().open) shell.controller.onRemoteEvent(event.detail);
    });
    document.addEventListener('calendar:annotations-bulk-changed', function () {
        if (shell && shell.controller.getState().open) shell.controller.refresh();
    });
    document.addEventListener('calendar:grid-refreshed', function () {
        if (shell && shell.controller.getState().open) shell.controller.refresh();
    });

    function openFromLink() {
        var link = readNotesParam(window.location.search);
        var service = annotations();
        var view = service && typeof service.view === 'function' ? service.view() : null;
        if (!link || !view || typeof view.scopeKey !== 'string') return;
        openPanel({ scope: view.scopeKey, kind: link.kind, date: link.date, target: link.target }, { replace: true });
    }

    // ---- the full-screen page (/Calendar/Notes) --------------------------------------------------------------------

    function initPage(pageEl) {
        var anchor = normalizeAnchor({
            scope: pageEl.getAttribute('data-scope'), kind: pageEl.getAttribute('data-kind'),
            date: pageEl.getAttribute('data-date'), target: pageEl.getAttribute('data-target')
        });
        if (!anchor) return;
        var s = ensureShell();
        var identity = {
            calendar: pageEl.getAttribute('data-label-calendar') || '', level: pageEl.getAttribute('data-label-level') || '',
            date: pageEl.getAttribute('data-label-date') || '', row: pageEl.getAttribute('data-label-row') || ''
        };
        var pendingText = '';
        try {
            pendingText = decodePending(window.sessionStorage.getItem(PENDING_KEY), anchor, Date.now()) || '';
            window.sessionStorage.removeItem(PENDING_KEY);
        } catch (e) { pendingText = ''; }
        var wantAdd = pageEl.getAttribute('data-add') === '1' || pendingText !== '';
        s.wantComposer = wantAdd;
        s.controller.open(anchor, { identity: identity, startAdd: wantAdd, pendingText: pendingText, surface: pageEl.getAttribute('data-surface') }).then(function () {
            if (s.wantComposer && !s.controller.getState().editor) s.wantComposer = false;
        });
        var back = document.getElementById('calNotesBack');
        if (back) {
            back.addEventListener('click', function (event) {
                var sameOrigin = document.referrer && document.referrer.indexOf(window.location.origin) === 0;
                if (!sameOrigin || window.history.length < 2) return;
                event.preventDefault();
                var guard = editGuard();
                var go = function () { window.history.back(); };
                if (guard && typeof guard.navigate === 'function') guard.navigate(go); else go();
            });
        }
        initPageRealtime(pageEl);
    }

    function initPageRealtime(pageEl) {
        var type = pageEl.getAttribute('data-rt-type');
        var realtime = window.CalendarRealtime;
        if (!type || !realtime || typeof realtime.initialize !== 'function') return;
        function id(name) { var v = pageEl.getAttribute(name); return v && /^[0-9]+$/.test(v) ? parseInt(v, 10) : null; }
        try {
            realtime.initialize({
                calendarType: type,
                scope: { moleculeId: id('data-rt-molecule'), jobTypeId: id('data-rt-jobtype'), areaId: id('data-rt-area'), companyId: id('data-rt-company') },
                onRefresh: function () { if (shell) shell.controller.refresh(); },
                handlers: {}
            });
        } catch (e) { warn('realtime unavailable on the notes page', e); }
    }

    function start() {
        var pageEl = document.getElementById('calNotesPage');
        if (pageEl) initPage(pageEl); else openFromLink();
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start);
    else start();
})();
