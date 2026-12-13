'use strict';
/**
 * FX-UI item 2 (OV02f, review OV-02 M1): Overview with `ViewMode=next7` - ArrowRight on the last day must stay put.
 *
 * The page's period links are inert in the "next 7 days" view (both lead to today's page). The template used to write
 * `data-cal-nav` on them anyway, so `crossPeriod` of calendar-keyboard-nav.js followed the anchor: the same page reloaded and the
 * focus jumped to the first day. The server now omits the attribute for an inert navigation (OverviewNext7NavigationTests.cs). This
 * file pins the other half, on the REAL keyboard script, which is shared by Shifts / Chores / On-Call / Overview and is NOT changed:
 *   - no `data-cal-nav` anchor -> the arrow on the last (first) day leaves the page, the focus and the session alone;
 *   - with the anchors (any live period) the same key still crosses into the next (previous) period: the other pages and the other
 *     Overview views keep their behaviour.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const DATES = ['2026-12-13', '2026-12-14', '2026-12-15'];

/** An Overview-like grid with one row of three days; `withNav` = the toolbar's two period links carry data-cal-nav. */
function makePage(withNav) {
    const page = createPage({ touch: false, pathname: '/Calendar/Overview' });
    const doc = page.doc;
    const store = new Map();
    const assigned = [];
    page.win.sessionStorage = {
        getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => { store.set(k, String(v)); }, removeItem: (k) => { store.delete(k); }
    };
    page.win.location.assign = (href) => { assigned.push(String(href)); };
    page.win.getComputedStyle = () => ({ direction: 'ltr', getPropertyValue: () => '44' });
    const cells = DATES.map((date) => {
        const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': date, 'data-row-id': 'user-1', tabindex: '0' }, []);
        cell.scrollIntoView = () => { };
        return cell;
    });
    const row = node(doc, 'tr', { 'data-row-id': 'user-1' }, [node(doc, 'td', { class: 'excel-calendar__row-label' }, []), ...cells]);
    const container = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'overview' },
        [node(doc, 'table', { class: 'excel-calendar__table' }, [node(doc, 'tbody', {}, [row])])]);
    container.scrollBy = () => { };
    doc.body.appendChild(container);
    for (const dir of ['prev', 'next']) {
        // Overview.cshtml: the period links; in next7 both hrefs are today's page (PreviousStart = NextStart = today)
        const attrs = { href: '?Start=2026-12-13&ViewMode=next7' };
        if (withNav) attrs['data-cal-nav'] = dir;
        const a = node(doc, 'a', attrs);
        a.href = 'http://localhost/Calendar/Overview?Start=2026-12-13&ViewMode=next7';
        doc.body.appendChild(a);
    }
    loadScripts(page, ['calendar-keyboard-nav.js']);
    domContentLoaded(page);
    return Object.assign(page, {
        cells, store, assigned,
        key(target, key) { return doc.dispatch('keydown', target, { key }); }
    });
}

describe('OV02f: the arrow keys at the edge of the next-7-days view', () => {
    it('no data-cal-nav anchor (what the server now writes for next7): ArrowRight on the last day stays - no reload, no focus hint', () => {
        const p = makePage(false);
        p.cells[2].focus();
        const e = p.key(p.cells[2], 'ArrowRight');
        assert.deepEqual(e.errors, []);
        assert.deepEqual(p.assigned, [], 'the page is not navigated');
        assert.equal(p.store.has('calKbdFocus'), false, 'no focus hint is left behind for a load that never comes');
        assert.equal(p.doc.activeElement, p.cells[2], 'the focus stays on the last day');
        assert.equal(e.defaultPrevented, true, 'the key is still taken (no browser default on a grid cell)');
    });

    it('no data-cal-nav anchor: ArrowLeft on the first day stays as well', () => {
        const p = makePage(false);
        p.cells[0].focus();
        const e = p.key(p.cells[0], 'ArrowLeft');
        assert.deepEqual(e.errors, []);
        assert.deepEqual(p.assigned, []);
        assert.equal(p.store.has('calKbdFocus'), false);
        assert.equal(p.doc.activeElement, p.cells[0]);
    });

    it('no data-cal-nav anchor: the arrows inside the period still move the focus', () => {
        const p = makePage(false);
        p.cells[0].focus();
        p.key(p.cells[0], 'ArrowRight');
        assert.equal(p.doc.activeElement, p.cells[1]);
        p.key(p.cells[1], 'ArrowRight');
        assert.equal(p.doc.activeElement, p.cells[2]);
        p.key(p.cells[2], 'ArrowLeft');
        assert.equal(p.doc.activeElement, p.cells[1]);
    });

    it('control, with the anchors (a live period: week / 2 weeks / month, and the other calendars): the edge key still crosses the period', () => {
        const p = makePage(true);
        p.key(p.cells[2], 'ArrowRight');
        assert.equal(p.assigned.length, 1, 'the same key navigates when the link is there');
        assert.deepEqual(JSON.parse(p.store.get('calKbdFocus')), { rowId: 'user-1', edge: 'first' });
        p.key(p.cells[0], 'ArrowLeft');
        assert.equal(p.assigned.length, 2);
        assert.equal(JSON.parse(p.store.get('calKbdFocus')).edge, 'last');
    });
});

describe('OV02f: the shared keyboard script is not part of the fix', () => {
    it('crossPeriod still returns quietly when the page has no link for that direction (the contract this fix relies on)', () => {
        const fs = require('node:fs');
        const { jsPath } = require('./helpers');
        const source = fs.readFileSync(jsPath('calendar-keyboard-nav.js'), 'utf8').replace(/\r\n/g, '\n');
        const body = source.slice(source.indexOf('function crossPeriod('), source.indexOf('// UI-05 (UI-03b U-m6)'));
        assert.match(body, /var anchor = document\.querySelector\('\[data-cal-nav="' \+ navDir \+ '"\]'\);\n\s*if \(!anchor \|\| !anchor\.getAttribute\('href'\)\) return;/);
    });
});
