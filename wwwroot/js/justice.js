/**
 * justice.js - the Justice page's and the Justice drawer's interactions.
 * Vanilla JS, IIFE-scoped, no globals, no external libraries.
 * Air-gapped safe.
 *
 * Implements (every handler is delegated on the document, because the drawer's fragment arrives after load):
 *   4. Drillable table rows: a click on the row, or Enter/Space on the focused
 *      row, navigates to its data-drill-href (PT-11).
 *   6. The shared fairness table (plan 10 section 5.3): sort, expand, grey rows, auto-submit of the controls.
 *
 * (Batch B5 removed the old page's client-side code: the basis toggle, the drill-into menu and the period auto-submit forms.
 * The server now renders every basis, period and drill control as a plain link or form; the sections keep their old numbers.)
 *
 * Reduced-motion: any CSS transitions/animations are already handled
 * in the stylesheet with @media (prefers-reduced-motion: reduce).
 * JS does not apply inline transitions; no guard needed here.
 *
 * DOM contract (derived from Pages/Shared/Justice/_JusticeTable.cshtml and Pages/Admin/Analytics.cshtml):
 *   tr.drillable[data-drill-href]     - clickable / keyboard-navigable row links
 *   button.fair-sort, select[data-fair-sort-select], button.fair-expand, button.fair-toggle, form[data-fair-autosubmit]
 */
(function () {
    'use strict';

    /* ─────────────────────────────────────────────────────────────
       4. DRILLABLE TABLE ROWS — click and keyboard (Enter/Space)
       PT-11: the row had only a keydown handler (and its attributes were
       emitted HTML-encoded), so a click on the row or its "›" arrow did
       nothing. Both events are delegated on the document: one listener
       serves every row, including a row that is added later.
       Clicks inside a link/button/input/select/label/textarea in the row are
       theirs; a click that ends a text selection is not a drill; the target
       must be a same-site path (one leading slash), never a full URL.
    ───────────────────────────────────────────────────────────── */
    var DRILL_ROW_SELECTOR = 'tr.drillable[data-drill-href]';
    var DRILL_INNER_SELECTOR = 'a, button, input, select, label, textarea';

    function drillRowOf(target) {
        if (!target || typeof target.closest !== 'function') return null;
        return target.closest(DRILL_ROW_SELECTOR);
    }

    /**
     * The row's drill target when it is a same-site path, else null. The server builds it with Url.Page, so it is "/" followed by a
     * letter ("/Admin/Analytics?..."). Anything else is refused: browsers read a backslash as a slash and drop tabs and newlines
     * inside a URL, so "/\host", "/<TAB>/host" or "/ /host" could leave the site although they start with one "/"; "//host" and
     * "scheme:" are refused by the same rule. Control characters and spaces are refused anywhere in the value.
     */
    function drillHrefOf(row) {
        var href = row.getAttribute('data-drill-href');
        if (!href || !/^\/[A-Za-z]/.test(href) || /[\u0000- \u007f]/.test(href)) return null;
        return href;
    }

    function hasTextSelection() {
        if (typeof window.getSelection !== 'function') return false;
        var sel = window.getSelection();
        return !!(sel && String(sel).length > 0);
    }

    document.addEventListener('click', function (e) {
        if (e.defaultPrevented) return;
        var row = drillRowOf(e.target);
        if (!row) return;
        var inner = e.target.closest(DRILL_INNER_SELECTOR);
        if (inner && inner !== row && row.contains(inner)) return;
        if (hasTextSelection()) return;
        var href = drillHrefOf(row);
        if (href) {
            window.location.href = href;
        }
    });

    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' && e.key !== ' ') return;
        var row = drillRowOf(e.target);
        /* only the focused row itself: Enter/Space inside a control of the row stays that control's */
        if (!row || e.target !== row) return;
        var href = drillHrefOf(row);
        if (!href) return;
        e.preventDefault();
        window.location.href = href;
    });

    /* ─────────────────────────────────────────────────────────────
       6. THE SHARED FAIRNESS TABLE (plan 10 section 5.3, batch B2)
       The server draws the table (Pages/Shared/Justice/_JusticeTable.cshtml); this section adds its behaviour. Every handler is
       delegated on the document, because the drawer's fragment arrives after load and the fake DOM of the Node tests dispatches
       only to the document and window listeners.
         - sort:    button.fair-sort (full page) sorts the tbody.fair-item blocks of its table; select[data-fair-sort-select] (drawer)
                    sorts the li.fair-crow rows of its ol[data-fair-sortable]. The keys are the raw invariant numbers of the
                    data-sort-* attributes, never the displayed text. A tie keeps the server's order. tbody.fair-notcounted is
                    never reordered (it is re-appended last). aria-sort is set on the active th and reset on the others.
         - expand:  button.fair-expand toggles aria-expanded and the hidden state of the element it controls.
         - grey:    button.fair-toggle collapses / opens the grey ("not counted") rows.
         - submit:  only form[data-fair-autosubmit] submits on change, never inside .justice-drawer (the calendar would navigate away),
                    never for a date input (the dates wait for Apply) and never when "Custom dates" was just picked.
       No inline opacity, no AppLocalizer: nothing here dims or words anything.
    ───────────────────────────────────────────────────────────── */
    function fairClosest(node, selector) {
        if (!node || typeof node.closest !== 'function') return null;
        return node.closest(selector);
    }

    /** Remembers the server's order of an element the first time a sort looks at it, so every tie falls back to it. */
    function fairRememberOrder(elements) {
        var i;
        var next = 0;
        for (i = 0; i < elements.length; i++) {
            if (typeof elements[i].fairOrder === 'number' && elements[i].fairOrder >= next) next = elements[i].fairOrder + 1;
        }
        for (i = 0; i < elements.length; i++) {
            if (typeof elements[i].fairOrder !== 'number') {
                elements[i].fairOrder = next;
                next += 1;
            }
        }
    }

    /** The page language for the name sort, or undefined (the browser default) when the page has none or the browser rejects it. */
    function fairLocale() {
        var lang = document.documentElement && document.documentElement.lang;
        if (!lang) return undefined;
        try {
            'a'.localeCompare('b', lang);
            return lang;
        } catch (e) {
            return undefined;
        }
    }

    function fairSortValue(element, key, asNumber) {
        var raw = element.getAttribute('data-sort-' + key);
        if (asNumber) {
            if (raw === null || raw === undefined || raw === '') return NaN;
            return parseFloat(raw);
        }
        return raw === null || raw === undefined ? '' : String(raw);
    }

    /** Sorts the elements by a data-sort key. direction: 'ascending' | 'descending'. A blank number is last in both directions. */
    function fairSortElements(elements, key, asNumber, direction) {
        var list = Array.prototype.slice.call(elements);
        var sign = direction === 'ascending' ? 1 : -1;
        var locale = asNumber ? undefined : fairLocale();
        fairRememberOrder(list);
        list.sort(function (a, b) {
            var va = fairSortValue(a, key, asNumber);
            var vb = fairSortValue(b, key, asNumber);
            var result = 0;
            if (asNumber) {
                var aBlank = va !== va;
                var bBlank = vb !== vb;
                if (aBlank && bBlank) return a.fairOrder - b.fairOrder;
                if (aBlank) return 1;
                if (bBlank) return -1;
                result = va < vb ? -1 : (va > vb ? 1 : 0);
            } else {
                result = String(va).localeCompare(String(vb), locale, { sensitivity: 'base', numeric: true });
            }
            if (result !== 0) return result * sign;
            return a.fairOrder - b.fairOrder;
        });
        return list;
    }

    function fairSortHeader(button) {
        var table = fairClosest(button, 'table');
        var th = fairClosest(button, 'th');
        var key = button.getAttribute('data-sort-key');
        if (!table || !th || !key) return;

        var asNumber = key !== 'name';
        var current = th.getAttribute('aria-sort');
        var direction;
        if (current === 'ascending') direction = 'descending';
        else if (current === 'descending') direction = 'ascending';
        else direction = asNumber ? 'descending' : 'ascending';

        var sorted = fairSortElements(table.querySelectorAll('tbody.fair-item'), key, asNumber, direction);
        var i;
        for (i = 0; i < sorted.length; i++) table.appendChild(sorted[i]);
        var notCounted = table.querySelectorAll('tbody.fair-notcounted');
        for (i = 0; i < notCounted.length; i++) table.appendChild(notCounted[i]);

        var headers = table.querySelectorAll('th[aria-sort]');
        for (i = 0; i < headers.length; i++) headers[i].setAttribute('aria-sort', 'none');
        th.setAttribute('aria-sort', direction);
    }

    function fairSortCompact(select) {
        var block = fairClosest(select, '.fair-block');
        var list = block ? block.querySelector('ol[data-fair-sortable]') : null;
        var key = select.value;
        if (!list || !key) return;
        var asNumber = key !== 'name';
        var sorted = fairSortElements(list.querySelectorAll('li.fair-crow'), key, asNumber, asNumber ? 'descending' : 'ascending');
        for (var i = 0; i < sorted.length; i++) list.appendChild(sorted[i]);
    }

    function fairToggleExpand(button) {
        var expanded = button.getAttribute('aria-expanded') === 'true';
        var id = button.getAttribute('aria-controls');
        var target = id ? document.getElementById(id) : null;
        button.setAttribute('aria-expanded', expanded ? 'false' : 'true');
        if (target) target.hidden = expanded;
    }

    function fairToggleGrey(button) {
        var section = fairClosest(button, '.fair-notcounted');
        if (!section) return;
        var collapsed = section.getAttribute('data-collapsed') === 'true';
        section.setAttribute('data-collapsed', collapsed ? 'false' : 'true');
        button.setAttribute('aria-expanded', collapsed ? 'true' : 'false');
        var rows = section.querySelectorAll('.fair-muted-item');
        for (var i = 0; i < rows.length; i++) rows[i].hidden = !collapsed;
    }

    document.addEventListener('click', function (e) {
        var target = e.target;
        var sort = fairClosest(target, 'button.fair-sort');
        if (sort) {
            fairSortHeader(sort);
            return;
        }
        var expand = fairClosest(target, 'button.fair-expand');
        if (expand) {
            fairToggleExpand(expand);
            return;
        }
        var toggle = fairClosest(target, 'button.fair-toggle');
        if (toggle) fairToggleGrey(toggle);
    });

    document.addEventListener('change', function (e) {
        var target = e.target;
        if (!target || typeof target.closest !== 'function') return;

        if (typeof target.hasAttribute === 'function' && target.hasAttribute('data-fair-sort-select')) {
            fairSortCompact(target);
            return;
        }

        var form = target.closest('form[data-fair-autosubmit]');
        if (!form || form.closest('.justice-drawer')) return;
        if (target.getAttribute('type') === 'date') return;
        if (target.tagName === 'SELECT' && target.value === 'custom') return;
        if (typeof form.requestSubmit === 'function') form.requestSubmit();
        else if (typeof form.submit === 'function') form.submit();
    });

    /**
     * Full page, compare form: Apply with BOTH custom dates filled means a custom comparison, even when "Custom dates" was never picked in the list
     * (the list still shows "None" or a preset). Without this the form went out with cmp= and the dates were ignored: Apply did nothing.
     * Only the Apply button (or Enter in a date, which the browser sends through that button) counts: the list's own auto-submit has no submitter
     * and keeps the person's choice. The drawer's forms are the panel's business (justice-panel.js).
     */
    document.addEventListener('submit', function (e) {
        var form = e.target;
        if (!form || typeof form.closest !== 'function' || form.closest('.justice-drawer')) return;
        var submitter = e.submitter;
        if (!submitter || !submitter.classList || !submitter.classList.contains('justice-form__apply')) return;
        var select = form.querySelector('select[name="cmp"]');
        var from = form.querySelector('input[name="cmpFrom"]');
        var to = form.querySelector('input[name="cmpTo"]');
        if (!select || !from || !to || !from.value || !to.value) return;
        select.value = 'custom';
    });

})();
