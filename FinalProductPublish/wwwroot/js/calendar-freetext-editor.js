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
 *        fullscreenBox                                the full-screen (mobile) editor's box: the visual viewport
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
 *                               opts = { pendingText?, pendingMode? ('append' | 'replace' | 'ask'), readOnly?, cell? }
 *                               pendingMode 'ask' (SH-03, Quick Entry "Add day note"): an empty text is prefilled; a text
 *                               that already has words is NOT touched - the saved text and the suggestion are shown apart,
 *                               with Append / Replace / Cancel, and the text box is read-only until the user chooses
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
    var VIEWPORT_MARGIN = 4;       // kept free at the top and bottom when the overlay takes the viewport's height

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
     *   { action: 'move', dir: 'down' | 'up' | 'next' | 'prev' }   save, then the next writable anchor (Enter, Tab and, while the
     *                            text box is EMPTY, the arrow keys: PT-08, see arrowDirection)
     *   { action: 'newline' }    Alt+Enter
     *   { action: 'commit' }     Ctrl/Cmd+Enter: save and close
     *   { action: 'escape' }     discard unsaved changes (the top-most layer rule is the caller's)
     *   { action: 'swallow' }    a page shortcut: must not reach the page
     *   { action: 'ignore' }     the auto-repeat of Enter (a key HELD down): it acts once, on the first press. Without this a
     *                            held Enter that opened the editor (Quick Entry) would save and move on, or press a button
     *   { action: 'focus', dir: 'next' | 'prev' }   Tab moves the focus through the editor's own controls
     *   { action: 'none' }       the key is the textarea's own (also: everything during IME composition)
     * ctx = { composing, fullscreen, alert, panel, empty, rtl }.
     *   empty / rtl = PT-08 (R165): the text box holds '' / the grid is right-to-left. Both are the caller's to read; a caller that
     *                does not pass them keeps the arrows as the text box's own (today's behaviour).
     *   alert / panel = the failure notice / a conflict, recovery or tray panel is showing. Only then (ruling R136) Tab
     *                goes textarea -> every enabled button -> textarea (WCAG 2.1.1: their buttons have no other key).
     *                With only Save / Cancel (or Close) showing Tab keeps its grid meaning — save and go to the next
     *                cell; those buttons are Ctrl+Enter / Enter and Escape, and the pointer.
     *   fullscreen = the mobile editor: Enter is a newline, Save / Cancel are explicit buttons, and Tab stays inside it.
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
            if (e.repeat && (e.ctrlKey || e.metaKey || (!e.altKey && !ctx.fullscreen))) return { action: 'ignore' };
            if (e.ctrlKey || e.metaKey) return { action: 'commit' };
            if (ctx.fullscreen) return none;
            if (e.altKey) return { action: 'newline' };
            return { action: 'move', dir: e.shiftKey ? 'up' : 'down' };
        }
        if (e.key === 'Tab') {
            if (e.ctrlKey || e.metaKey || e.altKey) return none;
            if (ctx.fullscreen || ctx.alert || ctx.panel) return { action: 'focus', dir: e.shiftKey ? 'prev' : 'next' };
            return { action: 'move', dir: e.shiftKey ? 'prev' : 'next' };
        }
        if (isPageShortcut(e)) return { action: 'swallow' };
        var arrow = arrowDirection(e, ctx);
        if (arrow) return { action: 'move', dir: arrow };
        return none;
    }

    /**
     * PT-08 (owner ruling R165, planner decisions PD-5): the Excel-like arrows. While the text box is EMPTY an arrow key moves
     * to the neighbouring cell and opens its editor, exactly where Tab / Shift+Tab / Enter / Shift+Enter would (the caller runs the
     * same mover): ArrowUp / ArrowDown = 'up' / 'down' (the same date in the previous / next row); ArrowRight / ArrowLeft = 'next' /
     * 'prev' (Tab / Shift+Tab) in a left-to-right page and the other way round in a right-to-left one - 'next' is the LATER date,
     * which is on the left there (PDR-16: the direction of the DATES is never mirrored, the key is).
     * null (the arrow is the text box's own: caret keys) when the box holds text - a saved note is text; during an IME composition
     * (the arrow picks the candidate: keyCode 229, isComposing, or the editor's own composition state); with Alt / Ctrl / Meta /
     * Shift held (Alt+Arrow is the page's period shortcut, Shift+Arrow selects); in the full-screen editor; and while a failure
     * notice or a conflict / recovery / tray panel is showing. The shared truth table is tests/js/helpers/arrow_rule_cases.js.
     */
    function arrowDirection(e, ctx) {
        var key = e.key;
        if (key !== 'ArrowUp' && key !== 'ArrowDown' && key !== 'ArrowLeft' && key !== 'ArrowRight') return null;
        if (!ctx || ctx.empty !== true || ctx.fullscreen || ctx.alert || ctx.panel) return null;
        if (composingKey(e, ctx)) return null;
        if (e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return null;
        if (key === 'ArrowDown') return 'down';
        if (key === 'ArrowUp') return 'up';
        var later = ctx.rtl ? key === 'ArrowLeft' : key === 'ArrowRight';
        return later ? 'next' : 'prev';
    }

    /**
     * Where Tab puts the focus among the editor's `count` controls (0 = the textarea, then its enabled buttons in order):
     * the next one, wrapping at both ends. current = -1 when the focus is on none of them. -1 when there is nothing.
     */
    function nextFocusIndex(current, count, backwards) {
        if (!(count > 0)) return -1;
        if (current < 0 || current >= count) return backwards ? count - 1 : 0;
        return (current + (backwards ? count - 1 : 1)) % count;
    }

    /**
     * Switches the editor's lockable buttons off (a save or a re-read of its opening is out) or on again. A button that
     * has the focus is never disabled under it: the focus goes to the textarea first (focusTextarea), so it stays inside
     * the editor. Returns true when it moved the focus.
     */
    function lockButtons(buttons, off, active, focusTextarea) {
        var rescued = false;
        for (var i = 0; i < buttons.length; i++) {
            if (off && buttons[i] === active) { focusTextarea(); rescued = true; }
            buttons[i].disabled = !!off;
        }
        return rescued;
    }

    /**
     * Where the focus goes when the editor closes: 'host' (its cell) only when the user ended the edit from inside the
     * editor — Escape, Enter at the column end, Save — and the focus was still inside it. Otherwise null: a press
     * somewhere else keeps the focus where that press put it (R124).
     */
    function focusAfterClose(reason, hadFocus) {
        return hadFocus && (reason === 'escape' || reason === 'end' || reason === 'commit') ? 'host' : null;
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
     * maxHeight = how tall the overlay may be from its top edge without leaving the visible area (the caller sets it as
     * the overlay's max block size; the overlay scrolls inside). An overlay taller than the visible grid (a conflict
     * panel, browser zoom, a low window) gets the viewport instead — size.viewport = { top, bottom } — so its buttons are
     * never off screen; it may then cover the grid's sticky head.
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
        var areaTop = clip.top, areaBottom = clip.bottom;
        if (height > clip.height && size.viewport) {
            areaTop = size.viewport.top + VIEWPORT_MARGIN;
            areaBottom = size.viewport.bottom - VIEWPORT_MARGIN;
        }
        var top = cell.top;
        if (top + height > areaBottom) top = areaBottom - height;
        if (top < areaTop) top = areaTop;
        var maxHeight = Math.max(0, areaBottom - top);

        var detached = cell.bottom <= clip.top || cell.top >= clip.bottom || cell.right <= clip.left || cell.left >= clip.right;
        return {
            left: Math.round(left), top: Math.round(top), width: Math.round(width), maxHeight: Math.floor(maxHeight),
            flipped: flipped, detached: detached
        };
    }

    /**
     * The box of the FULL-SCREEN editor (pure), in the coordinates of the layout viewport a fixed element is laid out in:
     * the visual viewport the user sees. vv = window.visualViewport ({ offsetLeft, offsetTop, width, height }) or null.
     * Why not `inset: 0` alone: a page that overflows sideways has a layout viewport wider than the screen (508 px on a 412 px
     * phone), and the stylesheet's box would then run past the screen's edge with Save / Cancel on it. The height follows the
     * on-screen keyboard. Null (no visual viewport, or a degenerate one) leaves the box to the stylesheet's `inset: 0`.
     */
    function fullscreenBox(vv) {
        if (!vv) return null;
        var width = Number(vv.width), height = Number(vv.height);
        if (!isFinite(width) || !isFinite(height) || width <= 0 || height <= 0) return null;
        var left = Number(vv.offsetLeft), top = Number(vv.offsetTop);
        return {
            left: Math.round(isFinite(left) ? left : 0),
            top: Math.round(isFinite(top) ? top : 0),
            width: Math.round(width),
            height: Math.round(height)
        };
    }

    // ---- small rules ---------------------------------------------------------------------------------------------------

    function counterState(length, max) {
        return { visible: length >= Math.floor(max * COUNTER_FROM), over: length > max, text: length + ' / ' + max };
    }

    /**
     * The server's normalisation of a text (Services/Annotations/AnnotationTextNormalizer.Normalize, which the save's
     * "no change" rule compares with): CRLF and CR -> LF, C0 controls removed except LF and TAB, then .NET's Trim().
     * It is the runtime's own mirror of that rule (calendar-annotations.js normalizeText, with its DOTNET_TRIM table) —
     * one copy in the repo. Used only to decide whether two texts are the same text; what the user typed is always
     * sent as typed.
     */
    var normalizeText = (function () {
        if (typeof module !== 'undefined' && module.exports && typeof window === 'undefined') return require('./calendar-annotations.js').normalizeText;
        return function (text) {
            // Looked up at call time. The runtime is always loaded before this script; without it texts are compared
            // as they are (more recovery offers, never fewer).
            var runtime = window.CalendarAnnotations;
            if (runtime && typeof runtime.normalizeText === 'function') return runtime.normalizeText(text);
            return text === null || text === undefined ? '' : String(text);
        };
    })();

    /** Puts a value in a string's {0} — as it is: `$&` and `$1` in a name are text, not replacement patterns. */
    function fmt(template, value) {
        var text = value === null || value === undefined ? '' : String(value);
        return String(template).replace('{0}', function () { return text; });
    }

    /**
     * The level the text is written on, for the editor's header (pure).
     * state: { hasTabs, tabName (null on the calendar level "All"), shared }; strings: { tab, calendar, sharedTab, sharedCalendar }.
     * An ordinary row: "This tab: Geo" / "Whole calendar", and nothing on a calendar without tabs (UI-03b). A SHARED row
     * (SH-01, PDR-10: another Shifts calendar draws the same shift; the server marks its row) always says where its text
     * lives — "only on this calendar" / "only on this tab (Geo)" — also where the calendar has no tabs.
     */
    function levelLabelOf(state, strings) {
        var onTab = state.tabName !== null && state.tabName !== undefined;
        if (state.shared) return onTab ? fmt(strings.sharedTab, state.tabName) : strings.sharedCalendar;
        if (!state.hasTabs) return '';
        return onTab ? fmt(strings.tab, state.tabName) : strings.calendar;
    }

    /**
     * What a chip's contextual indicator opens (pure; SH-02). A chip of a By Person row (`user-{id}`) links to the SLOT of its
     * shift type on the cell's date, a chip of a By Shift row (`shift-{id}`) to the DAY of the person on the chip, both on the
     * level the grid shows. Two chips of one slot therefore lead to the same anchor (the same key). chip = { shiftTypeId,
     * userId } as the DOM attributes read (strings). Null when there is nothing to open: a foreign row, a missing or
     * non-positive / non-numeric id (a note, chore or duty chip links nothing), no date, no scope.
     */
    function linkedAnchorOf(rowId, chip, date, scopeKey) {
        var id = String(rowId || '');
        var bySlot = id.indexOf('user-') === 0;
        if (!bySlot && id.indexOf('shift-') !== 0) return null;
        var raw = chip ? (bySlot ? chip.shiftTypeId : chip.userId) : null;
        if (raw === null || raw === undefined || !/^\d+$/.test(String(raw))) return null;
        var target = parseInt(raw, 10);
        if (!isFinite(target) || target <= 0 || !date || !scopeKey) return null;
        return { scope: scopeKey, kind: bySlot ? 'slot' : 'person', date: String(date), target: target };
    }

    /**
     * What an anchor opened from a chip's contextual indicator is called (pure; SH-02, FX-UI B1-F1 / B1-F2). The page the user is on has
     * no row for such an anchor (a slot is a row of the By Shift grid, a person's day of the By Person grid), so the row label cannot
     * name it; the chip it was opened from can: the name element of a By Person chip is its SHIFT, of a By Shift chip its PERSON.
     * chips = the chips of the cell the indicator sits in, as the DOM attributes read: [{ shiftTypeId, userId, name }] (strings; name =
     * the text of the chip's own name element, '' for a button that carries the ids but no name). A slot anchor is named by the first
     * named chip with its shift type, a person-day anchor by the first named chip with its user. '' when nothing names it.
     */
    function linkedNameOf(anchor, chips) {
        if (!anchor || !chips) return '';
        var key = anchor.kind === 'slot' ? 'shiftTypeId' : anchor.kind === 'person' ? 'userId' : null;
        if (!key) return '';
        var target = String(anchor.target);
        for (var i = 0; i < chips.length; i++) {
            if (chips[i] && chips[i].name && String(chips[i][key]) === target) return chips[i].name;
        }
        return '';
    }

    /**
     * "Edit merged": the user's text, then the stored one; a side that is empty or the same text (as the server compares
     * them) is not repeated.
     */
    function mergeTexts(mine, theirs) {
        mine = mine || '';
        theirs = theirs || '';
        var a = normalizeText(mine), b = normalizeText(theirs);
        if (!b || a === b) return mine;
        if (!a) return theirs;
        return mine + '\n' + theirs;
    }

    /**
     * What each live region of the editor shows, as one string per region: a region is rebuilt (and so announced) only
     * when its own string changes. A save going out or coming back (`saving`) is in none of them.
     */
    function renderSignatures(model) {
        var panel = model.panel;
        return {
            notices: JSON.stringify([!!model.viewOnly, !!model.busy, !!model.tooLong, !!model.changedElsewhere, !!model.otherTab, !!model.rowGone]),
            alert: JSON.stringify([model.failure || null]),
            panel: JSON.stringify(panel ? [panel.type, panel.id || 0, panel.server ? panel.server.version : 0,
                panel.draft ? panel.draft.savedAt : 0, !!panel.older, panel.type === 'pending' ? panel.text : null] : null)
        };
    }

    // What a click inside a cell may land on that is NOT the cell body: other controls, and the things other modules open
    // on a click — the legacy day-note chips and their panel (calendar-day-notes-panel.js), the legacy person-note chips
    // and badges and the assignment chips (calendar-assignment-details.js, which bails on a prevented click), the
    // contextual indicator. The editor neither opens on such a click nor prevents it.
    var CELL_BODY_IGNORE = ['button', 'a', 'input', 'select', 'textarea', 'label', '[data-assignment-id]',
        '.excel-calendar__assignment', '[data-legacy-note]', '.excel-calendar__day-notes', '.excel-calendar__day-note',
        '.cal-ctx-ind', '.cal-notes-marker'];

    /** True when a click on `target` is not an activation of the cell body (see above), or ends a text selection. */
    function ignoresCellClick(target, selection) {
        if (target && typeof target.closest === 'function' && target.closest(CELL_BODY_IGNORE.join(', '))) return true;
        return !!selection && selection.isCollapsed === false && String(selection.toString()).length > 0;
    }

    /**
     * Shows the grid's one shared pencil (R116) in a cell. o = { pencil, cell, anchor (CalendarAnnotations.anchorOf),
     * ownPencil (the cell has a pencil of its own), editorOnCell, focusHeld (the pencil has the keyboard focus),
     * expand (window.CalendarAnnotationExpand, looked up by the caller at call time) }.
     * Only in a writable cell inside the write window; a pencil that holds the keyboard focus is neither moved nor hidden.
     * Once it is in its cell the expand module names it (nameControl, when that module has it). Returns true when shown.
     */
    function placeSharedPencil(o) {
        if (!o || !o.pencil || !o.cell) return false;
        if (o.focusHeld) return false;
        if (!o.anchor || !o.anchor.writable || !o.anchor.inWriteWindow || o.ownPencil || o.editorOnCell) {
            o.pencil.hidden = true;
            return false;
        }
        o.cell.appendChild(o.pencil);                // the cell is its positioned box; CSS puts it in the cell's corner
        o.pencil.hidden = false;
        if (o.expand && typeof o.expand.nameControl === 'function') o.expand.nameControl(o.pencil, o.cell);
        return true;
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
     *   deps.drafts()   -> window.CalendarAnnotationDrafts | null   ({ tabId, save, remove, removeKey, newest, park, parkOwn })
     *                      (tests/js/freetext-contract.test.js checks every member used here against the real page objects)
     *   deps.view       the overlay:
     *       open(anchor, { text, viewOnly })   show the overlay over the anchor's cell with this text
     *       close(reason, anchor)              hide it. reason: 'move' | 'end' | 'escape' | 'outside' | 'commit' | 'close'
     *       getText() / setText(text) / setReadOnly(bool)
     *       render(model)                      notices, panel, unsaved mark (model: see modelOf)
     *       next(anchor, dir)                  the next writable anchor of the displayed grid, or null
     *       markFailed(anchor, on)             the "not saved" mark on the anchor's cells
     *       renderTray(entries)
     *       canAutoReopen()                    false while a dialog or sheet is open or the focus is in another field
     *       hint(kind)                         a toast: 'readOnly' | 'cannotOpen' | 'busy' | 'trayBlocks' | 'resolveFirst'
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

        function tooLong() {
            return !!s && !s.viewOnly && view.getText().length > max;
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
                panel: session.panel,                     // null | { type: 'conflict' | 'recovery' | 'tray' | 'pending', ... }
                length: text.length,
                max: max
            };
        }

        function render() {
            if (!s) return;
            var session = s;
            // The text box is read-only while a re-read is out and while a pending-text panel waits for the user's choice
            // (the view adds its own view-only rule). Derived here, from the state, so no path can leave it locked.
            safe(function () { view.setReadOnly(!!(session.viewOnly || session.busy || (session.panel && session.panel.type === 'pending'))); });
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

        // Anchors whose OFFERED, still undecided draft sits in this tab's own slot because it could not be parked (storage
        // full, or a store without park). While an anchor is here the editor neither writes nor clears that slot: what
        // the user types meanwhile is not drafted (the storage is full anyway), and the offered draft stays until
        // "Use draft" / "Discard draft", or until a later open can park it.
        var heldInOwnSlot = {};

        function writeDraft(session) {
            var store = drafts();
            if (!store || !session || session.viewOnly) return;
            if (heldInOwnSlot[session.key]) return;
            var text = view.getText();
            if (session.forcedDirty || text !== session.opening.text) store.save(session.key, text, session.opening.version);
            else store.remove(session.key);
        }

        /** Clears this tab's own draft slot of the anchor — never an offered draft the user has not decided on. */
        function dropDraft(key) {
            var store = drafts();
            if (store && !heldInOwnSlot[key]) store.remove(key);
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
                render();                                              // also puts the read-only state back (view.open reset it)
                return Promise.resolve(true);
            }

            if (s && !s.viewOnly && (sticky(s) || tooLong())) {
                // Something is unresolved in the open editor (a failed save, a conflict, a text over the limit): it is
                // not left for another anchor behind the user's back. They save, resolve or cancel it first.
                safe(function () { view.hint('resolveFirst'); });
                return Promise.resolve(false);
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
                if (viewOnly && typeof opts.pendingText === 'string' && opts.pendingText) {
                    // FX-6 (SH-03 review M2): the opener brought a suggestion to add (Quick Entry "Add day note") but this cell cannot be written by the
                    // caller (the page's marker was stale). A view-only editor would drop the suggestion without a word, so say why and answer false:
                    // the opener keeps what the user typed ("it did not open (it said why); the text stays here").
                    safe(function () { view.hint('readOnly'); });
                    return false;
                }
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
                    offerDraft(session);          // FIRST: it takes this tab's draft out of the slot applyPending writes
                    applyPending(opts);
                }
                render();
                safe(function () { if (typeof deps.onActivated === 'function') deps.onActivated(anchor); });
                return true;
            });
        }

        function applyPending(opts) {
            if (!s || s.viewOnly || typeof opts.pendingText !== 'string' || !opts.pendingText) return;
            if (opts.pendingMode === 'ask') { askPending(opts.pendingText); return; }
            var current = view.getText();
            var next = opts.pendingMode === 'replace' ? opts.pendingText : mergeTexts(current, opts.pendingText);
            view.setText(next);
            writeDraft(s);
        }

        /**
         * SH-03: the pending text of Quick Entry's "Add day note" - a suggestion, never an overwrite.
         *   - a newer suggestion while the panel is up replaces the panel's text (the saved text is untouched);
         *   - no words in the text box: the suggestion is prefilled (the editor is dirty; the user saves it);
         *   - the same words as the text box (as the server compares them): nothing to ask, nothing to do;
         *   - text the user has typed, or another panel (draft recovery, conflict) is showing: the suggestion is added
         *     below it, as the other modes do - nothing typed and no draft is replaced or hidden;
         *   - a clean editor with saved words: the "pending" panel - the saved text and the suggestion side by side, Append /
         *     Replace / Cancel. The text box is read-only until the user chooses and nothing is written.
         */
        function askPending(text) {
            var cur = s;
            var wanted = normalizeText(text);
            if (!wanted) return;
            if (cur.panel && cur.panel.type === 'pending') {
                cur.panel = { type: 'pending', text: text, stored: cur.panel.stored };
                return;
            }
            var current = view.getText();
            var have = normalizeText(current);
            if (!have) {
                view.setText(text);
                writeDraft(cur);
                return;
            }
            if (have === wanted && !isDirty()) return;
            if (isDirty() || cur.panel || cur.failure || cur.busy) {
                view.setText(mergeTexts(current, text));
                writeDraft(cur);
                return;
            }
            cur.panel = { type: 'pending', text: text, stored: cur.stored };
        }

        /** Append (the saved text, then the suggestion) or Replace (the suggestion alone). The user still saves; nothing is posted here. */
        function usePending(mode) {
            if (!s || s.busy || !s.panel || s.panel.type !== 'pending') return false;
            var text = s.panel.text;
            s.panel = null;
            view.setText(mode === 'replace' ? text : mergeTexts(view.getText(), text));
            writeDraft(s);
            render();
            return true;
        }
        function pendingAppend() { return usePending('append'); }
        function pendingReplace() { return usePending('replace'); }

        // Draft recovery: the newest draft of the anchor across tab ids is offered whenever it differs from what is
        // stored. It is never applied by itself: the panel shows the stored text beside it and the user chooses.
        function offerDraft(session) {
            var store = drafts();
            if (!store) return;
            delete heldInOwnSlot[session.key];
            var storedNow = normalizeText(session.opening.text);
            // This tab's own slot first, whatever is offered below: the draft offered may be ANOTHER tab's newer one,
            // and an older draft of this tab (the tab came back: Back, an unload prompt, a crash restore) would stay in
            // the slot this editor writes and clears. It is parked (and offered when it is the newest left), removed when
            // it is the stored text, and protected in place when it cannot be parked.
            if (typeof store.parkOwn === 'function') {
                var own = store.parkOwn(session.key);
                if (own && normalizeText(own.text) === storedNow) store.removeKey(own.storageKey);
                else if (own && !own.parked) heldInOwnSlot[session.key] = true;
            }
            var draft = null, drafted = null;
            for (var guardCount = 0; guardCount < 50; guardCount++) {
                draft = store.newest(session.key);
                if (!draft || typeof draft.text !== 'string') return;
                // Compared as the server compares (its "no change" rule): a draft that is the stored text but for a
                // trailing line break or outer spaces is nothing to recover — it is removed, and the next one is looked at.
                drafted = normalizeText(draft.text);
                if (drafted !== storedNow) break;
                store.removeKey(draft.storageKey);
                if (store.newest(session.key) && store.newest(session.key).storageKey === draft.storageKey) return;   // could not be removed
            }
            if (drafted === storedNow || drafted === normalizeText(view.getText())) return;
            // From here the draft is the user's to decide: only "Use draft" / "Discard draft" end it. A draft of this very
            // tab (a reload) sits in the slot this editor writes and clears while it works — typing, a clean close, a
            // re-read, pagehide — so it is parked under a key of its own first. "Close" (decide later) keeps it; it is
            // offered again at the next open.
            if (typeof store.park === 'function') {
                var parkedKey = store.park(draft.storageKey);
                if (parkedKey !== draft.storageKey) { draft.storageKey = parkedKey; draft.tabId = null; }
            }
            if (draft.tabId === store.tabId) heldInOwnSlot[session.key] = true;      // not parked: protected in place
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
                    if (text.length > max) {
                        // Every caller keeps an over-long editor open (close, outside, move, open). Should one ever get
                        // here, the text is not sent to be refused: it goes to the tray, visible and blocking.
                        tray.add(cur.anchor, text);
                        syncTray();
                    } else {
                        pending = cur.overwrite !== null ? cur.opening.save(text, { overwrite: cur.overwrite }) : cur.opening.save(text);
                    }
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
            // The editor's own save is out: a discard now could not stop it (it would be stored anyway, or come back as a
            // failure of a text the user had thrown away). Escape works again when the answer is in.
            if (cur.saving > 0) return Promise.resolve(false);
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
            if (tooLong()) { render(); return false; }
            release('outside');
            scheduleReopen();
            return true;
        }

        /** Saves a dirty text through the queue and closes. A text over the limit is not sent: the editor stays and says so. */
        function close() {
            if (!s) return null;
            if (tooLong()) { render(); return null; }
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
            if (cur.panel && cur.panel.type === 'pending') return Promise.resolve(false);   // Append / Replace / Cancel is a choice the user makes
            if (cur.viewOnly) {
                // Nothing to save: the key just goes on to the next cell (R136), or closes at the end of the grid.
                var onward = safe(function () { return view.next(cur.anchor, dir); }) || null;
                release(onward ? 'move' : 'end');
                if (!onward) return Promise.resolve(false);
                var viewToken = ++openToken;
                return readAndShow(onward, anchorKey(onward), {}, viewToken, false);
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
            if (cur.panel && cur.panel.type === 'pending') return Promise.resolve(false);   // ... and so is leaving the panel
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
                    // Not reachable in practice (review L-M8): clearFailure ran before this read and the editor holds the
                    // anchor, so no save of it can fail in between. Kept as the no-loss answer should it ever happen: the
                    // unsaved text is shown as unsaved (the old conflict panel stays until the next save replaces it).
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
            // Onto typed or unsaved text the draft is added below, as the tray's "Use this text" does: never instead of it.
            var text = isDirty() ? mergeTexts(view.getText(), draft.text) : draft.text;
            view.setText(text);
            s.forcedDirty = true;
            s.mustConfirm = true;
            s.panel = null;
            var store = drafts();
            if (store) {
                var offeredOwnSlot = draft.tabId === store.tabId;       // the offered draft itself sits (unparked) in the slot
                if (offeredOwnSlot) delete heldInOwnSlot[s.key];
                // The text is in the editor; its copy in the store moves to the editor's own slot. The offered draft goes
                // only once that write succeeded — with the storage full it stays until the save lands (then it equals
                // the stored text and the next open removes it). A slot that still protects ANOTHER undecided draft of
                // this tab is not written: the offered draft then stays as the stored copy of this text.
                var written = !heldInOwnSlot[s.key] && store.save(s.key, text, s.opening.version);
                if (written && !offeredOwnSlot) store.removeKey(draft.storageKey);
            }
            render();
            return true;
        }

        function discardRecovery() {
            if (!s || !s.panel || s.panel.type !== 'recovery') return false;
            var store = drafts();
            if (store) {
                if (s.panel.draft.tabId === store.tabId) delete heldInOwnSlot[s.key];   // the slot held THIS draft
                store.removeKey(s.panel.draft.storageKey);
            }
            s.panel = null;
            render();
            showCurrent(s);
            return true;
        }

        /**
         * A recovery / tray panel that declined a refresh (onRemoteChange) has closed without the user taking its text:
         * the clean editor still shows the text from before that refresh. It reads again, so the user sees the current
         * one. A dirty editor keeps its base and the notice — its next save must conflict.
         * The read is readCell({ discard: true }) without clearFailure (§15 limit 2 asks for clearFailure before a
         * DISCARDING read): here nothing is discarded — the editor is clean, so it has no standing failure; were there
         * one, the read returns it as `unsaved` and it is shown as unsaved. settleClean's dropDraft removes only this
         * tab's own slot, which a clean editor does not use; an offered draft is parked (offerDraft) and stays.
         */
        function showCurrent(cur) {
            if (!cur || cur !== s || cur.viewOnly || cur.busy || cur.panel || !cur.changedElsewhere || isDirty()) return false;
            reread(cur);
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

        /**
         * The explicit choice: the tray text goes into the textarea. Nothing is saved yet. It replaces a clean text (the
         * stored one, shown beside it in the panel); onto typed or unsaved text it is added below — never instead of it.
         */
        function useTray() {
            if (!s || !s.panel || s.panel.type !== 'tray') return false;
            var entry = tray.get(s.panel.id);
            s.panel = null;
            if (entry) {
                view.setText(isDirty() ? mergeTexts(view.getText(), entry.text) : entry.text);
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
            showCurrent(s);
            return true;
        }

        function discardTray(id) {
            var removed = tray.remove(id);
            var closed = !!s && !!s.panel && s.panel.type === 'tray' && s.panel.id === id;
            if (closed) s.panel = null;
            syncTray();
            render();
            if (closed) showCurrent(s);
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
            if (s.panel && (s.panel.type === 'recovery' || s.panel.type === 'tray' || s.panel.type === 'pending')) {
                // The panel shows "Saved now" beside the draft / tray / suggested text, and the user is choosing against THAT text.
                // Adopting the newer one underneath would let "Use draft" overwrite a text they never saw. The opening
                // keeps its base: their choice then saves into a 409 and the conflict panel shows both texts.
                s.changedElsewhere = true;
                render();
                return;
            }
            if (s.opening.adopt(state, { text: view.getText() })) {
                view.setText(s.opening.text);
                s.stored = { text: s.opening.text, by: null, at: null };
                s.changedElsewhere = false;       // the text shown IS the current one again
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
            var runtime = api();
            // A newer text of this anchor is still queued behind the save that landed: its draft stays until IT is stored.
            if (typeof runtime.isSaving === 'function' && runtime.isSaving(anchor)) return;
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

        /** Writes the draft now (the page is being hidden or left: the debounce may never fire). */
        function flushDraft() {
            cancelDraftTimer();
            if (s) writeDraft(s);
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
            pendingAppend: pendingAppend,
            pendingReplace: pendingReplace,
            onInput: onInput,
            flushDraft: flushDraft,
            setComposing: setComposing,
            isComposing: function () { return !!s && s.composing; },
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
        lockButtons: lockButtons,
        focusAfterClose: focusAfterClose,
        nextFocusIndex: nextFocusIndex,
        normalizeText: normalizeText,
        fmt: fmt,
        levelLabelOf: levelLabelOf,
        linkedAnchorOf: linkedAnchorOf,
        linkedNameOf: linkedNameOf,
        renderSignatures: renderSignatures,
        CELL_BODY_IGNORE: CELL_BODY_IGNORE,
        ignoresCellClick: ignoresCellClick,
        placeSharedPencil: placeSharedPencil,
        gridKeyAction: gridKeyAction,
        isPageShortcut: isPageShortcut,
        nextAnchor: nextAnchor,
        placeOverlay: placeOverlay,
        fullscreenBox: fullscreenBox,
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

    // =================================================================================================================
    // 2. Browser wiring (only with the switch on: <html data-calendar-modes="on">)
    // =================================================================================================================

    if (document.documentElement.getAttribute('data-calendar-modes') !== 'on' || window.CalendarFreeTextEditor) return;

    function annotations() { return window.CalendarAnnotations; }
    function editGuard() { return window.CalendarEditGuard; }

    // calendar-annotations.js is linked before this file; without the protocol there is nothing to build an editor on.
    if (!annotations() || typeof annotations().readCell !== 'function' || !editGuard()) return;

    var CELL_SELECTOR = 'td.excel-calendar__cell[data-date]';
    var HEADER_SELECTOR = 'th.excel-calendar__header-day[data-date]';
    var HOST_SELECTOR = CELL_SELECTOR + ', ' + HEADER_SELECTOR;
    var GRID_SELECTOR = '.excel-calendar[data-annotations-enabled]';
    // In-grid action targets (+, the day-notes trigger, chip x, the note marker) and the Draft buttons: each is replayed
    // after the whole save queue has settled. Links belong to the navigation guard, so every target has one owner.
    var ACTION_SELECTOR = '.excel-calendar__add-btn, .excel-calendar__day-notes-trigger, .excel-calendar__remove-btn, '
        + '.excel-calendar__trainee-remove-btn, .cal-notes-marker, #enterDraftBtn, #commitDraftBtn, #discardDraftBtn';
    var ACTION_CLASSES = ['excel-calendar__add-btn', 'excel-calendar__day-notes-trigger', 'excel-calendar__remove-btn',
        'excel-calendar__trainee-remove-btn', 'cal-notes-marker'];
    var OWN_SELECTOR = '.cal-ft-editor, .cal-ft-tray';
    // .cal-clash / .cal-clash-backdrop: the Draft commit's clash dialog (UI-06) opens over a clean, still open editor.
    var DIALOG_SELECTOR = '.modal, .modal-backdrop, .toast, .toast-container, .cal-clash, .cal-clash-backdrop';
    var NAV_FUNCTIONS = ['updateCalendarFilters', 'navigateToDate'];

    function warn(message, err) {
        if (window.Logger && typeof window.Logger.warn === 'function') window.Logger.warn('CalendarFreeTextEditor', message, err);
    }

    function t(key, fallback) {
        var L = window.AppLocalizer || {};
        return typeof L[key] === 'string' && L[key] ? L[key] : fallback;
    }

    function el(tag, className, text) {
        var node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = text;
        return node;
    }

    function button(className, label, action, id) {
        var b = el('button', className, label);
        b.type = 'button';
        b.setAttribute('data-ft-action', action);
        if (id !== undefined) b.setAttribute('data-ft-id', String(id));
        return b;
    }

    function closestOf(target, selector) {
        return target && typeof target.closest === 'function' ? target.closest(selector) : null;
    }

    function isTyping(target) {
        if (!target || !target.tagName) return false;
        return target.tagName === 'TEXTAREA' || target.tagName === 'INPUT' || target.isContentEditable === true;
    }

    function isRtl(node) {
        var dir = node && window.getComputedStyle ? window.getComputedStyle(node).direction : '';
        return dir === 'rtl' || (!dir && (document.documentElement.getAttribute('dir') || '').toLowerCase() === 'rtl');
    }

    function gridRoot() {
        return document.querySelector(GRID_SELECTOR);
    }

    function attrValue(value) {
        return String(value).replace(/["\\]/g, '\\$&');
    }

    /** Every cell that shows the anchor (mirrored rows), the date header for a header anchor. */
    function cellsOf(anchor) {
        var root = gridRoot();
        if (!root || !anchor || !/^\d{4}-\d{2}-\d{2}$/.test(String(anchor.date))) return [];
        if (anchor.kind === 'header') {
            return Array.prototype.slice.call(root.querySelectorAll('th.excel-calendar__header-day[data-date="' + anchor.date + '"]'));
        }
        var cells = [];
        var rows = root.querySelectorAll('tr[data-anchor-kind="' + attrValue(anchor.kind) + '"][data-anchor-target="' + attrValue(anchor.target) + '"]');
        for (var i = 0; i < rows.length; i++) {
            var cell = rows[i].querySelector('td[data-date="' + anchor.date + '"]');
            if (cell) cells.push(cell);
        }
        return cells;
    }

    function rowIdOf(cell) {
        var row = closestOf(cell, 'tr[data-row-id]');
        return row ? row.getAttribute('data-row-id') : null;
    }

    /** The cell the overlay sits over: the row the user activated when it is still there, else any cell of the anchor. */
    function findCell(anchor, rowId) {
        var cells = cellsOf(anchor);
        for (var i = 0; i < cells.length; i++) {
            if (rowId && rowIdOf(cells[i]) === rowId) return cells[i];
        }
        return cells.length ? cells[0] : null;
    }

    function textOf(node) {
        return node ? String(node.textContent || '').replace(/\s+/g, ' ').trim() : '';
    }

    /** The chips of a cell as linkedNameOf reads them: the ids the server wrote on each, and the text of its own name element. */
    function chipsOf(host) {
        var found = host && typeof host.querySelectorAll === 'function' ? host.querySelectorAll('[data-assignment-id]') : [];
        var chips = [];
        for (var i = 0; i < found.length; i++) {
            chips.push({
                shiftTypeId: found[i].getAttribute('data-shift-type-id'),
                userId: found[i].getAttribute('data-user-id'),
                name: textOf(found[i].querySelector('.excel-calendar__assignment-name'))
            });
        }
        return chips;
    }

    /**
     * "Row, date" of an anchor for labels (the tray, the editor's accessible name). An anchor opened from a chip's indicator has no row
     * on this page (SH-02): it is named by the shift / person of the chip it was opened from (anchor.cell is the chip's cell).
     */
    function describe(anchor, cell) {
        cell = cell && cell.isConnected ? cell : findCell(anchor, null);
        var parts = [];
        var row = closestOf(cell, 'tr');
        var name = row ? row.querySelector('.excel-calendar__row-label-name') : null;
        if (name) {
            parts.push(textOf(name));
        } else if (anchor && anchor.cell && anchor.cell.isConnected) {
            var linked = linkedNameOf(anchor, chipsOf(anchor.cell));
            if (linked) parts.push(linked);
        }
        var root = gridRoot();
        var header = root && anchor ? root.querySelector('th.excel-calendar__header-day[data-date="' + attrValue(anchor.date) + '"]') : null;
        var date = header ? (textOf(header.querySelector('.excel-calendar__day-name')) + ' ' + textOf(header.querySelector('.excel-calendar__day-date'))).trim() : '';
        parts.push(date || (anchor ? String(anchor.date) : ''));
        return parts.filter(function (p) { return !!p; }).join(', ');
    }

    /**
     * The level the text is written on: "This tab: Geo" / "Whole calendar" (only where the calendar has tabs); on a row that
     * another Shifts calendar draws too (SH-01: the server's data-annot-shared on the row) "only on this calendar / this tab".
     * cell: the cell the editor sits on (null for an anchor opened from a chip, or a date header: never a shared row).
     */
    function levelLabel(cell) {
        var view = annotations().view ? annotations().view() : null;
        var row = closestOf(cell, 'tr[data-row-id]');
        return levelLabelOf({
            hasTabs: !!document.querySelector('.cal-tab'),
            tabName: view && view.tabId ? textOf(document.querySelector('.cal-tab.cal-tab--active')) : null,
            shared: !!row && row.hasAttribute('data-annot-shared')
        }, {
            tab: t('FreeText_Level_Tab', 'This tab: {0}'),
            calendar: t('FreeText_Level_Calendar', 'Whole calendar'),
            sharedTab: t('FreeText_Level_SharedTab', 'Shared shift: this text is only on this tab ({0})'),
            sharedCalendar: t('FreeText_Level_SharedCalendar', 'Shared shift: this text is only on this calendar')
        });
    }

    function wantsFullscreen() {
        if (typeof window.matchMedia !== 'function') return false;
        return window.matchMedia('(max-width: 640px)').matches || !window.matchMedia('(any-pointer: fine)').matches;
    }

    // ---- the overlay -------------------------------------------------------------------------------------------------

    var overlay = null, whereEl, levelEl, draftEl, unsavedEl, counterEl, noticesEl, alertEl, textarea, panelEl, actionsEl;
    var pendingAppendEl = null;                    // SH-03: the pending panel's Append button (it takes the focus when the panel appears)
    var trayEl = null;
    var shown = null;             // { anchor, cell, rowId, viewOnly, cellFixed } while the overlay is open
    var fullscreen = false;
    var draftLabelOn = false;
    var rendered = { notices: '', alert: '', panel: '' };
    var positionQueued = false;
    var resizeObserver = null;
    var activatedListeners = [];
    var controller = null;

    function ensureOverlay() {
        if (overlay) return;
        overlay = el('div', 'cal-ft-editor');
        overlay.setAttribute('role', 'dialog');
        overlay.hidden = true;

        var head = el('div', 'cal-ft-editor__head');
        whereEl = el('span', 'cal-ft-editor__where');
        levelEl = el('span', 'cal-ft-editor__level');
        draftEl = el('span', 'cal-ft-editor__draft', t('FreeText_DraftLabel', 'draft'));
        draftEl.hidden = true;
        unsavedEl = el('span', 'cal-ft-editor__unsaved', t('FreeText_Unsaved', 'Not saved'));
        unsavedEl.hidden = true;
        counterEl = el('span', 'cal-ft-editor__counter');
        counterEl.hidden = true;             // no live region: a counter that speaks on every keystroke is noise; the
                                             // "longer than 1000 characters" notice below is what gets announced
        head.appendChild(whereEl);
        head.appendChild(levelEl);
        head.appendChild(draftEl);
        head.appendChild(unsavedEl);
        head.appendChild(counterEl);

        noticesEl = el('div', 'cal-ft-editor__notices');
        noticesEl.setAttribute('role', 'status');
        noticesEl.setAttribute('aria-live', 'polite');

        // A failed save and the conflict / recovery / tray panel are announced at once, and once: each is its own alert
        // region, rebuilt only when what it shows changes (renderSignatures) — the focus stays in the textarea meanwhile.
        alertEl = el('div', 'cal-ft-editor__alert');
        alertEl.setAttribute('role', 'alert');
        alertEl.hidden = true;

        textarea = el('textarea', 'cal-ft-editor__input');
        textarea.setAttribute('dir', 'auto');
        textarea.setAttribute('maxlength', String(MAX_LENGTH));
        textarea.setAttribute('rows', '2');
        textarea.setAttribute('aria-label', t('FreeText_Editor_Label', 'Free text'));

        panelEl = el('div', 'cal-ft-editor__panel');
        panelEl.setAttribute('role', 'alert');
        panelEl.hidden = true;

        actionsEl = el('div', 'cal-ft-editor__actions');
        actionsEl.appendChild(lockable(button('cal-ft-editor__btn cal-ft-editor__btn--primary cal-ft-editor__save', t('Save', 'Save'), 'commit')));
        actionsEl.appendChild(button('cal-ft-editor__btn cal-ft-editor__cancel', t('Cancel', 'Cancel'), 'escape'));

        overlay.appendChild(head);
        overlay.appendChild(noticesEl);
        overlay.appendChild(alertEl);
        overlay.appendChild(textarea);
        overlay.appendChild(panelEl);
        overlay.appendChild(actionsEl);
        document.body.appendChild(overlay);

        textarea.addEventListener('input', function () { autoGrow(); controller.onInput(); });
        textarea.addEventListener('compositionstart', function () { controller.setComposing(true); });
        textarea.addEventListener('compositionend', function () { controller.setComposing(false); });
        textarea.addEventListener('keydown', onEditorKeydown);
        overlay.addEventListener('keydown', function (e) {
            if (e.target === textarea) return;                  // the textarea has its own handler
            // A held Enter acts once: the repeat of the key that opened the editor (Quick Entry) must not press the focused
            // Append / Save / Replace button (a button is pressed by Enter on keydown).
            if (e.key === 'Enter' && e.repeat) { e.preventDefault(); e.stopPropagation(); return; }
            // Escape on a button of the overlay: the editor is the top-most layer here.
            if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); controller.escape().then(refocus); return; }
            // Tab on a button: on through the editor's controls and round again (never out to the page behind it).
            if (e.key === 'Tab' && !e.ctrlKey && !e.metaKey && !e.altKey) { e.preventDefault(); e.stopPropagation(); focusStep(e.shiftKey); }
        });
        overlay.addEventListener('click', onOwnClick);
    }

    function ensureTray() {
        if (trayEl) return;
        trayEl = el('div', 'cal-ft-tray');
        trayEl.setAttribute('role', 'region');
        trayEl.setAttribute('aria-label', t('FreeText_Tray_Title', 'Texts that were not saved'));
        trayEl.hidden = true;
        trayEl.addEventListener('click', onOwnClick);
        document.body.appendChild(trayEl);
    }

    function autoGrow() {
        if (!textarea || fullscreen) return;
        textarea.style.height = 'auto';
        textarea.style.height = Math.min(textarea.scrollHeight + 2, 240) + 'px';
        queuePosition();
    }

    /** The editor's own controls in Tab order: the textarea, then every button that can be pressed now. */
    function focusables() {
        var list = [textarea];
        var buttons = overlay.querySelectorAll('button');
        for (var i = 0; i < buttons.length; i++) {
            if (!buttons[i].disabled && buttons[i].getClientRects().length > 0) list.push(buttons[i]);
        }
        return list;
    }

    function focusStep(backwards) {
        var list = focusables();
        var next = nextFocusIndex(list.indexOf(document.activeElement), list.length, backwards);
        if (next >= 0) list[next].focus({ preventScroll: false });
    }

    function refocus() {
        if (shown && textarea && document.activeElement !== textarea && !closestOf(document.activeElement, DIALOG_SELECTOR)) {
            textarea.focus({ preventScroll: true });
        }
    }

    function rectOf(box) {
        return { left: box.left, top: box.top, right: box.right, bottom: box.bottom, width: box.right - box.left, height: box.bottom - box.top };
    }

    /** The visible part of the grid in viewport coordinates: below the sticky head, beside the sticky row labels. */
    function visibleGrid(root, header, rtl) {
        var view = { left: 0, top: 0, right: window.innerWidth, bottom: window.innerHeight };
        if (!root) return rectOf(view);
        var r = root.getBoundingClientRect();
        var clip = {
            left: Math.max(r.left, view.left), top: Math.max(r.top, view.top),
            right: Math.min(r.right, view.right), bottom: Math.min(r.bottom, view.bottom)
        };
        if (!header) {
            var thead = root.querySelector('thead');
            if (thead) clip.top = Math.max(clip.top, Math.min(thead.getBoundingClientRect().bottom, clip.bottom));
            // The sticky label column: the first label that is displayed (a hidden first row has an empty box), else the
            // head's corner cell.
            var labels = root.querySelectorAll('tbody .excel-calendar__row-label');
            var label = null;
            for (var i = 0; i < labels.length && !label; i++) {
                var box = labels[i].getBoundingClientRect();
                if (box.width > 0 && box.height > 0) label = labels[i];
            }
            if (!label) label = root.querySelector('thead tr > :first-child');
            if (label) {
                var l = label.getBoundingClientRect();
                if (rtl) clip.right = Math.min(clip.right, Math.max(l.left, clip.left));
                else clip.left = Math.max(clip.left, Math.min(l.right, clip.right));
            }
        }
        if (clip.right - clip.left < 40 || clip.bottom - clip.top < 40) return rectOf(view);   // the grid is off screen
        return rectOf(clip);
    }

    function position() {
        positionQueued = false;
        if (!shown || !overlay || overlay.hidden) return;
        if (fullscreen) {
            // The editor takes the VISUAL viewport (the screen), in both directions. Its box is laid out in the layout viewport,
            // which can be wider than the screen (a page that overflows sideways: 508 px on a 412 px phone), so `inset: 0` alone
            // would put Save / Cancel beyond the screen's edge. The on-screen keyboard shrinks the visual viewport's height: the
            // editor (and its Save / Cancel) stays above it. `right: auto` lets the width decide in a right-to-left page too.
            var box = fullscreenBox(window.visualViewport);
            overlay.style.left = box ? box.left + 'px' : '';
            overlay.style.right = box ? 'auto' : '';
            overlay.style.width = box ? box.width + 'px' : '';
            overlay.style.top = box ? box.top + 'px' : '';
            overlay.style.height = box ? box.height + 'px' : '';
            overlay.style.maxHeight = '';
            return;
        }
        overlay.style.right = '';
        overlay.style.height = '';
        var cell = shown.cell;
        if (!cell || !cell.isConnected) {
            cell = shown.cellFixed ? null : findCell(shown.anchor, shown.rowId);
            shown.cell = cell;
            observe();
        }
        controller.setRowGone(!cell);
        if (!cell) return;                      // "row no longer displayed": the overlay stays where it was
        var root = closestOf(cell, '.excel-calendar');
        var rtl = isRtl(root || document.body);
        overlay.style.maxHeight = '';                 // measured at its natural height, then capped to what is visible
        var place = placeOverlay(cell.getBoundingClientRect(), visibleGrid(root, shown.anchor.kind === 'header', rtl),
            { minWidth: MIN_WIDTH, height: overlay.offsetHeight, viewport: { top: 0, bottom: window.innerHeight } }, rtl);
        overlay.style.left = place.left + 'px';
        overlay.style.top = place.top + 'px';
        overlay.style.width = place.width + 'px';
        // Never taller than the room below its top edge: a tall conflict panel scrolls inside the overlay and Save /
        // Cancel stay on screen (zoom, a low window).
        overlay.style.maxHeight = place.maxHeight + 'px';
        overlay.classList.toggle('cal-ft-editor--flipped', place.flipped);
        overlay.classList.toggle('cal-ft-editor--detached', place.detached);
    }

    function queuePosition() {
        if (positionQueued || !shown) return;
        positionQueued = true;
        if (typeof window.requestAnimationFrame === 'function') window.requestAnimationFrame(position);
        else window.setTimeout(position, 16);
    }

    function observe() {
        if (resizeObserver) { resizeObserver.disconnect(); resizeObserver = null; }
        if (!shown || typeof window.ResizeObserver !== 'function') return;
        resizeObserver = new window.ResizeObserver(queuePosition);
        if (shown.cell) resizeObserver.observe(shown.cell);
        var root = closestOf(shown.cell, '.excel-calendar') || gridRoot();
        var thead = root ? root.querySelector('thead') : null;
        if (thead) resizeObserver.observe(thead);
    }

    // ---- rendering ---------------------------------------------------------------------------------------------------

    var FAILURE_TEXT = {
        switchedOff: ['FreeText_SwitchedOff', 'Notes are switched off, or this calendar is no longer available to you. Copy your text so it is not lost.'],
        forbidden: ['FreeText_Forbidden', 'You no longer have permission to write here. Copy your text so it is not lost.'],
        invalid: ['FreeText_Invalid', 'This text cannot be saved here. Copy your text so it is not lost.'],
        unknown: ['FreeText_SaveUnknown', 'The connection failed, so the text may or may not have been saved. It is kept here: try again.'],
        failed: ['FreeText_SaveFailed', 'The text was not saved. It is kept here: try again.']
    };

    function notice(kind, text) {
        var row = el('div', 'cal-ft-editor__notice cal-ft-editor__notice--' + kind);
        row.appendChild(el('span', 'cal-ft-editor__notice-text', text));
        return row;
    }

    function formatTime(value) {
        var date = typeof value === 'number' ? new Date(value) : new Date(String(value));
        if (isNaN(date.getTime())) return '';
        try { return date.toLocaleString(document.documentElement.lang || undefined); } catch (e) { return date.toLocaleString(); }
    }

    function quoted(label, text, by, at) {
        var box = el('div', 'cal-ft-editor__quote');
        var meta = label;
        if (by) meta += ' \u00b7 ' + by;
        var when = at ? formatTime(at) : '';
        if (when) meta += ' \u00b7 ' + when;
        box.appendChild(el('span', 'cal-ft-editor__quote-label', meta));
        var body = el('p', 'cal-ft-editor__quote-text', text || t('FreeText_Empty', '(empty)'));
        body.setAttribute('dir', 'auto');
        box.appendChild(body);
        return box;
    }

    function lockable(b) {
        b.setAttribute('data-ft-lock', '');          // disabled while a save or a re-read of this editor is out
        return b;
    }

    function renderAlert(model) {
        alertEl.textContent = '';
        alertEl.hidden = !model.failure;
        if (!model.failure) return;
        var pair = FAILURE_TEXT[model.failure] || FAILURE_TEXT.failed;
        var row = notice('error', t(pair[0], pair[1]));
        row.appendChild(lockable(button('cal-ft-editor__btn', t('FreeText_Retry', 'Try again'), 'retry')));
        row.appendChild(button('cal-ft-editor__btn', t('FreeText_Copy', 'Copy text'), 'copy'));
        alertEl.appendChild(row);
    }

    function renderNotices(model) {
        noticesEl.textContent = '';
        if (model.viewOnly) noticesEl.appendChild(notice('info', t('FreeText_ReadOnly', 'You can read this text but not change it.')));
        if (model.busy) noticesEl.appendChild(notice('info', t('FreeText_Loading', 'Loading the saved text...')));
        if (model.tooLong) {
            noticesEl.appendChild(notice('error', fmt(t('FreeText_TooLong', 'The text is longer than {0} characters. Shorten it to save.'), model.max)));
        }
        if (model.changedElsewhere) {
            noticesEl.appendChild(notice('warning', t('FreeText_ChangedElsewhere', 'Someone else changed this text. When you save, you will see both versions.')));
        }
        if (model.otherTab) noticesEl.appendChild(notice('warning', t('FreeText_OtherTab', 'This text is being edited in another tab.')));
        if (model.rowGone) noticesEl.appendChild(notice('warning', t('FreeText_RowGone', 'This row is no longer displayed. You can still save or cancel.')));
        noticesEl.hidden = !noticesEl.firstChild;
    }

    function renderPanel(model) {
        panelEl.textContent = '';
        var panel = model.panel;
        panelEl.hidden = !panel;
        if (!panel) return;
        var buttons = el('div', 'cal-ft-editor__panel-actions');
        if (panel.type === 'conflict') {
            var who = panel.server.updatedByName || t('FreeText_Conflict_Someone', 'someone else');
            panelEl.appendChild(el('p', 'cal-ft-editor__panel-title', fmt(t('FreeText_Conflict_Title', 'This text was changed by {0}. Your text is above.'), who)));
            panelEl.appendChild(quoted(t('FreeText_Conflict_Theirs', 'Their text'), panel.server.text, null, panel.server.updatedAt));
            buttons.appendChild(lockable(button('cal-ft-editor__btn cal-ft-editor__btn--primary', t('FreeText_KeepMine', 'Keep mine'), 'keepMine')));
            buttons.appendChild(lockable(button('cal-ft-editor__btn', t('FreeText_UseTheirs', 'Use theirs'), 'useTheirs')));
            buttons.appendChild(lockable(button('cal-ft-editor__btn', t('FreeText_EditMerged', 'Edit merged'), 'editMerged')));
        } else if (panel.type === 'recovery') {
            panelEl.appendChild(el('p', 'cal-ft-editor__panel-title', panel.older
                ? t('FreeText_Recovery_Older', 'An unsaved draft of this text was found. It is older than the saved text.')
                : t('FreeText_Recovery_Offer', 'An unsaved draft of this text was found.')));
            panelEl.appendChild(quoted(t('FreeText_Recovery_Draft', 'Draft'), panel.draft.text, null, panel.draft.savedAt));
            panelEl.appendChild(quoted(t('FreeText_StoredNow', 'Saved now'), panel.stored.text, panel.stored.by, panel.stored.at));
            buttons.appendChild(button('cal-ft-editor__btn cal-ft-editor__btn--primary', t('FreeText_Recovery_Use', 'Use draft'), 'useRecovery'));
            buttons.appendChild(button('cal-ft-editor__btn', t('FreeText_Recovery_Discard', 'Discard draft'), 'discardRecovery'));
            buttons.appendChild(button('cal-ft-editor__btn', t('Close', 'Close'), 'closePanel'));
        } else if (panel.type === 'tray') {
            panelEl.appendChild(el('p', 'cal-ft-editor__panel-title', t('FreeText_Tray_Compare', 'This text was not saved. Compare it with what is saved now before you use it.')));
            panelEl.appendChild(quoted(t('FreeText_Tray_Text', 'Text that was not saved'), panel.text, null, null));
            panelEl.appendChild(quoted(t('FreeText_StoredNow', 'Saved now'), panel.stored.text, panel.stored.by, panel.stored.at));
            buttons.appendChild(button('cal-ft-editor__btn cal-ft-editor__btn--primary', t('FreeText_Tray_Use', 'Use this text'), 'useTray'));
            buttons.appendChild(button('cal-ft-editor__btn', t('FreeText_Tray_Discard', 'Discard'), 'discardTray', panel.id));
            buttons.appendChild(button('cal-ft-editor__btn', t('Close', 'Close'), 'closePanel'));
        } else if (panel.type === 'pending') {
            // SH-03: the saved text and the suggested addition, apart; nothing is written or typed until a button is pressed.
            panelEl.appendChild(el('p', 'cal-ft-editor__panel-title', t('FreeText_Pending_Title', 'There is already text here. Nothing changes until you choose.')));
            panelEl.appendChild(quoted(t('FreeText_StoredNow', 'Saved now'), panel.stored.text, panel.stored.by, panel.stored.at));
            panelEl.appendChild(quoted(t('FreeText_Pending_Addition', 'Suggested addition'), panel.text, null, null));
            pendingAppendEl = button('cal-ft-editor__btn cal-ft-editor__btn--primary', t('FreeText_Pending_Append', 'Append'), 'pendingAppend');
            buttons.appendChild(pendingAppendEl);
            buttons.appendChild(button('cal-ft-editor__btn', t('FreeText_Pending_Replace', 'Replace'), 'pendingReplace'));
            buttons.appendChild(button('cal-ft-editor__btn', t('Cancel', 'Cancel'), 'escape'));
        }
        panelEl.appendChild(buttons);
    }

    function renderOverlay(model) {
        if (!overlay) return;
        unsavedEl.hidden = !model.unsaved;
        overlay.classList.toggle('cal-ft-editor--unsaved', !!model.unsaved);
        draftEl.hidden = !draftLabelOn;
        var counter = counterState(model.length, model.max);
        counterEl.hidden = !counter.visible;
        counterEl.textContent = counter.text;
        counterEl.classList.toggle('cal-ft-editor__counter--over', counter.over);
        var save = actionsEl.querySelector('.cal-ft-editor__save');
        if (save) save.hidden = model.viewOnly;       // switched off with the other lockable buttons, below
        var cancel = actionsEl.querySelector('.cal-ft-editor__cancel');
        if (cancel) cancel.textContent = model.viewOnly ? t('Close', 'Close') : t('Cancel', 'Cancel');
        var pendingPanel = !!(model.panel && model.panel.type === 'pending');
        actionsEl.hidden = pendingPanel;              // the panel has its own Cancel; Save has nothing to save yet

        // Each region is rebuilt only when what IT shows changes: typing or a save going out must not replace a focused
        // button, and an alert region that is rebuilt is announced again.
        var signature = renderSignatures(model);
        var lostFocus = false, panelDrawn = false;
        function rebuild(name, region, draw) {
            if (signature[name] === rendered[name]) return;
            rendered[name] = signature[name];
            if (region.contains(document.activeElement)) lostFocus = true;
            if (name === 'panel') panelDrawn = true;
            draw(model);
        }
        rebuild('notices', noticesEl, renderNotices);
        rebuild('alert', alertEl, renderAlert);
        rebuild('panel', panelEl, renderPanel);
        if (lostFocus) textarea.focus({ preventScroll: true });
        // SH-03: the choice is the next thing to do - the focus goes to Append once, when the panel appears (the text box is read-only).
        if (panelDrawn && pendingPanel && pendingAppendEl && pendingAppendEl.isConnected) pendingAppendEl.focus({ preventScroll: true });

        // The buttons that act on the editor's opening are dead while its save or re-read is out (§15 item 6) — switched
        // in place, without rebuilding their region.
        lockButtons(overlay.querySelectorAll('[data-ft-lock]'), !!(model.saving || model.busy), document.activeElement,
            function () { textarea.focus({ preventScroll: true }); });
        queuePosition();
    }

    function renderTray(entries) {
        ensureTray();
        trayEl.textContent = '';
        trayEl.hidden = entries.length === 0;
        if (!entries.length) return;
        trayEl.appendChild(el('p', 'cal-ft-tray__title', t('FreeText_Tray_Title', 'Texts that were not saved')));
        var list = el('ul', 'cal-ft-tray__list');
        for (var i = 0; i < entries.length; i++) {
            var item = el('li', 'cal-ft-tray__item');
            item.appendChild(el('span', 'cal-ft-tray__where', describe(entries[i].anchor, null)));
            var text = el('span', 'cal-ft-tray__text', entries[i].text);
            text.setAttribute('dir', 'auto');
            item.appendChild(text);
            item.appendChild(button('cal-ft-editor__btn cal-ft-editor__btn--primary', t('FreeText_Tray_Restore', 'Restore'), 'restoreTray', entries[i].id));
            item.appendChild(button('cal-ft-editor__btn', t('FreeText_Tray_Discard', 'Discard'), 'discardTray', entries[i].id));
            list.appendChild(item);
        }
        trayEl.appendChild(list);
    }

    function flashTray() {
        if (!trayEl || trayEl.hidden) return;
        trayEl.classList.remove('cal-ft-tray--flash');
        void trayEl.offsetWidth;
        trayEl.classList.add('cal-ft-tray--flash');
    }

    function markFailed(anchor, on) {
        var cells = cellsOf(anchor);
        for (var i = 0; i < cells.length; i++) {
            if (on) cells[i].setAttribute('data-ft-unsaved', t('FreeText_Unsaved', 'Not saved'));
            else cells[i].removeAttribute('data-ft-unsaved');
        }
    }

    function toast(kind, message) {
        var T = window.Toast;
        if (T && typeof T[kind] === 'function') T[kind](message);
    }

    var HINTS = {
        readOnly: ['info', 'FreeText_ReadOnlyHint', 'You cannot write free text here.'],
        cannotOpen: ['warning', 'FreeText_CannotOpen', 'The text could not be opened. Try again.'],
        busy: ['info', 'FreeText_Busy', 'This text is being saved or edited. Try again in a moment.'],
        trayBlocks: ['warning', 'FreeText_Tray_Blocked', 'Texts that were not saved are waiting. Restore or discard them first.'],
        resolveFirst: ['warning', 'FreeText_ResolveFirst', 'Finish with the text that was not saved first: save it or cancel it.']
    };

    function hint(kind) {
        var h = HINTS[kind];
        if (!h) return;
        toast(h[0], t(h[1], h[2]));
        if (kind === 'trayBlocks') flashTray();
    }

    function canAutoReopen() {
        if (document.querySelector('.modal.is-open, .modal--fullscreen-wrapper.is-open, .cal-annot-popover')) return false;
        if (document.body.classList.contains('bottom-sheet-open')) return false;
        var active = document.activeElement;
        if (!active || active === document.body) return true;
        if (closestOf(active, OWN_SELECTOR)) return true;
        return !isTyping(active) && !!closestOf(active, '.excel-calendar');
    }

    function confirmDiscard() {
        var modal = window.FeedbackModal;
        if (!modal || typeof modal.confirm !== 'function') return Promise.resolve(false);    // no dialog = keep the text
        return modal.confirm('warning', {
            title: t('FreeText_DiscardConfirm_Title', 'Discard this text?'),
            message: t('FreeText_DiscardConfirm_Message', 'This text was not saved. If you discard it, it is gone.'),
            okLabel: t('FreeText_DiscardConfirm_Ok', 'Discard'),
            cancelLabel: t('FreeText_DiscardConfirm_Cancel', 'Keep editing'),
            destructiveOk: true
        });
    }

    // ---- the next writable anchor of the displayed grid ----------------------------------------------------------------

    function gridModel(root) {
        var api = annotations();
        var rows = [];
        var elements = [];
        function cellOf(node) {
            var info = api.anchorOf(node);
            return { date: node.getAttribute('data-date'), writable: !!info && info.writable, inWindow: !!info && info.inWriteWindow };
        }
        var headers = root.querySelectorAll(HEADER_SELECTOR);
        if (headers.length) {
            var headerCells = [], headerEls = [];
            for (var h = 0; h < headers.length; h++) {
                headerCells.push(cellOf(headers[h]));
                headerEls.push(headers[h]);
            }
            rows.push({ kind: 'header', target: 0, writable: true, hidden: false, cells: headerCells });
            elements.push(headerEls);
        }
        var trs = root.querySelectorAll('tbody tr[data-row-id]');
        for (var r = 0; r < trs.length; r++) {
            var tr = trs[r];
            if (tr.classList.contains('excel-calendar__group-header')) continue;
            var tds = tr.querySelectorAll('td[data-date]');
            var cells = [], els = [];
            for (var c = 0; c < tds.length; c++) {
                cells.push(cellOf(tds[c]));
                els.push(tds[c]);
            }
            rows.push({
                kind: tr.getAttribute('data-anchor-kind') || '', target: tr.getAttribute('data-anchor-target') || '',
                writable: tr.getAttribute('data-anchor-writable') === 'true',
                hidden: tr.hidden || tr.offsetParent === null, cells: cells
            });
            elements.push(els);
        }
        return { rows: rows, elements: elements };
    }

    function nextOf(anchor, dir) {
        if (!shown || shown.cellFixed || !shown.cell || !shown.cell.isConnected) return null;
        var root = closestOf(shown.cell, GRID_SELECTOR);
        if (!root) return null;
        var model = gridModel(root);
        var row = -1;
        for (var r = 0; r < model.elements.length && row === -1; r++) {
            if (model.elements[r].indexOf(shown.cell) !== -1) row = r;
        }
        if (row === -1) return null;
        var next = nextAnchor({ rows: model.rows, rtl: isRtl(root) }, { row: row, date: anchor.date }, dir);
        if (!next) return null;
        var cells = model.rows[next.row].cells;
        for (var c = 0; c < cells.length; c++) {
            if (cells[c].date === next.date) return annotations().anchorOf(model.elements[next.row][c]);
        }
        return null;
    }

    // ---- the view the state machine drives -----------------------------------------------------------------------------

    function focusHost(cell) {
        if (!cell || !cell.isConnected) return;
        var target = cell.matches(CELL_SELECTOR) ? cell : cell.querySelector('.cal-annot__edit, .cal-notes-marker, .cal-annot__expand');
        if (target && typeof target.focus === 'function') target.focus({ preventScroll: true });
    }

    var view = {
        open: function (anchor, state) {
            ensureOverlay();
            var cell = anchor.cell && anchor.cell.isConnected ? anchor.cell : findCell(anchor, shown ? shown.rowId : null);
            // An anchor that has no cell of its own in this view (opened from a chip's contextual indicator) stays over
            // the element it was opened from.
            var fixed = !!cell && cellsOf(anchor).indexOf(cell) === -1;
            shown = { anchor: anchor, cell: cell, rowId: rowIdOf(cell), viewOnly: !!state.viewOnly, cellFixed: fixed };
            fullscreen = wantsFullscreen();
            overlay.classList.toggle('cal-ft-editor--fullscreen', fullscreen);
            overlay.classList.toggle('cal-ft-editor--view', !!state.viewOnly);
            textarea.value = state.text;
            textarea.readOnly = !!state.viewOnly;
            var where = describe(anchor, fixed ? null : cell);
            whereEl.textContent = where;
            levelEl.textContent = levelLabel(fixed ? null : cell);
            levelEl.hidden = !levelEl.textContent;
            // UI-05 (05 §15): the text box carries the same name as the dialog around it ("Free text: {row}, {date}"); a screen
            // reader in forms mode reads the focused text box, not the dialog, so the place must be on the box too.
            var label = t('FreeText_Editor_Label', 'Free text') + (where ? ': ' + where : '');
            overlay.setAttribute('aria-label', label);
            textarea.setAttribute('aria-label', label);
            // Never aria-modal, also not full screen: the page behind is not made inert, and saying so would hide it from
            // a screen reader's browse mode while it is still there. Tab is kept inside the editor by its key handling.
            rendered = { notices: '', alert: '', panel: '' };
            overlay.hidden = false;
            hidePencil();
            observe();
            autoGrow();
            position();
            textarea.focus({ preventScroll: true });
            if (!state.retarget) {
                try { textarea.setSelectionRange(textarea.value.length, textarea.value.length); } catch (e) { /* not focusable yet */ }
            }
        },
        close: function (reason) {
            if (!overlay) return;
            var was = shown;
            var hadFocus = overlay.contains(document.activeElement);
            overlay.hidden = true;
            shown = null;
            observe();
            if (was && focusAfterClose(reason, hadFocus) === 'host') focusHost(was.cell);
        },
        getText: function () { return textarea ? textarea.value : ''; },
        setText: function (text) {
            if (!textarea) return;
            textarea.value = text;
            autoGrow();
        },
        setReadOnly: function (on) { if (textarea) textarea.readOnly = !!on || (!!shown && shown.viewOnly); },
        render: renderOverlay,
        next: nextOf,
        markFailed: markFailed,
        renderTray: renderTray,
        canAutoReopen: canAutoReopen,
        hint: hint
    };

    controller = createEditor({
        api: annotations,
        guard: editGuard,
        drafts: function () { return window.CalendarAnnotationDrafts || null; },
        view: view,
        confirmDiscard: function () { return confirmDiscard().then(function (yes) { if (!yes) refocus(); return yes; }); },
        setTimeout: function (fn, ms) { return window.setTimeout(fn, ms); },
        clearTimeout: function (id) { window.clearTimeout(id); },
        maxLength: MAX_LENGTH,
        onActivated: function (anchor) {
            for (var i = 0; i < activatedListeners.length; i++) {
                try { activatedListeners[i](anchor); } catch (e) { warn('onActivated listener failed', e); }
            }
        },
        log: warn
    });

    // ---- keys ----------------------------------------------------------------------------------------------------------

    function insertNewline() {
        if (textarea.readOnly || textarea.value.length >= MAX_LENGTH) return;
        var start = textarea.selectionStart, end = textarea.selectionEnd;
        textarea.value = textarea.value.slice(0, start) + '\n' + textarea.value.slice(end);
        textarea.setSelectionRange(start + 1, start + 1);
        autoGrow();
        controller.onInput();
    }

    /** PT-08: the direction of the grid the editor sits over (the editor itself is portaled to <body>). */
    function editorIsRtl() {
        var root = shown && shown.cell ? closestOf(shown.cell, GRID_SELECTOR) : null;
        return isRtl(root || gridRoot() || document.body);
    }

    function onEditorKeydown(e) {
        var ctx = { fullscreen: fullscreen, alert: !alertEl.hidden, panel: !panelEl.hidden };
        var arrow = e.key === 'ArrowUp' || e.key === 'ArrowDown' || e.key === 'ArrowLeft' || e.key === 'ArrowRight';
        if (arrow) {
            ctx.empty = textarea.value === '';
            // keyCode 229 / isComposing are on the event; the editor's own state (compositionstart .. compositionend) covers a browser
            // that sends the last keydown of a composition without either (Safari). Scoped to the arrows: Enter / Tab keep their keys.
            ctx.composing = controller.isComposing();
            // Only the horizontal arrows depend on the direction, and only an empty box moves: the style is read when it is needed.
            ctx.rtl = ctx.empty && (e.key === 'ArrowLeft' || e.key === 'ArrowRight') ? editorIsRtl() : false;
        }
        var act = keyAction(e, ctx);
        if (act.action === 'none') return;
        e.stopPropagation();                        // the page's own Escape / Enter handlers must not act on this key too
        if (act.action === 'ignore') { e.preventDefault(); return; }     // a held Enter: it acted once, on the first press
        if (act.action === 'swallow') {
            if (e.altKey) e.preventDefault();       // Alt+Arrow would otherwise be the browser's Back / Forward
            return;
        }
        e.preventDefault();
        if (act.action === 'newline') insertNewline();
        else if (act.action === 'focus') focusStep(act.dir === 'prev');
        else if (act.action === 'move') {
            // PT-08 (Q14b): an arrow at the edge of the grid stays where it is (Excel does not wrap), unlike Enter / Tab, which close
            // the editor at the end: nothing is moved, closed or saved.
            if (arrow && !(shown && shown.anchor && nextOf(shown.anchor, act.dir))) return;
            controller.move(act.dir);
        }
        else if (act.action === 'commit') controller.commit();
        else if (act.action === 'escape') controller.escape().then(refocus);
    }

    // Page shortcuts (Alt+Arrow period navigation, Ctrl+P) must not fire while the user types in the editor: stopped at
    // the window before the pages' own document listeners see them. Only for the editor's own textarea — every other
    // field of the page keeps today's behaviour.
    function onWindowKeydown(e) {
        if (textarea && e.target === textarea && isPageShortcut(e)) {
            e.stopPropagation();
            if (e.altKey) e.preventDefault();
            return;
        }
        if (closestOf(e.target, OWN_SELECTOR) || isTyping(e.target)) return;
        var host = closestOf(e.target, HOST_SELECTOR);
        if (!host || !closestOf(host, GRID_SELECTOR)) return;

        var action = gridKeyAction(e);
        if (action === 'edit') {
            e.preventDefault();
            e.stopPropagation();
            openOn(host);
            return;
        }
        if (action === 'addNote') {
            // Shift+F2 on a grid cell is owned HERE (window capture): calendar-cell-notes.js keeps a bubbling document
            // handler as the fallback for a page without this script, and it returns on a prevented event — so one key
            // press opens one panel. CalendarCellNotes.addNote(anchor, { opener }): the opener gets the focus back.
            var notes = window.CalendarCellNotes;
            var anchor = annotations().anchorOf(host);
            if (notes && typeof notes.addNote === 'function' && anchor) {
                e.preventDefault();
                e.stopPropagation();
                notes.addNote(anchor, { opener: host });
            }
            return;
        }
        // Free Text mode: Enter on the focused cell opens the editor (the router decides; Regular / Quick Entry keep theirs).
        if (e.key === 'Enter' && e.target === host && !e.repeat && !e.altKey && !e.ctrlKey && !e.metaKey && !e.shiftKey) {
            var modes = window.CalendarModes;
            if (modes && typeof modes.routeFor === 'function' && modes.routeFor(e, host) === 'freeText') {
                e.preventDefault();
                e.stopImmediatePropagation();
                modes.activate(e, host);
            }
        }
    }

    // ---- opening from the grid -------------------------------------------------------------------------------------------

    // CH-01 (05 section 9): on the Chores calendar a routed press (click / tap) on a row the caller may not write opens
    // Add note instead of a dead end - silently in Regular mode (there the press MEANS "write here", the editor or a
    // note), after the hint in Free Text mode. Not for F2 (Shift+F2 is the Add note key) and not for a date outside the
    // write window. The notes panel asks the server what the caller may do; nothing is decided here.
    function choresAddNote(anchor, host) {
        var modes = window.CalendarModes;
        var notes = window.CalendarCellNotes;
        if (anchor.writable || !anchor.inWriteWindow) return null;      // outside the write window: the hint only
        if (!modes || typeof modes.config !== 'function' || typeof modes.effective !== 'function') return null;
        if (String(modes.config().calendarKey || '').indexOf('chores:') !== 0) return null;
        if (!notes || typeof notes.addNote !== 'function') return null;
        return {
            silent: modes.effective() === 'regular',
            open: function () { notes.addNote(anchor, { opener: host }); }
        };
    }

    function openOn(host, routed) {
        var anchor = annotations().anchorOf(host);
        if (!anchor) return false;
        if (!anchor.writable || !anchor.inWriteWindow) {
            var note = routed ? choresAddNote(anchor, host) : null;
            if (!note || !note.silent) hint('readOnly');
            if (note) note.open();
            return false;
        }
        controller.open(anchor, {});
        return true;
    }

    /** The anchor a chip's contextual indicator stands for: the slot on a By Person row, the person-day on a By Shift row. */
    function linkedAnchor(indicator) {
        var chip = closestOf(indicator, '[data-assignment-id]');
        var cell = closestOf(indicator, CELL_SELECTOR);
        var view = annotations().view ? annotations().view() : null;
        if (!chip || !cell || !view) return null;
        var anchor = linkedAnchorOf(rowIdOf(cell), {
            shiftTypeId: chip.getAttribute('data-shift-type-id'),
            userId: chip.getAttribute('data-user-id')
        }, cell.getAttribute('data-date'), view.scopeKey);
        if (anchor) anchor.cell = cell;
        return anchor;
    }

    // ---- the shared floating pencil (R116) ---------------------------------------------------------------------------------

    var pencilTemplate = null;

    function floatingPencil(root) {
        if (!root) return null;
        var pencil = root.querySelector('.cal-annot__edit--floating');
        if (pencil) {
            if (!pencilTemplate) { pencilTemplate = pencil.cloneNode(true); pencilTemplate.hidden = true; }
            return pencil;
        }
        if (!pencilTemplate) return null;
        // The cell that held the shared pencil was replaced by a patch: the grid gets its one pencil back.
        pencil = pencilTemplate.cloneNode(true);
        root.appendChild(pencil);
        return pencil;
    }

    function hidePencil() {
        var pencils = document.querySelectorAll('.cal-annot__edit--floating');
        for (var i = 0; i < pencils.length; i++) {
            if (pencils[i] !== document.activeElement) pencils[i].hidden = true;   // a focused pencil stays where it is
        }
    }

    function hasOwnPencil(cell) {
        var pencils = cell.querySelectorAll('.cal-annot__edit');
        for (var i = 0; i < pencils.length; i++) {
            if (!pencils[i].classList.contains('cal-annot__edit--floating')) return true;
        }
        return false;
    }

    /** Shows the grid's one shared pencil in an empty writable cell — only inside the write window (UI-02 contract). */
    function showPencilIn(cell) {
        var root = closestOf(cell, GRID_SELECTOR);
        var pencil = floatingPencil(root);
        if (!pencil) return;
        if (pencil.parentNode === cell && !pencil.hidden) return;
        placeSharedPencil({
            pencil: pencil, cell: cell, anchor: annotations().anchorOf(cell), ownPencil: hasOwnPencil(cell),
            editorOnCell: !!shown && shown.cell === cell, focusHeld: pencil === document.activeElement,
            expand: window.CalendarAnnotationExpand          // looked up now: the module may not be loaded, or be older
        });
    }

    function onPointerOver(e) {
        var cell = closestOf(e.target, CELL_SELECTOR);
        if (cell) showPencilIn(cell);
        else if (!closestOf(e.target, '.cal-annot__edit--floating')) hidePencil();
    }

    function onFocusIn(e) {
        var cell = closestOf(e.target, CELL_SELECTOR);
        if (cell) showPencilIn(cell);
        rememberValue(e.target);
    }

    // ---- presses and clicks ----------------------------------------------------------------------------------------------

    var replaying = false;

    /** True while a navigation or an in-grid action has something to wait for, or something that must block it. */
    function needsGuard() {
        return controller.hasWork() || editGuard().hasUnsavedWork();
    }

    // A press outside the overlay saves and closes (autosave). Never preventDefault: the press goes on to its target.
    function onPressOutside(e) {
        if (!controller.isOpen() || !e.target) return;
        if (closestOf(e.target, OWN_SELECTOR) || closestOf(e.target, DIALOG_SELECTOR)) return;
        if (e.target === gridRoot() || e.target === document.documentElement) return;   // a scrollbar: scrolling is not leaving
        controller.outside();
    }

    function refind(node, cell) {
        if (node.isConnected) return node;
        if (!cell || !cell.isConnected) return null;
        for (var i = 0; i < ACTION_CLASSES.length; i++) {
            if (node.classList.contains(ACTION_CLASSES[i])) return cell.querySelector('.' + ACTION_CLASSES[i]);
        }
        return null;
    }

    function onWindowClick(e) {
        if (replaying || !e.target || closestOf(e.target, OWN_SELECTOR)) return;

        // 1. Pencils: the cell's own, the header's, and the shared floating one.
        var pencil = closestOf(e.target, '.cal-annot__edit');
        if (pencil && closestOf(pencil, GRID_SELECTOR)) {
            e.preventDefault();
            e.stopImmediatePropagation();
            var host = closestOf(pencil, HOST_SELECTOR);
            if (host) openOn(host);
            return;
        }

        // 2. A chip's contextual indicator: the linked anchor (read-only when the user cannot write it).
        var indicator = closestOf(e.target, '.cal-ctx-ind');
        if (indicator && closestOf(indicator, GRID_SELECTOR)) {
            var linked = linkedAnchor(indicator);
            if (!linked) return;                     // nothing to open here: the click is left exactly as it was
            e.preventDefault();
            e.stopImmediatePropagation();
            controller.open(linked, {});
            return;
        }

        // 3. In-grid actions and the Draft buttons: stop, save the whole queue, close the editor, replay the click.
        var action = closestOf(e.target, ACTION_SELECTOR);
        if (action) {
            // A notes marker is held only for the EDITOR's own work. With just an unsaved note in the notes panel the
            // click belongs to calendar-cell-notes.js, which asks "discard / keep editing" itself; saveAll would only
            // be refused by that note and move the focus.
            if (!(action.classList.contains('cal-notes-marker') ? controller.hasWork() : needsGuard())) return;
            e.preventDefault();
            e.stopImmediatePropagation();
            var actionCell = closestOf(action, HOST_SELECTOR);
            editGuard().saveAll().then(function (ok) {
                if (!ok) { controller.reopenFailed(); return; }      // the action is skipped; the failed editor shows its panel
                controller.close();
                var target = refind(action, actionCell);
                if (!target) return;
                replaying = true;
                try { target.click(); } finally { replaying = false; }
            });
            return;
        }

        // 4. Links (the calendar page's and the layout's): while something is unsaved the navigation guard owns them.
        var link = closestOf(e.target, 'a[href]');
        if (link && !closestOf(link, DIALOG_SELECTOR)) {
            if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
            var href = link.getAttribute('href') || '';
            var frame = link.getAttribute('target');
            if (!href || href.charAt(0) === '#' || /^javascript:/i.test(href) || link.hasAttribute('download') || (frame && frame !== '_self')) return;
            if (!needsGuard()) return;
            e.preventDefault();
            e.stopImmediatePropagation();
            editGuard().navigate(link.href).then(function (went) { if (!went) controller.reopenFailed(); });
            return;
        }

        // 5. A cell body.
        var cell = closestOf(e.target, HOST_SELECTOR);
        if (!cell || !closestOf(cell, GRID_SELECTOR)) return;
        // Not the cell body: another control, a chip, a legacy note chip or panel, the contextual indicator — or the end
        // of a text selection. Returned BEFORE any preventDefault: those clicks reach their own handlers untouched.
        if (ignoresCellClick(e.target, typeof window.getSelection === 'function' ? window.getSelection() : null)) return;
        if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
        if (cell.hasAttribute('data-ft-unsaved')) {
            // A text of this cell is waiting unsaved: activating the cell opens it, in any mode.
            var waiting = annotations().anchorOf(cell);
            if (waiting) { e.preventDefault(); e.stopImmediatePropagation(); controller.open(waiting, {}); }
            return;
        }
        var modes = window.CalendarModes;
        if (modes && typeof modes.routeFor === 'function' && modes.routeFor(e, cell) === 'freeText') {
            e.preventDefault();
            e.stopImmediatePropagation();
            modes.activate(e, cell);
        }
    }

    function copyText() {
        var text = textarea ? textarea.value : '';
        var done = function () { toast('success', t('FreeText_Copied', 'The text was copied.')); };
        var fallback = function () {
            try { textarea.focus(); textarea.select(); if (document.execCommand('copy')) done(); } catch (e) { warn('copy failed', e); }
        };
        if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
            navigator.clipboard.writeText(text).then(done, fallback);
        } else {
            fallback();
        }
    }

    function onOwnClick(e) {
        var b = closestOf(e.target, '[data-ft-action]');
        if (!b || b.disabled) return;
        e.preventDefault();
        var id = parseInt(b.getAttribute('data-ft-id'), 10);
        switch (b.getAttribute('data-ft-action')) {
            case 'commit': controller.commit(); break;
            case 'escape': controller.escape().then(refocus); break;
            case 'retry': controller.retry().then(refocus); break;
            case 'copy': copyText(); break;
            case 'keepMine': controller.keepMine().then(refocus); break;
            case 'useTheirs': controller.useTheirs().then(refocus); break;
            case 'editMerged': controller.editMerged(); refocus(); break;
            case 'useRecovery': controller.useRecovery(); refocus(); break;
            case 'discardRecovery': controller.discardRecovery(); refocus(); break;
            case 'useTray': controller.useTray(); refocus(); break;
            case 'closePanel': controller.closePanel(); refocus(); break;
            case 'pendingAppend': controller.pendingAppend(); refocus(); break;
            case 'pendingReplace': controller.pendingReplace(); refocus(); break;
            case 'restoreTray': controller.restoreTray(id); break;
            case 'discardTray': controller.discardTray(id); refocus(); break;
            default: break;
        }
    }

    // ---- filter selects and the date box (navigations that bypass link capture) --------------------------------------------

    var previousValues = typeof WeakMap === 'function' ? new WeakMap() : null;

    function isNavInput(node) {
        if (!node || typeof node.matches !== 'function' || !node.matches('select, input[type="date"]')) return false;
        return !!node.closest('.cal-page') && !node.closest('.excel-calendar, .modal, .bottom-sheet, ' + OWN_SELECTOR);
    }

    function initialValue(node) {
        if (node.tagName === 'SELECT') {
            for (var i = 0; i < node.options.length; i++) {
                if (node.options[i].defaultSelected) return node.options[i].value;
            }
            return node.options.length ? node.options[0].value : '';
        }
        return node.defaultValue;
    }

    function rememberValue(node) {
        if (previousValues && isNavInput(node)) previousValues.set(node, node.value);
    }

    // The pages' selects navigate from an inline onchange. With unsaved work the change is held at the window, the queue
    // is saved, and the change is replayed — or the previous value is put back when a save failed.
    function onWindowChange(e) {
        var node = e.target;
        if (replaying || !isNavInput(node)) return;
        var before = previousValues && previousValues.has(node) ? previousValues.get(node) : initialValue(node);
        if (!needsGuard()) { rememberValue(node); return; }
        e.stopImmediatePropagation();
        editGuard().saveAll().then(function (ok) {
            if (!ok) {
                node.value = before;
                controller.reopenFailed();
                return;
            }
            controller.close();
            rememberValue(node);
            replaying = true;
            try { node.dispatchEvent(new Event('change', { bubbles: true })); } finally { replaying = false; }
        });
    }

    // The pages' navigation functions (called from inline handlers and from scripts) go through the guard too.
    function wrapNavigationFunctions() {
        NAV_FUNCTIONS.forEach(function (name) {
            var original = window[name];
            if (typeof original !== 'function' || original.freeTextGuarded) return;
            var guarded = function () {
                var self = this, args = arguments;
                if (replaying || !needsGuard()) return original.apply(self, args);
                editGuard().navigate(function () { original.apply(self, args); })
                    .then(function (went) { if (!went) controller.reopenFailed(); });
                return undefined;
            };
            guarded.freeTextGuarded = true;
            window[name] = guarded;
        });
    }

    // ---- start -------------------------------------------------------------------------------------------------------------

    window.addEventListener('keydown', onWindowKeydown, true);
    window.addEventListener('click', onWindowClick, true);
    window.addEventListener('change', onWindowChange, true);
    document.addEventListener(typeof window.PointerEvent === 'function' ? 'pointerdown' : 'mousedown', onPressOutside, true);
    document.addEventListener('focusin', onFocusIn);
    if (typeof window.matchMedia !== 'function' || window.matchMedia('(any-pointer: fine)').matches) {
        document.addEventListener('mouseover', onPointerOver);
    }

    // The page is being hidden or left: the draft is written now (pagehide costs no back-forward cache; the unload
    // warning itself is the protocol script's).
    window.addEventListener('pagehide', function () { controller.flushDraft(); });
    document.addEventListener('visibilitychange', function () { if (document.hidden) controller.flushDraft(); });

    window.addEventListener('scroll', queuePosition, true);
    window.addEventListener('resize', queuePosition);
    if (window.visualViewport) {
        window.visualViewport.addEventListener('resize', queuePosition);
        window.visualViewport.addEventListener('scroll', queuePosition);
    }
    document.addEventListener('calendar:grid-refreshed', function () {
        // The grid root was replaced: find the cell again, redraw the "not saved" marks.
        if (shown && !shown.cellFixed) shown.cell = null;
        controller.failedAnchors().forEach(function (anchor) { markFailed(anchor, true); });
        queuePosition();
    });
    document.addEventListener('calendar:annotation-patched', function () {
        var pencils = document.querySelectorAll(CELL_SELECTOR + ' > .cal-annot__edit--floating');
        for (var i = 0; i < pencils.length; i++) {
            if (!pencils[i].hidden && hasOwnPencil(pencils[i].parentNode)) pencils[i].hidden = true;
        }
        queuePosition();
    });

    function start() {
        wrapNavigationFunctions();
        var modes = window.CalendarModes;
        if (modes && typeof modes.registerActivation === 'function') {
            modes.registerActivation('freeText', function (event, cell) { openOn(cell, true); });
            // A mode switch saved everything first (CalendarModes.set awaits CalendarEditGuard.saveAll — NT-18); the
            // editor of the old mode then closes. close() never discards: a text typed meanwhile is saved.
            if (typeof modes.onChange === 'function') modes.onChange(function () { controller.close(); });
        }
        var drafts = window.CalendarAnnotationDrafts;
        if (drafts && typeof drafts.onOtherTab === 'function') {
            drafts.onOtherTab(function (key, editing) { controller.setOtherTab(key, editing); });
        }
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start);
    else start();

    window.CalendarFreeTextEditor = {
        open: function (anchor, opts) {
            opts = opts || {};
            if (anchor && opts.cell) {
                anchor = { scope: anchor.scope, kind: anchor.kind, date: anchor.date, target: anchor.target, cell: opts.cell };
            }
            return controller.open(anchor, opts);
        },
        isOpen: function () { return controller.isOpen(); },
        isDirty: function () { return controller.isDirty(); },
        saveIfDirty: function () { return controller.saveIfDirty(); },
        close: function () { controller.close(); },
        setDraftLabel: function (on) { draftLabelOn = !!on; if (draftEl) draftEl.hidden = !draftLabelOn; },
        onActivated: function (fn) { if (typeof fn === 'function') activatedListeners.push(fn); },
        tray: function () { return controller.tray().map(function (e) { return { id: e.id, anchor: e.anchor, text: e.text }; }); }
    };
})();
