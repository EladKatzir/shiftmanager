'use strict';
/**
 * UI-05: calendar-keyboard-nav.js asks the router what Enter on a focused cell means (one decision point for click, tap, Enter
 * and F2), and cleans its focus hint up when the edit guard refuses a keyboard period change (UI-03b U-m6).
 *
 * With the switch off (no <html data-calendar-modes="on">) nobody is asked: Enter / Space are exactly today's code path.
 *
 * The REAL calendar-keyboard-nav.js runs in the fake page.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

function makePage(options) {
    const o = Object.assign({ modesOn: true, route: 'sheet', router: true, qeClaims: false, plus: true, guard: null }, options || {});
    const page = createPage({ touch: false });
    const doc = page.doc;
    const log = [];
    page.win.getComputedStyle = () => ({ direction: 'ltr', getPropertyValue: () => '44' });
    const store = new Map();
    page.win.sessionStorage = {
        getItem: (k) => (store.has(k) ? store.get(k) : null),
        setItem: (k, v) => { store.set(k, String(v)); },
        removeItem: (k) => { store.delete(k); }
    };
    page.win.location.assign = (href) => { log.push(['assign', href]); };
    if (o.modesOn) doc.documentElement.setAttribute('data-calendar-modes', 'on');
    if (o.router) {
        page.win.CalendarModes = {
            routeFor: (event, cell) => { log.push(['routeFor', event.key, cell]); return o.route; },
            activate: (event, cell) => { log.push(['activate', cell]); return o.route; }
        };
    }
    page.win.CalendarQuickEntry = { activateCell: (cell, opts) => { log.push(['qe', cell, opts.wantsSheet]); return o.qeClaims; } };
    if (o.guard) page.win.CalendarEditGuard = o.guard;

    const plus = node(doc, 'button', { type: 'button', class: 'excel-calendar__add-btn' });
    plus.click = () => { log.push(['plus']); };
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': '2026-12-21', tabindex: '0' }, o.plus ? [plus] : []);
    cell.scrollIntoView = () => { };
    const row = node(doc, 'tr', { 'data-row-id': 'shift-1' }, [cell]);
    doc.body.appendChild(node(doc, 'div', { class: 'excel-calendar' }, [node(doc, 'table', { class: 'excel-calendar__table' }, [node(doc, 'tbody', {}, [row])])]));
    const next = node(doc, 'a', { 'data-cal-nav': 'next', href: '/Calendar/Shifts?week=2' });
    next.href = 'http://localhost/Calendar/Shifts?week=2';
    doc.body.appendChild(next);

    loadScripts(page, ['calendar-keyboard-nav.js']);
    domContentLoaded(page);
    return Object.assign(page, {
        cell, log, store,
        key: (key, init) => doc.dispatch('keydown', cell, Object.assign({ key }, init || {})),
        names: () => log.map((entry) => entry[0])
    });
}

describe('UI-05: Enter on a focused cell follows the router', () => {
    it('route "sheet" (Regular): the + sheet, and Quick Entry is not asked', () => {
        const p = makePage({ route: 'sheet' });
        const e = p.key('Enter');
        assert.deepEqual(e.errors, []);
        assert.deepEqual(p.names(), ['routeFor', 'plus']);
        assert.equal(p.log[0][2], p.cell);
        assert.equal(e.defaultPrevented, true);
    });

    it('route "quickEntry": Quick Entry opens its input on the cell (the + sheet stays closed)', () => {
        const p = makePage({ route: 'quickEntry', qeClaims: true });
        const e = p.key('Enter');
        assert.deepEqual(p.names(), ['routeFor', 'qe']);
        assert.equal(e.defaultPrevented, true);
    });

    it('route "freeText": the registered editor is activated; neither Quick Entry nor the + sheet acts', () => {
        const p = makePage({ route: 'freeText', qeClaims: true });
        const e = p.key('Enter');
        assert.deepEqual(p.names(), ['routeFor', 'activate']);
        assert.equal(p.log[1][1], p.cell);
        assert.equal(e.defaultPrevented, true);
    });

    it('a held Enter after a handled one is swallowed (one activation per press), also on the Free Text route', () => {
        const p = makePage({ route: 'freeText' });
        p.key('Enter');
        const repeat = p.key('Enter', { repeat: true });
        assert.equal(repeat.defaultPrevented, true);
        assert.deepEqual(p.names(), ['routeFor', 'activate']);
    });

    it('Space and Shift+Enter are not routed: they keep today\'s meaning (Quick Entry first, then the + sheet)', () => {
        const space = makePage({ route: 'freeText' });
        space.key(' ');
        assert.deepEqual(space.names(), ['qe', 'plus']);

        const shift = makePage({ route: 'freeText', qeClaims: true });
        shift.key('Enter', { shiftKey: true });
        assert.deepEqual(shift.names(), ['qe']);
        assert.equal(shift.log[0][2], false, 'Shift+Enter is the twin of clicking the cell body');
    });
});

describe('UI-05: with the switch off, or without the router, Enter is today\'s', () => {
    it('switch off: the router is never asked', () => {
        const p = makePage({ modesOn: false, route: 'freeText' });
        p.key('Enter');
        assert.deepEqual(p.names(), ['qe', 'plus']);
    });

    it('switch on, the router did not load: today\'s order', () => {
        const p = makePage({ router: false });
        p.key('Enter');
        assert.deepEqual(p.names(), ['qe', 'plus']);
    });

    it('an answer this file does not know ("none") falls back to today\'s order', () => {
        const p = makePage({ route: 'none' });
        p.key('Enter');
        assert.deepEqual(p.names(), ['routeFor', 'qe', 'plus']);
    });
});

describe('UI-05 (U-m6): a keyboard period change that the edit guard refuses leaves no focus hint behind', () => {
    const flush = () => new Promise((resolve) => setImmediate(resolve));

    it('the guard refuses (a save failed): the hint is removed, so a later page load does not move the focus', async () => {
        const p = makePage({ guard: { navigate: () => Promise.resolve(false) } });
        p.key('ArrowRight');
        assert.equal(p.store.has('calKbdFocus'), true, 'the hint is written before the navigation is asked for');
        await flush();
        assert.equal(p.store.has('calKbdFocus'), false);
    });

    it('the guard lets it through: the hint stays for the next page', async () => {
        const p = makePage({ guard: { navigate: () => Promise.resolve(true) } });
        p.key('ArrowRight');
        await flush();
        assert.equal(p.store.has('calKbdFocus'), true);
    });

    it('no guard (switch off): location.assign, hint kept - as before', async () => {
        const p = makePage({ modesOn: false });
        p.key('ArrowRight');
        await flush();
        assert.deepEqual(p.names(), ['assign']);
        assert.equal(p.store.has('calKbdFocus'), true);
    });
});
