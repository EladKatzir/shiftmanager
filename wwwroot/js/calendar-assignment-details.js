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
 * overflow must not clip it), positioned with logical-direction awareness, and closed by Escape, the close button, a
 * press outside, or the grid being refreshed (the popover then shows stale text); scrolling or resizing only moves it.
 *
 * Focus (EVT-04-FX): whichever way it closes, the focus goes back to the chip / badge that opened it, even though a
 * chip is not natively focusable: the module gives it a temporary tabindex="-1" and takes it off again only when the
 * chip loses the focus (taking it off at once makes the browser drop the focus to the body). A chip that has a tabindex
 * of its own, or is a native control, is left exactly as it is. Where the focus goes, in this order, first that accepts it:
 *     opener   the chip that opened the popover, if it is still in the document;
 *     chip     the same chip found again in the same cell (the grid refresh replaced the markup);
 *     cell     that cell (a grid cell is a tab stop of its own);
 *     grid     the grid root of the same view (temporary tabindex, as for a chip);
 *     none     nothing of the view is left: the focus stays where the browser put it (the body).
 * Nothing is moved ("kept") when the focus is already on something else when the popover closes: it is not modal, and a
 * press on a text box or another control keeps what that control took. A press elsewhere on the page that takes no
 * focus (the browser clears the focus for it AFTER this module's listener ran) is restored from a 0 ms timer.
 * Opening a popover from another chip while one is open makes THAT chip the opener.
 *
 * Pointer only for now: a chip is not a tab stop (that is a markup change of the shared row partial, outside this
 * task), so there is no keyboard way to open it; once it is open, focus is inside the popover and Escape closes it.
 *
 * LEG-03 (D13, D40; AC 20): the same popover also opens the details of a legacy PERSON NOTE (type B, the grey text chips and
 * the 📝 badges of every calendar). The server marks such an element `data-legacy-note="B" data-legacy-id="{entry id}"` (only
 * while the switch is on, only when the grid root carries `data-legacy-note-scope`), and the script asks
 *     GET /Api/Calendar/Annotations/LegacyNote?type=B&id=&scope=
 * It shows who the note is about, its text, who wrote it and when, and - only when the server says `actions.canDelete` - a
 * Delete button behind a two-step confirmation (no native confirm), which calls the page's own `window.deleteTextEntry(id)`
 * (calendar-inline-edit.js: the same POST, toast and grid refresh as the x on the chip). The button is a courtesy of the
 * server's answer, never a decision of this file: DeleteTextEntry still enforces its rule.
 *
 * The focus contract above holds for these openers too: a legacy note chip or badge is a plain element, so it gets the same
 * temporary tabindex="-1", and after a grid refresh it is found again by its note id (`data-legacy-id`) in the same cell,
 * else its cell, else the grid root of the same view. A grid that names only a legacy scope (`data-legacy-note-scope`, the
 * Overview and Team grids have no annotation scope yet) is a view of that scope for this purpose.
 *
 * LEG-02 (D13, D17, D40; AC 20): the same popover opens the details of a legacy OVERVIEW NOTE (type C: the note text of an Overview
 * or Team cell, the 📋 chip of a By Person row, the 📋 badge of a By Shift or On-Call cell). The server marks it
 * `data-legacy-note="C" data-legacy-id="{entry id}"` (the same two attributes, the same conditions) and the script asks
 *     GET /Api/Calendar/Annotations/LegacyNote?type=C&id=&scope=[&surface=team]
 * It shows who the note is about, its text, WHEN IT WAS LAST UPDATED and who first created it, labelled as the creator: nothing
 * records who last edited an overview note, so a note that was edited says so and no writer is ever named. Only when the server
 * says `actions.canEdit` (the Overview of the note's own desk, a holder of the note right, never the Team page) is there an
 * Edit button: it closes the popover and opens the Overview's own note editor (calendar-overview-notes.js, the "noteModal") on
 * the note, by its id, whose Save and Delete go to `Overview?handler=SaveLegacyNote`. A page without that editor never shows
 * the button. A grid that says `data-calendar-surface="team"` adds `surface=team`, which only ever narrows the actions.
 *
 * Node (tests/js) gets the DOM-free pieces through module.exports and nothing else (it has no page to wire): the focus
 * helpers (tests/js/assignment_details_focus_test.js) and the legacy-note request, timestamp, delete eligibility and view of
 * the response (tests/js/legacy-note-details.test.js). In a browser the file wires itself.
 *
 * Public API: window.CalendarAssignmentDetails = { open(chipEl), close(), isOpen(), lastFocusReturn() }
 * (lastFocusReturn: where the close of the CURRENT popover put the focus: "opener" | "chip" | "cell" | "grid" | "kept" | "none";
 * null while a popover is open, and for an outside press until its restore ran, and before any close).
 */
(function () {
    'use strict';

    var ENDPOINT = '/Api/Calendar/Annotations/AssignmentDetails';
    var CHIP_SELECTOR = '.excel-calendar__assignment[data-details-type]';
    var GRID_SELECTOR = '.excel-calendar[data-annotation-scope]';
    var CELL_SELECTOR = '.excel-calendar__cell';
    // Anything inside a chip that has an action of its own. The trainee picker is injected into the cell at run time.
    var OWN_ACTION_SELECTOR = [
        'button', 'a', 'select', 'input', 'textarea', 'label',
        '.excel-calendar__remove-btn', '.excel-calendar__add-trainee-btn', '.excel-calendar__trainee-remove-btn',
        '.excel-calendar__trainee-picker', '.cal-ctx-ind', '.cal-notes-marker'
    ].join(',');
    var KNOWN_TYPES = { shift: true, chore: true, duty: true };
    var VIEWPORT_MARGIN = 8;
    var ANCHOR_GAP = 6;

    // ---- LEG-03: the DOM-free core (also what Node loads) -------------------------------------------------------------

    var LEGACY_ENDPOINT = '/Api/Calendar/Annotations/LegacyNote';
    var LEGACY_CHIP_SELECTOR = '[data-legacy-note="B"]';
    // LEG-02: a legacy OVERVIEW note (C) opens the same popover; every opener of the popover is a person note OR an overview note.
    var LEGACY_NOTE_SELECTOR = LEGACY_CHIP_SELECTOR + ',[data-legacy-note="C"]';
    var LEGACY_GRID_SELECTOR = '.excel-calendar[data-legacy-note-scope]';
    // A calendar view for the focus return: a grid that names an annotation scope or a legacy-note scope (Overview and Team
    // have only the second until they get an annotation config of their own).
    var ANY_GRID_SELECTOR = GRID_SELECTOR + ',' + LEGACY_GRID_SELECTOR;
    // The spelling of a calendar scope key (shifts:1:2, shifts:1:tech, shifts:1:2:tab3, chores:1, onduty:1, overview:1):
    // anything else is never sent, so the server only ever sees a request it can parse.
    var LEGACY_SCOPE_PATTERN = /^[a-z]+:[A-Za-z0-9]+(?::[A-Za-z0-9]+)*$/;
    var TIMESTAMP_PATTERN = /^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})?$/;

    /**
     * `type=B&id=&scope=` for a flagged note (`type` = 'B' by default, or 'C' for a legacy overview note, LEG-02), or null when the
     * element does not say enough (nothing is then sent). `surface` = 'team' (the Team page's grid) adds `surface=team`, which only
     * ever narrows what the server offers; any other value adds nothing.
     */
    function legacyNoteQuery(idText, scope, type, surface) {
        if (typeof idText !== 'string' || !/^[0-9]{1,9}$/.test(idText)) return null;
        var id = parseInt(idText, 10);
        if (!(id > 0)) return null;
        if (typeof scope !== 'string' || scope.length === 0 || scope.length > 100 || !LEGACY_SCOPE_PATTERN.test(scope)) return null;
        var kind = type === undefined || type === null ? 'B' : type;
        if (kind !== 'B' && kind !== 'C') return null;
        var params = new URLSearchParams();
        params.set('type', kind);
        params.set('id', String(id));
        params.set('scope', scope);
        if (surface === 'team') params.set('surface', 'team');
        return params.toString();
    }

    /** Which legacy kind a flagged element is: 'C' for `data-legacy-note="C"`, else 'B'. */
    function noteKindOf(el) {
        return el && typeof el.getAttribute === 'function' && el.getAttribute('data-legacy-note') === 'C' ? 'C' : 'B';
    }

    /** The server sends the stored UTC time with no offset ("2026-12-12T09:30:00"): that is UTC, not the browser's local
     *  time. An explicit offset is kept. Anything that is not a real timestamp (or the CLR's default value) is null. */
    function parseCreatedAt(text) {
        if (typeof text !== 'string' || !TIMESTAMP_PATTERN.test(text)) return null;
        var normalised = text.replace(/(\.[0-9]{3})[0-9]+/, '$1');
        if (!/(Z|[+-][0-9]{2}:[0-9]{2})$/.test(normalised)) normalised += 'Z';
        var date = new Date(normalised);
        if (isNaN(date.getTime()) || date.getUTCFullYear() < 1970) return null;
        return date;
    }

    /** Whether the response offers Delete: only an explicit `actions.canDelete === true` on a note that has an id. */
    function offersDelete(data) {
        return !!data && typeof data === 'object' && Number.isInteger(data.id) && data.id > 0
            && !!data.actions && typeof data.actions === 'object' && data.actions.canDelete === true;
    }

    /** LEG-02: whether the response offers Edit: only an explicit `actions.canEdit === true` on a note that has an id. */
    function offersEdit(data) {
        return !!data && typeof data === 'object' && Number.isInteger(data.id) && data.id > 0
            && !!data.actions && typeof data.actions === 'object' && data.actions.canEdit === true;
    }

    /** What the popover shows, from a LegacyNote?type=B|C response: plain data only (the DOM code uses textContent). */
    function noteView(data) {
        var d = data && typeof data === 'object' ? data : {};
        var text = typeof d.text === 'string' ? d.text : '';
        var subject = d.subject && typeof d.subject === 'object' ? d.subject : {};
        var creator = d.creator && typeof d.creator === 'object' ? d.creator : {};
        return {
            // LEG-02: 'C' for a legacy overview note (its response has no author: it names the creator and the last update)
            kind: d.type === 'C' ? 'C' : 'B',
            id: Number.isInteger(d.id) && d.id > 0 ? d.id : 0,
            subject: typeof subject.name === 'string' ? subject.name : '',
            subjectId: Number.isInteger(subject.id) && subject.id > 0 ? subject.id : 0,
            text: text,
            hasText: text.trim() !== '',
            author: typeof d.authorName === 'string' ? d.authorName : '',
            authorDeleted: d.authorDeleted === true,
            date: typeof d.date === 'string' ? d.date : '',
            created: parseCreatedAt(d.createdAt),
            lastUpdated: parseCreatedAt(d.lastUpdatedAt),
            edited: d.edited === true,
            // only an explicit true says the last editor is known (an unedited note was written by its creator)
            editorRecorded: d.editorRecorded === true,
            creator: typeof creator.name === 'string' ? creator.name : '',
            creatorDeleted: creator.deleted === true,
            canDelete: offersDelete(d),
            canEdit: offersEdit(d)
        };
    }

    /** How long after the confirming Delete the second half of a double-click is still taken for an echo of it. */
    var ECHO_WINDOW_MS = 500;

    /**
     * Whether a press is the second (or later) half of a double-click that confirmed Delete: the browser counts the clicks of
     * a sequence in `event.detail`, so the confirming click is 1 and what follows within the window is above 1. A new press of
     * the user's own after the window, or the first click of a new sequence (detail 1), is not an echo. `elapsedMs` below 0
     * (a clock that went backwards) is never an echo.
     */
    function isEchoOfDoubleClick(detail, elapsedMs) {
        return typeof detail === 'number' && detail > 1 && typeof elapsedMs === 'number' && elapsedMs >= 0 && elapsedMs <= ECHO_WINDOW_MS;
    }

    /** N-2: an Overview answer never carries the source row's note, so "no note" would be a claim the page cannot make. */
    function offersNoteLine(scope) {
        return !(typeof scope === 'string' && scope.indexOf('overview:') === 0);
    }

    var core = {
        offersNoteLine: offersNoteLine,
        LEGACY_ENDPOINT: LEGACY_ENDPOINT,
        ECHO_WINDOW_MS: ECHO_WINDOW_MS,
        isEchoOfDoubleClick: isEchoOfDoubleClick,
        legacyNoteQuery: legacyNoteQuery,
        parseCreatedAt: parseCreatedAt,
        offersDelete: offersDelete,
        noteView: noteView,
        offersEdit: offersEdit,
        noteKindOf: noteKindOf,
        // EVT-04-FX: the DOM-free focus helpers (function declarations, defined below)
        focusIsLost: focusIsLost,
        giveFocus: giveFocus,
        returnFocus: returnFocus
    };

    var popover = null;      // the open popover element
    var openerChip = null;   // the chip that opened it (focus returns there)
    var openerRef = null;    // what finds that chip again if a grid refresh replaced it (see describeOpener)
    var lastReturn = null;   // where the last close put the focus (returnFocus' answer), for diagnostics and the browser checks
    var requestToken = 0;    // a newer open supersedes an older, slower response
    var inFlight = null;     // AbortController of the request in flight
    var deleteRef = null;    // after Delete: what finds the opener's place again (see followUpAfterDelete); null = nothing armed
    var echoSince = null;    // after Delete: Date.now() of the confirmation while the double-click guard is in force (see armEchoGuard)

    // ---- focus return: DOM-free (the elements and the document are passed in, so tests/js drives it under Node) -----------

    /** True when the focus is nowhere: no active element, the body or root element, or an element that has left the document. */
    function focusIsLost(doc) {
        var active = doc.activeElement;
        return !active || active === doc.body || active === doc.documentElement || active.isConnected === false;
    }

    /**
     * Focuses `el` and says whether it holds the focus now. A plain element (a chip) is not focusable by itself: it gets a
     * temporary tabindex="-1", which stays until the element loses the focus; removing it right away makes the browser
     * drop the focus again at the next rendering update (the focus fix-up for an element that stopped being focusable).
     * An element with a tabindex of its own, or a native control, is left as it is. If the element cannot take the focus
     * (not rendered), the temporary tabindex is taken off again.
     */
    function giveFocus(el, doc) {
        if (!el || typeof el.focus !== 'function') return false;
        var added = false;
        if (!el.hasAttribute('tabindex') && !(el.tabIndex >= 0)) {
            el.setAttribute('tabindex', '-1');
            added = true;
        }
        el.focus({ preventScroll: true });
        var took = doc.activeElement === el;
        if (added) {
            if (took) {
                var onBlur = function () {
                    // The window losing the focus blurs the element too, but it stays the active element: keep the tabindex
                    // then, or the focus would be dropped when the window comes back.
                    if (doc.activeElement === el) return;
                    el.removeEventListener('blur', onBlur);
                    if (el.getAttribute('tabindex') === '-1') el.removeAttribute('tabindex');
                };
                el.addEventListener('blur', onBlur);
            } else {
                el.removeAttribute('tabindex');
            }
        }
        return took;
    }

    /**
     * Puts the focus back after the popover went away. `env`: { doc, opener, refind: { chip(), cell(), grid() } }, where
     * the refind functions look the element up in the live page NOW and return an element or null.
     * Returns 'kept' (the focus was somewhere else already: nothing is moved), or where it went: 'opener' | 'chip' |
     * 'cell' | 'grid', or 'none' when no candidate was left or none accepted the focus.
     */
    function returnFocus(env) {
        var doc = env.doc;
        if (!focusIsLost(doc)) return 'kept';
        var refind = env.refind || {};
        var steps = [
            ['opener', function () { return env.opener; }],
            ['chip', refind.chip],
            ['cell', refind.cell],
            ['grid', refind.grid]
        ];
        for (var i = 0; i < steps.length; i++) {
            var find = steps[i][1];
            var target = typeof find === 'function' ? find() : null;
            if (target && target.isConnected && giveFocus(target, doc)) return steps[i][0];
        }
        return 'none';
    }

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
            duty: L.OnDuty || 'On duty',
            // R126: AC 20 says a person note is "styled as legacy": its popover carries the same name the legacy day notes have
            legacyDialog: L.Annotation_LegacyNote || 'Legacy note',
            writtenBy: L.LegacyNote_WrittenBy || 'Written by',
            addedOn: L.LegacyNote_AddedOn || 'Added',
            deleteNote: L.LegacyNote_Delete || 'Delete note',
            deleteConfirm: L.LegacyNote_DeleteConfirm || 'Delete this note? This cannot be undone.',
            legacyLoadFailed: L.LegacyNote_LoadFailed || 'The note could not be loaded.',
            deleteFailed: L.LegacyNote_DeleteFailed || 'The note could not be deleted.',
            // LEG-02: a legacy overview note says when it was last updated and who first created it (never who wrote it)
            lastUpdated: L.LastUpdated || 'Last updated',
            createdBy: L.CreatedBy || 'Created by',
            editorNotRecorded: L.LegacyNote_EditorNotRecorded || 'Who last edited this note is not recorded.',
            editNote: L.EditNote || 'Edit note',
            del: L.Delete || 'Delete',
            cancel: L.Cancel || 'Cancel'
        };
    }

    // ---- reading the click -------------------------------------------------------------------------------------------

    /** The grid root when the annotation surface is on for it, else null. */
    function annotatedGridOf(el) {
        var grid = el && el.closest ? el.closest(GRID_SELECTOR) : null;
        if (!grid || !grid.hasAttribute('data-annotations-enabled')) return null;
        return grid;
    }

    /** LEG-03: the grid root when it names the scope its person notes open under, else null (switch off, or no scope). */
    function legacyGridOf(el) {
        return el && el.closest ? el.closest(LEGACY_GRID_SELECTOR) : null;
    }

    function isLegacyNote(el) {
        return !!el && !!el.matches && el.matches(LEGACY_NOTE_SELECTOR);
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

        var chip = target.closest(CHIP_SELECTOR + ',' + LEGACY_NOTE_SELECTOR);
        if (!chip || chip.classList.contains('is-busy-elsewhere')) return null;

        // A control inside the chip (the x, the trainee +, ...) keeps its own meaning.
        var own = target.closest(OWN_ACTION_SELECTOR);
        if (own && chip.contains(own)) return null;

        // Releasing a text selection that started in the chip is not a request for details.
        var selection = window.getSelection ? window.getSelection() : null;
        if (selection && !selection.isCollapsed && chip.contains(selection.anchorNode)) return null;

        return (isLegacyNote(chip) ? legacyGridOf(chip) : annotatedGridOf(chip)) ? chip : null;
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

    function renderItem(item, S, scope) {
        var section = el('section', 'assignment-details__item');
        var kindLabel = ({ shift: S.shift, chore: S.chore, duty: S.duty })[item.type] || item.type;
        section.appendChild(el('span', 'assignment-details__kind', kindLabel));
        // FX-6 (QA-02b1 a11y): h2, not h3 - the details panel is a dialog opened from a page whose last heading is an h1/h2, so an h3 skipped a level (axe heading-order)
        section.appendChild(el('h2', 'assignment-details__title', item.title));

        var facts = el('dl', 'assignment-details__facts');
        fact(facts, S.date, item.date);
        fact(facts, S.time, timeRange(item));
        fact(facts, kindLabel, item.typeName);
        fact(facts, S.assignee, item.assignee);
        fact(facts, S.trainee, item.trainee);
        section.appendChild(facts);

        if (!offersNoteLine(scope)) return section;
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

    function buildShell(S, dialogLabel) {
        var root = el('div', 'assignment-details');
        root.setAttribute('role', 'dialog');
        root.setAttribute('aria-modal', 'false');
        root.setAttribute('aria-label', dialogLabel);
        root.setAttribute('tabindex', '-1');

        var header = el('div', 'assignment-details__header');
        header.appendChild(el('span', 'assignment-details__kind', dialogLabel));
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

    /** What identifies the opener again after a grid refresh replaced its markup (a chip has no id of its own in the DOM). */
    function describeOpener(chip) {
        var cell = chip.closest(CELL_SELECTOR);
        var grid = chip.closest(ANY_GRID_SELECTOR);
        return {
            scope: grid ? gridScope(grid) : null,
            rowId: cell ? cell.getAttribute('data-row-id') : null,
            date: cell ? cell.getAttribute('data-date') : null,
            type: chip.getAttribute('data-details-type'),
            id: chip.getAttribute('data-details-id'),
            userId: chip.getAttribute('data-user-id'),
            // LEG-03: a person note chip / badge has no details type; it is the same note by its entry id
            legacyId: isLegacyNote(chip) ? chip.getAttribute('data-legacy-id') : null
        };
    }

    /** The scope a view is known by: its annotation scope, else its legacy-note scope (the same value where both exist). */
    function gridScope(grid) {
        return grid.getAttribute('data-annotation-scope') || grid.getAttribute('data-legacy-note-scope');
    }

    /** Look-ups into the live page for returnFocus: the same chip in the same cell, that cell, the grid root of the same view. */
    function refindFor(ref) {
        function cell() {
            if (!ref || !ref.rowId || !ref.date) return null;
            var cells = document.querySelectorAll(CELL_SELECTOR);
            for (var i = 0; i < cells.length; i++) {
                if (cells[i].getAttribute('data-row-id') !== ref.rowId || cells[i].getAttribute('data-date') !== ref.date) continue;
                // Row ids and dates repeat across views: only a cell of the opener's own view (same grid scope) counts.
                var gridOfCell = cells[i].closest(ANY_GRID_SELECTOR);
                if (gridOfCell && gridScope(gridOfCell) === ref.scope) return cells[i];
            }
            return null;
        }
        return {
            cell: cell,
            chip: function () {
                var c = cell();
                if (!c) return null;
                if (ref.legacyId) {
                    // LEG-03: a person note is the same note by its entry id, whatever it is drawn as (chip or badge)
                    var notes = c.querySelectorAll(LEGACY_NOTE_SELECTOR);
                    for (var n = 0; n < notes.length; n++) {
                        if (notes[n].getAttribute('data-legacy-id') === ref.legacyId) return notes[n];
                    }
                    return null;
                }
                var chips = c.querySelectorAll(CHIP_SELECTOR);
                for (var i = 0; i < chips.length; i++) {
                    if (chips[i].getAttribute('data-details-type') !== ref.type) continue;
                    var id = chips[i].getAttribute('data-details-id');
                    // A chip with an id is the same chip by (kind, id); an overlay chip (no id) by (kind, person) in this cell.
                    if (ref.id ? id === ref.id : (!id && chips[i].getAttribute('data-user-id') === ref.userId)) return chips[i];
                }
                return null;
            },
            grid: function () {
                var grids = document.querySelectorAll(ANY_GRID_SELECTOR);
                for (var i = 0; i < grids.length; i++) {
                    if (ref && gridScope(grids[i]) === ref.scope) return grids[i];
                }
                return null;
            }
        };
    }

    function restoreFocus(opener, ref) {
        lastReturn = returnFocus({ doc: document, opener: opener, refind: refindFor(ref) });
    }

    function close() {
        if (!popover) return;
        var opener = openerChip, ref = openerRef;
        openerChip = null;
        openerRef = null;
        removePopover();
        // Back to where the user was (removing the popover dropped the focus it held).
        restoreFocus(opener, ref);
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
        var opener = openerChip, ref = openerRef;
        lastReturn = null;       // until the restore below has run (a late restore of an earlier press may have left an answer)
        removePopover();
        openerChip = null;
        openerRef = null;
        // The browser moves the focus for this very press (onto the control that was pressed, or nowhere) AFTER this
        // listener returns, and that would undo a restore made here. So it is done once the press has had its effect, and
        // only if the press left the focus nowhere; a control that took it (a text box) or the popover that the click on
        // another chip opens keeps it (returnFocus: 'kept').
        window.setTimeout(function () { restoreFocus(opener, ref); }, 0);
    }

    function onGridRefreshed() {
        // The rows were replaced: the chip this popover is about may be gone, and its text may be stale. The focus it
        // held must not be lost with it: the chip is looked up again in the new markup (the old element is detached).
        var opener = openerChip, ref = openerRef;
        removePopover();
        openerChip = null;
        openerRef = null;
        restoreFocus(opener, ref);
    }

    function onViewportChange() {
        if (popover && openerChip) position(openerChip);
    }

    /**
     * Shows the popover next to `chip`, loads `url` and hands the JSON to `render(data, body)` (which throws when the
     * response is not usable). `dialogLabel` names the dialog; `failedText` is what a failed or empty load says.
     */
    function present(chip, S, dialogLabel, url, render, failedText) {
        if (popover) removePopover();
        disarmFollowUp();         // this popover's own refresh handling answers from now on
        disarmEchoGuard();
        var shell = buildShell(S, dialogLabel);
        popover = shell.root;
        openerChip = chip;
        openerRef = describeOpener(chip);
        lastReturn = null;       // it describes the close of THIS popover, never an earlier one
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

        fetch(url, {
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
            render(data, shell.body);
            position(chip);
        }).catch(function (error) {
            if (error && error.name === 'AbortError') return;
            if (token !== requestToken || !popover) return;
            setBodyMessage(shell.body, failedText, true);
            position(chip);
        });
    }

    function renderItems(data, body, S, scope) {
        var items = data && Array.isArray(data.items) ? data.items : [];
        if (items.length === 0) throw new Error('no items');
        body.textContent = '';
        items.forEach(function (item) { body.appendChild(renderItem(item, S, scope)); });
    }

    // ---- LEG-03: the details of a legacy person note ------------------------------------------------------------------

    function formatWhen(date) {
        try {
            return date.toLocaleString(document.documentElement.lang || undefined, { dateStyle: 'medium', timeStyle: 'short' });
        } catch (e) {
            return date.toLocaleString();
        }
    }

    function button(className, text, onClick) {
        var b = el('button', 'assignment-details__button ' + className, text);
        b.type = 'button';
        b.addEventListener('click', function (e) {
            e.stopPropagation();
            onClick(b);
        });
        return b;
    }

    /**
     * After Delete the popover is already gone and the page's own refresh is under way, so nobody listens for the grid swap
     * any more. This is the one listener that does, once: the refresh gives the focus back to the cell that held it when the
     * refresh STARTED (that is why the popover closes first, see renderDeleteActions), and when that cell is gone, or the
     * refresh could not refocus it, the focus is put back the way a refresh with an open popover does it (the same note by its
     * entry id, its cell, the grid root), so it never ends up on the body. lastFocusReturn() then says where it ended up:
     * 'kept' when the refresh itself had put it somewhere.
     *
     * It is a safety net for the time right after the delete, not a claim on the focus: the user's next key or mouse press
     * ends it (onInputAfterDelete), so a refresh that comes later (someone else's edit) never pulls the focus back from where
     * the user put it. After a FAILED delete no refresh comes at all, so that press is what disarms the net.
     */
    function followUpAfterDelete() {
        var ref = deleteRef;
        disarmFollowUp();
        if (ref) lastReturn = returnFocus({ doc: document, opener: null, refind: refindFor(ref) });
    }

    /** The user acted: a key or a mouse press. A held key (the auto-repeat of the Enter that confirmed) and the echo of the
     *  confirming double-click are not the user acting. */
    function onInputAfterDelete(event) {
        if (event && event.repeat) return;
        if (event && echoSince !== null && isEchoOfDoubleClick(event.detail, Date.now() - echoSince)) return;
        disarmFollowUp();
    }

    function armFollowUp(ref) {
        disarmFollowUp();
        deleteRef = ref;
        document.addEventListener('calendar:grid-refreshed', followUpAfterDelete);
        document.addEventListener('mousedown', onInputAfterDelete, true);
        document.addEventListener('keydown', onInputAfterDelete, true);
    }

    function disarmFollowUp() {
        if (deleteRef === null) return;
        deleteRef = null;
        document.removeEventListener('calendar:grid-refreshed', followUpAfterDelete);
        document.removeEventListener('mousedown', onInputAfterDelete, true);
        document.removeEventListener('keydown', onInputAfterDelete, true);
    }

    var ECHO_EVENTS = ['mousedown', 'mouseup', 'click', 'dblclick'];

    /**
     * Confirming Delete removes the popover on the FIRST click of a double-click, so the second press would land on whatever
     * was under it (a cell, a chip that then opens, the x of a chip). For about half a second only the events of a click
     * sequence that is still counting (`detail` above 1) are swallowed in the capture phase; the first press of a new sequence
     * (detail 1) is the user's own: it passes, and it ends the guard, like the end of the window does.
     */
    function swallowEcho(event) {
        var elapsed = echoSince === null ? -1 : Date.now() - echoSince;
        if (elapsed < 0 || elapsed > ECHO_WINDOW_MS) {
            disarmEchoGuard();
            return;
        }
        if (isEchoOfDoubleClick(event.detail, elapsed)) {
            event.preventDefault();
            event.stopPropagation();
            return;
        }
        if (event.type === 'mousedown') disarmEchoGuard();
    }

    function armEchoGuard() {
        disarmEchoGuard();
        echoSince = Date.now();
        for (var i = 0; i < ECHO_EVENTS.length; i++) document.addEventListener(ECHO_EVENTS[i], swallowEcho, true);
    }

    function disarmEchoGuard() {
        if (echoSince === null) return;
        echoSince = null;
        for (var i = 0; i < ECHO_EVENTS.length; i++) document.removeEventListener(ECHO_EVENTS[i], swallowEcho, true);
    }

    /**
     * Delete, behind a second step (no native confirm): the first button only asks; the confirmation calls the page's own
     * deleteTextEntry (the same POST, toast and grid refresh as the x on the chip). Whether the server really deletes is still
     * DeleteTextEntry's decision.
     *
     * Order matters: the popover is closed BEFORE the delete runs. deleteTextEntry starts the grid refresh without awaiting it,
     * and that refresh notes the cell that holds the focus at that moment; closing afterwards would leave the focus inside the
     * popover then and on a chip the swap detaches later (the focus ends on the body). Closed first, the focus is on the opener
     * (back in its cell), so the refresh refocuses that cell in the new grid.
     *
     * A failure (403, 404, network) is reported by deleteTextEntry itself, with a toast: the popover is closed, the focus is on
     * the note (no refresh came, so the chip is still there), and the toast is the feedback. If it rejects or throws instead (a
     * bug, not a server answer) it goes to handleApiError (the same toast) or the console. If the page has no deleteTextEntry
     * at all nothing is closed: the popover says so and keeps the focus.
     *
     * The popover leaves on the first click of a double-click, so for half a second the rest of that click sequence is swallowed
     * (armEchoGuard) instead of falling through to the grid underneath; and the follow-up after the delete ends with the user's
     * next key or mouse press (armFollowUp), so a failed delete leaves nothing behind that could pull the focus back later.
     */
    function renderDeleteActions(view, S) {
        var actions = el('div', 'assignment-details__actions');
        actions.appendChild(button('assignment-details__button--danger', S.deleteNote, function () {
            actions.textContent = '';
            var question = el('p', 'assignment-details__confirm', S.deleteConfirm);
            question.setAttribute('role', 'alert');
            actions.appendChild(question);
            var cancel = button('', S.cancel, function () { close(); });
            var confirm = button('assignment-details__button--danger', S.del, function () {
                var run = window.deleteTextEntry;
                if (typeof run !== 'function') {
                    if (window.console && console.warn) console.warn('deleteTextEntry is not available on this page.');
                    actions.textContent = '';
                    var failed = el('p', 'assignment-details__confirm', S.deleteFailed);
                    failed.setAttribute('role', 'alert');
                    actions.appendChild(failed);
                    var closeButton = popover ? popover.querySelector('.assignment-details__close') : null;
                    if (closeButton) closeButton.focus({ preventScroll: true });
                    return;
                }
                var onFailure = function (error) {
                    if (window.console && console.warn) console.warn('[calendar] deleting the note failed', error);
                    if (typeof window.handleApiError === 'function') window.handleApiError(null, error);
                };
                var ref = openerRef;
                close();                    // focus back on the opener first: the refresh below notes where the focus is
                armFollowUp(ref);
                armEchoGuard();             // the second half of a double-click would land on what was under the popover
                try { Promise.resolve(run(view.id)).catch(onFailure); } catch (e) { onFailure(e); }
            });
            actions.appendChild(confirm);
            actions.appendChild(cancel);
            cancel.focus({ preventScroll: true });
        }));
        return actions;
    }

    /**
     * LEG-02: Edit, for a legacy overview note the server says the caller may edit (`actions.canEdit`) - and only on a page that
     * has the Overview's note editor (the modal of calendar-overview-notes.js). The popover closes first (the focus goes back to the
     * note that opened it), then the editor opens on THIS note by its id, so its Save and Delete reach exactly this note.
     */
    function canOpenNoteEditor() {
        var notes = window.CalendarOverviewNotes;
        return !!notes && typeof notes.open === 'function' && !!document.getElementById('noteModal');
    }

    function renderEditActions(view, S) {
        var actions = el('div', 'assignment-details__actions');
        actions.appendChild(button('', S.editNote, function () {
            if (!canOpenNoteEditor()) return;
            close();
            window.CalendarOverviewNotes.open(view.subjectId, view.date, view.subject, view.text, view.id);
        }));
        return actions;
    }

    function renderLegacyNote(view, S) {
        var section = el('section', 'assignment-details__item');
        // Who the note is about, then what it says: the subject is the title, the text is the note.
        section.appendChild(el('h2', 'assignment-details__title', view.subject));

        var facts = el('dl', 'assignment-details__facts');
        fact(facts, S.date, view.date);
        section.appendChild(facts);

        var note = el('div', 'assignment-details__note');
        note.appendChild(el('span', 'assignment-details__note-label', S.note));
        // dir=auto: a Hebrew note in an English page (and the reverse) reads in its own direction.
        var text = el('p', 'assignment-details__note-text' + (view.hasText ? '' : ' assignment-details__note-text--empty'),
            view.hasText ? view.text : S.noNote);
        text.setAttribute('dir', 'auto');
        note.appendChild(text);
        section.appendChild(note);

        if (view.kind === 'C') {
            // DEF-COVR: when it was last updated, who first created it (labelled as the creator) and, once it was edited, that
            // nobody records the editor. Never "written by": any holder of the note right may overwrite a colleague's note.
            if (view.lastUpdated) section.appendChild(el('p', 'assignment-details__author', S.lastUpdated + ': ' + formatWhen(view.lastUpdated)));
            if (view.creator) section.appendChild(el('p', 'assignment-details__author', S.createdBy + ': ' + view.creator));
            if (view.edited && !view.editorRecorded) section.appendChild(el('p', 'assignment-details__author', S.editorNotRecorded));
            if (view.canEdit && canOpenNoteEditor()) section.appendChild(renderEditActions(view, S));
            return section;
        }

        if (view.author) section.appendChild(el('p', 'assignment-details__author', S.writtenBy + ': ' + view.author));
        if (view.created) section.appendChild(el('p', 'assignment-details__author', S.addedOn + ': ' + formatWhen(view.created)));
        if (view.canDelete) section.appendChild(renderDeleteActions(view, S));
        return section;
    }

    function renderLegacyBody(data, body, S) {
        var view = noteView(data);
        if (view.id === 0) throw new Error('no note');
        body.textContent = '';
        body.appendChild(renderLegacyNote(view, S));
    }

    function openLegacy(chip) {
        var grid = legacyGridOf(chip);
        if (!grid) return false;
        // A badge may name its own scope (On-Call "all areas": the holder's own area); one that is malformed opens nothing,
        // it never falls back to the grid's scope.
        var ownScope = chip.getAttribute('data-legacy-scope');
        // LEG-02: the Team page's grid says so; the server then offers no action (it only ever narrows).
        var surface = grid.getAttribute('data-calendar-surface') === 'team' ? 'team' : null;
        var query = legacyNoteQuery(chip.getAttribute('data-legacy-id'), ownScope ? ownScope : grid.getAttribute('data-legacy-note-scope'),
            noteKindOf(chip), surface);
        if (!query) return false;
        var S = labels();
        present(chip, S, S.legacyDialog, LEGACY_ENDPOINT + '?' + query,
            function (data, body) { renderLegacyBody(data, body, S); }, S.legacyLoadFailed);
        return true;
    }

    function open(chip) {
        if (!chip || !chip.isConnected) return false;
        if (isLegacyNote(chip)) return openLegacy(chip);
        var grid = annotatedGridOf(chip);
        if (!grid) return false;
        var params = queryFor(chip, grid);
        if (!params) return false;

        var S = labels();
        present(chip, S, S.dialog, ENDPOINT + '?' + params.toString(),
            function (data, body) { renderItems(data, body, S, gridScope(grid)); }, S.loadFailed);
        return true;
    }

    // ---- Node (tests/js) --------------------------------------------------------------------------------------------

    // A page never takes this branch (it has a window): the DOM-free pieces (the focus helpers and the legacy-note core) are
    // handed to Node's test runner, and with no page there is nothing to wire.
    if (typeof module !== 'undefined' && module.exports && typeof window === 'undefined') {
        module.exports = core;
    }
    if (typeof document === 'undefined' || typeof window === 'undefined') return;

    // ---- wiring -----------------------------------------------------------------------------------------------------

    // One delegated listener in the bubble phase: the controls inside a chip (x, trainee +) handle their own click
    // first and are skipped above; nothing is captured or stopped, so every other handler of the page runs as before.
    document.addEventListener('click', function (event) {
        var chip = shouldOpenFor(event);
        if (chip) open(chip);
    });

    window.CalendarAssignmentDetails = {
        open: open,
        close: close,
        isOpen: isOpen,
        lastFocusReturn: function () { return lastReturn; }
    };
})();
