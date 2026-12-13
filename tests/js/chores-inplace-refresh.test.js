'use strict';
/**
 * CH-02 (behind FF_CALENDAR_ANNOTATIONS): a peer's chore change refreshes the Chores grid IN PLACE, through
 * CalendarEditGuard - it never calls location.reload() while an editor or a Quick Entry input holds text, and it does not
 * depend on GET /Api/Calendar/GetChoresData (open item C35: that endpoint still checks the caller's HOME desk).
 *
 * What runs here is the page's own code, cut out of Pages/Calendar/Chores.cshtml (none of it holds Razor):
 *   - the switch-ON script: the block that starts at the "CH-02" comment inside `@if (modeConfig is not null)`;
 *   - the realtime handler `handleChoreChanged` of the page's main script (unchanged by CH-02);
 *   - for the switch-OFF pins, today's `refreshCalendarData` of the main script, byte for byte (hash) and by behaviour.
 * The REAL calendar-inline-edit.js (triggerCalendarRefresh, the coalescing) and the REAL CalendarEditGuard
 * (calendar-annotations.js createEditGuard) run under them; the page, the network and the clock are fakes.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { loadCore, makeTimers, deferred, settle, readJs } = require('./helpers');

const CHORES_PAGE = path.join(__dirname, '..', '..', 'Pages', 'Calendar', 'Chores.cshtml');
const PAGE = fs.readFileSync(CHORES_PAGE, 'utf8').replace(/\r\n/g, '\n');

// ---- the page's own source ---------------------------------------------------------------------------------------------

/** Today's switch-off refresh function and its handler: "// Refresh calendar data via AJAX" up to the filter section. */
function legacyRefreshSource() {
    const start = PAGE.indexOf('// Refresh calendar data via AJAX');
    const end = PAGE.indexOf('// Update calendar with new filter selections');
    assert.ok(start > 0 && end > start, 'the legacy refresh block of Chores.cshtml was not found');
    const source = PAGE.slice(start, end);
    // Razor holes of that block (three constants of the request): fill them as the page would.
    return source
        .replace("'@Model.StartDate.ToString(\"yyyy-MM-dd\")'", "'2026-01-04'")
        .replace("'@Model.EndDate.ToString(\"yyyy-MM-dd\")'", "'2026-01-10'")
        .replace('@Model.MoleculeId;', '7;');
}

function handlerSource() {
    const start = PAGE.indexOf('// Handle real-time chore change');
    const end = PAGE.indexOf('// Update calendar with new filter selections');
    assert.ok(start > 0 && end > start, 'handleChoreChanged was not found');
    return PAGE.slice(start, end);
}

/** The switch-ON script of CH-02. */
function inPlaceSource() {
    const start = PAGE.indexOf('// CH-02');
    assert.ok(start > 0, 'the CH-02 script of Chores.cshtml was not found');
    const end = PAGE.indexOf('</script>', start);
    assert.ok(end > start, 'the CH-02 script is not closed');
    const source = PAGE.slice(start, end);
    assert.ok(!/@[A-Za-z(]/.test(source), 'the CH-02 script must hold no Razor expression (it is plain script)');
    return source;
}

// ---- the fake page -------------------------------------------------------------------------------------------------------

/**
 * One Chores page. `guardOn` installs the real edit guard (the switch-on page); `legacy` runs today's refresh function
 * instead of the CH-02 script. The fake network answers every fetch from `net.respond` (default: an OK page with a grid).
 */
function page(opts) {
    const o = Object.assign({ guardOn: true, legacy: false, quickEntryInput: false }, opts || {});
    const log = { fetches: [], reloads: 0, swaps: 0, events: [] };
    const timers = makeTimers();
    const state = { grid: { id: 'g0', scrollLeft: 0, scrollTop: 0, replaceWith(n) { log.swaps++; state.grid = n; } } };
    const fresh = () => ({ id: 'fresh', scrollLeft: 0, scrollTop: 0, querySelector() { return null; } });
    const net = {
        gate: null,
        respond(url) {
            const ok = !net.fail;
            return { ok, text: async () => '<html></html>' };
        },
        fail: false,
        rejects: false
    };
    const document = {
        addEventListener() {}, querySelectorAll() { return []; },
        documentElement: { lang: 'en', getAttribute() { return null; } },
        activeElement: null, body: {},
        querySelector(sel) {
            if (sel === '.excel-calendar') return state.grid;
            if (sel === '.quick-entry-input') return o.quickEntryInput ? { tagName: 'INPUT' } : null;
            return null;
        },
        dispatchEvent(e) { log.events.push(e.type); }
    };
    const window = { addEventListener() {}, location: { href: 'http://x/Calendar/Chores?MoleculeId=7' }, scrollY: 0, scrollTo() {}, console: { warn() {} } };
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
    // The page's main inline script defines the legacy function and the handler; the CH-02 script (switch on) redefines the former.
    vm.runInContext(legacyRefreshSource() + '\n' + handlerSource(), context, { filename: 'Chores.cshtml(main)' });
    if (!o.legacy) vm.runInContext(inPlaceSource(), context, { filename: 'Chores.cshtml(CH-02)' });
    return { context, window, log, state, net, timers, guard };
}

function input(s) { return { isDirty() { return !!s.dirty; }, isComposing() { return !!s.composing; } }; }

// ---- switch ON ----------------------------------------------------------------------------------------------------------------

test('on: a ChoreChanged event swaps the grid in place - one fetch of the page itself, no reload, no GetChoresData', async () => {
    const p = page();
    p.context.handleChoreChanged({});
    await settle();
    assert.equal(p.log.swaps, 1, 'the grid was swapped in place');
    assert.equal(p.log.reloads, 0, 'no location.reload()');
    assert.equal(p.log.fetches.length, 1);
    assert.ok(!p.log.fetches.some((u) => /GetChoresData/.test(u)), 'C35: the refresh must not call GetChoresData');
    assert.ok(p.log.events.includes('calendar:grid-refreshed'), 'the load-time modules re-bind');
});

test('on: the page registers refreshCalendarData as the realtime onRefresh and it is the in-place path as well', async () => {
    const p = page();
    await p.context.refreshCalendarData();
    assert.equal(p.log.swaps, 1);
    assert.equal(p.log.reloads, 0);
    assert.ok(!p.log.fetches.some((u) => /GetChoresData/.test(u)));
});

test('on: a dirty editor / Quick Entry input - events fetch nothing, swap nothing, reload nothing', async () => {
    const p = page();
    const state = { dirty: true };
    p.guard.register(input(state));
    for (let i = 0; i < 4; i++) p.context.handleChoreChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 0, 'nothing is fetched while the input holds text');
    assert.equal(p.log.swaps, 0);
    assert.equal(p.log.reloads, 0, 'zero reloads while dirty');
    assert.equal(p.guard.hasDeferred(), true, 'the refresh is remembered');
});

test('on: after the input closes the deferred refresh runs once, in place, and the page is never reloaded', async () => {
    const p = page();
    const entry = p.guard.register(input({ dirty: true }));
    for (let i = 0; i < 4; i++) p.context.handleChoreChanged({});
    await settle();
    p.guard.unregister(entry);
    p.timers.advance(300);
    await settle();
    assert.equal(p.log.fetches.length, 1, 'four events while typing replay as ONE refresh');
    assert.equal(p.log.swaps, 1, 'the peer\'s chore is on the grid without a reload');
    assert.equal(p.log.reloads, 0);
    assert.equal(p.guard.hasDeferred(), false);
});

test('on: an IME composition (empty value) defers too', async () => {
    const p = page();
    p.guard.register(input({ dirty: false, composing: true }));
    p.context.handleChoreChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.reloads, 0);
});

test('on: the user starts typing while the fetch is in flight - the fetched grid is dropped, nothing reloads', async () => {
    const p = page();
    p.net.gate = deferred();
    const state = { dirty: false };
    p.guard.register(input(state));
    p.context.handleChoreChanged({});
    await settle();
    state.dirty = true;
    p.net.gate.resolve();
    await settle();
    assert.equal(p.log.swaps, 0, 'no swap over the typed text');
    assert.equal(p.log.reloads, 0);
});

test('on: sad path - the fetch fails while the user types: no reload; with nothing dirty the old reload fallback stays', async () => {
    const typing = page();
    typing.net.gate = deferred();
    const state = { dirty: false };
    typing.guard.register(input(state));
    typing.context.handleChoreChanged({});
    await settle();
    state.dirty = true;
    typing.net.fail = true;
    typing.net.gate.resolve();
    await settle();
    assert.equal(typing.log.reloads, 0, 'a failed fetch never reloads over typed text');

    const idle = page();
    idle.net.fail = true;
    idle.context.handleChoreChanged({});
    await settle();
    assert.equal(idle.log.reloads, 1, 'nothing dirty: the reload fallback of today');

    const offline = page();
    offline.net.rejects = true;
    offline.context.handleChoreChanged({});
    await settle();
    assert.equal(offline.log.reloads, 1);
});

test('on: repeated events coalesce - one in flight plus one trailing', async () => {
    const p = page();
    p.net.gate = deferred();
    for (let i = 0; i < 6; i++) p.context.handleChoreChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 1, 'one request in flight');
    p.net.gate.resolve();
    await settle(6);
    assert.equal(p.log.fetches.length, 2, 'exactly one trailing refresh');
    assert.equal(p.log.swaps, 2);
    assert.equal(p.log.reloads, 0);
});

test('on: an open but empty Quick Entry input does not block (nothing to lose); a Quick Entry input with text does', async () => {
    const p = page({ quickEntryInput: true });
    const state = { dirty: false };
    p.guard.register(input(state));       // what calendar-quick-entry.js registers: dirty = non-empty value
    p.context.handleChoreChanged({});
    await settle();
    assert.equal(p.log.swaps, 1, 'an empty input: the refresh runs (calendar-quick-entry.js re-points on grid-refreshed)');
    state.dirty = true;
    p.context.handleChoreChanged({});
    await settle();
    assert.equal(p.log.swaps, 1, 'with text typed: nothing more');
    assert.equal(p.log.reloads, 0);
});

// ---- switch OFF: today's code, unchanged ------------------------------------------------------------------------------------------

test('off: today\'s refresh block is byte-for-byte unchanged (hash of "// Refresh calendar data via AJAX" ... the filter section)', () => {
    const start = PAGE.indexOf('// Refresh calendar data via AJAX');
    const end = PAGE.indexOf('// Update calendar with new filter selections');
    const hash = crypto.createHash('sha256').update(PAGE.slice(start, end)).digest('hex');
    assert.equal(hash, '8db9dfbe60336739673a8c3f9aef3147ff3cc770172f0d1226c198a00aff5b66');
});

test('off: the realtime wiring is unchanged (onRefresh: refreshCalendarData, onChoreChanged: handleChoreChanged)', () => {
    assert.ok(PAGE.includes('onRefresh: refreshCalendarData,'));
    assert.ok(PAGE.includes('onChoreChanged: handleChoreChanged'));
});

test('off: no CH-02 script outside the switch - it sits inside `@if (modeConfig is not null)`', () => {
    const at = PAGE.indexOf('// CH-02');
    assert.ok(at > 0);
    const before = PAGE.slice(0, at);
    const gate = before.lastIndexOf('@if (modeConfig is not null)');
    assert.ok(gate > 0, 'the CH-02 script is inside an `@if (modeConfig is not null)` block');
    assert.ok(gate > before.lastIndexOf('@section Scripts'), 'in the page\'s Scripts section');
    assert.equal(PAGE.split('// CH-02').length - 1, 1, 'one CH-02 script');
});

test('off: with the switch off a ChoreChanged event runs today\'s path - GetChoresData, then location.reload()', async () => {
    const p = page({ guardOn: false, legacy: true });
    p.net.respond = () => ({ ok: true, json: async () => ({ success: true }), text: async () => '' });
    p.context.handleChoreChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 1);
    assert.match(p.log.fetches[0], /\/Api\/Calendar\/GetChoresData\?moleculeId=7/);
    assert.equal(p.log.reloads, 1, 'today: a full reload');
    assert.equal(p.log.swaps, 0);
});

test('off: with an open Quick Entry input today\'s path returns without fetching (unchanged)', async () => {
    const p = page({ guardOn: false, legacy: true, quickEntryInput: true });
    p.context.handleChoreChanged({});
    await settle();
    assert.equal(p.log.fetches.length, 0);
    assert.equal(p.log.reloads, 0);
});

// ---- the draft-staging reload stays ---------------------------------------------------------------------------------------------

test('the Chores Draft-staging reloads of the page are not touched by CH-02', () => {
    // The draft handlers (commit / discard / enter) reload on purpose; CH-02 replaces only the realtime refresh.
    const draft = PAGE.slice(PAGE.indexOf('// --- Draft Mode (Spec C)'));
    assert.ok(/location\.(reload|href)/.test(draft), 'the draft block still navigates / reloads');
});
