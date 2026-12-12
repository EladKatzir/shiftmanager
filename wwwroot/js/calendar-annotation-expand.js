/**
 * Free Text previews: overflow detection and the expand popover (UI-02; D31, D32, AC 16-17).
 *
 * The SERVER renders every annotation layer (Pages/Shared/Components/ExcelCalendarTable/_CellAnnotation.cshtml); this
 * file builds no annotation markup. It does two things:
 *   1. Overflow: a preview is clamped to two lines by CSS. The server shows the expand button (`button.cal-annot__expand`)
 *      when the text has more than the preview carries; for the rest, a text that still overflows the clamp in a narrow
 *      column gets its pre-rendered, hidden expand button revealed here (a measurement, no markup).
 *   2. The expand popover: a click on `.cal-annot__expand` or `.cal-notes-marker` opens a small read-only popover with the
 *      cell's full text, its notes and the other level, from
 *          GET /Api/Calendar/Annotations/Cell?scope=&kind=&date=&target=
 *      The popover is portaled to <body> (the grid's sticky layout and overflow must not clip it) and never grows a row.
 *      Nothing here writes; the editor and the notes panel belong to UI-03.
 *
 * Contract read from the DOM (05 §9): the grid root `.excel-calendar[data-annotation-scope]` that also carries the bare
 * `data-annotations-enabled`; the anchor from the band itself (`data-anchor-kind` / `data-anchor-target`, fragments and
 * headers) or from its row (`tr[data-anchor-kind]`) plus the cell's / header's `data-date`. A grid without the contract
 * is not touched: with the switch off the server renders none of it, and this file does nothing.
 *
 * Text only: every value from the server goes in through `textContent` (with `dir="auto"` for mixed Hebrew/English text),
 * line breaks stay through CSS (`white-space: pre-wrap`), never through markup. Closed by Escape, a click outside, the grid
 * being refreshed, scrolling or resizing; focus returns to the control that opened it. A second click on that same control
 * closes it (the press of the opener is not an "outside" press: UI-02-FX F6).
 *
 * Names (UI-02-FX F9): every marker, expand button, pencil and chip context indicator of the grid gets its full accessible name here,
 * at no server bytes: the server's short label + the row header's text + the date header's text (see nameControl). It runs with
 * measure(), so on the page load and after calendar:grid-refreshed. On THIS branch nothing listens for a cell patch yet: the live
 * patcher's `calendar:annotation-patched` hook (a listener that calls measure) exists once ne/ui-03a merges, and until then a
 * patched cell is named on the next refresh pass. UI-03b must call CalendarAnnotationExpand.nameControl(pencil, cell) for the
 * shared floating pencil (it is not inside any cell, so the grid pass leaves it to its owner).
 *
 * Public API: window.CalendarAnnotationExpand = { open(buttonEl), close(), isOpen(), measure(rootEl), nameControl(control, hostCell?) }.
 */
(function () {
    'use strict';

    var ENDPOINT = '/Api/Calendar/Annotations/Cell';
    var GRID_SELECTOR = '.excel-calendar[data-annotation-scope]';
    var TRIGGER_SELECTOR = '.cal-annot__expand, .cal-notes-marker';
    var VIEWPORT_MARGIN = 8;
    var ANCHOR_GAP = 6;
    var KINDS = { header: true, person: true, slot: true, duty: true };

    var popover = null;      // the open popover element
    var openerEl = null;     // the control that opened it (focus returns there)
    var requestToken = 0;    // a newer open supersedes an older, slower response
    var inFlight = null;     // AbortController of the request in flight
    var measureQueued = false;

    // ---- strings (looked up at call time: the localizer may arrive after this file) ----------------------------------

    function labels() {
        var L = window.AppLocalizer || {};
        return {
            close: L.Close || 'Close',
            showText: L.Annotation_ShowText || 'Show full text',
            loading: L.Loading || 'Loading...',
            failed: L.Annotation_PopoverFailed || 'The text could not be loaded.'
        };
    }

    // ---- reading the DOM ---------------------------------------------------------------------------------------------

    /** The grid root when the annotation surface is on for it, else null. */
    function annotatedGridOf(el) {
        var grid = el && el.closest ? el.closest(GRID_SELECTOR) : null;
        if (!grid || !grid.hasAttribute('data-annotations-enabled')) return null;
        return grid;
    }

    function isPositiveOrZeroInt(text) {
        return typeof text === 'string' && /^[0-9]{1,9}$/.test(text);
    }

    /** The anchor a band stands for: { scope, kind, date, target } or null when the DOM does not say. */
    function anchorOf(band, grid) {
        var scope = grid.getAttribute('data-annotation-scope') || '';
        var kind = band.getAttribute('data-anchor-kind');
        var target = band.getAttribute('data-anchor-target');
        var row = band.closest('tr');
        if (kind === null && row) {
            kind = row.getAttribute('data-anchor-kind');
            target = row.getAttribute('data-anchor-target');
        }
        var host = band.closest('td[data-date], th[data-date]');
        var date = host ? host.getAttribute('data-date') : null;
        if (!scope || !KINDS[kind] || !isPositiveOrZeroInt(target) || !date || !/^\d{4}-\d{2}-\d{2}$/.test(date)) return null;
        return { scope: scope, kind: kind, date: date, target: target };
    }

    // ---- overflow ----------------------------------------------------------------------------------------------------

    /** Every control that opens the popover says so (the server leaves aria-haspopup out: markup budget, 05 §14). */
    function decorate(scope) {
        var triggers = scope.querySelectorAll(
            '.excel-calendar[data-annotations-enabled] .cal-annot__expand, .excel-calendar[data-annotations-enabled] .cal-notes-marker');
        for (var i = 0; i < triggers.length; i++) {
            if (!triggers[i].hasAttribute('aria-haspopup')) triggers[i].setAttribute('aria-haspopup', 'dialog');
        }
    }

    // ---- accessible names: the context of a control, composed here (UI-02-FX F9, ruling R127) -----------------------------
    // NT-38: a control's name carries WHAT it is (the server's short label: "Notes: 2", "Show full text", "Edit free text"), WHICH
    // ROW (the row header's text) and WHICH DAY (the column's date header text). The server writes only the short label (the
    // markup budget, 05 section 14: every byte repeats once per anchor); the rest is read from the grid's own header cells, so it is
    // already localised and right-to-left correct. Idempotent: the server's label is kept once in data-annot-label and the composed
    // name in data-annot-name; an aria-label that is NOT the composed one (a fresh server label from a patch, a refresh) is the new
    // short label. No row or date to read: the short label stays. `host` = the cell or date header to take the context from, for a
    // control that is not inside one (UI-03's shared pencil, named for the cell it is shown over).
    function nameControl(control, host, cache) {
        var current = control.getAttribute('aria-label');
        var grid = annotatedGridOf(control);
        if (!current || !grid) return;        // an unnamed hidden expand button is named when it is revealed
        host = host || control.closest('td[data-date], th[data-date]');
        var composed = control.getAttribute('data-annot-name') === current && control.hasAttribute('data-annot-label');
        var base = composed ? control.getAttribute('data-annot-label') : current;
        var words = function (text) { return (text || '').replace(/\s+/g, ' ').trim(); };
        var parts = [];
        if (host && host.tagName === 'TD') {
            var rowLabel = host.closest('tr') ? host.closest('tr').querySelector('.excel-calendar__row-label-name') : null;
            var own = '';       // the row label's own text: its company badge and icon are not part of the row's name
            for (var n = 0; rowLabel && n < rowLabel.childNodes.length; n++) if (rowLabel.childNodes[n].nodeType === 3) own += rowLabel.childNodes[n].nodeValue;
            if (words(own)) parts.push(words(own));
        }
        var date = host ? host.getAttribute('data-date') : null;
        if (date && /^\d{4}-\d{2}-\d{2}$/.test(date)) {
            var names = dateNamesOf(cache || {}, grid);
            if (!(date in names)) {
                var th = grid.querySelector('th.excel-calendar__header-day[data-date="' + date + '"]');
                var name = th ? th.querySelector('.excel-calendar__day-name') : null;
                var day = th ? th.querySelector('.excel-calendar__day-date') : null;
                names[date] = words((name ? name.textContent : '') + ' ' + (day ? day.textContent : ''));
            }
            if (names[date]) parts.push(names[date]);
        }
        var full = parts.length ? base + ', ' + parts.join(', ') : base;
        if (full !== current) control.setAttribute('aria-label', full);
        if (parts.length) {
            // written only when different: a resize frame or a refresh pass over a named grid changes nothing in the DOM
            if (control.getAttribute('data-annot-label') !== base) control.setAttribute('data-annot-label', base);
            if (control.getAttribute('data-annot-name') !== full) control.setAttribute('data-annot-name', full);
        } else if (composed) {
            control.removeAttribute('data-annot-label');
            control.removeAttribute('data-annot-name');
        }
    }

    /** The date header texts of ONE grid, by date, from a per-pass cache: two grids on a page may share dates but not headers. */
    function dateNamesOf(cache, grid) {
        if (!cache.grids) { cache.grids = []; cache.dates = []; }
        var at = cache.grids.indexOf(grid);
        if (at < 0) { at = cache.grids.push(grid) - 1; cache.dates[at] = {}; }
        return cache.dates[at];
    }

    /** Every annotation control of the scope, including a chip's context indicator (a button with a short label, hidden until the
     *  linked anchor has annotations: named hidden too, so it is right the moment it is shown). The shared floating pencil is named
     *  by its owner, per cell, with nameControl. */
    function nameControls(scope) {
        var controls = scope.querySelectorAll('.cal-notes-marker, .cal-annot__expand, .cal-annot__edit, .cal-ctx-ind');
        var cache = {};
        for (var i = 0; i < controls.length; i++) {
            if (!controls[i].classList.contains('cal-annot__edit--floating')) nameControl(controls[i], null, cache);
        }
    }

    /** Reveals the hidden expand button of every preview that overflows its two-line clamp (one read pass, one write pass). */
    function measure(root) {
        var scope = root && root.querySelectorAll ? root : document;
        decorate(scope);
        var texts = scope.querySelectorAll('.cal-annot:not(.cal-annot--header):not(.cal-annot--compact) .cal-annot__text');
        var reveal = [];
        for (var i = 0; i < texts.length; i++) {
            var text = texts[i];
            var button = text.parentElement ? text.parentElement.querySelector('.cal-annot__expand[hidden]') : null;
            if (button && text.scrollHeight > text.clientHeight + 1) reveal.push(button);
        }
        var showText = labels().showText;
        for (var j = 0; j < reveal.length; j++) {
            if (!reveal[j].hasAttribute('aria-label')) reveal[j].setAttribute('aria-label', showText);
            reveal[j].hidden = false;
        }
        nameControls(scope);
    }

    function queueMeasure() {
        if (measureQueued) return;
        measureQueued = true;
        var run = function () {
            measureQueued = false;
            measure(document);
        };
        if (typeof window.requestAnimationFrame === 'function') window.requestAnimationFrame(run);
        else window.setTimeout(run, 16);
    }

    // ---- the popover -------------------------------------------------------------------------------------------------

    function el(tag, className, text) {
        var node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = text;
        return node;
    }

    function section(label, bodyText, extraNode) {
        var box = el('div', 'cal-annot-popover__section');
        if (label) box.appendChild(el('span', 'cal-annot-popover__meta', label));
        if (bodyText) {
            var p = el('p', 'cal-annot-popover__text', bodyText);
            p.setAttribute('dir', 'auto');
            box.appendChild(p);
        }
        if (extraNode) box.appendChild(extraNode);
        return box;
    }

    function fill(body, data) {
        body.textContent = '';
        var added = 0;
        var freeText = data && data.freeText && typeof data.freeText.text === 'string' ? data.freeText.text : '';
        if (freeText) { body.appendChild(section('', freeText)); added++; }
        var notes = data && Array.isArray(data.notes) ? data.notes : [];
        for (var i = 0; i < notes.length; i++) {
            var note = notes[i];
            if (!note || note.deleted || typeof note.text !== 'string' || !note.text) continue;
            body.appendChild(section(typeof note.authorName === 'string' ? note.authorName : '', note.text));
            added++;
        }
        var inherited = data && Array.isArray(data.inherited) ? data.inherited : [];
        for (var k = 0; k < inherited.length; k++) {
            var level = inherited[k];
            if (!level) continue;
            var name = typeof level.tabName === 'string' ? level.tabName : '';
            if (level.freeText && typeof level.freeText.text === 'string' && level.freeText.text) {
                body.appendChild(section(name, level.freeText.text)); added++;
            }
            var levelNotes = Array.isArray(level.notes) ? level.notes : [];
            for (var n = 0; n < levelNotes.length; n++) {
                if (levelNotes[n] && typeof levelNotes[n].text === 'string' && levelNotes[n].text) {
                    body.appendChild(section(name, levelNotes[n].text)); added++;
                }
            }
        }
        return added;
    }

    function position(anchorEl) {
        if (!popover || !anchorEl) return;
        var rect = anchorEl.getBoundingClientRect();
        var width = popover.offsetWidth;
        var height = popover.offsetHeight;
        var rtl = (document.documentElement.getAttribute('dir') || '').toLowerCase() === 'rtl'
            || (window.getComputedStyle && window.getComputedStyle(document.body).direction === 'rtl');
        var left = rtl ? rect.right - width : rect.left;
        left = Math.max(VIEWPORT_MARGIN, Math.min(left, window.innerWidth - width - VIEWPORT_MARGIN));
        var top = rect.bottom + ANCHOR_GAP;
        if (top + height > window.innerHeight - VIEWPORT_MARGIN) {
            var above = rect.top - height - ANCHOR_GAP;
            top = above >= VIEWPORT_MARGIN ? above : Math.max(VIEWPORT_MARGIN, window.innerHeight - height - VIEWPORT_MARGIN);
        }
        popover.style.left = Math.round(left) + 'px';
        popover.style.top = Math.round(top) + 'px';
    }

    // A scroll anywhere closes the popover (it would be anchored to a cell that moved) - EXCEPT a scroll of the popover's OWN
    // scroller (UI-02 fix round 1, I-5): a long text plus notes overflows its max height, and a capture listener on window
    // also receives the scroll event of an element inside it, so reading the text closed the popover on the first wheel tick.
    function onScroll(event) {
        if (popover && event && event.target && popover.contains(event.target)) return;
        close();
    }

    function close() {
        requestToken++;
        if (inFlight) { try { inFlight.abort(); } catch (e) { /* aborting twice is fine */ } inFlight = null; }
        if (!popover) return;
        document.removeEventListener('keydown', onKeyDown, true);
        document.removeEventListener('mousedown', onOutsidePointer, true);
        document.removeEventListener('touchstart', onOutsidePointer, true);
        document.removeEventListener('calendar:grid-refreshed', close);
        window.removeEventListener('resize', close);
        window.removeEventListener('scroll', onScroll, true);
        var gone = popover;
        var back = openerEl;
        popover = null;
        openerEl = null;
        if (gone.parentNode) gone.parentNode.removeChild(gone);
        if (back && document.contains(back) && typeof back.focus === 'function') back.focus();
    }

    function onKeyDown(event) {
        if (event.key === 'Escape' && popover) {
            event.preventDefault();
            event.stopPropagation();
            close();
        }
    }

    // UI-02-FX F6: a press on the control that OPENED the popover is not an outside press. Its click toggles the popover off (the
    // branch in open() below); closing it here on the mousedown made that click open it again, so the mouse could not close it.
    // Any other press outside the popover still closes it. Pure (no globals), so Node's test runner can drive it.
    function isOutsidePress(pop, opener, target) {
        if (!pop) return false;
        if (pop.contains(target)) return false;
        if (opener && opener.contains(target)) return false;
        return true;
    }

    function onOutsidePointer(event) {
        if (isOutsidePress(popover, openerEl, event.target)) close();
    }

    function open(trigger) {
        if (!trigger || !trigger.closest) return;
        var grid = annotatedGridOf(trigger);
        var band = trigger.closest('.cal-annot');
        var anchor = grid && band ? anchorOf(band, grid) : null;
        if (!anchor) return;
        if (popover && openerEl === trigger) { close(); return; }
        if (popover) close();
        nameControl(trigger);      // the dialog takes the control's full name, also when a patch landed just before this click

        var t = labels();
        openerEl = trigger;
        popover = el('div', 'cal-annot-popover');
        popover.setAttribute('role', 'dialog');
        popover.setAttribute('tabindex', '-1');
        var name = trigger.getAttribute('aria-label');
        if (name) popover.setAttribute('aria-label', name);
        var closeButton = el('button', 'cal-annot-popover__close', '×');
        closeButton.type = 'button';
        closeButton.setAttribute('aria-label', t.close);
        closeButton.addEventListener('click', close);
        var body = el('div', 'cal-annot-popover__body', t.loading);
        popover.appendChild(closeButton);
        popover.appendChild(body);
        document.body.appendChild(popover);
        position(trigger);
        popover.focus();

        document.addEventListener('keydown', onKeyDown, true);
        document.addEventListener('mousedown', onOutsidePointer, true);
        document.addEventListener('touchstart', onOutsidePointer, true);
        document.addEventListener('calendar:grid-refreshed', close);
        window.addEventListener('resize', close);
        window.addEventListener('scroll', onScroll, true);

        var params = new URLSearchParams();
        params.set('scope', anchor.scope);
        params.set('kind', anchor.kind);
        params.set('date', anchor.date);
        params.set('target', anchor.target);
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
            if (!response.ok) throw new Error('status ' + response.status);
            return response.json();
        }).then(function (data) {
            if (token !== requestToken || !popover) return;
            if (fill(body, data) === 0) body.textContent = t.failed;
            position(trigger);
        }).catch(function (error) {
            if (token !== requestToken || !popover || (error && error.name === 'AbortError')) return;
            body.textContent = t.failed;
            position(trigger);
        });
    }

    // A page never takes this branch (it has a window): the DOM-free helper is handed to Node's test runner (tests/js).
    if (typeof module !== 'undefined' && module.exports && typeof window === 'undefined') {
        module.exports = { isOutsidePress: isOutsidePress };
    }
    if (typeof document === 'undefined' || typeof window === 'undefined') return;

    // ---- wiring ------------------------------------------------------------------------------------------------------

    document.addEventListener('click', function (event) {
        if (event.defaultPrevented || event.button > 0) return;
        var target = event.target;
        var trigger = target && target.closest ? target.closest(TRIGGER_SELECTOR) : null;
        if (!trigger || !annotatedGridOf(trigger)) return;
        event.preventDefault();
        // Later document-level listeners of the BUBBLE phase do not see a click on an annotation control. stopPropagation() does NOT
        // reach the other capture listeners of `document` (UI-02-FX2 AF-3: calendar-bottom-sheet.js is one): that one ignores the
        // annotation controls by selector, as the other consumers of a cell click do.
        event.stopPropagation();
        open(trigger);
    }, true);

    document.addEventListener('calendar:grid-refreshed', queueMeasure);
    // UI-03a: a live patch swaps one cell's annotation layer in place (calendar-annotations.js); its clamp is measured again.
    document.addEventListener('calendar:annotation-patched', queueMeasure);
    window.addEventListener('resize', queueMeasure);
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', queueMeasure);
    else queueMeasure();

    window.CalendarAnnotationExpand = {
        open: open,
        close: close,
        isOpen: function () { return !!popover; },
        measure: measure,
        nameControl: function (control, host) { nameControl(control, host, null); }
    };
})();
