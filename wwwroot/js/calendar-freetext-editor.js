/**
 * Free Text editor (UI-03b; 05 §9): the user-facing half of the Free Text protocol of calendar-annotations.js.
 *
 * Loaded only while FF_CALENDAR_ANNOTATIONS is on (Pages/Shared/_CalendarModeAssets.cshtml), after
 * calendar-annotations.js and calendar-modes.js. Every other module's global is looked up at call time.
 *
 * The file has two parts.
 *
 *   1. A DOM-free core (exported to Node for the unit tests in tests/js/freetext-*.test.js):
 *        keyAction / gridKeyAction / isPageShortcut   the key table
 *        nextAnchor                                   the next writable anchor for Enter / Tab and their Shift variants
 *        placeOverlay                                 where the overlay sits over its cell, clipped to the visible grid
 *        createTray                                   the texts of 'staleOpening' saves, kept until the user deals with them
 *        createEditor                                 the editor's state machine on the contract of UI-03a
 *                                                     (task-UI-03a-report.md §3 + §15): it opens only through
 *                                                     CalendarAnnotations.readCell, saves only through the opening that
 *                                                     answer carries, and never holds a version of its own.
 *
 *   2. The browser wiring: the overlay (a textarea portaled to <body>), the tray, the shared floating pencil (R116),
 *      the capture-phase interception of in-grid actions, links and filter changes, and
 *
 *        window.CalendarFreeTextEditor = {
 *          open(anchor, opts)   Promise<boolean>. anchor = { scope, kind, date, target } (as CalendarAnnotations.anchorOf
 *                               gives it; an optional `cell` element says where the overlay sits);
 *                               opts = { pendingText?, pendingMode? ('append' | 'replace'), readOnly?, cell? }
 *          isOpen(), isDirty()
 *          saveIfDirty()        Promise<boolean>: true when nothing of this editor is left unsaved
 *          close()              saves a dirty text through the queue (never discards) and closes the overlay
 *          setDraftLabel(on)    UI-06 hook: shows the "draft" label in the editor's header while it stages
 *          onActivated(fn)      fn(anchor) after an editor opened (later modules)
 *          tray()               the texts waiting in the tray: [{ id, anchor, text }]
 *        }
 *
 * Text is never lost silently: a failed save keeps the text in the editor (or hands it back to it), a text that cannot be
 * saved through its opening goes to a visible tray that blocks navigation, and what is typed is also written to the
 * draft store (calendar-annotation-drafts.js). User text reaches the DOM only through textContent / value.
 */
(function () {
    'use strict';

    var MAX_LENGTH = 1000;
    var COUNTER_FROM = 0.9;        // the live counter appears at 90 % of the limit
    var MIN_WIDTH = 220;

    // =================================================================================================================
    // 1. DOM-free core
    // =================================================================================================================

    function noop() { }

    function anchorKey(anchor) {
        if (!anchor) return '';
        return String(anchor.scope) + '|' + String(anchor.kind) + '|' + String(anchor.date) + '|' + String(anchor.target);
    }

    // ---- key table (05 §9) -------------------------------------------------------------------------------------------

    function composingKey(e, ctx) {
        return !!(e.isComposing || e.keyCode === 229 || (ctx && ctx.composing));
    }

    /** Alt+Arrow (period navigation) and Ctrl+P (print): page shortcuts that must not fire while the user types. */
    function isPageShortcut(e) {
        if (!e) return false;
        if (e.altKey && (e.key === 'ArrowLeft' || e.key === 'ArrowRight')) return true;
        return !!(e.ctrlKey && (e.key === 'p' || e.key === 'P'));
    }

    /**
     * What a key pressed inside the editor does.
     *   { action: 'move', dir: 'down' | 'up' | 'next' | 'prev' }   save, then the next writable anchor
     *   { action: 'newline' }    Alt+Enter
     *   { action: 'commit' }     Ctrl/Cmd+Enter: save and close
     *   { action: 'escape' }     discard unsaved changes (the top-most layer rule is the caller's)
     *   { action: 'swallow' }    a page shortcut: must not reach the page
     *   { action: 'none' }       the key is the textarea's own (also: everything during IME composition)
     * ctx = { composing, fullscreen }. The full-screen (mobile) editor keeps Enter and Tab native: Enter is a newline,
     * and Save / Cancel are explicit buttons.
     */
    function keyAction(e, ctx) {
        ctx = ctx || {};
        var none = { action: 'none' };
        if (!e) return none;
        if (e.key === 'Enter' || e.key === 'Tab' || e.key === 'Escape') {
            if (composingKey(e, ctx)) return none;
        }
        if (e.key === 'Escape') return { action: 'escape' };
        if (e.key === 'Enter') {
            if (e.ctrlKey || e.metaKey) return { action: 'commit' };
            if (ctx.fullscreen) return none;
            if (e.altKey) return { action: 'newline' };
            return { action: 'move', dir: e.shiftKey ? 'up' : 'down' };
        }
        if (e.key === 'Tab') {
            if (ctx.fullscreen || e.ctrlKey || e.metaKey || e.altKey) return none;
            return { action: 'move', dir: e.shiftKey ? 'prev' : 'next' };
        }
        if (isPageShortcut(e)) return { action: 'swallow' };
        return none;
    }

    /** A key pressed on a grid cell or header (outside the editor): 'edit' (F2), 'addNote' (Shift+F2) or 'none'. */
    function gridKeyAction(e) {
        if (!e || e.key !== 'F2' || e.ctrlKey || e.metaKey || e.altKey || composingKey(e, null)) return 'none';
        return e.shiftKey ? 'addNote' : 'edit';
    }

    // ---- next writable anchor ------------------------------------------------------------------------------------------

    function cellOn(row, date) {
        for (var i = 0; i < row.cells.length; i++) {
            if (row.cells[i].date === date) return row.cells[i];
        }
        return null;
    }

    function cellKey(row, cell) {
        return String(row.kind) + '|' + String(row.target) + '|' + String(cell.date);
    }

    function usable(row, cell, fromKey) {
        if (!row || !cell || row.hidden || row.writable === false || !row.kind) return false;
        if (cell.writable === false || cell.inWindow === false) return false;
        return cellKey(row, cell) !== fromKey;      // an identical mirrored anchor is the anchor being left
    }

    /**
     * The next writable anchor from `from` = { row: index, date }.
     *   grid = { rows: [{ kind, target, writable, hidden, cells: [{ date, writable?, inWindow? }] }] } in display order;
     *          the date header, when it takes part, is a row of kind 'header' whose cells carry their own `writable`.
     *   dir  = 'down' | 'up'    the same date in the following / preceding rows (Enter, Shift+Enter)
     *          'next' | 'prev'  the later / earlier date in the row, wrapping to the following / preceding row
     *                           (Tab, Shift+Tab). PDR-16: cells are in date order, so "next" is the reading direction
     *                           in LTR and in RTL (visually leftwards there) — the direction is never mirrored.
     * Skips read-only rows, hidden rows, rows without a cell on the date, dates outside the write window and the
     * mirrors of the anchor being left. Returns { row, date } or null (the end: the editor closes).
     */
    function nextAnchor(grid, from, dir) {
        if (!grid || !Array.isArray(grid.rows) || !from) return null;
        var rows = grid.rows;
        var start = rows[from.row];
        if (!start) return null;
        var startCell = cellOn(start, from.date);
        var fromKey = startCell ? cellKey(start, startCell) : '';
        var r, c, cell;

        if (dir === 'down' || dir === 'up') {
            var step = dir === 'down' ? 1 : -1;
            for (r = from.row + step; r >= 0 && r < rows.length; r += step) {
                cell = cellOn(rows[r], from.date);
                if (usable(rows[r], cell, fromKey)) return { row: r, date: cell.date };
            }
            return null;
        }

        if (dir === 'next' || dir === 'prev') {
            var forward = dir === 'next';
            var index = -1;
            for (c = 0; c < start.cells.length; c++) {
                if (start.cells[c].date === from.date) { index = c; break; }
            }
            if (index === -1) return null;
            for (r = from.row; r >= 0 && r < rows.length; r += forward ? 1 : -1) {
                // A mirrored row (the same person or slot drawn again) holds the anchors of the row being left.
                if (r !== from.row && rows[r].kind === start.kind && String(rows[r].target) === String(start.target)) continue;
                var cells = rows[r].cells;
                var first =r === from.row ? index + (forward ? 1 : -1) : (forward ? 0 : cells.length - 1);
                for (c = first; c >= 0 && c < cells.length; c += forward ? 1 : -1) {
                    if (usable(rows[r], cells[c], fromKey)) return { row: r, date: cells[c].date };
                }
            }
            return null;
        }
        return null;
    }

    // ---- overlay placement ---------------------------------------------------------------------------------------------

    /**
     * Where the overlay sits. cell / clip = { left, top, right, bottom, width, height } in viewport coordinates (clip =
     * the visible part of the grid, below its sticky head); size = { minWidth, height }.
     * It starts on the cell's inline-start edge and is at least minWidth wide; when that would leave the visible grid it
     * flips and keeps the cell's inline-end edge instead; it is never wider than the visible grid and never outside it.
     * detached = the cell itself is scrolled out of the visible grid (the overlay waits at the nearest edge).
     */
    function placeOverlay(cell, clip, size, rtl) {
        var width = Math.max(size.minWidth || 0, cell.width);
        if (width > clip.width) width = clip.width;
        var flipped = false;
        var left;
        if (!rtl) {
            left = cell.left;
            if (left + width > clip.right) { left = cell.right - width; flipped = true; }
        } else {
            left = cell.right - width;
            if (left < clip.left) { left = cell.left; flipped = true; }
        }
        if (left + width > clip.right) left = clip.right - width;
        if (left < clip.left) left = clip.left;

        var height = size.height || 0;
        var top = cell.top;
        if (top + height > clip.bottom) top = clip.bottom - height;
        if (top < clip.top) top = clip.top;

        var detached = cell.bottom <= clip.top || cell.top >= clip.bottom || cell.right <= clip.left || cell.left >= clip.right;
        return { left: Math.round(left), top: Math.round(top), width: Math.round(width), flipped: flipped, detached: detached };
    }

    // ---- small rules ---------------------------------------------------------------------------------------------------

    function counterState(length, max) {
        return { visible: length >= Math.floor(max * COUNTER_FROM), over: length > max, text: length + ' / ' + max };
    }

    /** "Edit merged": the user's text, then the stored one; a side that is empty or identical is not repeated. */
    function mergeTexts(mine, theirs) {
        mine = mine || '';
        theirs = theirs || '';
        if (!theirs || mine === theirs) return mine;
        if (!mine) return theirs;
        return mine + '\n' + theirs;
    }

    /** Which notice a failed save shows: 'switchedOff' (404, NT-57) | 'forbidden' | 'invalid' | 'unknown' | 'failed'. */
    function failureNotice(failure) {
        var reason = failure && failure.reason;
        if (reason === 'notFound') return 'switchedOff';
        if (reason === 'forbidden' || reason === 'unauthorized') return 'forbidden';
        if (reason === 'invalid') return 'invalid';
        if (failure && failure.outcomeUnknown === true) return 'unknown';
        return 'failed';
    }

    // ---- tray ----------------------------------------------------------------------------------------------------------

    /**
     * Texts whose save came back 'staleOpening' (the editor order was broken): the runtime keeps such a text only until
     * the next save of its anchor, so the editor keeps it here until the user restores or discards it.
     */
    function createTray() {
        var entries = [];
        var seq = 0;
        return {
            add: function (anchor, text) {
                text = text === null || text === undefined ? '' : String(text);
                if (!anchor || !text) return null;
                var key = anchorKey(anchor);
                for (var i = 0; i < entries.length; i++) {
                    if (entries[i].key === key && entries[i].text === text) return entries[i];
                }
                var entry = { id: ++seq, key: key, anchor: anchor, text: text };
                entries.push(entry);
                return entry;
            },
            remove: function (id) {
                for (var i = 0; i < entries.length; i++) {
                    if (entries[i].id === id) { entries.splice(i, 1); return true; }
                }
                return false;
            },
            get: function (id) {
                for (var i = 0; i < entries.length; i++) {
                    if (entries[i].id === id) return entries[i];
                }
                return null;
            },
            list: function () { return entries.slice(); },
            size: function () { return entries.length; }
        };
    }

    // ---- the editor ----------------------------------------------------------------------------------------------------

    /**
     * The editor's state machine. Everything it touches is injected:
     *   deps.api()      -> window.CalendarAnnotations  ({ readCell, clearFailure, setHooks })
     *   deps.guard()    -> window.CalendarEditGuard    ({ register, unregister })
     *   deps.drafts()   -> window.CalendarAnnotationDrafts | null   ({ save, remove, removeKey, newest })
     *   deps.view       the overlay:
     *       open(anchor, { text, viewOnly })   show the overlay over the anchor's cell with this text
     *       close(reason, anchor)              hide it. reason: 'move' | 'end' | 'escape' | 'outside' | 'commit' | 'close'
     *       getText() / setText(text) / setReadOnly(bool)
     *       render(model)                      notices, panel, unsaved mark (model: see modelOf)
     *       next(anchor, dir)                  the next writable anchor of the displayed grid, or null
     *       markFailed(anchor, on)             the "not saved" mark on the anchor's cells
     *       renderTray(entries)
     *       canAutoReopen()                    false while a dialog or sheet is open or the focus is in another field
     *       hint(kind)                         a toast: 'readOnly' | 'cannotOpen' | 'busy' | 'trayBlocks'
     *   deps.confirmDiscard()  -> Promise<boolean>  (a FeedbackModal: never a native dialog)
     *   deps.setTimeout / clearTimeout, deps.maxLength, deps.draftDelayMs, deps.onActivated(anchor), deps.log
     */
    function createEditor(deps) {
        deps = deps || {};
        var view = deps.view;
        var log = typeof deps.log === 'function' ? deps.log : noop;
        var max = deps.maxLength > 0 ? deps.maxLength : MAX_LENGTH;
        var setTimer = deps.setTimeout || setTimeout;
        var clearTimer = deps.clearTimeout || clearTimeout;
        var draftDelayMs = deps.draftDelayMs >= 0 ? deps.draftDelayMs : 400;

        var s = null;                 // the open session, or null
        var openToken = 0;            // a later open() supersedes an earlier one that is still reading
        var tray = createTray();
        var failed = {};              // anchorKey -> anchor: saves that failed after their editor had moved on
        var reopenTimer = null;
        var draftTimer = null;
        var trayRegistered = false;

        function api() { return deps.api(); }
        function guard() { return deps.guard(); }
        function drafts() { return typeof deps.drafts === 'function' ? deps.drafts() : null; }

        function safe(fn) {
            try { return fn(); } catch (e) { log('editor callback failed', e); return undefined; }
        }

        // ---- the two inputs registered with the guard ----

        var input = {
            name: 'freeTextEditor',
            anchor: function () { return s && !s.viewOnly ? s.anchor : null; },
            isDirty: function () { return isDirty(); },
            isComposing: function () { return !!s && s.composing; },
            saveIfDirty: function () { return saveIfDirty(); },
            onRemoteChange: function (anchor, state) { onRemoteChange(anchor, state); }
        };

        // §15 item 3: a stale text lives only here once its anchor is saved again, and saveAll / navigation / the unload
        // warning do not see it. While the tray holds text it is a registered input that is dirty and refuses to "save":
        // mode switch and navigation are blocked, the unload warning is armed. kind 'note' = not a Free Text writer.
        var trayInput = {
            name: 'freeTextTray',
            kind: 'note',
            isDirty: function () { return tray.size() > 0; },
            saveIfDirty: function () {
                if (tray.size() === 0) return Promise.resolve(true);
                safe(function () { view.hint('trayBlocks'); });
                return Promise.resolve(false);
            }
        };

        // Once the tray holds a stale text, the runtime's standing copy of it is redundant (the tray blocks navigation
        // and the unload by itself) and would otherwise come back as `unsaved` on the next open of the anchor.
        function takeStale(anchor, text) {
            tray.add(anchor, text);
            var runtime = api();
            var list = typeof runtime.failures === 'function' ? runtime.failures() : [];
            var key = anchorKey(anchor);
            for (var i = 0; i < list.length; i++) {
                if (list[i] && list[i].reason === 'staleOpening' && list[i].text === text && anchorKey(list[i].anchor) === key) {
                    runtime.clearFailure(anchor);
                    break;
                }
            }
            syncTray();
        }

        function syncTray() {
            var holds = tray.size() > 0;
            if (holds && !trayRegistered) { guard().register(trayInput); trayRegistered = true; }
            if (!holds && trayRegistered) { guard().unregister(trayInput); trayRegistered = false; }
            safe(function () { view.renderTray(tray.list()); });
        }

        // ---- state ----

        function isDirty() {
            if (!s || s.viewOnly) return false;
            return s.forcedDirty || view.getText() !== s.opening.text;
        }

        /** True while the editor shows something the user has to resolve: it does not close or move on by itself. */
        function sticky(session) {
            return !!session && (!!session.failure || (!!session.panel && session.panel.type === 'conflict'));
        }

        function modelOf(session) {
            var text = view.getText();
            return {
                viewOnly: session.viewOnly,
                dirty: !session.viewOnly && (session.forcedDirty || text !== session.opening.text),
                unsaved: !!session.failure || (!!session.panel && session.panel.type === 'conflict') || session.forcedDirty,
                saving: session.saving > 0,
                busy: session.busy,
                failure: session.failure,                 // null | 'switchedOff' | 'forbidden' | 'invalid' | 'unknown' | 'failed'
                tooLong: text.length > max,
                changedElsewhere: session.changedElsewhere,
                otherTab: session.otherTab,
                rowGone: session.rowGone,
                panel: session.panel,                     // null | { type: 'conflict' | 'recovery' | 'tray', ... }
                length: text.length,
                max: max
            };
        }

        function render() {
            if (!s) return;
            var session = s;
            safe(function () { view.render(modelOf(session)); });
        }

        function clearMark(key) {
            var anchor = failed[key];
            if (!anchor) return;
            delete failed[key];
            safe(function () { view.markFailed(anchor, false); });
        }

        function cancelDraftTimer() {
            if (draftTimer !== null) { clearTimer(draftTimer); draftTimer = null; }
        }

        function writeDraft(session) {
            var store = drafts();
            if (!store || !session || session.viewOnly) return;
            var text = view.getText();
            if (session.forcedDirty || text !== session.opening.text) store.save(session.key, text, session.opening.version);
            else store.remove(session.key);
        }

        function dropDraft(key) {
            var store = drafts();
            if (store) store.remove(key);
        }

        // ---- opening ----

        /**
         * Opens the editor on an anchor. Resolves true when an editor (or the read-only view) is shown.
         * Same tick, in the contract's order: the open editor's dirty text is saved through its opening, it is
         * unregistered, and only then the new anchor is read.
         */
        function open(anchor, opts) {
            opts = opts || {};
            if (!anchor) return Promise.resolve(false);
            var key = anchorKey(anchor);

            if (s && s.busy) return Promise.resolve(false);            // a re-read of the open anchor is out (§15 item 1)
            if (s && s.key === key) {
                // A mirrored cell of the anchor that is already open: the ONE editor moves there (same text, same base).
                var same = s;
                safe(function () { view.open(anchor, { text: view.getText(), viewOnly: same.viewOnly, retarget: true }); });
                applyPending(opts);
                render();
                return Promise.resolve(true);
            }

            release('move');
            var token = ++openToken;
            return readAndShow(anchor, key, opts, token, false);
        }

        function readAndShow(anchor, key, opts, token, again) {
            return api().readCell(anchor).then(function (cell) {
                if (token !== openToken) return false;                 // a later open() took over
                if (!cell.ok && (cell.reason === 'busy' || cell.reason === 'dirty')) {
                    safe(function () { view.hint('busy'); });          // §15 item 4: no opening to dereference
                    return false;
                }
                if (cell.unsaved && cell.unsaved.reason === 'staleOpening' && !again) {
                    // Rule 12: a stale text is not loaded into an editor behind the user's back. It goes to the tray (it
                    // is there already when the hook ran), the runtime's copy is dropped and the cell is read clean.
                    takeStale(anchor, cell.unsaved.text);
                    api().clearFailure(anchor);
                    return readAndShow(anchor, key, opts, token, true);
                }
                if (!cell.opening) {
                    safe(function () { view.hint('cannotOpen'); });
                    return false;
                }
                var unsaved = cell.unsaved || null;
                var viewOnly = !unsaved && (opts.readOnly === true || cell.canWrite !== true);
                if (!unsaved && !cell.ok) {
                    safe(function () { view.hint('cannotOpen'); });
                    return false;
                }

                var session = {
                    anchor: anchor, key: key, opening: cell.opening, viewOnly: viewOnly,
                    forcedDirty: !!unsaved,          // an editor opened on unsaved text is dirty until saved or discarded
                    mustConfirm: !!unsaved,          // ... and never discards on Escape without a confirmation
                    composing: false, saving: 0, busy: false, overwrite: null,
                    failure: null, changedElsewhere: false, otherTab: false, rowGone: false, panel: null,
                    stored: {
                        text: cell.ok ? cell.text : null,
                        by: cell.ok ? cell.updatedByName || null : null,
                        at: cell.ok ? cell.updatedAt || null : null
                    }
                };
                s = session;
                if (!viewOnly && !guard().register(input)) {
                    s = null;                                          // rule 1: never show an editor that is not registered
                    safe(function () { view.hint('busy'); });
                    return false;
                }
                clearMark(key);
                var text = unsaved ? unsaved.text : cell.text;
                safe(function () { view.open(anchor, { text: text, viewOnly: viewOnly }); });

                if (unsaved) {
                    if (unsaved.server) {
                        session.panel = { type: 'conflict', opening: cell.opening, server: unsaved.server };
                    } else {
                        session.failure = failureNotice(unsaved);
                    }
                    failed[key] = anchor;                              // still unsaved: the mark stays until it is resolved
                    safe(function () { view.markFailed(anchor, true); });
                } else if (!viewOnly) {
                    applyPending(opts);
                    offerDraft(session);
                }
                render();
                safe(function () { if (typeof deps.onActivated === 'function') deps.onActivated(anchor); });
                return true;
            });
        }

        function applyPending(opts) {
            if (!s || s.viewOnly || typeof opts.pendingText !== 'string' || !opts.pendingText) return;
            var current = view.getText();
            var next = opts.pendingMode === 'replace' ? opts.pendingText : mergeTexts(current, opts.pendingText);
            view.setText(next);
            writeDraft(s);
        }

        // Draft recovery: the newest draft of the anchor across tab ids is offered whenever it differs from what is
        // stored. It is never applied by itself: the panel shows the stored text beside it and the user chooses.
        function offerDraft(session) {
            var store = drafts();
            if (!store) return;
            var draft = store.newest(session.key);
            if (!draft || typeof draft.text !== 'string') return;
            if (draft.text === session.opening.text || draft.text === view.getText()) {
                if (draft.text === session.opening.text) store.removeKey(draft.storageKey);
                return;
            }
            session.panel = {
                type: 'recovery', draft: draft, stored: session.stored,
                older: typeof draft.baseVersion === 'number' && draft.baseVersion < session.opening.version
            };
        }

        // ---- closing ----

        /**
         * Closes the open editor. A dirty text is saved through the opening FIRST (synchronously, before unregister:
         * rule 5); its result arrives through the hooks. Returns the save's promise, or null when nothing was sent.
         */
        function release(reason) {
            if (!s) return null;
            var cur = s;
            var pending = null;
            cancelDraftTimer();
            if (!cur.viewOnly) {
                if (!cur.busy && isDirty()) {
                    writeDraft(cur);                                   // the draft stays until the save is known to be stored
                    var text = view.getText();
                    pending = cur.overwrite !== null ? cur.opening.save(text, { overwrite: cur.overwrite }) : cur.opening.save(text);
                } else {
                    dropDraft(cur.key);
                }
                guard().unregister(input);
            }
            s = null;
            safe(function () { view.close(reason, cur.anchor); });
            return pending;
        }

        /** Drops the text of the open editor (the user chose to) and closes it. */
        function discardAndClose(reason) {
            if (!s) return;
            var cur = s;
            cancelDraftTimer();
            if (!cur.viewOnly) {
                api().clearFailure(cur.anchor);
                dropDraft(cur.key);
                guard().unregister(input);
            }
            clearMark(cur.key);
            s = null;
            safe(function () { view.close(reason || 'escape', cur.anchor); });
            scheduleReopen();
        }

        /** Escape: discard unsaved changes — after a confirmation when the text came back from a failed save or a recovery. */
        function escape() {
            if (!s) return Promise.resolve(false);
            var cur = s;
            if (cur.busy) return Promise.resolve(false);
            if (cur.viewOnly || !isDirty()) {
                release('escape');
                scheduleReopen();
                return Promise.resolve(true);
            }
            if (!cur.mustConfirm) {
                discardAndClose('escape');
                return Promise.resolve(true);
            }
            return Promise.resolve(deps.confirmDiscard()).then(function (yes) {
                if (!yes || s !== cur) return false;
                discardAndClose('escape');
                return true;
            }, function () { return false; });
        }

        /** A press outside the overlay: save and close — unless the editor shows something the user has to resolve. */
        function outside() {
            if (!s) return false;
            if (s.busy || sticky(s)) return false;
            release('outside');
            scheduleReopen();
            return true;
        }

        function close() {
            if (!s) return null;
            var pending = release('close');
            scheduleReopen();
            return pending;
        }

        // ---- saving ----

        function saveCurrent() {
            var cur = s;
            if (!cur || cur.viewOnly) return Promise.resolve({ ok: true, noChange: true });
            var saving = cur.opening;                                  // the opening the editor holds NOW
            var text = view.getText();
            if (text.length > max) {
                render();
                return Promise.resolve({ ok: false, reason: 'tooLong', text: text });
            }
            var options = cur.overwrite !== null ? { overwrite: cur.overwrite } : undefined;
            cur.saving++;
            render();
            return saving.save(text, options).then(function (result) {
                cur.saving--;
                if (s !== cur || cur.opening !== saving) return result;   // moved on: onSaved / onSaveFailed tell the page
                if (result.ok) {
                    cur.forcedDirty = false;
                    cur.mustConfirm = false;
                    cur.overwrite = null;
                    cur.failure = null;
                    cur.changedElsewhere = false;                      // rule 8: dropped when a save resolves ok
                    if (cur.panel && cur.panel.type === 'conflict') cur.panel = null;
                    cur.stored = { text: saving.text, by: null, at: null };
                    clearMark(cur.key);
                    if (view.getText() === saving.text) dropDraft(cur.key);
                } else if (result.reason === 'staleOpening') {
                    // An order bug somewhere: this editor's opening was superseded. The text is in the tray (the hook
                    // put it there); this editor can save nothing more, so it closes without saving.
                    guard().unregister(input);
                    s = null;
                    safe(function () { view.close('close', cur.anchor); });
                    takeStale(cur.anchor, text);
                    return result;
                } else {
                    cur.forcedDirty = true;
                    cur.mustConfirm = true;                            // reopened / kept after a failed save: Escape asks
                    cur.overwrite = null;
                    if (result.reason === 'conflict' && result.server) {
                        cur.failure = null;
                        cur.panel = { type: 'conflict', opening: saving, server: result.server };   // the panel keeps ITS opening
                    } else {
                        cur.failure = failureNotice(result);
                    }
                    failed[cur.key] = cur.anchor;
                    safe(function () { view.markFailed(cur.anchor, true); });
                }
                render();
                return result;
            });
        }

        /** For the guard (saveAll, navigate, mode switch): true when nothing of this editor is left unsaved. */
        function saveIfDirty() {
            if (!s || s.viewOnly) return Promise.resolve(true);
            var cur = s;
            if (cur.busy && cur.busyPromise) {
                return cur.busyPromise.then(function () { return s === cur ? saveIfDirty() : true; });
            }
            if (!isDirty()) return Promise.resolve(true);
            return saveCurrent().then(function (result) { return result.ok === true; });
        }

        /** Enter / Tab and their Shift variants: save and go to the next writable anchor (or close at the end). */
        function move(dir) {
            if (!s || s.busy) return Promise.resolve(false);
            var cur = s;
            if (cur.viewOnly) {
                release('end');
                return Promise.resolve(false);
            }
            if (sticky(cur) || view.getText().length > max) {
                // Something is unresolved here: the key saves in place and the editor stays.
                if (cur.panel && cur.panel.type === 'conflict') return Promise.resolve(false);
                return saveCurrent().then(function () { return false; });
            }
            var target = safe(function () { return view.next(cur.anchor, dir); }) || null;
            release(target ? 'move' : 'end');
            if (!target) {
                scheduleReopen();
                return Promise.resolve(false);
            }
            var token = ++openToken;
            return readAndShow(target, anchorKey(target), {}, token, false);
        }

        /** Ctrl+Enter and the full-screen editor's Save button: save, and close only when the save is stored. */
        function commit() {
            if (!s || s.busy) return Promise.resolve(false);
            var cur = s;
            if (cur.viewOnly || !isDirty()) {
                release('commit');
                scheduleReopen();
                return Promise.resolve(true);
            }
            if (cur.panel && cur.panel.type === 'conflict') return Promise.resolve(false);
            return saveCurrent().then(function (result) {
                if (!result.ok || s !== cur) return false;
                if (isDirty()) return false;                           // typed on while the save was out
                release('commit');
                scheduleReopen();
                return true;
            });
        }

        // ---- conflict panel (bound to the opening that got the conflict) ----

        function conflictPanel() {
            return s && s.panel && s.panel.type === 'conflict' && s.panel.opening === s.opening ? s.panel : null;
        }

        /** Keep mine: overwrite the version the user was shown. */
        function keepMine() {
            var panel = conflictPanel();
            if (!panel || s.saving > 0 || s.busy) return Promise.resolve(false);   // §15 item 6
            s.overwrite = panel.server.version;
            return saveCurrent().then(function (result) { return result.ok === true; });
        }

        /** Use theirs: drop the local text and take the stored one. clearFailure FIRST (§15 item 2). */
        function useTheirs() {
            var panel = conflictPanel();
            if (!panel || s.saving > 0 || s.busy) return Promise.resolve(false);
            var cur = s;
            api().clearFailure(cur.anchor);
            if (panel.opening.adopt(panel.server, { discard: true })) {
                view.setText(cur.opening.text);
                settleClean(cur, panel.server);
                return Promise.resolve(true);
            }
            return reread(cur);
        }

        /** Edit merged: both texts in the textarea; the next save overwrites the version the user has now seen. */
        function editMerged() {
            var panel = conflictPanel();
            if (!panel || s.saving > 0 || s.busy) return false;
            view.setText(mergeTexts(view.getText(), panel.server.text));
            s.overwrite = panel.server.version;
            s.forcedDirty = true;
            s.panel = null;
            writeDraft(s);
            render();
            return true;
        }

        function settleClean(cur, stored) {
            cur.forcedDirty = false;
            cur.mustConfirm = false;
            cur.overwrite = null;
            cur.failure = null;
            cur.changedElsewhere = false;
            cur.panel = null;
            cur.stored = {
                text: cur.opening.text, by: stored && stored.updatedByName || null, at: stored && stored.updatedAt || null
            };
            clearMark(cur.key);
            dropDraft(cur.key);
            render();
        }

        /**
         * The user discarded the local text and the opening could not adopt the stored one: read the anchor again.
         * The textarea is read-only until the answer is in (§15 item 1).
         */
        function reread(cur) {
            cur.busy = true;
            safe(function () { view.setReadOnly(true); });
            render();
            cur.busyPromise = api().readCell(cur.anchor, { input: input, discard: true }).then(function (cell) {
                cur.busy = false;
                cur.busyPromise = null;
                if (s !== cur) return false;
                safe(function () { view.setReadOnly(false); });
                if (cell.ok && cell.opening) {
                    cur.opening = cell.opening;
                    view.setText(cell.unsaved ? cell.unsaved.text : cell.text);
                    if (cell.unsaved) { cur.forcedDirty = true; cur.mustConfirm = true; render(); return false; }
                    settleClean(cur, { updatedByName: cell.updatedByName, updatedAt: cell.updatedAt });
                    return true;
                }
                // The stored text could not be read: nothing can be edited safely. The user's text was discarded by
                // their own choice; the editor closes.
                guard().unregister(input);
                s = null;
                clearMark(cur.key);
                safe(function () { view.close('close', cur.anchor); });
                safe(function () { view.hint('cannotOpen'); });
                return false;
            });
            return cur.busyPromise;
        }

        /** Try again after a failed save (the runtime re-reads before it sends when the outcome was unknown). */
        function retry() {
            if (!s || s.saving > 0 || s.busy) return Promise.resolve(false);
            return saveCurrent().then(function (result) { return result.ok === true; });
        }

        // ---- recovery and tray panels ----

        function useRecovery() {
            if (!s || !s.panel || s.panel.type !== 'recovery') return false;
            var draft = s.panel.draft;
            view.setText(draft.text);
            s.forcedDirty = true;
            s.mustConfirm = true;
            s.panel = null;
            var store = drafts();
            if (store) { store.save(s.key, draft.text, s.opening.version); if (draft.tabId !== store.tabId) store.removeKey(draft.storageKey); }
            render();
            return true;
        }

        function discardRecovery() {
            if (!s || !s.panel || s.panel.type !== 'recovery') return false;
            var store = drafts();
            if (store) store.removeKey(s.panel.draft.storageKey);
            s.panel = null;
            render();
            return true;
        }

        /** Restore a tray text: open its anchor the normal way and show the text beside what is stored now. */
        function restoreTray(id) {
            var entry = tray.get(id);
            if (!entry) return Promise.resolve(false);
            return open(entry.anchor, {}).then(function (opened) {
                if (!opened || !s || s.key !== entry.key || s.viewOnly || !tray.get(id)) return false;
                if (s.panel && s.panel.type === 'conflict') return false;   // the conflict first; the entry stays in the tray
                s.panel = { type: 'tray', id: id, text: entry.text, stored: s.stored };
                render();
                return true;
            });
        }

        /** The explicit choice: the tray text replaces what the textarea shows. Nothing is saved yet. */
        function useTray() {
            if (!s || !s.panel || s.panel.type !== 'tray') return false;
            var entry = tray.get(s.panel.id);
            s.panel = null;
            if (entry) {
                view.setText(entry.text);
                s.forcedDirty = true;
                s.mustConfirm = true;
                tray.remove(entry.id);
                writeDraft(s);
                syncTray();
            }
            render();
            return !!entry;
        }

        function closePanel() {
            if (!s || !s.panel || s.panel.type === 'conflict') return false;
            s.panel = null;
            render();
            return true;
        }

        function discardTray(id) {
            var removed = tray.remove(id);
            if (s && s.panel && s.panel.type === 'tray' && s.panel.id === id) s.panel = null;
            syncTray();
            render();
            return removed;
        }

        // ---- what the runtime tells the editor ----

        function onRemoteChange(anchor, state) {
            if (!s || s.viewOnly || !state) return;
            if (state.state === 'changedElsewhere') {
                s.changedElsewhere = true;        // dirty, or clean with a failed read (§15 item 5): the opening keeps its base
                render();
                return;
            }
            if (typeof state.version !== 'number' || typeof state.text !== 'string') return;   // a note or another level
            if (s.busy || isDirty()) return;
            if (s.opening.adopt(state, { text: view.getText() })) {
                view.setText(s.opening.text);
                s.stored = { text: s.opening.text, by: null, at: null };
                render();
            }
        }

        function onSaveFailed(anchor, failure) {
            if (!failure) return;
            if (failure.reason === 'staleOpening') {                   // FIRST, always (§15 N3)
                takeStale(anchor, failure.text);
                return;
            }
            var key = anchorKey(anchor);
            if (s && s.key === key && !s.viewOnly && s.opening.isCurrent()) return;   // the open editor's own failure
            // Never save, close or read inside the hook: mark the anchor; it is reopened from a timer.
            failed[key] = anchor;
            safe(function () { view.markFailed(anchor, true); });
            scheduleReopen();
        }

        function onSaved(anchor) {
            var key = anchorKey(anchor);
            if (s && s.key === key && !s.viewOnly) return;             // the open editor handles its own result
            clearMark(key);
            dropDraft(key);
        }

        // "On failure the editor reopens that anchor with the local text": from a timer, never inside the hook, and only
        // when it takes nothing from the user — no dirty or composing editor, no dialog or sheet, focus not elsewhere.
        function scheduleReopen() {
            if (reopenTimer !== null) return;
            reopenTimer = setTimer(function () {
                reopenTimer = null;
                reopenFailed();
            }, 0);
        }

        function reopenFailed() {
            var keys = Object.keys(failed);
            if (keys.length === 0) return false;
            if (s && (s.viewOnly ? false : (s.busy || s.composing || isDirty() || failed[s.key]))) return false;
            if (!safe(function () { return view.canAutoReopen(); })) return false;
            var anchor = failed[keys[0]];
            open(anchor, {});
            return true;
        }

        // ---- typing ----

        function onInput() {
            if (!s || s.viewOnly) return;
            var cur = s;
            cancelDraftTimer();
            draftTimer = setTimer(function () {
                draftTimer = null;
                if (s === cur) writeDraft(cur);
            }, draftDelayMs);
            render();
        }

        function setComposing(on) {
            if (s) s.composing = !!on;
        }

        function setOtherTab(key, editing) {
            if (!s || s.key !== key) return;
            s.otherTab = !!editing;
            render();
        }

        function setRowGone(gone) {
            if (!s || s.rowGone === !!gone) return;
            s.rowGone = !!gone;
            render();
        }

        api().setHooks({ onSaveFailed: onSaveFailed, onSaved: onSaved });

        return {
            open: open,
            close: close,
            isOpen: function () { return s !== null; },
            isDirty: isDirty,
            saveIfDirty: saveIfDirty,
            anchor: function () { return s ? s.anchor : null; },
            isViewOnly: function () { return !!s && s.viewOnly; },
            isBusy: function () { return !!s && s.busy; },
            isSticky: function () { return sticky(s); },
            move: move,
            commit: commit,
            escape: escape,
            outside: outside,
            retry: retry,
            keepMine: keepMine,
            useTheirs: useTheirs,
            editMerged: editMerged,
            useRecovery: useRecovery,
            discardRecovery: discardRecovery,
            restoreTray: restoreTray,
            useTray: useTray,
            discardTray: discardTray,
            closePanel: closePanel,
            onInput: onInput,
            setComposing: setComposing,
            setOtherTab: setOtherTab,
            setRowGone: setRowGone,
            reopenFailed: reopenFailed,
            failedAnchors: function () { return Object.keys(failed).map(function (k) { return failed[k]; }); },
            tray: function () { return tray.list(); },
            /** True while a navigation or an in-grid action has something to wait for (or to be blocked by). */
            hasWork: function () { return s !== null || tray.size() > 0 || Object.keys(failed).length > 0; }
        };
    }

    var core = {
        MAX_LENGTH: MAX_LENGTH,
        anchorKey: anchorKey,
        keyAction: keyAction,
        gridKeyAction: gridKeyAction,
        isPageShortcut: isPageShortcut,
        nextAnchor: nextAnchor,
        placeOverlay: placeOverlay,
        counterState: counterState,
        mergeTexts: mergeTexts,
        failureNotice: failureNotice,
        createTray: createTray,
        createEditor: createEditor
    };

    // ---- Node guard (unit tests); the browser part below never runs there -------------------------------------------
    if (typeof module !== 'undefined' && module.exports && typeof window === 'undefined') {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') {
        return;
    }

    // BROWSER-WIRING-PLACEHOLDER
})();
