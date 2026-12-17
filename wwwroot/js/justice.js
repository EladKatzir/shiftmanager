/**
 * justice.js — Justice Analytics page interactions.
 * Vanilla JS, IIFE-scoped, no globals, no external libraries.
 * Air-gapped safe.
 *
 * Implements:
 *   1. Fairness-basis toggle (client-side, no round-trip):
 *      swaps Expected, Expected %, deviation pill + band class,
 *      share-bar colour, donut-seg class, eq-seg class, basis-tag text.
 *   2. Drill-into dropdown: open/close, outside-click, Escape,
 *      aria-expanded, arrow-key nav of items.
 *   3. Period date inputs: auto-submit #justice-period-form on change.
 *   4. Drillable table rows: a click on the row, or Enter/Space on the focused
 *      row, navigates to its data-drill-href (PT-11; delegated on the document).
 *   5. Group-by toggle: NOT present in markup — skipped (see report).
 *
 * Reduced-motion: any CSS transitions/animations are already handled
 * in the stylesheet with @media (prefers-reduced-motion: reduce).
 * JS does not apply inline transitions; no guard needed here.
 *
 * DOM contract (derived from Pages/Admin/Analytics.cshtml):
 *   [data-basis-toggle]               — .basis-switch container
 *   .basis-opt[data-basis]            — "bysize" | "equal" toggle links
 *   tr > td[data-exp-bysize]          — Expected value for bysize basis
 *   tr > td[data-exp-equal]           — Expected value for equal basis
 *   tr > td[data-expshare-bysize]     — Expected-share % for bysize
 *   tr > td[data-expshare-equal]      — Expected-share % for equal
 *   tr > td[data-band-bysize]         — deviation band name for bysize
 *   tr > td[data-band-equal]          — deviation band name for equal
 *   tr > td[data-dev-bysize]          — deviation text for bysize
 *   tr > td[data-dev-equal]           — deviation text for equal
 *   .expected-cell                    — <span> wrapping number + .basis-tag
 *   .basis-tag                        — inline chip showing "by size"/"≈ equal"
 *   .expected-share                   — td showing expected % of total
 *   .share-fill.dev-band-*            — share-bar colour fill inside a row
 *   .dev-pill.dev-band-*              — deviation pill inside the deviation td
 *   .dev-icon                         — icon span inside .dev-pill
 *   .donut-seg.dev-band-*             — SVG circles in the share donut
 *   .eq-seg.eq-seg-*                  — spans in the distribution ribbon
 *   .dl-swatch.dev-band-*             — colour swatches in the donut legend
 *   .dl-dev.*                         — deviation text in the donut legend
 *   .gauge-seg.gauge-seg--*           — NOT swapped (gauge shows distribution,
 *                                       counts are server-computed — static)
 *   .drill-into#drillIntoCtrl         — dropdown wrapper
 *   .drill-into-btn                   — toggle button
 *   .drill-menu                       — dropdown panel (role=listbox)
 *   .drill-menu-item[role=option]     — <a> links inside menu
 *   #justice-period-form              — date range form (auto-submit on change)
 *   tr.drillable[data-drill-href]     — clickable / keyboard-navigable row links
 *   [data-groupby-toggle]             — NOT present in cshtml (skipped)
 */
(function () {
    'use strict';

    /* ─────────────────────────────────────────────────────────────
       Band icon map — must match BandIcon() in Analytics.cshtml
    ───────────────────────────────────────────────────────────── */
    var BAND_ICONS = {
        over:      '▲▲',
        softover:  '▲',
        balanced:  '■',
        softunder: '▼',
        under:     '▼▼'
    };

    /* ─────────────────────────────────────────────────────────────
       ALL band CSS suffixes (dev-band-* and eq-seg-*)
    ───────────────────────────────────────────────────────────── */
    var ALL_BANDS = ['over', 'softover', 'balanced', 'softunder', 'under', 'notarget'];

    /* ─────────────────────────────────────────────────────────────
       Utility: remove all dev-band-* classes from an element
    ───────────────────────────────────────────────────────────── */
    function clearBandClasses(el, prefix) {
        var p = prefix || 'dev-band-';
        ALL_BANDS.forEach(function (b) { el.classList.remove(p + b); });
    }

    /* ─────────────────────────────────────────────────────────────
       Chore work-type detection + hours formatter.
       Chore Actual/Expected are weighted MINUTES; the data-exp-* attrs stay
       numeric (minutes) so the basis toggle can swap them, but the visible
       Expected cell must read in hours — same as the server-rendered value.
       IS_CHORE is read once from the table's data-worktype attribute.
       formatHoursFromMinutes mirrors ShiftManager.Services.DurationFormat.FormatHours
       (minutes/60, 1 decimal, trailing ".0" trimmed, locale-neutral 'h').
    ───────────────────────────────────────────────────────────── */
    var IS_CHORE = (function () {
        var t = document.querySelector('table.jt');
        return !!(t && t.getAttribute('data-worktype') === 'Chore');
    })();

    function formatHoursFromMinutes(minutes) {
        var m = Number(minutes);
        if (!isFinite(m) || m < 0) m = 0;
        // Mirror the server: FormatHours((int)Math.Round(activeExp)) — round minutes to a whole
        // number first, THEN divide by 60, so a fractional-minute data-exp-* attr can't drift.
        var h = Math.round(m) / 60;
        var s = (Math.round(h * 10) / 10).toString();
        return s + 'h';
    }

    /* ─────────────────────────────────────────────────────────────
       1. FAIRNESS-BASIS TOGGLE
    ───────────────────────────────────────────────────────────── */
    var basisSwitch = document.querySelector('[data-basis-toggle]');

    if (basisSwitch) {
        basisSwitch.querySelectorAll('.basis-opt[data-basis]').forEach(function (opt) {
            opt.addEventListener('click', function (e) {
                // Allow the <a> href fallback if JS is somehow broken; preventDefault here
                // since we handle it in JS. If the element lacks data-basis we skip.
                var basis = opt.getAttribute('data-basis');
                if (!basis) return;

                e.preventDefault();

                /* Update active state on the toggle options */
                basisSwitch.querySelectorAll('.basis-opt').forEach(function (o) {
                    o.classList.remove('active');
                    o.setAttribute('aria-pressed', 'false');
                });
                opt.classList.add('active');
                opt.setAttribute('aria-pressed', 'true');

                _applyBasis(basis);
            });
        });
    }

    /**
     * Apply a basis ("bysize" | "equal") to all data-driven cells in the table,
     * the donut slices, the distribution ribbon, and the donut legend.
     */
    function _applyBasis(basis) {
        var isBySize = (basis === 'bysize');

        /* ── Basis-tag text: "by size" (bysize) or "≈ equal" (equal) ── */
        /* We read the existing text from the active opt element itself.
           The server renders the text inside <loc> which resolves to
           the localised string. We swap between the two opt elements' texts. */
        var bysizeOpt = basisSwitch ? basisSwitch.querySelector('[data-basis="bysize"]') : null;
        var equalOpt  = basisSwitch ? basisSwitch.querySelector('[data-basis="equal"]')  : null;
        var bysizeText = bysizeOpt ? bysizeOpt.textContent.trim() : '';
        var equalText  = equalOpt  ? equalOpt.textContent.trim()  : '';
        var newTagText = isBySize ? bysizeText : equalText;

        /* ── Per-row updates ── */
        /* Each tbody row that participates carries the 6 data-* attrs on its tds.
           We iterate rows and update each cell in one pass. */
        var rows = document.querySelectorAll('table.jt tbody tr');
        rows.forEach(function (tr) {
            _updateRowBasis(tr, basis, newTagText);
        });

        /* ── Donut segments (share donut) ── */
        /* Each .donut-seg circle has a dev-band-* class derived from row order.
           The donut rows are ordered by Actual descending (server-side).
           We cannot reorder them client-side (no data), so we only recolour.
           Each donut circle is paired positionally with a tbody row.
           The donut legend .dl-swatch and .dl-dev are also paired. */
        _updateDonutByPosition(basis);

        /* ── Distribution ribbon (eq-seg spans) ── */
        /* The ribbon is sorted by band server-side; client-side we can only
           recolour each segment. Each eq-seg span maps to a tbody row by
           presence of its band class (no positional pairing is reliable).
           Instead we store the band update on each segment's title attr—
           but titles are read-only content.
           Safe approach: rebuild band from positional pairing with rows
           ordered by Actual descending (matching ribbon sort). */
        _updateRibbonByBand(basis);
    }

    /**
     * Update a single table row's Expected, Expected %, and deviation cells
     * for the given basis.
     */
    function _updateRowBasis(tr, basis, newTagText) {
        var isBySize = (basis === 'bysize');

        /* ── Expected cell ── */
        var expTd = tr.querySelector('[data-exp-bysize]');
        if (expTd) {
            var expVal = isBySize
                ? expTd.getAttribute('data-exp-bysize')
                : expTd.getAttribute('data-exp-equal');
            if (expVal !== null) {
                /* For chore work-type the data-exp-* value is weighted minutes — render it as
                   hours so the post-toggle cell matches the server-rendered chore Expected
                   (e.g. "12.5h"). Shift/on-duty keep the raw numeric value unchanged. */
                var expDisplay = IS_CHORE ? formatHoursFromMinutes(expVal) : expVal;
                var expCell = expTd.querySelector('.expected-cell');
                if (expCell) {
                    /* Replace the leading text node (the number) before .basis-tag */
                    var tag = expCell.querySelector('.basis-tag');
                    if (tag) {
                        /* Set the text node that precedes the tag */
                        var firstNode = expCell.firstChild;
                        if (firstNode && firstNode.nodeType === Node.TEXT_NODE) {
                            firstNode.nodeValue = expDisplay + ' ';
                        } else {
                            /* No text node — insert one before tag */
                            expCell.insertBefore(document.createTextNode(expDisplay + ' '), tag);
                        }
                        tag.textContent = newTagText;
                    }
                }
            }
        }

        /* ── Expected % of total ── */
        var expShareTd = tr.querySelector('[data-expshare-bysize]');
        if (expShareTd) {
            var shareVal = isBySize
                ? expShareTd.getAttribute('data-expshare-bysize')
                : expShareTd.getAttribute('data-expshare-equal');
            if (shareVal !== null) {
                expShareTd.textContent = shareVal;
            }
        }

        /* ── Deviation pill ── */
        var devTd = tr.querySelector('[data-dev-bysize]');
        if (devTd) {
            var devText = isBySize
                ? devTd.getAttribute('data-dev-bysize')
                : devTd.getAttribute('data-dev-equal');
            var newBand = isBySize
                ? devTd.getAttribute('data-band-bysize')
                : devTd.getAttribute('data-band-equal');

            if (devText !== null && newBand !== null) {
                var pill = devTd.querySelector('.dev-pill');
                if (pill) {
                    /* Swap band class */
                    clearBandClasses(pill, 'dev-band-');
                    pill.classList.add('dev-band-' + newBand);

                    /* Update icon + text. Structure: <span class="dev-icon">ICON</span>TEXT */
                    var icon = pill.querySelector('.dev-icon');
                    if (icon) {
                        icon.textContent = BAND_ICONS[newBand] || '—';
                        /* Text node after icon */
                        var textNode = icon.nextSibling;
                        if (textNode && textNode.nodeType === Node.TEXT_NODE) {
                            textNode.nodeValue = devText;
                        } else {
                            pill.appendChild(document.createTextNode(devText));
                        }
                    } else {
                        /* Pill has no .dev-icon (notarget case) — leave text alone */
                    }

                    /* Update aria-label on pill if present */
                    /* We cannot re-localise aria-label without string keys, so we
                       leave it at the server-rendered value (it will become stale on
                       client-side toggle — acceptable; full accuracy requires a reload). */
                }
            }

            /* ── Share bar fill colour ── */
            /* The .share-fill lives in the % of total td (previous sibling of expTd).
               In the cshtml column order: Name | Actual | %total | Expected | ExpShare% | Dev | ...
               The % of total td holds .share-bar > .share-fill with dev-band-* class. */
            var shareFill = tr.querySelector('.share-fill');
            if (shareFill && newBand) {
                clearBandClasses(shareFill, 'dev-band-');
                shareFill.classList.add('dev-band-' + newBand);
            }
        }
    }

    /**
     * Update donut segments and legend items by position.
     * The donut renders rows ordered by Actual descending (donutRows in cshtml).
     * The legend .dl-item rows are rendered in the same order.
     * We gather the new band for each donut row from the tbody rows that
     * match by order-of-appearance in the donut (which matches
     * rows sorted by Actual descending).
     *
     * Since we cannot re-sort in JS (no Actual value exposed on donut segs),
     * we rebuild the band sequence by reading data-band-* from the tbody rows
     * sorted by their existing order, then apply positionally.
     *
     * The donut rows are sorted by Actual DESC.  The tbody rows are sorted
     * by the server's default (deviation order by default).  These orders may
     * differ.  However, the cshtml computes donutRows = v.Rows.OrderByDescending(r => r.Actual).
     * We cannot reconstruct that sort from the DOM without the Actual values
     * (which ARE present as the 2nd <td> in each row).
     */
    function _updateDonutByPosition(basis) {
        var isBySize = (basis === 'bysize');

        /* Build (actual, band) pairs from tbody rows */
        var rowData = [];
        document.querySelectorAll('table.jt tbody tr').forEach(function (tr) {
            var devTd   = tr.querySelector('[data-band-bysize]');
            var actualTd = tr.querySelectorAll('td')[1]; /* 2nd td = Actual */
            if (!devTd || !actualTd) return;
            var band    = isBySize
                ? devTd.getAttribute('data-band-bysize')
                : devTd.getAttribute('data-band-equal');
            var actual  = parseFloat(actualTd.textContent.trim());
            rowData.push({ band: band, actual: isNaN(actual) ? 0 : actual });
        });

        /* Sort by Actual DESC — mirrors the donut render order */
        rowData.sort(function (a, b) { return b.actual - a.actual; });

        /* Apply to donut segments (.donut-seg circles) */
        var donutSegs = document.querySelectorAll('.donut-seg');
        donutSegs.forEach(function (seg, i) {
            if (i >= rowData.length) return;
            clearBandClasses(seg, 'dev-band-');
            seg.classList.add('dev-band-' + rowData[i].band);
        });

        /* Apply to donut legend swatches (.dl-swatch) and deviation text (.dl-dev) */
        var dlSwatches = document.querySelectorAll('.donut-legend .dl-swatch');
        var dlDevs     = document.querySelectorAll('.donut-legend .dl-dev');
        dlSwatches.forEach(function (swatch, i) {
            if (i >= rowData.length) return;
            clearBandClasses(swatch, 'dev-band-');
            swatch.classList.add('dev-band-' + rowData[i].band);
        });
        dlDevs.forEach(function (devEl, i) {
            if (i >= rowData.length) return;
            /* Remove old band class and apply new one (dl-dev uses band name directly) */
            ALL_BANDS.forEach(function (b) { devEl.classList.remove(b); });
            devEl.classList.add(rowData[i].band);
        });
    }

    /**
     * Update equity ribbon segments.
     * The ribbon is sorted by band (OrderByDescending(r => r.Band/BandEqual)).
     * We cannot reorder segments client-side (no data).
     * We rebuild the new band sequence by reading from tbody rows,
     * sorting by the appropriate band enum order (Over > SoftOver > Balanced > SoftUnder > Under).
     */
    function _updateRibbonByBand(basis) {
        var isBySize = (basis === 'bysize');

        var BAND_ORDER = { over: 5, softover: 4, balanced: 3, softunder: 2, under: 1 };

        /* Build (actual, newBand) pairs from tbody rows */
        var rowData = [];
        document.querySelectorAll('table.jt tbody tr').forEach(function (tr) {
            var devTd   = tr.querySelector('[data-band-bysize]');
            var actualTd = tr.querySelectorAll('td')[1];
            if (!devTd || !actualTd) return;
            var newBand = isBySize
                ? devTd.getAttribute('data-band-bysize')
                : devTd.getAttribute('data-band-equal');
            var actual  = parseFloat(actualTd.textContent.trim());
            rowData.push({ band: newBand, actual: isNaN(actual) ? 0 : actual });
        });

        /* Sort by band descending (matches cshtml: OrderByDescending(r => r.BandEqual)) */
        rowData.sort(function (a, b) {
            var oa = BAND_ORDER[a.band] || 0;
            var ob = BAND_ORDER[b.band] || 0;
            return ob - oa;
        });

        /* Apply to eq-seg spans in the ribbon */
        var segs = document.querySelectorAll('.equity-ribbon .eq-seg');
        segs.forEach(function (seg, i) {
            if (i >= rowData.length) return;
            /* Remove old eq-seg-* class */
            ALL_BANDS.forEach(function (b) { seg.classList.remove('eq-seg-' + b); });
            seg.classList.add('eq-seg-' + rowData[i].band);
        });
    }

    /* ─────────────────────────────────────────────────────────────
       2. DRILL-INTO DROPDOWN
       The cshtml renders an inline onclick on .drill-into-btn for
       open/close, but we enhance it properly here by replacing that
       with delegated event management.
    ───────────────────────────────────────────────────────────── */
    var drillWrap = document.getElementById('drillIntoCtrl');

    if (drillWrap) {
        var drillBtn  = drillWrap.querySelector('.drill-into-btn');
        var drillMenu = drillWrap.querySelector('.drill-menu');

        function _openDrill() {
            drillWrap.classList.add('open');
            drillBtn.setAttribute('aria-expanded', 'true');
            /* Focus first focusable item */
            var firstItem = drillMenu ? drillMenu.querySelector('.drill-menu-item[role="option"]') : null;
            if (firstItem) firstItem.focus();
        }

        function _closeDrill(returnFocus) {
            drillWrap.classList.remove('open');
            drillBtn.setAttribute('aria-expanded', 'false');
            if (returnFocus && drillBtn) drillBtn.focus();
        }

        function _isDrillOpen() {
            return drillWrap.classList.contains('open');
        }

        if (drillBtn) {
            /* Override the inline onclick (it will still fire, but we preventDefault
               on clicks so the inline onclick's classList.toggle still happens.
               Safest: remove the inline handler by replacing it. */
            drillBtn.removeAttribute('onclick');

            drillBtn.addEventListener('click', function (e) {
                e.stopPropagation();
                if (_isDrillOpen()) {
                    _closeDrill(false);
                } else {
                    _openDrill();
                }
            });
        }

        /* Items are real <a> links — navigation on click is native.
           We only close the menu so the page doesn't stay open after navigation. */
        if (drillMenu) {
            drillMenu.querySelectorAll('.drill-menu-item[role="option"]').forEach(function (item) {
                item.addEventListener('click', function () {
                    /* Close immediately; the <a> href will navigate */
                    _closeDrill(false);
                });
            });
        }

        /* Arrow-key navigation inside the menu */
        drillWrap.addEventListener('keydown', function (e) {
            if (!_isDrillOpen()) {
                /* Open on arrow-down when closed */
                if (e.key === 'ArrowDown') {
                    e.preventDefault();
                    _openDrill();
                }
                return;
            }

            var items = drillMenu
                ? Array.prototype.slice.call(
                    drillMenu.querySelectorAll('.drill-menu-item[role="option"]'))
                : [];
            var active = document.activeElement;
            var idx    = items.indexOf(active);

            if (e.key === 'ArrowDown') {
                e.preventDefault();
                var next = idx < items.length - 1 ? items[idx + 1] : items[0];
                if (next) next.focus();
            } else if (e.key === 'ArrowUp') {
                e.preventDefault();
                var prev = idx > 0 ? items[idx - 1] : items[items.length - 1];
                if (prev) prev.focus();
            } else if (e.key === 'Escape') {
                e.preventDefault();
                _closeDrill(true);
            } else if (e.key === 'Tab') {
                /* Let Tab close the menu naturally without trapping focus */
                _closeDrill(false);
            }
        });

        /* Outside-click: close */
        document.addEventListener('click', function (e) {
            if (_isDrillOpen() && !drillWrap.contains(e.target)) {
                _closeDrill(false);
            }
        });

        /* Escape anywhere on page */
        document.addEventListener('keydown', function (e) {
            if (e.key === 'Escape' && _isDrillOpen()) {
                _closeDrill(true);
            }
        });
    }

    /* ─────────────────────────────────────────────────────────────
       3. PERIOD DATE INPUTS — auto-submit on change
       #justice-period-form contains two <input type="date">.
       We auto-submit when both have values (so partial edits don't fire).
    ───────────────────────────────────────────────────────────── */
    var periodForm = document.getElementById('justice-period-form');
    if (periodForm) {
        periodForm.querySelectorAll('input[type="date"]').forEach(function (dateInput) {
            dateInput.addEventListener('change', function () {
                /* Only submit if both date inputs have values */
                var allFilled = true;
                periodForm.querySelectorAll('input[type="date"]').forEach(function (d) {
                    if (!d.value) allFilled = false;
                });
                if (allFilled) {
                    periodForm.submit();
                }
            });
        });
    }

    /* A/B compare form — same auto-submit behaviour */
    var abForm = document.getElementById('justice-ab-form');
    if (abForm) {
        abForm.querySelectorAll('input[type="date"]').forEach(function (dateInput) {
            dateInput.addEventListener('change', function () {
                var allFilled = true;
                abForm.querySelectorAll('input[type="date"]').forEach(function (d) {
                    if (!d.value) allFilled = false;
                });
                if (allFilled) {
                    abForm.submit();
                }
            });
        });
    }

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
       5. GROUP-BY TOGGLE — NOT PRESENT
       The cshtml does not emit [data-groupby-toggle] for any level.
       Feature skipped. See report.
    ───────────────────────────────────────────────────────────── */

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

})();
