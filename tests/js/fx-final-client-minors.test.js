'use strict';
/**
 * FX-FINAL (final client review, minors): the small fixes that are not part of the modes guide.
 *
 *   minor 3   calendar-draft-commit.js   keepalive only on a STAGED save; the commit POST does not carry it (a keepalive body is capped at 64 KB)
 *   minor 5   excel-calendar-groups.js   no throw when calendar-lazy-rows.js (window.CalendarRowVisibility) is not on the page
 *   minor 6   calendar-quick-entry.js    a colour reaches cssText only as hex; a chore chip's text colour follows the luminance (switch on)
 *   minor 7   calendar-lazy-rows.js      "N more rows..." is the localized Calendar_MoreRows with the switch on, the old English text with it off
 *
 * (Minor 1, the legacy Overview note editor, is tested in overview-notes.test.js; minor 10 in annotation-bottom-sheet-guard.test.js.)
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { makePage: makeBarePage } = require('./helpers/fake_page');
const { jsPath, settle } = require('./helpers');
const { createPage, loadScripts, domContentLoaded, node, JS_DIR, PageElement } = require('./helpers/page_dom.js');

// What the lazy loader needs from a tbody and the fake DOM does not have (test-local; the same stand-ins as chores-filter.test.js).
if (!PageElement.prototype.insertBefore) {
    Object.defineProperty(PageElement.prototype, 'nextSibling', {
        get() {
            if (!this.parentNode) return null;
            const all = this.parentNode.nodes;
            return all[all.indexOf(this) + 1] || null;
        }
    });
    PageElement.prototype.insertBefore = function (child, before) {
        if (child.parentNode) child.parentNode.removeChild(child);
        const i = before ? this.nodes.indexOf(before) : -1;
        if (i === -1) this.nodes.push(child); else this.nodes.splice(i, 0, child);
        child.parentNode = this;
        return child;
    };
    PageElement.prototype.remove = function () { if (this.parentNode) this.parentNode.removeChild(this); };
}

const ANCHOR = { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100 };
const jsonResponse = (status, body) => ({ status, ok: status >= 200 && status < 300, headers: { get: () => 'application/json' }, json: async () => body, text: async () => JSON.stringify(body) });

describe('minor 3: keepalive belongs to the staged saves, not to the commit', () => {
    function draftPage() {
        const requests = [];
        const fetch = async (url, init) => {
            const method = (init && init.method) || 'GET';
            requests.push({ method, url: String(url), keepalive: init && init.keepalive });
            if (method === 'POST') return jsonResponse(200, { changeId: 3, staged: true, committed: 0 });
            if (String(url).indexOf('CommitPreview') !== -1) return jsonResponse(200, { clashes: [] });
            return jsonResponse(200, { freeText: { text: 'live', version: 5 }, notes: [], permissions: { canWriteFreeText: true } });
        };
        const p = makeBarePage({ window: { fetch, CalendarModes: { config: () => ({ draftSessionId: 7 }) } } });
        p.context.fetch = fetch;
        for (const name of ['calendar-annotations.js', 'calendar-clash-dialog.js', 'calendar-draft-commit.js']) p.load(name);
        return { win: p.window, requests };
    }

    it('a staged Free Text save asks for keepalive', async () => {
        const { win, requests } = draftPage();
        const cell = await win.CalendarAnnotations.readCell(ANCHOR);
        await cell.opening.save('typed in the draft');
        await settle();
        const posts = requests.filter((r) => r.method === 'POST');
        assert.deepEqual(posts.map((r) => r.url), ['/Api/Calendar/Annotations/Draft/FreeText']);
        assert.equal(posts[0].keepalive, true);
    });

    it('the commit POST does not', async () => {
        const { win, requests } = draftPage();
        const result = await win.CalendarDraftCommit.commit({ commitUrl: '/Api/Calendar/Draft/Commit', payload: { draftSessionId: 7 } });
        await settle();
        const posts = requests.filter((r) => r.method === 'POST');
        assert.deepEqual(posts.map((r) => r.url), ['/Api/Calendar/Draft/Commit']);
        assert.notEqual(posts[0].keepalive, true, 'a commit with many clash resolutions must not hit the 64 KB keepalive cap');
        assert.equal(typeof result, 'object');
    });
});

describe('minor 5: the group bands work without the row-visibility rule on the page', () => {
    function groupsPage(withRule) {
        const page = createPage({ touch: false, pathname: '/Calendar/Chores' });
        const { doc, win } = page;
        const header = node(doc, 'tr', { class: 'excel-calendar__group-header', 'data-group-id': 'g1' }, [node(doc, 'td', {}, [])]);
        // the shared fake's classList.toggle calls `this.add` on the element (it has none): a real one, kept here
        const classes = new Set(['excel-calendar__group-header']);
        Object.defineProperty(header, 'classList', {
            value: { contains: (c) => classes.has(c), add: (c) => classes.add(c), remove: (c) => classes.delete(c), toggle: (c, force) => { if (force === undefined ? !classes.has(c) : force) classes.add(c); else classes.delete(c); } }
        });
        doc.body.appendChild(node(doc, 'table', { class: 'excel-calendar__table' }, [node(doc, 'tbody', {}, [header])]));
        win.localStorage = { getItem: () => null, setItem() { } };
        const applied = [];
        if (withRule) win.CalendarRowVisibility = { applyGroup: (id) => applied.push(id), updateCounts: () => applied.push('counts') };
        loadScripts(page, ['excel-calendar-groups.js']);
        domContentLoaded(page);
        return { win, header, applied };
    }

    it('collapse-all and the count refresh do not throw', () => {
        const { win, header } = groupsPage(false);
        win.collapseAllGroups();
        assert.equal(header.classList.contains('is-collapsed'), true, 'the band itself still collapses');
        win.updateGroupCounts();
    });

    it('with the rule present both still ask it', () => {
        const { win, applied } = groupsPage(true);
        win.collapseAllGroups();
        win.updateGroupCounts();
        assert.deepEqual(applied.filter((x) => x === 'g1' || x === 'counts').slice(-2), ['g1', 'counts']);
    });
});

describe('minor 6: colours in Quick Entry', () => {
    const source = fs.readFileSync(path.join(JS_DIR, 'calendar-quick-entry.js'), 'utf8');
    const helpers = (() => {
        const start = source.indexOf('function isHexColor(');
        const end = source.indexOf('function getCurrentMode()');
        assert.ok(start > 0 && end > start, 'the colour helpers sit before getCurrentMode');
        const context = vm.createContext({});
        vm.runInContext(source.slice(start, end) + '\nthis.isHexColor = isHexColor; this.readableTextOn = readableTextOn;', context);
        return context;
    })();

    it('only a hex colour is a colour', () => {
        for (const ok of ['#fff', '#FFF', '#a1b2c3', '#000000']) assert.equal(helpers.isHexColor(ok), true, ok);
        for (const bad of ['red', 'rgb(0,0,0)', '#12', '#12345', '#1234567', '#fff;background:url(//x)', 'url(javascript:1)', '', null, undefined, 42]) {
            assert.equal(helpers.isHexColor(bad), false, String(bad));
        }
    });

    it('the text colour on a chip follows the luminance of the type colour', () => {
        assert.equal(helpers.readableTextOn('#ffff00'), '#111', 'yellow takes dark text');
        assert.equal(helpers.readableTextOn('#fff'), '#111');
        assert.equal(helpers.readableTextOn('#f0e68c'), '#111', 'a light khaki takes dark text');
        assert.equal(helpers.readableTextOn('#0000ff'), '#fff', 'blue takes white text');
        assert.equal(helpers.readableTextOn('#000'), '#fff');
        assert.equal(helpers.readableTextOn('#800000'), '#fff');
        assert.equal(helpers.readableTextOn('not a colour'), '#fff', 'anything else keeps the chip\'s original white');
    });

    it('the colour dot is drawn for a hex colour only, and the chip text follows luminance only while the switch is on', () => {
        assert.match(source, /if \(entry\.item\.color && isHexColor\(entry\.item\.color\)\) \{/);
        assert.match(source, /chip\.style\.color = modesOn\(\) \? readableTextOn\(choreTypeForTitle\.color\) : '#fff';/);
    });
});

describe('minor 7: the "N more rows..." text', () => {
    const COLUMNS = 9;

    function lazyPage(options) {
        const o = Object.assign({ modesOn: false, localizer: {} }, options || {});
        const page = createPage({ touch: false, pathname: '/Calendar/Chores', localizer: o.localizer });
        const { doc, win } = page;
        win.Logger = { log() { } };
        win.IntersectionObserver = function (callback) { return { callback, observe() { }, unobserve() { }, disconnect() { } }; };
        if (o.modesOn) doc.documentElement.setAttribute('data-calendar-modes', 'on');
        const tbody = node(doc, 'tbody', {}, []);
        tbody.appendChild(node(doc, 'tr', { class: 'excel-calendar__group-header', 'data-group-id': 'g1' }, [node(doc, 'td', {}, [])]));
        for (let n = 0; n < 62; n++) {
            const label = node(doc, 'td', { class: 'excel-calendar__row-label' });
            label.textContent = 'Row ' + n;
            tbody.appendChild(node(doc, 'tr', { 'data-row-id': 'user-' + n, 'data-group-id': 'g1' }, [label]));
        }
        // PT-01: a real grid, with its <colgroup> and header row (1 label + 7 day + 1 total column = 9): the helper rows span the table's
        // REAL column count, not a fixed 100 (see lazy-rows-colspan.test.js).
        const cols = [];
        const heads = [];
        for (let c = 0; c < COLUMNS; c++) {
            cols.push(node(doc, 'col', { class: 'excel-calendar__col', 'data-col-key': 'c' + c }));
            heads.push(node(doc, 'th', { scope: 'col' }));
        }
        const table = node(doc, 'table', { class: 'excel-calendar__table' }, [
            node(doc, 'colgroup', {}, cols), node(doc, 'thead', { class: 'excel-calendar__header' }, [node(doc, 'tr', {}, heads)]), tbody]);
        doc.body.appendChild(node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'chores' }, [table]));
        loadScripts(page, ['calendar-lazy-rows.js']);
        domContentLoaded(page);
        const loading = tbody.children.find((r) => r.className === 'calendar-lazy-loading');
        return { loading };
    }

    it('with the switch off it is the English text it always was', () => {
        const { loading } = lazyPage({ localizer: { Calendar_MoreRows: 'SHOULD-NOT-APPEAR {0}' } });
        assert.ok(loading, 'the lazy window put its "more rows" row in');
        assert.equal(loading.textContent, '12 more rows...');
        const cell = loading.children[0];
        assert.equal(cell.getAttribute('colspan'), String(COLUMNS), 'the loading row spans the table\'s real column count (PT-01), not the old fixed 100');
        assert.equal(cell.getAttribute('style'), 'text-align:center;padding:0.5rem;color:var(--muted);font-size:0.85rem;');
        assert.equal(cell.children[0].className, 'calendar-lazy-loading__text');
    });

    it('with the switch on it is the localized text, {0} = the count', () => {
        const { loading } = lazyPage({ modesOn: true, localizer: { Calendar_MoreRows: '\u05E2\u05D5\u05D3 {0} \u05E9\u05D5\u05E8\u05D5\u05EA...' } });
        assert.equal(loading.textContent, '\u05E2\u05D5\u05D3 12 \u05E9\u05D5\u05E8\u05D5\u05EA...');
    });

    it('with the switch on but no key on the page it falls back to the English text', () => {
        assert.equal(lazyPage({ modesOn: true }).loading.textContent, '12 more rows...');
    });

    it('a localized text is never parsed as markup', () => {
        const { loading } = lazyPage({ modesOn: true, localizer: { Calendar_MoreRows: '<b>{0}</b>' } });
        assert.equal(loading.textContent, '<b>12</b>');
        assert.equal(loading.children[0].children[0].children.length, 0);
    });
});
