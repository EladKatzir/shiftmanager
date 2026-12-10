/**
 * Calendar Lazy Rows — Progressive rendering for large calendars
 * Hides rows beyond INITIAL_VISIBLE and reveals them in batches as the user scrolls.
 * This prevents DOM overload for calendars with 50-150+ rows.
 */
(function () {
    'use strict';

    var INITIAL_VISIBLE = 50;
    var BATCH_SIZE = 20;
    var THRESHOLD_PX = 300; // reveal next batch when sentinel is within 300px of viewport

    // Ids of the groups that are collapsed right now. The group collapse (excel-calendar-groups.js, toggleGroup) marks a
    // collapsed group's header row .is-collapsed and hides the group's rows; that header row is read here, so there is no
    // second copy of the persisted state. A table without group headers gives an empty map.
    function collapsedGroupIds(table) {
        var ids = Object.create(null);
        var headers = table.querySelectorAll('tr.excel-calendar__group-header.is-collapsed');
        for (var i = 0; i < headers.length; i++) {
            var id = headers[i].getAttribute('data-group-id');
            if (id) ids[id] = true;
        }
        return ids;
    }

    // Take a row out of the lazy set. It is shown unless its group is collapsed: then it keeps display:none (a later expand of
    // the group shows it). Returns whether the row was shown.
    function revealRow(row, collapsed) {
        row.classList.remove('calendar-lazy-hidden');
        var groupId = row.getAttribute('data-group-id');
        if (groupId && collapsed[groupId]) return false;
        row.style.display = '';
        return true;
    }

    function init() {
        var tables = document.querySelectorAll('.excel-calendar__table');
        tables.forEach(function (table) {
            var tbody = table.querySelector('tbody');
            if (!tbody) return;

            var rows = tbody.querySelectorAll('tr:not(.excel-calendar__group-header)');
            if (rows.length <= INITIAL_VISIBLE) return; // no need to lazy-load

            Logger.log('LazyRows', rows.length + ' rows detected, lazy-loading after ' + INITIAL_VISIBLE);

            // Hide rows beyond initial visible count
            var hiddenRows = [];
            for (var i = INITIAL_VISIBLE; i < rows.length; i++) {
                rows[i].classList.add('calendar-lazy-hidden');
                rows[i].style.display = 'none';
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
    document.addEventListener('calendar:grid-refreshed', function () {
        init();
        // Another listener of this event runs after this one and rewrites the rows' display (the Shifts page re-applies its
        // filter, which shows every row). Once all listeners have run (microtask), hide the rows still waiting for the loader again.
        var again = function () {
            document.querySelectorAll('tr.calendar-lazy-hidden').forEach(function (row) {
                row.style.display = 'none';
            });
        };
        if (window.Promise) { Promise.resolve().then(again); } else { setTimeout(again, 0); }
    });
})();
