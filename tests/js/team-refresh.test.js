'use strict';
/**
 * TM-01 (behind FF_CALENDAR_ANNOTATIONS): the Team page refreshes the Overview annotations it projects when the tab becomes
 * visible again (visibilitychange) and when the page is restored from the back/forward cache (pageshow, persisted) - IN PLACE,
 * through triggerCalendarRefresh (calendar-inline-edit.js) and so through CalendarEditGuard: a Quick Entry time-off input that holds
 * typed text defers the refresh and replays it once, and the page is never reloaded over typed text. Since FX-2 round 3 Team also has a realtime
 * channel (team-{companyId}, tests/js/team-realtime.test.js) whose events refresh it the same guarded way; these two events remain the
 * fallback for a tab that was hidden or frozen, and the first paint is the server render ("on load").
 *
 * What runs here is the page's own code, cut out of Pages/Calendar/Team.cshtml: the block that starts at the "TM-01" comment inside
 * `@if (modeConfig is not null)`. The REAL calendar-inline-edit.js and the REAL CalendarEditGuard (calendar-annotations.js
 * createEditGuard) run under it; the page, the network and the clock are fakes.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadCore, makeTimers, deferred, settle, readJs } = require('./helpers');

const TEAM_PAGE = path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'Team.cshtml');
const PAGE = fs.readFileSync(TEAM_PAGE, 'utf8').replace(/\r\n/g, '\n');

/** The TM-01 script of the page (switch on). */
function projectionSource() {
    const start = PAGE.indexOf('// TM-01');
    assert.ok(start > 0, 'the TM-01 script of Team.cshtml was not found');
    const end = PAGE.indexOf('</script>', start);
    assert.ok(end > start, 'the TM-01 script is not closed');
    const source = PAGE.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the TM-01 script must hold no Razor expression (it is plain script)');
    return source;
}

/**
 * One Team page. `guardOn` installs the real edit guard (the switch-on page). The fake network answers every fetch from
 * `net.respond` (default: an OK page with a grid).
 */
function page(opts) {
    const o = Object.assign({ guardOn: true, visibility: 'visible', noGrid: false }, opts || {});
    const log = { fetches: [], reloads: 0, swaps: 0, events: [] };
    const timers = makeTimers();
    const grid = (id) => ({ id, scrollLeft: 0, scrollTop: 0, querySelector() { return null; }, replaceWith(n) { log.swaps++; state.grid = n; } });
    const state = { grid: grid('g0') };
    const fresh = () => grid('fresh');
    const net = {
        gate: null,
        respond() { return { ok: !net.fail, text: async () => '<html></html>' }; },
        fail: false,
        rejects: false
    };
    const docListeners = {};
    const winListeners = {};
    const document = {
        visibilityState: o.visibility,
        addEventListener(type, fn) { (docListeners[type] = docListeners[type] || []).push(fn); },
        querySelectorAll() { return []; },
        documentElement: { lang: 'en', getAttribute() { return null; } },
        activeElement: null, body: {},
        querySelector(sel) { return sel === '.excel-calendar' && !o.noGrid ? state.grid : null; },
        dispatchEvent(e) { log.events.push(e.type); }
    };
    const window = {
        addEventListener(type, fn) { (winListeners[type] = winListeners[type] || []).push(fn); },
        location: { href: 'http://x/Calendar/Team?SelectedCompanyId=1&SelectedJobTypeId=2&ViewMode=week' },
        scrollY: 0, scrollTo() {}, console: { warn() {} }
    };
    const globals = {
        window, document, console: { warn() {}, log() {}, error() {} },
        location: { reload() { log.reloads++; } },
        fetch(url) {
            log.fetches.push(String(url));
            if (net.rejects) return Promise.reject(new Error('offline'));
            const answer = net.respond(url);
            return net.gate ? net.gate.promise.then(() => answer) : Promise.resolve(answer);
        },
        DOMParser: function () { this.parseFromString = () => ({ querySelector: (s) => (s === '.excel-calendar' ? fresh() : null) }); },
        CustomEvent: function (type, init) { this.type = type; this.detail = init && init.detail; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, URLSearchParams, navigator: {}
    };
    const context = vm.createContext(globals);
    vm.runInContext(readJs('calendar-inline-edit.js'), context, { filename: 'calendar-inline-edit.js' });
    let guard = null;
    if (o.guardOn) {
        guard = loadCore().createEditGuard({
            refresh() { context.triggerCalendarRefresh(); },
            reload() { log.reloads++; },
            setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, pollMs: 500, replayDelayMs: 300
        });
        window.CalendarEditGuard = guard;
    }
    vm.runInContext(projectionSource(), context, { filename: 'Team.cshtml(TM-01)' });
    return {
        context, window, document, log, state, net, timers, guard,
        becomeVisible() { document.visibilityState = 'visible'; (docListeners.visibilitychange || []).forEach((fn) => fn({})); },
        becomeHidden() { document.visibilityState = 'hidden'; (docListeners.visibilitychange || []).forEach((fn) => fn({})); },
        pageshow(persisted) { (winListeners.pageshow || []).forEach((fn) => fn({ persisted })); },
        listeners: { document: docListeners, window: winListeners }
    };
}

function input(s) { return { isDirty() { return !!s.dirty; }, isComposing() { return !!s.composing; } }; }

// ---- the events ------------------------------------------------------------------------------------------------------------

test('a tab becoming visible swaps the grid in place - one fetch of the page itself, no reload, no GetOverviewData', async () => {
    const p = page({ visibility: 'hidden' });
    p.becomeVisible();
    await settle();
    assert.equal(p.log.swaps, 1, 'the grid was swapped in place');
    assert.equal(p.log.reloads, 0, 'no location.reload()');
    assert.equal(p.log.fetches.length, 1);
    assert.equal(p.log.fetches[0], 'http://x/Calendar/Team?SelectedCompanyId=1&SelectedJobTypeId=2&ViewMode=week',
        'the page itself (the viewed desk, job type and period are all in its query string)');
    assert.ok(p.log.events.includes('calendar:grid-refreshed'), 'the load-time modules re-bind');
});

test('a tab becoming hidden refreshes nothing', async () => {
    const p = page();
    p.becomeHidden();
    await settle();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.swaps, 0);
});

test('a page restored from the back/forward cache refreshes; a normal load does not (the server render is the first paint)', async () => {
    const p = page();
    p.pageshow(false);
    await settle();
    assert.equal(p.log.fetches.length, 0, 'a normal pageshow: the render is fresh');

    p.pageshow(true);
    await settle();
    assert.equal(p.log.fetches.length, 1, 'a bfcache restore shows an old render: refresh it');
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
});

test('the page registers exactly one visibilitychange and one pageshow listener, and none for realtime events', () => {
    const p = page();
    assert.equal((p.listeners.document.visibilitychange || []).length, 1);
    assert.equal((p.listeners.window.pageshow || []).length, 1);
    // (calendar-inline-edit.js adds its own click handlers to the document; the page's script adds exactly these two events)
    assert.deepEqual(Object.keys(p.listeners.document).filter((k) => k !== 'click').sort(), ['visibilitychange']);
    assert.deepEqual(Object.keys(p.listeners.window).sort(), ['pageshow']);
});

// ---- through the guard ---------------------------------------------------------------------------------------------------------

test('a Quick Entry time-off input holding text: the refresh fetches nothing, swaps nothing, reloads nothing - and is remembered', async () => {
    const p = page();
    const state = { dirty: true };
    p.guard.register(input(state));
    for (let i = 0; i < 4; i++) p.becomeVisible();
    await settle();
    assert.equal(p.log.fetches.length, 0, 'nothing is fetched while the input holds text');
    assert.equal(p.log.swaps, 0);
    assert.equal(p.log.reloads, 0, 'zero reloads while dirty');
    assert.equal(p.guard.hasDeferred(), true, 'the refresh is remembered');
});

test('after the input closes the deferred refresh runs once, in place, and the page is never reloaded', async () => {
    const p = page();
    const entry = p.guard.register(input({ dirty: true }));
    for (let i = 0; i < 4; i++) p.becomeVisible();
    p.pageshow(true);
    await settle();
    p.guard.unregister(entry);
    p.timers.advance(300);
    await settle();
    assert.equal(p.log.fetches.length, 1, 'five events while typing replay as ONE refresh');
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
    assert.equal(p.guard.hasDeferred(), false);
});

test('the user starts typing while the fetch is in flight - the fetched grid is dropped, nothing reloads', async () => {
    const p = page();
    p.net.gate = deferred();
    const state = { dirty: false };
    p.guard.register(input(state));
    p.becomeVisible();
    await settle();
    state.dirty = true;
    p.net.gate.resolve();
    await settle();
    assert.equal(p.log.swaps, 0, 'no swap over the typed text');
    assert.equal(p.log.reloads, 0);
});

test('sad path - the fetch fails while the user types: no reload; with nothing dirty the old reload fallback stays', async () => {
    const typing = page();
    typing.net.gate = deferred();
    const state = { dirty: false };
    typing.guard.register(input(state));
    typing.becomeVisible();
    await settle();
    state.dirty = true;
    typing.net.fail = true;
    typing.net.gate.resolve();
    await settle();
    assert.equal(typing.log.reloads, 0, 'a failed fetch never reloads over typed text');

    const idle = page();
    idle.net.fail = true;
    idle.becomeVisible();
    await settle();
    assert.equal(idle.log.reloads, 1, 'nothing dirty: the reload fallback of today');
});

test('repeated events coalesce - one in flight plus one trailing', async () => {
    const p = page();
    p.net.gate = deferred();
    for (let i = 0; i < 6; i++) p.becomeVisible();
    await settle();
    assert.equal(p.log.fetches.length, 1, 'one request in flight');
    p.net.gate.resolve();
    await settle(6);
    assert.equal(p.log.fetches.length, 2, 'exactly one trailing refresh');
    assert.equal(p.log.swaps, 2);
    assert.equal(p.log.reloads, 0);
});

// ---- fix round 1 (review M-1): a Team page without a grid ------------------------------------------------------------------------

// A switch-on Team page for a desk with no molecule / no job type renders no grid. calendar-inline-edit.js then falls back to
// location.reload() (nothing to swap), which would lose what the user typed into the page's own inputs (the saved-view name, the
// add-table dialog). With the switch off nothing refreshes at all, so the page must not start to.

test('no grid on the page: a tab becoming visible fetches nothing and reloads nothing (typed text on the page survives)', async () => {
    for (const guardOn of [true, false]) {
        const p = page({ noGrid: true, guardOn, visibility: 'hidden' });
        p.becomeVisible();
        await settle();
        assert.equal(p.log.fetches.length, 0, 'guardOn=' + guardOn + ': nothing is fetched');
        assert.equal(p.log.swaps, 0);
        assert.equal(p.log.reloads, 0, 'guardOn=' + guardOn + ': no location.reload()');
    }
});

test('no grid on the page: a bfcache restore reloads nothing either', async () => {
    const p = page({ noGrid: true });
    p.pageshow(true);
    await settle();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.reloads, 0);
});

test('with a grid the refresh still runs (the early return is only for a page without one)', async () => {
    const p = page({ noGrid: false });
    p.becomeVisible();
    await settle();
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
});

test('source: the script looks for the grid before it refreshes', () => {
    const code = projectionSource().split('\n').filter((l) => !l.trim().startsWith('//')).join('\n');
    assert.ok(/querySelector\(\s*['"]\.excel-calendar['"]\s*\)/.test(code), 'refreshProjection asks for .excel-calendar');
    assert.ok(code.indexOf('.excel-calendar') < code.indexOf('triggerCalendarRefresh'), 'and decides before it calls triggerCalendarRefresh');
});

// ---- the page's source -----------------------------------------------------------------------------------------------------------

test('source: the script names no data endpoint and reloads nothing itself (the shared in-place path does)', () => {
    const source = projectionSource();
    assert.ok(!/GetOverviewData|location\.reload|replaceWith|outerHTML|innerHTML|fetch\(/.test(source));
    assert.ok(/triggerCalendarRefresh/.test(source));
});

test('source: one TM-01 script, inside `@if (modeConfig is not null)` (the switch), in the Scripts section, after the page\'s own scripts', () => {
    const at = PAGE.indexOf('// TM-01');
    assert.ok(at > 0);
    assert.equal(PAGE.split('// TM-01').length - 1, 1, 'one TM-01 script');
    const before = PAGE.slice(0, at);
    const gate = before.lastIndexOf('@if (modeConfig is not null)');
    assert.ok(gate > 0, 'the TM-01 script is inside an `@if (modeConfig is not null)` block');
    assert.ok(gate > before.lastIndexOf('@section Scripts'), 'in the page\'s Scripts section');
    assert.ok(gate > before.lastIndexOf('function navigateToDate'), 'after the page\'s own inline script');
});

test('source: the realtime channel (FX-2 round 3) exists only inside the switch gate - with the switch off Team loads no hub and no calendar-realtime.js', () => {
    const gate = PAGE.lastIndexOf('@if (modeConfig is not null)\n    {\n        <script');
    assert.ok(gate > 0);
    for (const needle of [/calendar-realtime\.js/i, /signalr/i]) {
        const match = needle.exec(PAGE);
        assert.ok(match && match.index > gate, String(needle) + ' appears only after the switch gate');
    }
});

test('source: the grid script that makes the guard available is linked on Team (calendar-annotations.js through the mode assets)', () => {
    assert.ok(/_CalendarModeAssets/.test(PAGE));
    assert.ok(/calendar-inline-edit\.js/.test(PAGE));
});
