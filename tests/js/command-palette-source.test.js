'use strict';
/**
 * PT-21 (R167, Q2 = A): the Ctrl-J command palette lists what the sidebar lists.
 *
 * _Layout.cshtml writes the visible navigation leaves (already filtered by grants, feature flags and the Owner's sidebar rules)
 * into <script type="application/json" id="navPaletteData">; site.js getCommandPalettePages() builds the palette from that block
 * when it is present and falls back to the old hard-coded list only when the block is absent. site.js runs here for real in a
 * vm sandbox with a stub DOM (the same arrangement as minifier-safe-defaults.test.js); the block is handed in through a fake
 * document.getElementById. The decision logic (navPalettePagesFromJson) is DOM-free (R119).
 *
 * Run (Node 22, no packages):   node --test tests/js/command-palette-source.test.js
 */
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { test } = require('node:test');
const assert = require('node:assert/strict');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const SITE_SOURCE = fs.readFileSync(path.join(JS_DIR, 'site.js'), 'utf8');
// The two source scans read the readable source; against a minified copy (SM_TEST_JS_DIR) only the behaviour tests apply.
const SOURCE_SCAN_SKIP = process.env.SM_TEST_JS_DIR ? 'source scan: readable source only' : false;

/** A permissive stand-in for a DOM node: every property is another stand-in, every call returns one, lists are empty. */
function stub(seed) {
    const store = Object.assign(Object.create(null), seed || {});
    return new Proxy(function () {}, {
        get(_, key) {
            if (key === Symbol.toPrimitive) return () => '';
            if (key === 'then') return undefined;
            if (key === 'length') return 0;
            if (key in store) return store[key];
            return stub();
        },
        set(_, key, value) { store[key] = value; return true; },
        has() { return true; },
        apply() { return stub(); }
    });
}

/**
 * site.js in a sandbox. blockText === undefined: the page has no #navPaletteData block; otherwise the block's text content.
 * `lookups` records every id asked of document.getElementById.
 */
function loadSite(blockText) {
    const lookups = [];
    const context = {
        console: { log() {}, warn() {}, error() {}, info() {}, debug() {} },
        setTimeout() { return 1; }, clearTimeout() {}, setInterval() { return 1; }, clearInterval() {},
        navigator: { onLine: true, language: 'en-US', userAgent: 'node' },
        localStorage: { getItem() { return null; }, setItem() {}, removeItem() {} },
        sessionStorage: { getItem() { return null; }, setItem() {}, removeItem() {} },
        fetch() { return Promise.resolve({ ok: true, status: 200 }); },
        addEventListener() {}, removeEventListener() {}, dispatchEvent() { return true; },
        Date, Math, JSON, Promise, Error
    };
    context.document = stub({
        readyState: 'complete',
        documentElement: stub({ lang: 'en-US', dir: 'ltr' }),
        body: stub(),
        getElementById(id) {
            lookups.push(id);
            return id === 'navPaletteData' && blockText !== undefined ? { textContent: blockText } : null;
        }
    });
    context.window = context;
    context.AppLocalizer = {};
    vm.createContext(context);
    vm.runInContext(SITE_SOURCE, context, { filename: 'site.js' });
    return { context, lookups };
}

const LEAVES = [
    { key: 'Nav2_Home', title: 'Home', route: '/Home/Index', icon: 'home' },
    { key: 'Nav2_Overview', title: 'Overview', route: '/Calendar/Overview', icon: 'calendar' },
    { key: 'Nav2_Team', title: 'Team', route: '/Calendar/Team', icon: 'users' }
];

const pagesFor = (leaves) => loadSite(JSON.stringify(leaves)).context.getCommandPalettePages();
// The pages are built inside the vm sandbox (another realm): copy them out before deepEqual compares prototypes.
const routes = (pages) => Array.from(pages, (p) => p.url);

test('PT-21: with the block, the palette is exactly the block (same routes, same order, same titles)', () => {
    const pages = pagesFor(LEAVES);
    assert.deepEqual(routes(pages), LEAVES.map((l) => l.route));
    assert.deepEqual(Array.from(pages, (p) => p.title), LEAVES.map((l) => l.title));
    assert.deepEqual(Array.from(pages, (p) => p.icon), LEAVES.map((l) => l.icon));
});

test('PT-21: with the block, no entry has a route that is not in the block (the old hard-coded list is not mixed in)', () => {
    const pages = pagesFor(LEAVES);
    const allowed = new Set(LEAVES.map((l) => l.route));
    for (const p of pages) assert.ok(allowed.has(p.url), `${p.url} is not in the block`);
    for (const stale of ['/Admin/ShiftTypes', '/Admin/TimeOff', '/Admin/Users', '/Calendar/Month', '/Public/Chores']) {
        assert.ok(!routes(pages).includes(stale), `${stale} came from the old list`);
    }
});

test('PT-21: a leaf the Owner hid (absent from the block) is absent from the palette', () => {
    const withTeam = pagesFor(LEAVES);
    const withoutTeam = pagesFor(LEAVES.filter((l) => l.key !== 'Nav2_Team'));
    assert.ok(routes(withTeam).includes('/Calendar/Team'));
    assert.ok(!routes(withoutTeam).includes('/Calendar/Team'));
    assert.equal(withoutTeam.length, LEAVES.length - 1);
});

test('PT-21: every entry is usable by the palette code (string subtitle, no role gate, reachable for any role)', () => {
    const { context } = loadSite(JSON.stringify(LEAVES));
    for (const p of context.getCommandPalettePages()) {
        assert.equal(typeof p.subtitle, 'string', 'filterCommandPalette calls page.subtitle.toLowerCase()');
        assert.equal(typeof p.title, 'string');
        assert.equal(context.canAccessPage(p, 'Employee'), true);
        assert.equal(context.canAccessPage(p, 'Owner'), true);
        assert.equal(context.canAccessPage(p, null), true);
    }
});

test('PT-21: an empty block means an empty palette, not the old list (a user with nothing visible sees nothing)', () => {
    assert.deepEqual(Array.from(pagesFor([])), []);
});

test('PT-21: no block at all (a page without the layout data) falls back to the old list', () => {
    const { context, lookups } = loadSite(undefined);
    const pages = context.getCommandPalettePages();
    assert.ok(lookups.includes('navPaletteData'), 'the block is looked up by its id');
    assert.ok(pages.length > 20, 'the old list has more than twenty entries');
    assert.ok(routes(pages).includes('/Calendar/Month'));
    assert.ok(routes(pages).includes('/Home/Index'));
});

test('PT-21: a block that cannot be read gives an empty palette (fail closed: never the old list)', () => {
    for (const bad of ['', 'not json', '{"a":1}', '"text"', '[1,2', 'null', '[null]']) {
        const pages = loadSite(bad).context.getCommandPalettePages();
        assert.deepEqual(routes(pages), [], `block ${JSON.stringify(bad)}`);
    }
});

test('PT-21: entries that are not a plain same-site path are dropped (no javascript:, no other site)', () => {
    const hostile = [
        { key: 'a', title: 'ok', route: '/Ok/Page', icon: 'home' },
        { key: 'b', title: 'js', route: 'javascript:alert(1)', icon: 'home' },
        { key: 'c', title: 'proto-relative', route: '//evil.example/x', icon: 'home' },
        { key: 'd', title: 'absolute', route: 'https://evil.example/x', icon: 'home' },
        { key: 'e', title: 'backslash', route: '/\\evil.example', icon: 'home' },
        { key: 'f', title: 'empty', route: '', icon: 'home' },
        { key: 'g', title: 'number', route: 42, icon: 'home' },
        { key: 'h', title: 'missing', icon: 'home' },
        { key: 'i', route: '/No/Title', icon: 'home' }
    ];
    assert.deepEqual(routes(pagesFor(hostile)), ['/Ok/Page']);
});

test('PT-21: a missing icon gets a default one, a title with markup stays plain text', () => {
    const pages = pagesFor([{ key: 'x', title: '</script><img src=x onerror=alert(1)>', route: '/X' }]);
    assert.equal(pages.length, 1);
    assert.equal(typeof pages[0].icon, 'string');
    assert.ok(pages[0].icon.length > 0);
    assert.equal(pages[0].title, '</script><img src=x onerror=alert(1)>', 'kept verbatim as text: the renderer escapes it');
});

test('PT-21: navPalettePagesFromJson is DOM-free (no document, window or element access in its body)', { skip: SOURCE_SCAN_SKIP }, () => {
    const { context } = loadSite(undefined);
    assert.equal(typeof context.navPalettePagesFromJson, 'function');
    const start = SITE_SOURCE.indexOf('function navPalettePagesFromJson');
    assert.ok(start >= 0, 'the function is declared in site.js');
    const body = SITE_SOURCE.slice(start, SITE_SOURCE.indexOf('\nfunction ', start + 10));
    assert.ok(!/\bdocument\b|\bwindow\b|innerHTML|querySelector|getElementById/.test(body), 'the parsing logic touches no DOM');
    const pages = context.navPalettePagesFromJson(JSON.stringify(LEAVES));
    assert.deepEqual(routes(pages), LEAVES.map((l) => l.route));
});

test('PT-21: the recent-pages list cannot bring back a page the block does not hold', () => {
    // filterCommandPalette maps the stored recent URLs onto getCommandPalettePages(): a url missing from the block is dropped.
    const { context } = loadSite(JSON.stringify(LEAVES));
    const pages = context.getCommandPalettePages();
    const recent = ['/Calendar/Team', '/Admin/Users'].map((url) => pages.find((p) => p.url === url)).filter(Boolean);
    assert.deepEqual(recent.map((p) => p.url), ['/Calendar/Team']);
});

test('PT-21: site.js adds no inline script and no network call for the palette', { skip: SOURCE_SCAN_SKIP }, () => {
    const start = SITE_SOURCE.indexOf('function getCommandPalettePages');
    const end = SITE_SOURCE.indexOf('let commandPaletteState');
    const region = SITE_SOURCE.slice(start, end);
    assert.ok(!/fetch\(|XMLHttpRequest|eval\(|new Function|document\.write|createElement\(['"]script/.test(region));
    assert.ok(/navPaletteData/.test(region), 'the block id appears in the palette code');
});
