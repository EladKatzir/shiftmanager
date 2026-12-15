/**
 * Calendar Lazy Rows — Progressive rendering for large calendars
 * Hides rows beyond INITIAL_VISIBLE and reveals them in batches as the user scrolls.
 * This prevents DOM overload for calendars with 50-150+ rows.
 *
 * It also hosts the ONE row-visibility rule (window.CalendarRowVisibility, below): the lazy window, the group collapse and the
 * Shifts filter all decide a row's display through it. This is the script that is loaded on every calendar that has lazy rows, and
 * on Shifts - the only page with a filter and a collapse - before excel-calendar-groups.js and the page's own script.
 */
(function () {
    'use strict';

    var INITIAL_VISIBLE = 50;
    var BATCH_SIZE = 20;
    var THRESHOLD_PX = 300; // reveal next batch when sentinel is within 300px of viewport

    // Ids of the groups that are collapsed right now, among the header rows under ``root`` (a table, or the document). The group
    // collapse (excel-calendar-groups.js, toggleGroup) marks a collapsed group's header row .is-collapsed and hides the group's
    // rows; that header row is read here, so there is no second copy of the persisted state. No group headers: an empty map.
    // "N more rows..." under the rows the loader has not reached. FX-FINAL (client minor 7): with the annotation switch on the text is the
    // localized Calendar_MoreRows ({0} = N); with the switch off it stays the English text it always was, byte for byte.
    function moreRowsText(count) {
        var template = document.documentElement.getAttribute('data-calendar-modes') === 'on' && window.AppLocalizer && window.AppLocalizer['Calendar_MoreRows'];
        return template ? String(template).replace('{0}', count) : count + ' more rows...';
    }

    function collapsedGroupIds(root) {
        var ids = Object.create(null);
        var headers = root.querySelectorAll('tr.excel-calendar__group-header.is-collapsed');
        for (var i = 0; i < headers.length; i++) {
            var id = headers[i].getAttribute('data-group-id');
            if (id) ids[id] = true;
        }
        return ids;
    }

    // ---- The one row-visibility rule ------------------------------------------------------------------------------------
    // A data row is shown only when ALL of these hold:
    //   (a) it matches the search text (its row label or its assignment names contain it, case-insensitive),
    //   (b) its group is enabled in the group filter,
    //   (c) its group is not collapsed (the group's header row carries .is-collapsed),
    //   (d) the lazy loader has reached it (no .calendar-lazy-hidden) - EXCEPT while a search text is active: then the lazy
    //       window is lifted, so a search finds the rows past it. The rows keep their class, which is the loader's own state
    //       ("not reached yet"); the sentinel and the loading row are hidden for as long as the search lasts (applyAll).
    // Whoever sets a data row's display on the Shifts calendar asks this rule: the filter (applyFilter in Shifts.cshtml ->
    // setFilter + applyAll), the group collapse and expand (toggleGroup -> applyGroup) and the loader's reveal (revealRow).
    // The Chores filter (applyFilter in Chores.cshtml, C17) asks it the same way; Chores has no group filter and no collapse.
    // Search text and group filter are page state handed in with setFilter; a page without a filter keeps the empty one, and
    // the rule is then "not collapsed and reached by the loader". The group header counts (R96) read matchesFilter().
    var filter = { query: '', disabled: Object.create(null) };

    // ``query``: the search box's text (trimmed and lower-cased here); ``disabledGroupIds``: the ids of the groups unchecked in
    // the group filter.
    function setFilter(query, disabledGroupIds) {
        filter.query = String(query || '').trim().toLowerCase();
        filter.disabled = Object.create(null);
        var ids = disabledGroupIds || [];
        for (var i = 0; i < ids.length; i++) filter.disabled[ids[i]] = true;
    }

    // (a) and (b): the row matches the search text and its group is enabled - whatever its collapse and lazy state.
    function matchesFilter(row) {
        if (filter.disabled[row.getAttribute('data-group-id') || '']) return false;
        if (!filter.query) return true;
        var labelEl = row.querySelector('.excel-calendar__row-label');
        var label = (labelEl ? labelEl.textContent : '').toLowerCase();
        var names = Array.prototype.map.call(row.querySelectorAll('.excel-calendar__assignment-name'),
            function (el) { return el.textContent.toLowerCase(); }).join(' ');
        return label.indexOf(filter.query) !== -1 || names.indexOf(filter.query) !== -1;
    }

    // (a)-(d): should the row be displayed? ``collapsed``: the map collapsedGroupIds() returns.
    function rowShown(row, collapsed) {
        if (!matchesFilter(row)) return false;
        var groupId = row.getAttribute('data-group-id');
        if (groupId && collapsed[groupId]) return false;
        return !!filter.query || !row.classList.contains('calendar-lazy-hidden');
    }

    // Set the row's display from the rule. Returns whether the row is shown.
    function applyRow(row, collapsed) {
        var shown = rowShown(row, collapsed);
        row.style.display = shown ? '' : 'none';
        return shown;
    }

    // The rule for the rows of one group; the group collapse calls it after it has set the header's .is-collapsed.
    function applyGroup(groupId) {
        var collapsed = collapsedGroupIds(document);
        var rows = document.querySelectorAll('tr[data-group-id="' + groupId + '"]');
        for (var i = 0; i < rows.length; i++) {
            if (!rows[i].classList.contains('excel-calendar__group-header')) applyRow(rows[i], collapsed);
        }
    }

    // The rule for every data row of the page, after the filter changed (or the grid was swapped). The header of a disabled
    // group is hidden. The loader's sentinel and loading row stand for rows that are still lazy-pending; while a search text is
    // active the window is lifted, so both are hidden (the loader cannot fire and no "N more rows" is claimed) and come back
    // when the search is emptied.
    function applyAll() {
        var collapsed = collapsedGroupIds(document);
        var rows = document.querySelectorAll('tr[data-row-id]');
        for (var i = 0; i < rows.length; i++) {
            if (!rows[i].classList.contains('excel-calendar__group-header')) applyRow(rows[i], collapsed);
        }
        var headers = document.querySelectorAll('tr.excel-calendar__group-header');
        for (var j = 0; j < headers.length; j++) {
            headers[j].style.display = filter.disabled[headers[j].getAttribute('data-group-id') || ''] ? 'none' : '';
        }
        var chrome = document.querySelectorAll('tr.calendar-lazy-sentinel, tr.calendar-lazy-loading');
        for (var k = 0; k < chrome.length; k++) chrome[k].style.display = filter.query ? 'none' : '';
    }

    // R96, the group header counts: how many of a group's rows match the filter (matchesFilter: the search text AND the group
    // enabled), whatever the rows' collapse and lazy state - the number is a function of the filter alone. "(total)" when every
    // row matches, "(matching/total)" otherwise. The one copy of the count rule: Shifts reaches it through
    // window.updateGroupCounts (excel-calendar-groups.js), Chores calls it from its filter (C17).
    function updateCounts() {
        var counts = document.querySelectorAll('.excel-calendar__group-count[data-group-total]');
        for (var i = 0; i < counts.length; i++) {
            var band = counts[i].closest('.excel-calendar__group-header');
            if (!band) continue;
            var total = parseInt(counts[i].getAttribute('data-group-total'), 10);
            var rows = document.querySelectorAll('tr[data-group-id="' + band.getAttribute('data-group-id') + '"]');
            var matching = 0;
            for (var j = 0; j < rows.length; j++) {
                if (!rows[j].classList.contains('excel-calendar__group-header') && matchesFilter(rows[j])) matching++;
            }
            counts[i].textContent = matching === total ? '(' + total + ')' : '(' + matching + '/' + total + ')';
        }
    }

    // PT-01: how many columns the table really has - what the helper rows below (the sentinel and the "N more rows" row) must span.
    // They used to span 100: under `table-layout: fixed` (.excel-calendar--resizable) a cell that spans 100 columns makes the browser
    // create 100 columns and hand the width the real <col>s do not use to the phantom ones, an empty band beside the calendar.
    // The <colgroup> is the plan of the grid (a <col span="n"> is n columns); without one the colspans of the first header row
    // are summed; without that, 1. Never 0 (a colspan of 0 is not a span of the whole table).
    function tableColumnCount(table) {
        var count = 0;
        var colgroup = table.querySelector('colgroup');
        var cols = colgroup ? colgroup.querySelectorAll('col') : [];
        for (var i = 0; i < cols.length; i++) {
            count += Math.max(1, parseInt(cols[i].getAttribute('span'), 10) || 1);
        }
        if (count === 0) {
            var thead = table.querySelector('thead');
            var headerRow = thead ? thead.querySelector('tr') : null;
            var cells = headerRow ? headerRow.children : [];
            for (var j = 0; j < cells.length; j++) {
                count += Math.max(1, parseInt(cells[j].getAttribute('colspan'), 10) || 1);
            }
        }
        return count > 0 ? count : 1;
    }

    window.CalendarRowVisibility = {
        setFilter: setFilter,
        matchesFilter: matchesFilter,
        applyGroup: applyGroup,
        applyAll: applyAll,
        updateCounts: updateCounts,
        columnCount: tableColumnCount
    };

    // Take a row out of the lazy set (the loader has reached it) and show it as the rule says: not when its group is collapsed
    // (a later expand of the group shows it), not when the filter hides it. Returns whether the row was shown.
    function revealRow(row, collapsed) {
        row.classList.remove('calendar-lazy-hidden');
        return applyRow(row, collapsed);
    }

    // The loader's reach, per table (its position among the page's calendar tables): the data-row-id of every row the loader has
    // let through so far - the first INITIAL_VISIBLE rows and each batch it revealed. An in-place refresh (calendar:grid-refreshed)
    // swaps in a server-rendered grid in which every row is visible, and the code that triggered it has already restored the scroll
    // position and the keyboard focus (the edited cell) on that grid. init() therefore lazifies only the rows past this reach: the
    // rows the user has been shown are not hidden again, so the focus and the scroll position survive, and the loader is armed again
    // only if rows remain past its reach (R97). The reach is keyed by row id and not by row index: rows added or removed anywhere in
    // the refreshed grid move the indexes but not the identity of the rows the user has seen, so the window starts behind the last
    // row that was seen and a refresh that changes the row count needs no special case. A first load has no reach: the window is
    // INITIAL_VISIBLE rows. Unrelated to the search: a search shows rows past the window without moving it.
    var reached = [];

    function rowKey(row) {
        return row.getAttribute('data-row-id') || '';
    }

    function markReached(seen, row) {
        var key = rowKey(row);
        if (key) seen[key] = true;
    }

    // Index of the first lazy row of a freshly rendered table: right behind the last row that the loader had let through before
    // (never before INITIAL_VISIBLE); INITIAL_VISIBLE when there is no reach to carry.
    function lazyStart(tableIndex, rows) {
        var before = reached[tableIndex];
        var start = INITIAL_VISIBLE;
        if (before) {
            for (var i = rows.length - 1; i >= INITIAL_VISIBLE; i--) {
                if (before[rowKey(rows[i])]) { start = i + 1; break; }
            }
        }
        return start;
    }

    function init() {
        var tables = document.querySelectorAll('.excel-calendar__table');
        tables.forEach(function (table, tableIndex) {
            var tbody = table.querySelector('tbody');
            if (!tbody) return;

            var rows = tbody.querySelectorAll('tr:not(.excel-calendar__group-header)');
            if (rows.length <= INITIAL_VISIBLE) { // no need to lazy-load
                reached[tableIndex] = null;
                return;
            }

            // Where the lazy window starts: INITIAL_VISIBLE on a first load, behind the carried reach after an in-place refresh
            var start = lazyStart(tableIndex, rows);
            var reach = Object.create(null);
            reached[tableIndex] = reach;
            for (var r = 0; r < start && r < rows.length; r++) markReached(reach, rows[r]);
            if (start >= rows.length) return; // the loader had reached every row: nothing to arm

            Logger.log('LazyRows', rows.length + ' rows detected, lazy-loading after ' + start);

            // Hide the rows past the window (the rule shows one anyway while a search text is active)
            var collapsedAtInit = collapsedGroupIds(table);
            var hiddenRows = [];
            for (var i = start; i < rows.length; i++) {
                rows[i].classList.add('calendar-lazy-hidden');
                applyRow(rows[i], collapsedAtInit);
                hiddenRows.push(rows[i]);
            }

            // PT-01: both helper rows span the table's real column count (see tableColumnCount)
            var columns = tableColumnCount(table);

            // Add a sentinel row at the end of the visible section
            var sentinel = document.createElement('tr');
            sentinel.className = 'calendar-lazy-sentinel';
            sentinel.innerHTML = '<td colspan="' + columns + '" style="height:1px;padding:0;border:none;"></td>';
            // Insert sentinel after the last visible row
            var lastVisibleRow = rows[start - 1];
            if (lastVisibleRow.nextSibling) {
                tbody.insertBefore(sentinel, lastVisibleRow.nextSibling);
            } else {
                tbody.appendChild(sentinel);
            }

            // Add loading indicator
            var loadingRow = document.createElement('tr');
            loadingRow.className = 'calendar-lazy-loading';
            var loadingCell = document.createElement('td');
            loadingCell.setAttribute('colspan', String(columns));
            loadingCell.setAttribute('style', 'text-align:center;padding:0.5rem;color:var(--muted);font-size:0.85rem;');
            var loadingText = document.createElement('span');
            loadingText.className = 'calendar-lazy-loading__text';
            loadingText.textContent = moreRowsText(rows.length - start);
            loadingCell.appendChild(loadingText);
            loadingRow.appendChild(loadingCell);
            sentinel.parentNode.insertBefore(loadingRow, sentinel.nextSibling);
            if (filter.query) {
                // A search is active (a grid swapped in while searching): the window is lifted, see applyAll()
                sentinel.style.display = 'none';
                loadingRow.style.display = 'none';
            }

            // Use IntersectionObserver to reveal batches
            if ('IntersectionObserver' in window) {
                var revealedCount = 0;
                var observer = new IntersectionObserver(function (entries) {
                    entries.forEach(function (entry) {
                        if (!entry.isIntersecting) return;

                        // Reveal next batch (rows of a collapsed group stay hidden)
                        var collapsed = collapsedGroupIds(table);
                        var keptHidden = 0;
                        var end = Math.min(revealedCount + BATCH_SIZE, hiddenRows.length);
                        for (var j = revealedCount; j < end; j++) {
                            if (!revealRow(hiddenRows[j], collapsed)) keptHidden++;
                            markReached(reach, hiddenRows[j]);
                        }
                        revealedCount = end;

                        // Update loading text
                        var remaining = hiddenRows.length - revealedCount;
                        if (remaining > 0) {
                            var loadingText = loadingRow.querySelector('.calendar-lazy-loading__text');
                            if (loadingText) {
                                loadingText.textContent = remaining + ' more rows...';
                            }
                        }

                        // Move sentinel after newly revealed rows
                        if (revealedCount < hiddenRows.length) {
                            var lastRevealed = hiddenRows[revealedCount - 1];
                            if (lastRevealed.nextSibling) {
                                tbody.insertBefore(sentinel, lastRevealed.nextSibling);
                            }
                            tbody.insertBefore(loadingRow, sentinel.nextSibling);
                            if (keptHidden > 0) {
                                // Hidden rows add no height, so the sentinel can still be inside the observer's range, and an
                                // observer only calls back when the sentinel's intersection changes: without this the loading
                                // would stop here with rows left. Observing again reports the sentinel's current state.
                                observer.unobserve(sentinel);
                                observer.observe(sentinel);
                            }
                        } else {
                            // All rows revealed — clean up
                            observer.disconnect();
                            sentinel.remove();
                            loadingRow.remove();
                            Logger.log('LazyRows', 'All rows revealed');
                        }
                    });
                }, {
                    root: null,
                    rootMargin: THRESHOLD_PX + 'px',
                    threshold: 0
                });

                observer.observe(sentinel);
            } else {
                // Fallback: show all rows immediately if no IntersectionObserver (rows of a collapsed group stay hidden)
                var collapsedNow = collapsedGroupIds(table);
                hiddenRows.forEach(function (row) {
                    revealRow(row, collapsedNow);
                    markReached(reach, row);
                });
                sentinel.remove();
                loadingRow.remove();
            }
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }

    // Re-run after an in-place grid refresh: the swapped-in grid is server-rendered with every row
    // visible and no sentinel, so lazy-loading must be re-applied - for the rows past the loader's reach only (see `reached`).
    document.addEventListener('calendar:grid-refreshed', init);

    // PT-32: the corner cell (the "People" / "Shifts" token with its chevron) is drawn as a dropdown on every calendar (calendar.css), but only Shifts wired it
    // (the inline wireFilterHeader of Shifts.cshtml); Chores and On-Call have the same filter dialog, opened from the toolbar button
    // alone, so a click on their corner did nothing. The rule lives here because every calendar loads this file. It acts for a page that
    // defines window.openFilterModal (Team and Overview define none: nothing is wired there). One delegated handler on the document, so a
    // grid swapped in by an in-place refresh needs no re-wiring; only role/tabindex are re-applied to the new corner. A corner Shifts
    // already wired (data-filter-wired="1") is left to Shifts: one click opens the dialog once.
    var CORNER_SELECTOR = '.excel-calendar__corner[data-mode]';

    function cornerCanOpenFilter() {
        return typeof window.openFilterModal === 'function';
    }

    // The corner a click/key event belongs to, or null: not on a corner, on the column-resize handle inside it (that is the drag
    // handle, not a request to open the dialog), or on a corner with its own wiring.
    function cornerOfTarget(target) {
        if (!target || typeof target.closest !== 'function') return null;
        if (target.closest('.excel-calendar__col-resizer')) return null;
        var corner = target.closest(CORNER_SELECTOR);
        if (!corner || corner.getAttribute('data-filter-wired') === '1') return null;
        return corner;
    }

    // F-B (lane-3 browser check): calendar.css draws the corner as a dropdown on EVERY calendar (pointer cursor, the caret), so a page with no
    // filter dialog (Team, Overview) showed a clickable-looking corner that does nothing. The look belongs where the filter exists: a corner on a
    // page that defines none is marked data-filter-none="1", which site.css turns into the plain cursor and no caret. The markup the server
    // writes is unchanged (every switch-off byte pin is what it was). Re-run after an in-place refresh, like the role/tabindex below.
    function markCorners() {
        var canOpen = cornerCanOpenFilter();
        document.querySelectorAll(CORNER_SELECTOR).forEach(function (corner) {
            if (corner.getAttribute('data-filter-wired') === '1') return;
            if (canOpen) {
                corner.removeAttribute('data-filter-none');
                corner.setAttribute('role', 'button');
                corner.setAttribute('tabindex', '0');
            } else {
                corner.setAttribute('data-filter-none', '1');
            }
        });
    }

    document.addEventListener('click', function (e) {
        if (!cornerCanOpenFilter() || !cornerOfTarget(e.target)) return;
        window.openFilterModal();
    });

    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter' && e.key !== ' ') return;
        if (!cornerCanOpenFilter() || !cornerOfTarget(e.target)) return;
        e.preventDefault();
        window.openFilterModal();
    });

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', markCorners);
    } else {
        markCorners();
    }
    document.addEventListener('calendar:grid-refreshed', markCorners);
})();
