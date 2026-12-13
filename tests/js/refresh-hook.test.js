'use strict';
// UI-03a: _doCalendarRefresh (calendar-inline-edit.js) consults window.CalendarEditGuard before and after its fetch and
// routes its location.reload() fallbacks through it. Without the guard (switch off) it behaves exactly as before.
// The real file runs in a vm sandbox with a minimal fake page.
const test = require('node:test');
const assert = require('node:assert/strict');
const { runScript, deferred, settle } = require('./helpers');

function page(options) {
    const opts = options || {};
    const log = { reloads: 0, fetches: 0, swaps: 0, events: [] };
    const fetchGate = opts.manualFetch ? deferred() : null;
    const freshGrid = { id: 'fresh', querySelector() { return null; }, scrollLeft: 0, scrollTop: 0 };
    const grid = opts.noGrid ? null : {
        id: 'old', scrollLeft: 0, scrollTop: 0,
        replaceWith(node) { log.swaps++; state.grid = node; }
    };
    const state = { grid };
    const freshDoc = { querySelector(sel) { return sel === '.excel-calendar' ? (opts.freshHasNoGrid ? null : freshGrid) : null; } };
    const document = {
        addEventListener() {}, querySelectorAll() { return []; },
        documentElement: { lang: 'en', getAttribute() { return null; } },
        activeElement: null, body: {},
        querySelector(sel) { return sel === '.excel-calendar' ? state.grid : null; },
        dispatchEvent(e) { log.events.push(e.type); }
    };
    const window = { addEventListener() {}, location: { href: 'http://x/Calendar/Shifts' }, scrollY: 0, scrollTo() {}, console: { warn() {} } };
    const response = { ok: opts.responseOk !== false, text: async () => '<html></html>' };
    const globals = {
        window, document,
        console: { warn() {}, log() {}, error() {} },
        location: { reload() { log.reloads++; } },
        fetch() {
            log.fetches++;
            if (opts.fetchRejects) return Promise.reject(new Error('offline'));
            return fetchGate ? fetchGate.promise.then(() => response) : Promise.resolve(response);
        },
        DOMParser: function () { this.parseFromString = () => freshDoc; },
        CustomEvent: function (type, init) { this.type = type; this.detail = init && init.detail; },
        setTimeout, clearTimeout, URLSearchParams, navigator: {}
    };
    const context = runScript('calendar-inline-edit.js', globals);
    return { context, window, log, state, freshDoc, releaseFetch: () => fetchGate.resolve(), failFetch: () => fetchGate.reject(new Error('offline')) };
}

function fakeGuard(state) {
    const calls = { defer: 0, reload: 0, starting: 0, checked: [] };
    return {
        calls,
        shouldDeferRefresh() { return !!state.dirty; },
        deferRefresh() { calls.defer++; return true; },
        reload() { calls.reload++; return false; },
        refreshStarting() { calls.starting++; },
        checkFreshDocument(doc) { calls.checked.push(doc); }
    };
}

// ---- switch off: no guard on the page -----------------------------------------------------------------------------

test('switch off: a refresh swaps the grid in place and announces it', async () => {
    const p = page();
    await p.context._doCalendarRefresh();
    assert.equal(p.log.swaps, 1);
    assert.deepEqual(p.log.events, ['calendar:grid-refreshed']);
    assert.equal(p.log.reloads, 0);
});

test('switch off: the reload fallbacks are unguarded (missing grid, non-OK response, missing fresh grid, network error)', async () => {
    for (const opts of [{ noGrid: true }, { responseOk: false }, { freshHasNoGrid: true }, { fetchRejects: true }]) {
        const p = page(opts);
        await p.context._doCalendarRefresh();
        assert.equal(p.log.reloads, 1, JSON.stringify(opts));
        assert.equal(p.log.swaps, 0);
    }
});

test('switch off: an object that is not a guard is ignored', async () => {
    const p = page({ fetchRejects: true });
    p.window.CalendarEditGuard = {};
    await p.context._doCalendarRefresh();
    assert.equal(p.log.reloads, 1);
});

// ---- switch on: the guard is consulted ----------------------------------------------------------------------------

test('nothing dirty: the refresh behaves as before, and tells the guard when it starts and what it fetched', async () => {
    const p = page();
    const guard = p.window.CalendarEditGuard = fakeGuard({ dirty: false });
    await p.context._doCalendarRefresh();
    assert.equal(p.log.fetches, 1);
    assert.equal(p.log.swaps, 1);
    assert.deepEqual(p.log.events, ['calendar:grid-refreshed']);
    assert.equal(guard.calls.defer, 0);
    assert.equal(guard.calls.starting, 1);
    assert.deepEqual(guard.calls.checked, [p.freshDoc], 'the build / switch check sees the fetched document');
});

test('dirty before the fetch: nothing is fetched or swapped; the refresh is deferred', async () => {
    const p = page();
    const guard = p.window.CalendarEditGuard = fakeGuard({ dirty: true });
    await p.context._doCalendarRefresh();
    assert.equal(p.log.fetches, 0);
    assert.equal(p.log.swaps, 0);
    assert.equal(guard.calls.defer, 1);
    assert.equal(p.log.reloads, 0);
});

test('turned dirty while the fetch was in flight: the fetched grid is NOT swapped in; the refresh is deferred', async () => {
    const p = page({ manualFetch: true });
    const state = { dirty: false };
    const guard = p.window.CalendarEditGuard = fakeGuard(state);
    const run = p.context._doCalendarRefresh();
    await settle();
    state.dirty = true;                       // the user started typing during the fetch
    p.releaseFetch();
    await run;
    assert.equal(p.log.swaps, 0, 'zero full-grid swaps while dirty');
    assert.deepEqual(p.log.events, []);
    assert.equal(guard.calls.defer, 1);
});

test('dirty: a failing refresh fetch does not reload the page; the refresh is deferred and tried again after the input closes', async () => {
    for (const failure of ['non-OK response', 'network error']) {
        const p = page({ manualFetch: true, responseOk: failure !== 'non-OK response' });
        const state = { dirty: false };
        const guard = p.window.CalendarEditGuard = fakeGuard(state);
        const run = p.context._doCalendarRefresh();
        await settle();
        state.dirty = true;                       // the user started typing during the fetch
        if (failure === 'network error') p.failFetch(); else p.releaseFetch();
        await run;
        assert.equal(p.log.reloads, 0, 'no location.reload() while the user is typing');
        assert.equal(guard.calls.defer, 1);
    }
});

test('the missing-grid and missing-fresh-grid fallbacks are deferred while dirty and reload at once when nothing is dirty', async () => {
    const dirtyNoGrid = page({ noGrid: true });
    const g1 = dirtyNoGrid.window.CalendarEditGuard = fakeGuard({ dirty: true });
    await dirtyNoGrid.context._doCalendarRefresh();
    assert.deepEqual([dirtyNoGrid.log.reloads, g1.calls.defer], [0, 1]);

    const state = { dirty: false };
    const dirtyNoFresh = page({ freshHasNoGrid: true, manualFetch: true });
    const g2 = dirtyNoFresh.window.CalendarEditGuard = fakeGuard(state);
    const run = dirtyNoFresh.context._doCalendarRefresh();
    await settle();
    state.dirty = true;
    dirtyNoFresh.releaseFetch();
    await run;
    assert.deepEqual([dirtyNoFresh.log.reloads, g2.calls.defer], [0, 1]);

    for (const opts of [{ noGrid: true }, { freshHasNoGrid: true }, { responseOk: false }, { fetchRejects: true }]) {
        const clean = page(opts);
        clean.window.CalendarEditGuard = fakeGuard({ dirty: false });
        await clean.context._doCalendarRefresh();
        assert.equal(clean.log.reloads, 1, 'nothing dirty: today\'s reload ' + JSON.stringify(opts));
    }
});

test('triggerCalendarRefresh still coalesces: calls during a refresh give exactly one trailing run', async () => {
    const p = page({ manualFetch: true });
    p.window.CalendarEditGuard = fakeGuard({ dirty: false });
    p.context.triggerCalendarRefresh();
    p.context.triggerCalendarRefresh();
    p.context.triggerCalendarRefresh();
    await settle();
    assert.equal(p.log.fetches, 1);
    p.releaseFetch();
    await settle(6);
    assert.equal(p.log.fetches, 2);
});

// ---- Quick Entry registration (static: the file is one large DOM-bound IIFE; behaviour is a Phase B check) ---------

test('Quick Entry registers its open input with the guard only with the switch on, and unregisters it on close', () => {
    // A match on SOURCE text: always the source file (the minifier of the served copies renames the IIFE's local functions).
    const js = require('node:fs').readFileSync(require('node:path').join(__dirname, '..', '..', 'wwwroot', 'js', 'calendar-quick-entry.js'), 'utf8');
    const register = js.slice(js.indexOf('function registerWithEditGuard(input)'), js.indexOf('function unregisterFromEditGuard(input)'));
    assert.match(register, /if \(!modesOn\(\)\) return;/, 'switch off: nothing is registered');
    assert.match(register, /isDirty: function \(\) \{ return \(input\.value \|\| ''\) !== ''; \}/, 'dirty = a non-empty value');
    assert.match(register, /isComposing: function \(\)/);
    assert.doesNotMatch(register, /saveIfDirty/, 'Quick Entry text is never saved by the guard and never warns on unload');
    const open = js.slice(js.indexOf('function openInput(cell, cellData, noteOnly)'), js.indexOf('function closeInput()'));
    assert.match(open, /activeInput = input;\s+registerWithEditGuard\(input\);/);
    const close = js.slice(js.indexOf('function closeInput()'), js.indexOf('// --- Input events ---'));
    assert.match(close, /if \(activeInput\) \{\s+unregisterFromEditGuard\(activeInput\);/);
    assert.equal(js.split('registerWithEditGuard(input);').length - 1, 1, 'both kinds of input (assign and note-only) pass through the one call');
});
