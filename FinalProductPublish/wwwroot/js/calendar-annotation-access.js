/**
 * Touch and keyboard ways into the annotation layer (UI-05; 05 §9 and §15).
 *
 * Loaded only while FF_CALENDAR_ANNOTATIONS is on (Pages/Shared/_CalendarModeAssets.cshtml) and it does nothing unless the
 * server rendered <html data-calendar-modes="on">. Three things, each of them a way to reach something that so far needed
 * a mouse:
 *
 * 1. The bottom sheet's entries (the coarse-pointer entry points, ruling R116). On touch a tap on a cell opens the bottom
 *    sheet (calendar-bottom-sheet.js asks CalendarModes.routeFor), and the sheet takes every tap in the cell, a chip's too.
 *    calendar-bottom-sheet.js calls CalendarAnnotationAccess.sheetPopulated(cellData, bodyEl, closeSheet) each time it has
 *    filled the sheet, and this file appends one section:
 *        "Edit free text"   - when the cell's anchor is writable and inside the write window  -> CalendarFreeTextEditor.open
 *        "Notes" / "Notes (n)"  - when the cell has an anchor                                  -> CalendarCellNotes.openPanel
 *        "Details: {name}"  - one per chip that has details (an assignment or a legacy person note) -> CalendarAssignmentDetails.open
 *    Every entry is a plain <button>; its text goes in through textContent. An entry is offered only when the module it
 *    calls is on the page (looked up at call time). What the user may do is decided by the server behind those modules.
 *
 * 2. A keyboard path to a chip's details. A chip is not a tab stop (one stop per cell keeps Tab usable in a grid of hundreds
 *    of chips), so its details needed a pointer. While the focus is inside a cell, the chips of THAT cell that have details
 *    get tabindex="0" (marked data-cal-access-stop, described by one hidden hint); Enter or Space on a focused chip opens
 *    its details. When the focus leaves the cell they are taken out of the tab order again. A chip with a tab stop of its
 *    own is never touched. No role is put on the chip: it holds buttons of its own (remove, trainee), and a button inside a
 *    button role is invalid.
 *
 * 3. Arrow keys to the date headers. The header controls (note marker, expand, pencil) are buttons, reachable with Tab
 *    only by walking the whole page. From a cell of the first visible row, Up goes to the first shown control of that
 *    date's header; from a header control, Down goes back to the first visible row and Left / Right go to the neighbouring
 *    header that has a control (a later date is on the left in a right-to-left page). F2 / Shift+F2 on a header control are
 *    the Free Text editor's (calendar-freetext-editor.js). Only in a grid that carries data-annotations-enabled.
 *
 * Node (tests/js) gets the DOM-free core through module.exports and nothing else.
 *
 * Public API (browser, switch on): window.CalendarAnnotationAccess = { sheetPopulated(cellData, bodyEl, closeSheet) }.
 */
(function () {
    'use strict';

    var NAME_MAX = 60;

    // ---- the DOM-free core -----------------------------------------------------------------------------------------

    /**
     * What the sheet offers for one cell.
     * info = { canEditText, canOpenNotes, noteCount (the marker's text, '' = none), chips: [name], canOpenDetails }.
     */
    function sheetEntries(info) {
        var entries = [];
        if (!info) return entries;
        if (info.canEditText) entries.push({ action: 'freeText' });
        if (info.canOpenNotes) entries.push({ action: 'notes', count: info.noteCount || '' });
        if (info.canOpenDetails) {
            var chips = info.chips || [];
            for (var i = 0; i < chips.length; i++) entries.push({ action: 'details', index: i, name: chips[i] });
        }
        return entries;
    }

    /** `{0}` replaced by the value as plain text (a replacer function: `$&` in a name is not a pattern). */
    function fmt(template, value) {
        return String(template).replace('{0}', function () { return String(value); });
    }

    function entryLabel(entry, S) {
        if (entry.action === 'freeText') return S.editFreeText;
        if (entry.action === 'notes') return entry.count ? fmt(S.notesCount, entry.count) : S.notes;
        return fmt(S.details, entry.name);
    }

    /** A chip's name for a label: one line, trimmed, at most 60 characters. */
    function chipName(text) {
        var name = String(text == null ? '' : text).replace(/\s+/g, ' ').trim();
        return name.length > NAME_MAX ? name.slice(0, NAME_MAX) : name;
    }

    /** Where an arrow key goes from a date-header control: 'down' | 'next' (later date) | 'prev' | null. */
    function headerStep(key, rtl) {
        if (key === 'ArrowDown') return 'down';
        if (key === 'ArrowRight') return rtl ? 'prev' : 'next';
        if (key === 'ArrowLeft') return rtl ? 'next' : 'prev';
        return null;
    }

    /** The index of the nearest entry of `has` (booleans) after / before `from` that is true; -1 = none. */
    function nextWithControl(has, from, dir) {
        var step = dir === 'next' ? 1 : -1;
        for (var i = from + step; i >= 0 && i < has.length; i += step) {
            if (has[i]) return i;
        }
        return -1;
    }

    var core = {
        sheetEntries: sheetEntries,
        entryLabel: entryLabel,
        chipName: chipName,
        headerStep: headerStep,
        nextWithControl: nextWithControl
    };

    // A page never takes this branch (it has a window): Node's test runner gets the core, and there is nothing to wire.
    if (typeof module !== 'undefined' && module.exports && typeof window === 'undefined') {
        module.exports = core;
    }
    if (typeof document === 'undefined' || typeof window === 'undefined') return;
    if (document.documentElement.getAttribute('data-calendar-modes') !== 'on') return;

    // ---- the page ----------------------------------------------------------------------------------------------------

    var CELL_SELECTOR = 'td.excel-calendar__cell[data-date]';
    var HEADER_SELECTOR = 'th.excel-calendar__header-day[data-date]';
    var HEADER_CONTROL_SELECTOR = '.cal-annot__edit, .cal-notes-marker, .cal-annot__expand';
    var ANNOTATED_GRID_SELECTOR = '.excel-calendar[data-annotations-enabled]';
    // The chips calendar-assignment-details.js opens: an assignment that says what it is, a legacy person note (B) or a legacy
    // overview note (C, LEG-02).
    var DETAIL_CHIP_SELECTOR = '.excel-calendar__assignment[data-details-type], [data-legacy-note="B"], [data-legacy-note="C"]';
    var STOP_ATTR = 'data-cal-access-stop';
    var ENTRY_ATTR = 'data-cal-access';
    var HINT_ID = 'calAccessChipHint';

    function strings() {
        var L = window.AppLocalizer || {};
        return {
            sheetTitle: L.CalAccess_SheetTitle || 'Text and notes',
            editFreeText: L.CalAccess_EditFreeText || 'Edit free text',
            notes: L.CalAccess_Notes || 'Notes',
            notesCount: L.CalAccess_NotesCount || 'Notes ({0})',
            details: L.CalAccess_Details || 'Details: {0}',
            chipHint: L.CalAccess_ChipHint || 'Press Enter to open the details'
        };
    }

    function closestOf(node, selector) {
        return node && typeof node.closest === 'function' ? node.closest(selector) : null;
    }

    function detailsModule() {
        var details = window.CalendarAssignmentDetails;
        return details && typeof details.open === 'function' ? details : null;
    }

    function rowIdOf(cell) {
        var own = cell.getAttribute('data-row-id');
        if (own) return own;
        var row = closestOf(cell, 'tr');
        return row ? row.getAttribute('data-row-id') || '' : '';
    }

    /** The chips of a cell that have details, in document order (a "busy elsewhere" ghost opens nothing). */
    function detailChips(cell) {
        var found = cell.querySelectorAll(DETAIL_CHIP_SELECTOR);
        var chips = [];
        for (var i = 0; i < found.length; i++) {
            if (!found[i].classList.contains('is-busy-elsewhere')) chips.push(found[i]);
        }
        return chips;
    }

    function nameOf(chip) {
        var nameEl = chip.querySelector('.excel-calendar__assignment-name');
        var name = chipName((nameEl || chip).textContent);
        // LEG-02: the 📋 badge of an overview note is an icon with the note's text only in its title: that is its name.
        if (name === '' && typeof chip.getAttribute === 'function') name = chipName(chip.getAttribute('title'));
        return name;
    }

    // ---- 1. the bottom sheet's entries -------------------------------------------------------------------------------

    var sheet = null;            // { cell, anchor, chips, close } of the sheet that is filled now

    function inPage(el) {
        for (var n = el; n; n = n.parentNode) {
            if (n === document.documentElement) return true;
        }
        return false;
    }

    /**
     * The grid cell the sheet was opened for: the cell the sheet's data carries (the one that was tapped), while it is
     * still in the page. Only without it (a sheet opened from plain data) is the cell looked up by row id and date,
     * where a row drawn twice gives the first of the two.
     */
    function cellOf(cellData) {
        if (!cellData) return null;
        var given = cellData.cell;
        if (given && typeof given.querySelector === 'function' && inPage(given)) return given;
        if (!cellData.date) return null;
        var cells = document.querySelectorAll(CELL_SELECTOR);
        for (var i = 0; i < cells.length; i++) {
            if (cells[i].getAttribute('data-date') === cellData.date && rowIdOf(cells[i]) === (cellData.rowId || '')) return cells[i];
        }
        return null;
    }

    function anchorOf(cell) {
        var api = window.CalendarAnnotations;
        if (!api || typeof api.anchorOf !== 'function') return null;
        var anchor = api.anchorOf(cell);
        return anchor && anchor.scope && anchor.kind && anchor.date ? anchor : null;
    }

    function plainAnchor(anchor) {
        return { scope: anchor.scope, kind: anchor.kind, date: anchor.date, target: anchor.target };
    }

    function sheetPopulated(cellData, bodyEl, closeSheet) {
        sheet = null;
        var cell = cellOf(cellData);
        if (!cell || !bodyEl) return;
        var anchor = anchorOf(cell);
        var editor = window.CalendarFreeTextEditor;
        var notes = window.CalendarCellNotes;
        var chips = detailChips(cell);
        var marker = anchor ? cell.querySelector('.cal-notes-marker') : null;
        var names = [];
        for (var c = 0; c < chips.length; c++) names.push(nameOf(chips[c]));

        var entries = sheetEntries({
            canEditText: !!anchor && anchor.writable === true && anchor.inWriteWindow === true && !!editor && typeof editor.open === 'function',
            canOpenNotes: !!anchor && !!notes && typeof notes.openPanel === 'function',
            noteCount: marker ? chipName(marker.textContent) : '',
            chips: names,
            canOpenDetails: !!detailsModule()
        });
        if (!entries.length) return;

        var S = strings();
        var section = document.createElement('div');
        section.className = 'bottom-sheet__section cal-access-sheet';
        var title = document.createElement('h4');
        title.className = 'bottom-sheet__section-title cal-access-sheet__title';
        title.textContent = S.sheetTitle;
        section.appendChild(title);
        var list = document.createElement('div');
        list.className = 'cal-access-sheet__list';
        for (var i = 0; i < entries.length; i++) {
            var button = document.createElement('button');
            button.setAttribute('type', 'button');
            button.className = 'cal-access-sheet__btn';
            button.setAttribute(ENTRY_ATTR, entries[i].action);
            if (entries[i].action === 'details') button.setAttribute('data-cal-access-index', String(entries[i].index));
            button.setAttribute('dir', 'auto');
            button.textContent = entryLabel(entries[i], S);
            list.appendChild(button);
        }
        section.appendChild(list);
        bodyEl.appendChild(section);
        sheet = { cell: cell, anchor: anchor, chips: chips, close: closeSheet };
    }

    function onEntryClick(e) {
        var button = closestOf(e.target, '[' + ENTRY_ATTR + ']');
        if (!button || !sheet || !closestOf(button, '.bottom-sheet')) return;
        e.preventDefault();
        var current = sheet;
        var action = button.getAttribute(ENTRY_ATTR);
        if (!current.cell.isConnected) return;       // the grid was redrawn under the open sheet: nothing to open on

        if (action === 'details') {
            var chip = current.chips[parseInt(button.getAttribute('data-cal-access-index'), 10)];
            var details = detailsModule();
            if (!chip || !chip.isConnected || !details) return;
            closeNow(current);
            details.open(chip);
            return;
        }
        if (!current.anchor) return;
        if (action === 'freeText') {
            var editor = window.CalendarFreeTextEditor;
            if (!editor || typeof editor.open !== 'function') return;
            closeNow(current);
            editor.open(plainAnchor(current.anchor), { cell: current.cell });
            return;
        }
        if (action === 'notes') {
            var notes = window.CalendarCellNotes;
            if (!notes || typeof notes.openPanel !== 'function') return;
            closeNow(current);
            notes.openPanel(plainAnchor(current.anchor), { opener: current.cell });
        }
    }

    function closeNow(current) {
        sheet = null;
        if (typeof current.close === 'function') current.close();
    }

    // ---- 2. chips by keyboard --------------------------------------------------------------------------------------------

    var armedCell = null;

    function hint() {
        var el = document.getElementById(HINT_ID);
        if (el) return el;
        el = document.createElement('span');
        el.setAttribute('id', HINT_ID);
        el.className = 'cal-access-hint';
        el.textContent = strings().chipHint;
        // FX-6 (QA-02b1 a11y): inside the page's <main> landmark, not loose in <body> (axe region: all content belongs to a landmark).
        // The hint is read through aria-describedby, so where it sits changes nothing for a screen reader; a page without <main> keeps the body.
        var landmark = document.getElementById('main-content') || document.querySelector('main');
        (landmark || document.body).appendChild(el);
        return el;
    }

    function arm(cell) {
        if (!cell || !detailsModule()) return;
        var chips = detailChips(cell);
        for (var i = 0; i < chips.length; i++) {
            var chip = chips[i];
            if (chip.hasAttribute(STOP_ATTR)) continue;
            // A chip with a tab stop of its own is left alone. tabindex="-1" is the temporary one the details module gives
            // the chip it returns the focus to: that chip belongs in the tab order of its cell like the others.
            if (chip.hasAttribute('tabindex') && chip.getAttribute('tabindex') !== '-1') continue;
            chip.setAttribute('tabindex', '0');
            // A focusable element needs a role and a name (WCAG 4.1.2). A chip holds buttons, so it is a group, named
            // like its entry in the sheet ("Details: {name}"). A role or a label the server gave is kept; the marker
            // attribute remembers which of the two are ours, so that disarm takes back exactly those.
            var ours = [];
            if (!chip.hasAttribute('role')) { chip.setAttribute('role', 'group'); ours.push('role'); }
            if (!chip.hasAttribute('aria-label')) {
                chip.setAttribute('aria-label', entryLabel({ action: 'details', name: nameOf(chip) }, strings()));
                ours.push('aria-label');
            }
            chip.setAttribute(STOP_ATTR, ours.join(' '));
            hint();
            chip.setAttribute('aria-describedby', HINT_ID);
        }
    }

    function disarm(cell) {
        if (!cell) return;
        var chips = cell.querySelectorAll('[' + STOP_ATTR + ']');
        for (var i = 0; i < chips.length; i++) {
            var ours = (chips[i].getAttribute(STOP_ATTR) || '').split(' ');
            for (var k = 0; k < ours.length; k++) {
                if (ours[k] === 'role' || ours[k] === 'aria-label') chips[i].removeAttribute(ours[k]);
            }
            chips[i].removeAttribute('tabindex');
            chips[i].removeAttribute(STOP_ATTR);
            chips[i].removeAttribute('aria-describedby');
        }
    }

    function follow(target) {
        var cell = closestOf(target, CELL_SELECTOR);
        if (cell !== armedCell) {
            disarm(armedCell);
            armedCell = cell;
        }
        arm(cell);
    }

    function onFocusIn(e) {
        follow(e.target);
    }

    function onChipKeydown(e) {
        var chip = e.target;
        if (!chip || typeof chip.hasAttribute !== 'function' || !chip.hasAttribute(STOP_ATTR)) return;
        if (e.key !== 'Enter' && e.key !== ' ') return;
        if (e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return;
        // The key is the chip's: the grid's own Enter / Space (the + sheet, Quick Entry) must not act on it too.
        e.preventDefault();
        e.stopPropagation();
        if (e.repeat) return;
        var details = detailsModule();
        if (details) details.open(chip);
    }

    // ---- 3. date headers by arrow keys -----------------------------------------------------------------------------------

    function isRtl() {
        return (document.documentElement.getAttribute('dir') || '').toLowerCase() === 'rtl';
    }

    /** The data rows a keyboard user can be on: the same rule as calendar-keyboard-nav.js (no group headers, no hidden rows). */
    function visibleRows(grid) {
        var rows = grid.querySelectorAll('tr[data-row-id]');
        var visible = [];
        for (var i = 0; i < rows.length; i++) {
            if (rows[i].classList.contains('excel-calendar__group-header')) continue;
            if (rows[i].style && rows[i].style.display === 'none') continue;
            if (!closestOf(rows[i], 'tbody')) continue;
            visible.push(rows[i]);
        }
        return visible;
    }

    function headerControl(header) {
        if (!header) return null;
        var controls = header.querySelectorAll(HEADER_CONTROL_SELECTOR);
        for (var i = 0; i < controls.length; i++) {
            if (!controls[i].hidden && !controls[i].disabled) return controls[i];
        }
        return null;
    }

    function byDate(list, date) {
        for (var i = 0; i < list.length; i++) {
            if (list[i].getAttribute('data-date') === date) return list[i];
        }
        return null;
    }

    function focusOn(e, target) {
        if (!target || typeof target.focus !== 'function') return;
        e.preventDefault();
        target.focus();
    }

    function onArrowKeydown(e) {
        if (e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return;
        var target = e.target;
        var grid = closestOf(target, ANNOTATED_GRID_SELECTOR);
        if (!grid) return;

        // Up from a cell of the first visible row: that date's header.
        if (e.key === 'ArrowUp') {
            if (!target.matches || !target.matches(CELL_SELECTOR)) return;
            var rows = visibleRows(grid);
            if (!rows.length || closestOf(target, 'tr') !== rows[0]) return;
            focusOn(e, headerControl(byDate(grid.querySelectorAll(HEADER_SELECTOR), target.getAttribute('data-date'))));
            return;
        }

        var header = closestOf(target, HEADER_SELECTOR);
        if (!header || !target.matches || !target.matches(HEADER_CONTROL_SELECTOR)) return;
        var step = headerStep(e.key, isRtl());
        if (!step) return;
        if (step === 'down') {
            var first = visibleRows(grid)[0];
            focusOn(e, first ? byDate(first.querySelectorAll(CELL_SELECTOR), header.getAttribute('data-date')) : null);
            return;
        }
        var headers = grid.querySelectorAll(HEADER_SELECTOR);
        var has = [];
        var from = -1;
        for (var i = 0; i < headers.length; i++) {
            has.push(!!headerControl(headers[i]));
            if (headers[i] === header) from = i;
        }
        var next = from === -1 ? -1 : nextWithControl(has, from, step);
        e.preventDefault();                          // an arrow on a header control never scrolls the page under it
        if (next !== -1) headerControl(headers[next]).focus();
    }

    // ---- start -------------------------------------------------------------------------------------------------------

    document.addEventListener('click', onEntryClick);
    document.addEventListener('focusin', onFocusIn);
    document.addEventListener('keydown', onChipKeydown, true);
    document.addEventListener('keydown', onArrowKeydown);
    // The grid was redrawn (or one cell was patched): the chips of the cell that holds the focus are new elements.
    var rearm = function () { follow(document.activeElement); };
    document.addEventListener('calendar:grid-refreshed', rearm);
    document.addEventListener('calendar:annotation-patched', rearm);

    window.CalendarAnnotationAccess = {
        sheetPopulated: sheetPopulated
    };
})();
