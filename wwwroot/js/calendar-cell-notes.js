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
    var NARROW_MAX = 767;                // --breakpoint-md is 768: below it the grid is a phone / small tablet layout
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
        return opts && opts.add ? url + '&add=1' : url;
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
                state.cell = result.body; state.load = 'ready'; state.failedStatus = null; state.stale = false;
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
            } else if (result.status === 401) {
                editor.error = { kind: 'signedOut' }; reason = 'signedOut';
            } else if (result.status === 403) {
                editor.error = { kind: 'forbidden' }; reason = 'forbidden';
            } else {
                editor.error = { kind: 'failed', status: result.status }; reason = 'failed';
            }
            changed();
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
                failToast(result.status, 'deleteFailed');
                if (result.status === 404) await refresh();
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
            var result = await write('restore', { noteId: noteId, version: note.version });
            if (result.status !== 200) {
                failToast(result.status, 'restoreFailed');
                if (result.status === 404 || result.status === 403) await refresh();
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
            var result = await write('restore', { noteId: noteId, version: version });
            if (result.status !== 200) {
                failToast(result.status, 'restoreFailed');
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

    var core = {
        normalizeAnchor: normalizeAnchor,
        createController: createController,
        parseNotesLink: parseNotesLink,
        formatNotesLink: formatNotesLink,
        readNotesParam: readNotesParam,
        withNotesParam: withNotesParam,
        withoutNotesParam: withoutNotesParam,
        notesPageUrl: notesPageUrl,
        surfaceFor: surfaceFor,
        calendarKeyOfScope: calendarKeyOfScope,
        eventMatchesAnchor: eventMatchesAnchor,
        noteActions: noteActions,
        groupCell: groupCell,
        historyRows: historyRows,
        decideLeave: decideLeave,
        escapeTarget: escapeTarget,
        chooseFocusReturn: chooseFocusReturn
    };

    // ---- Node guard (unit tests); the browser part below never runs there ------------------------------------------
    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') {
        return;
    }
})();
