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

    var core = {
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
