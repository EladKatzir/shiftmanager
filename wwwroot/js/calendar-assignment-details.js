/**
 * Read-only assignment details (EVT-04; D14, D43; AC 22).
 *
 * A click on the BODY of a calendar chip that says what it is (`data-details-type="shift|chore|duty"`, rendered only
 * while the annotation switch is on) opens a small popover with the chip's title, type, times, assignee and the
 * assignment-specific note, from
 *     GET /Api/Calendar/Annotations/AssignmentDetails?type=&scope=&id=            (a chip with an id of its own)
 *     GET /Api/Calendar/Annotations/AssignmentDetails?type=&scope=&user=&date=    (an overlay chip: the cell it sits in)
 * Nothing here writes. The popover never shows a control that edits.
 *
 * What the script reads (05 §9, the grid-root contract): the grid root `.excel-calendar[data-annotation-scope]` that
 * also carries the bare `data-annotations-enabled` attribute. A grid without both is not touched: with the switch
 * off the server renders neither, and this file does nothing.
 *
 * What a click does NOT open: the remove x, the trainee + / x, the trainee picker, any button / link / form control
 * inside a chip, the annotation indicators (`.cal-ctx-ind`, `.cal-notes-marker`), a "busy elsewhere" ghost, a chip
 * without a type, a modified or non-primary click, and a click that ends a text selection.
 *
 * Text only: every value from the server goes in through `textContent`; the note keeps its line breaks through CSS
 * (`white-space: pre-wrap`), never through markup. The popover is portaled to <body> (the grid's sticky layout and
 * overflow must not clip it), positioned with logical-direction awareness, closed by Escape, a click outside, the grid
 * being refreshed, scrolling the page or resizing it; focus returns to the chip that opened it.
 *
 * Pointer only for now: a chip is not a tab stop (that is a markup change of the shared row partial, outside this
 * task), so there is no keyboard way to open it; once it is open, focus is inside the popover and Escape closes it.
 *
 * Public API: window.CalendarAssignmentDetails = { open(chipEl), close(), isOpen() }.
 */
(function () {
    'use strict';

    var ENDPOINT = '/Api/Calendar/Annotations/AssignmentDetails';
    var CHIP_SELECTOR = '.excel-calendar__assignment[data-details-type]';
    var GRID_SELECTOR = '.excel-calendar[data-annotation-scope]';
    // Anything inside a chip that has an action of its own. The trainee picker is injected into the cell at run time.
    var OWN_ACTION_SELECTOR = [
        'button', 'a', 'select', 'input', 'textarea', 'label',
        '.excel-calendar__remove-btn', '.excel-calendar__add-trainee-btn', '.excel-calendar__trainee-remove-btn',
        '.excel-calendar__trainee-picker', '.cal-ctx-ind', '.cal-notes-marker'
    ].join(',');
    var KNOWN_TYPES = { shift: true, chore: true, duty: true };
    var VIEWPORT_MARGIN = 8;
    var ANCHOR_GAP = 6;

    var popover = null;      // the open popover element
    var openerChip = null;   // the chip that opened it (focus returns there)
    var requestToken = 0;    // a newer open supersedes an older, slower response
    var inFlight = null;     // AbortController of the request in flight

    // ---- strings (looked up at call time: the localizer may arrive after this file) ----------------------------------

    function labels() {
        var L = window.AppLocalizer || {};
        return {
            dialog: L.AssignmentDetails_Dialog || 'Assignment details',
            close: L.Close || 'Close',
            loading: L.Loading || 'Loading...',
            loadFailed: L.AssignmentDetails_LoadFailed || 'The details could not be loaded.',
            noNote: L.AssignmentDetails_NoNote || 'No note',
            note: L.Note || 'Note',
            assignee: L.Assignee || 'Assignee',
            trainee: L.Trainee || 'Trainee',
            date: L.Date || 'Date',
            time: L.Time || 'Time',
            shift: L.Shift || 'Shift',
            chore: L.Chore || 'Chore',
            duty: L.OnDuty || 'On duty'
        };
    }

    // ---- reading the click -------------------------------------------------------------------------------------------

    /** The grid root when the annotation surface is on for it, else null. */
    function annotatedGridOf(el) {
        var grid = el && el.closest ? el.closest(GRID_SELECTOR) : null;
        if (!grid || !grid.hasAttribute('data-annotations-enabled')) return null;
        return grid;
    }

    function positiveInt(text) {
        if (typeof text !== 'string' || !/^[0-9]{1,9}$/.test(text)) return null;
        var n = parseInt(text, 10);
        return n > 0 ? n : null;
    }

    /** `?type=&scope=&id=` for a chip with an id; `?type=&scope=&user=&date=` for one without; null when the chip
     *  does not say enough (then nothing opens: a request the server would call malformed is never sent). */
    function queryFor(chip, grid) {
        var type = chip.getAttribute('data-details-type');
        var scope = grid.getAttribute('data-annotation-scope');
        if (!KNOWN_TYPES[type] || !scope) return null;

        var params = new URLSearchParams();
        params.set('type', type);
        params.set('scope', scope);

        var id = positiveInt(chip.getAttribute('data-details-id'));
        if (id !== null) {
            params.set('id', String(id));
            return params;
        }

        var cell = chip.closest('.excel-calendar__cell');
        var date = cell ? cell.getAttribute('data-date') : null;
        var user = positiveInt(chip.getAttribute('data-user-id'));
        if (user === null && cell) {
            // A By Person / Chores row is `user-{id}`.
            var rowId = cell.getAttribute('data-row-id') || '';
            var m = /^user-([0-9]{1,9})$/.exec(rowId);
            user = m ? positiveInt(m[1]) : null;
        }
        if (user === null || !date || !/^[0-9]{4}-[0-9]{2}-[0-9]{2}$/.test(date)) return null;
        params.set('user', String(user));
        params.set('date', date);
        return params;
    }

    function shouldOpenFor(event) {
        if (event.defaultPrevented) return null;
        if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return null;
        var target = event.target;
        if (!target || !target.closest) return null;

        var chip = target.closest(CHIP_SELECTOR);
        if (!chip || chip.classList.contains('is-busy-elsewhere')) return null;

        // A control inside the chip (the x, the trainee +, ...) keeps its own meaning.
        var own = target.closest(OWN_ACTION_SELECTOR);
        if (own && chip.contains(own)) return null;

        // Releasing a text selection that started in the chip is not a request for details.
        var selection = window.getSelection ? window.getSelection() : null;
        if (selection && !selection.isCollapsed && chip.contains(selection.anchorNode)) return null;

        return annotatedGridOf(chip) ? chip : null;
    }

    // ---- the popover -------------------------------------------------------------------------------------------------

    function el(tag, className, text) {
        var node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = text;
        return node;
    }

    function fact(list, term, value) {
        if (value === null || value === undefined || value === '') return;
        list.appendChild(el('dt', null, term));
        list.appendChild(el('dd', null, value));
    }

    function timeRange(item) {
        if (item.startTime && item.endTime) return item.startTime + '–' + item.endTime;
        return item.startTime || item.endTime || '';
    }

    function renderItem(item, S) {
        var section = el('section', 'assignment-details__item');
        var kindLabel = ({ shift: S.shift, chore: S.chore, duty: S.duty })[item.type] || item.type;
        section.appendChild(el('span', 'assignment-details__kind', kindLabel));
        section.appendChild(el('h3', 'assignment-details__title', item.title));

        var facts = el('dl', 'assignment-details__facts');
        fact(facts, S.date, item.date);
        fact(facts, S.time, timeRange(item));
        fact(facts, kindLabel, item.typeName);
        fact(facts, S.assignee, item.assignee);
        fact(facts, S.trainee, item.trainee);
        section.appendChild(facts);

        var note = el('div', 'assignment-details__note');
        note.appendChild(el('span', 'assignment-details__note-label', S.note));
        var hasNote = typeof item.note === 'string' && item.note.trim() !== '';
        // dir=auto: a Hebrew note in an English page (and the reverse) reads in its own direction.
        var text = el('p', 'assignment-details__note-text' + (hasNote ? '' : ' assignment-details__note-text--empty'),
            hasNote ? item.note : S.noNote);
        text.setAttribute('dir', 'auto');
        note.appendChild(text);
        section.appendChild(note);
        return section;
    }

    function buildShell(S) {
        var root = el('div', 'assignment-details');
        root.setAttribute('role', 'dialog');
        root.setAttribute('aria-modal', 'false');
        root.setAttribute('aria-label', S.dialog);
        root.setAttribute('tabindex', '-1');

        var header = el('div', 'assignment-details__header');
        header.appendChild(el('span', 'assignment-details__kind', S.dialog));
        var closeButton = el('button', 'assignment-details__close', '×');
        closeButton.type = 'button';
        closeButton.setAttribute('aria-label', S.close);
        closeButton.setAttribute('title', S.close);
        closeButton.addEventListener('click', function (e) {
            e.stopPropagation();
            close();
        });
        header.appendChild(closeButton);
        root.appendChild(header);

        var body = el('div', 'assignment-details__body');
        body.setAttribute('aria-live', 'polite');
        root.appendChild(body);
        return { root: root, body: body };
    }

    function setBodyMessage(body, text, isError) {
        body.textContent = '';
        body.appendChild(el('p', 'assignment-details__status' + (isError ? ' assignment-details__status--error' : ''), text));
    }

    /** Next to the chip, inside the viewport, mirrored for RTL pages. */
    function position(chip) {
        if (!popover || !chip.isConnected) return;
        var rect = chip.getBoundingClientRect();
        var width = popover.offsetWidth;
        var height = popover.offsetHeight;
        var viewportW = document.documentElement.clientWidth;
        var viewportH = document.documentElement.clientHeight;
        var rtl = window.getComputedStyle(document.documentElement).direction === 'rtl';

        // Start edge aligned with the chip's start edge (left in LTR, right in RTL).
        var left = rtl ? rect.right - width : rect.left;
        left = Math.max(VIEWPORT_MARGIN, Math.min(left, viewportW - width - VIEWPORT_MARGIN));

        var top = rect.bottom + ANCHOR_GAP;
        if (top + height > viewportH - VIEWPORT_MARGIN) {
            var above = rect.top - ANCHOR_GAP - height;
            top = above >= VIEWPORT_MARGIN ? above : Math.max(VIEWPORT_MARGIN, viewportH - height - VIEWPORT_MARGIN);
        }
        popover.style.left = Math.round(left) + 'px';
        popover.style.top = Math.round(top) + 'px';
    }

    // ---- open / close -----------------------------------------------------------------------------------------------

    function removePopover() {
        if (inFlight) {
            try { inFlight.abort(); } catch (e) { /* already settled */ }
            inFlight = null;
        }
        requestToken++;
        if (popover && popover.parentNode) popover.parentNode.removeChild(popover);
        popover = null;
        document.removeEventListener('keydown', onKeyDown, true);
        document.removeEventListener('mousedown', onOutsidePointer, true);
        document.removeEventListener('calendar:grid-refreshed', onGridRefreshed);
        window.removeEventListener('resize', onViewportChange);
        window.removeEventListener('scroll', onViewportChange, true);
    }

    function close() {
        if (!popover) return;
        var chip = openerChip;
        openerChip = null;
        removePopover();
        // Back to where the user was; a chip the grid replaced meanwhile has nothing to focus.
        if (chip && chip.isConnected && typeof chip.focus === 'function') {
            var hadTabindex = chip.hasAttribute('tabindex');
            if (!hadTabindex) chip.setAttribute('tabindex', '-1');
            chip.focus({ preventScroll: true });
            if (!hadTabindex) chip.removeAttribute('tabindex');
        }
    }

    function isOpen() {
        return popover !== null;
    }

    function onKeyDown(e) {
        if (e.key === 'Escape' && popover) {
            e.preventDefault();
            e.stopPropagation();
            close();
        }
    }

    function onOutsidePointer(e) {
        if (!popover || popover.contains(e.target)) return;
        // A click on another chip opens that chip's details (the click handler runs next); anything else just closes.
        removePopover();
        openerChip = null;
    }

    function onGridRefreshed() {
        // The rows were replaced: the chip this popover is about may be gone, and its text may be stale.
        removePopover();
        openerChip = null;
    }

    function onViewportChange() {
        if (popover && openerChip) position(openerChip);
    }

    function open(chip) {
        if (!chip || !chip.isConnected) return false;
        var grid = annotatedGridOf(chip);
        if (!grid) return false;
        var params = queryFor(chip, grid);
        if (!params) return false;

        if (popover) removePopover();
        var S = labels();
        var shell = buildShell(S);
        popover = shell.root;
        openerChip = chip;
        setBodyMessage(shell.body, S.loading, false);
        document.body.appendChild(popover);
        position(chip);
        popover.focus({ preventScroll: true });

        document.addEventListener('keydown', onKeyDown, true);
        document.addEventListener('mousedown', onOutsidePointer, true);
        document.addEventListener('calendar:grid-refreshed', onGridRefreshed);
        window.addEventListener('resize', onViewportChange);
        window.addEventListener('scroll', onViewportChange, true);

        var token = ++requestToken;
        var controller = typeof AbortController === 'function' ? new AbortController() : null;
        inFlight = controller;

        fetch(ENDPOINT + '?' + params.toString(), {
            method: 'GET',
            credentials: 'same-origin',
            headers: { 'X-Requested-With': 'XMLHttpRequest', 'Accept': 'application/json' },
            cache: 'no-store',
            signal: controller ? controller.signal : undefined
        }).then(function (response) {
            if (!response.ok) {
                // 404 is "not shown here / not yours / gone": one answer, no detail to show.
                throw new Error('status ' + response.status);
            }
            return response.json();
        }).then(function (data) {
            if (token !== requestToken || !popover) return;   // closed or superseded meanwhile
            var items = data && Array.isArray(data.items) ? data.items : [];
            if (items.length === 0) throw new Error('no items');
            shell.body.textContent = '';
            items.forEach(function (item) { shell.body.appendChild(renderItem(item, S)); });
            position(chip);
        }).catch(function (error) {
            if (error && error.name === 'AbortError') return;
            if (token !== requestToken || !popover) return;
            setBodyMessage(shell.body, S.loadFailed, true);
            position(chip);
        });
        return true;
    }

    // ---- wiring -----------------------------------------------------------------------------------------------------

    // One delegated listener in the bubble phase: the controls inside a chip (x, trainee +) handle their own click
    // first and are skipped above; nothing is captured or stopped, so every other handler of the page runs as before.
    document.addEventListener('click', function (event) {
        var chip = shouldOpenFor(event);
        if (chip) open(chip);
    });

    window.CalendarAssignmentDetails = { open: open, close: close, isOpen: isOpen };
})();
