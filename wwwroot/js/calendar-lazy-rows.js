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

    window.CalendarRowVisibility = {
        setFilter: setFilter,
        matchesFilter: matchesFilter,
        applyGroup: applyGroup,
        applyAll: applyAll
    };

    // Take a row out of the lazy set (the loader has reached it) and show it as the rule says: not when its group is collapsed
    // (a later expand of the group shows it), not when the filter hides it. Returns whether the row was shown.
    function revealRow(row, collapsed) {
        row.classList.remove('calendar-lazy-hidden');
        return applyRow(row, collapsed);
    }

    function init() {
        var tables = document.querySelectorAll('.excel-calendar__table');
        tables.forEach(function (table) {
            var tbody = table.querySelector('tbody');
            if (!tbody) return;

            var rows = tbody.querySelectorAll('tr:not(.excel-calendar__group-header)');
            if (rows.length <= INITIAL_VISIBLE) return; // no need to lazy-load

            Logger.log('LazyRows', rows.length + ' rows detected, lazy-loading after ' + INITIAL_VISIBLE);

            // Hide rows beyond initial visible count (the rule shows one anyway while a search text is active)
            var collapsedAtInit = collapsedGroupIds(table);
            var hiddenRows = [];
            for (var i = INITIAL_VISIBLE; i < rows.length; i++) {
                rows[i].classList.add('calendar-lazy-hidden');
                applyRow(rows[i], collapsedAtInit);
                hiddenRows.push(rows[i]);
            }

            // Add a sentinel row at the end of the visible section
            var sentinel = document.createElement('tr');
            sentinel.className = 'calendar-lazy-sentinel';
            sentinel.innerHTML = '<td colspan="100" style="height:1px;padding:0;border:none;"></td>';
            // Insert sentinel after the last visible row
            var lastVisibleRow = rows[INITIAL_VISIBLE - 1];
            if (lastVisibleRow.nextSibling) {
                tbody.insertBefore(sentinel, lastVisibleRow.nextSibling);
            } else {
                tbody.appendChild(sentinel);
            }

            // Add loading indicator
            var loadingRow = document.createElement('tr');
            loadingRow.className = 'calendar-lazy-loading';
            loadingRow.innerHTML = '<td colspan="100" style="text-align:center;padding:0.5rem;color:var(--muted);font-size:0.85rem;">' +
                '<span class="calendar-lazy-loading__text">' + (rows.length - INITIAL_VISIBLE) + ' more rows...</span></td>';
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
    // visible and no sentinel, so lazy-loading must be re-applied.
    document.addEventListener('calendar:grid-refreshed', init);
})();
