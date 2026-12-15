// =====================================================================
// Sidebar rules editor (R167, PT-20) - the small script of /Owner/Hub/SidebarRules.
//
// Vanilla JS, no framework, no inline handlers (CSP). Three jobs:
//   1. "covers N people": when a filter changes, ask the page (?handler=Coverage) and rewrite the count.
//   2. Rows under a ticked hub are shown as covered by it (the server hides everything below a hidden hub).
//   3. Preview as user: search a person (?handler=SearchUsers), then show the sidebar THAT person gets (?handler=Preview).
//
// The decisions (request addresses, wording, tree flattening, which rows a ticked hub covers) are DOM-free functions exported for
// Node (tests/js/sidebar-rules-core.test.js, R119). Everything that comes from the server or from a person (names, labels,
// keys) is written with textContent, never parsed as HTML.
// =====================================================================

(function () {
    'use strict';

    var MIN_SEARCH = 2;

    /** A positive whole number from a string or a number, else null. */
    function positiveInt(value) {
        if (value === null || value === undefined) return null;
        var text = String(value).trim();
        if (!/^[0-9]+$/.test(text)) return null;
        var n = parseInt(text, 10);
        return n > 0 ? n : null;
    }

    /** Address of the coverage count for the four filters; a filter that is not a positive id means "all" and is left out. */
    function coverageUrl(filters) {
        var f = filters || {};
        var url = '?handler=Coverage';
        ['roleTemplateId', 'jobTypeId', 'moleculeId', 'deskCompanyId'].forEach(function (name) {
            var id = positiveInt(f[name]);
            if (id !== null) url += '&' + name + '=' + id;
        });
        return url;
    }

    /** Address of the person search, or null while fewer than two characters are typed. */
    function searchUrl(text) {
        var t = (text === null || text === undefined ? '' : String(text)).trim();
        if (t.length < MIN_SEARCH) return null;
        return '?handler=SearchUsers&query=' + encodeURIComponent(t);
    }

    /** Address of the preview of one person, or null when the id is not a positive whole number. */
    function previewUrl(userId) {
        var id = positiveInt(userId);
        return id === null ? null : '?handler=Preview&userId=' + id;
    }

    /** "Covers 1 person" / "Covers N people": the template with {0} for the number, singular for exactly one. */
    function coversText(one, many, n) {
        if (n === 1) return String(one);
        return String(many).split('{0}').join(String(n));
    }

    /** The preview tree as flat lines, depth first: { depth, key, label, route, isGroup }. Labels are data, never markup. */
    function previewLines(items) {
        var lines = [];
        (function walk(list, depth) {
            if (!Array.isArray(list)) return;
            for (var i = 0; i < list.length; i++) {
                var item = list[i];
                if (!item) continue;
                var children = Array.isArray(item.children) ? item.children : [];
                lines.push({
                    depth: depth,
                    key: item.key,
                    label: item.label ? String(item.label) : String(item.key),
                    route: item.route || null,
                    isGroup: children.length > 0
                });
                walk(children, depth + 1);
            }
        })(items, 0);
        return lines;
    }

    /**
     * The keys that sit below a ticked key (a hidden hub or subgroup hides everything under it). entries = [{ key, parent }];
     * ticked = the keys whose box is ticked. A ticked key is not covered by itself; a broken or circular parent chain ends the walk.
     */
    function coveredKeys(entries, ticked) {
        var parentOf = Object.create(null);
        var isTicked = Object.create(null);
        (entries || []).forEach(function (e) { parentOf[e.key] = e.parent || ''; });
        (ticked || []).forEach(function (k) { isTicked[k] = true; });
        var covered = new Set();
        (entries || []).forEach(function (e) {
            var seen = Object.create(null);
            seen[e.key] = true;
            var cur = parentOf[e.key] || '';
            while (cur) {
                if (isTicked[cur] && cur !== e.key) { covered.add(e.key); break; }
                if (seen[cur]) break;
                seen[cur] = true;
                cur = parentOf[cur] || '';
            }
        });
        return covered;
    }

    var core = {
        MIN_SEARCH: MIN_SEARCH,
        coverageUrl: coverageUrl,
        searchUrl: searchUrl,
        previewUrl: previewUrl,
        coversText: coversText,
        previewLines: previewLines,
        coveredKeys: coveredKeys
    };

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
    if (typeof document === 'undefined') return;

    // ---------------------------------------------------------------- DOM (browser only)

    function debounce(fn, ms) {
        var timer = null;
        return function () {
            var args = arguments;
            if (timer) clearTimeout(timer);
            timer = setTimeout(function () { timer = null; fn.apply(null, args); }, ms);
        };
    }

    function getJson(url) {
        return fetch(url, { headers: { 'Accept': 'application/json' }, credentials: 'same-origin' }).then(function (response) {
            if (!response.ok) throw new Error('HTTP ' + response.status);
            return response.json();
        });
    }

    function tell(root, key) {
        var message = root.getAttribute('data-' + key) || '';
        if (window.FeedbackModal && typeof window.FeedbackModal.show === 'function') {
            window.FeedbackModal.show('error', message);
        }
    }

    function init() {
        var root = document.getElementById('sidebarRulesEditor');
        if (!root) return;

        // ---- 1. covers N people
        var coversEl = document.getElementById('srCovers');
        var filterSelects = root.querySelectorAll('select[data-sr-filter]');
        var coverageSeq = 0;
        function refreshCoverage() {
            var filters = {};
            for (var i = 0; i < filterSelects.length; i++) {
                filters[filterSelects[i].getAttribute('data-sr-filter')] = filterSelects[i].value;
            }
            var seq = ++coverageSeq;
            getJson(coverageUrl(filters)).then(function (data) {
                if (seq !== coverageSeq || !coversEl) return;       // an older answer must not overwrite a newer one
                coversEl.textContent = coversText(root.getAttribute('data-covers-one'), root.getAttribute('data-covers-many'), data.count);
            }).catch(function () {
                if (seq === coverageSeq) tell(root, 'covers-failed');
            });
        }
        var refreshCoverageSoon = debounce(refreshCoverage, 200);
        for (var s = 0; s < filterSelects.length; s++) filterSelects[s].addEventListener('change', refreshCoverageSoon);

        // ---- 2. rows under a ticked hub
        var rows = root.querySelectorAll('[data-sr-row]');
        function markCovered() {
            var entries = [];
            var ticked = [];
            for (var i = 0; i < rows.length; i++) {
                var key = rows[i].getAttribute('data-key');
                entries.push({ key: key, parent: rows[i].getAttribute('data-parent') || '' });
                var box = rows[i].querySelector('input.sr-eye');
                if (box && box.checked && !box.disabled) ticked.push(key);
            }
            var covered = coveredKeys(entries, ticked);
            for (var j = 0; j < rows.length; j++) {
                rows[j].classList.toggle('sr-row--covered', covered.has(rows[j].getAttribute('data-key')));
            }
        }
        for (var r = 0; r < rows.length; r++) {
            var box = rows[r].querySelector('input.sr-eye');
            if (box) box.addEventListener('change', markCovered);
        }
        markCovered();

        // ---- 3. preview as user
        var searchInput = document.getElementById('srUserSearch');
        var results = document.getElementById('srUserResults');
        var panel = document.getElementById('srPreview');
        var previewSeq = 0;

        function renderPreview(data) {
            panel.textContent = '';
            var title = document.createElement('h3');
            title.className = 'sr-preview__title';
            title.textContent = (root.getAttribute('data-preview-for') || '{0}').split('{0}').join(data.user && data.user.name ? data.user.name : '');
            panel.appendChild(title);
            if (data.user && data.user.desk) {
                var sub = document.createElement('p');
                sub.className = 'sr-preview__desk';
                sub.textContent = data.user.desk;
                panel.appendChild(sub);
            }
            var list = document.createElement('ul');
            list.className = 'sr-preview__list';
            previewLines(data.items).forEach(function (line) {
                var li = document.createElement('li');
                li.className = 'sr-preview__item' + (line.isGroup ? ' sr-preview__item--group' : '');
                li.style.paddingInlineStart = (line.depth * 16) + 'px';
                li.textContent = line.label;
                if (line.route) li.title = line.route;
                list.appendChild(li);
            });
            panel.appendChild(list);
        }

        function loadPreview(userId) {
            var url = previewUrl(userId);
            if (!url) return;
            var seq = ++previewSeq;
            getJson(url).then(function (data) {
                if (seq === previewSeq) renderPreview(data);
            }).catch(function () {
                if (seq === previewSeq) tell(root, 'preview-failed');
            });
        }

        function renderResults(people) {
            results.textContent = '';
            if (!people.length) {
                var none = document.createElement('li');
                none.className = 'sr-results__none';
                none.textContent = root.getAttribute('data-search-none') || '';
                results.appendChild(none);
                return;
            }
            people.forEach(function (p) {
                var li = document.createElement('li');
                var button = document.createElement('button');
                button.type = 'button';
                button.className = 'sr-results__person';
                button.textContent = p.desk ? p.name + ' - ' + p.desk : p.name;
                button.title = p.email || '';
                button.addEventListener('click', function () { loadPreview(p.id); });
                li.appendChild(button);
                results.appendChild(li);
            });
        }

        if (searchInput && results && panel) {
            var searchSeq = 0;
            var searchSoon = debounce(function () {
                var url = searchUrl(searchInput.value);
                var seq = ++searchSeq;
                if (!url) { results.textContent = ''; return; }
                getJson(url).then(function (people) {
                    if (seq === searchSeq) renderResults(Array.isArray(people) ? people : []);
                }).catch(function () {
                    if (seq === searchSeq) tell(root, 'search-failed');
                });
            }, 250);
            searchInput.addEventListener('input', searchSoon);
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
