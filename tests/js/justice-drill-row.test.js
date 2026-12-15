'use strict';
/**
 * PT-11 (O4a): a drillable row of the Justice table (tr.drillable[data-drill-href]) opens its drill level with the MOUSE as well as
 * the keyboard. Before PT-11 only a keydown handler existed (and, with the quoted-attribute bug, it navigated to a wrong URL), so a
 * click on the row or on its "› כניסה" arrow did nothing.
 *
 * The REAL justice.js runs in the fake page (tests/js/helpers/page_dom.js). Row-level listeners are not tracked by that page's event
 * path (only window/document listeners are), so the script delegates both events on the document: that is also why one listener
 * serves every row, including rows added later.
 *
 * Run (Node 22, no packages):   node --test tests/js/justice-drill-row.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const HREF = '/Admin/Analytics?scope=Company&scopeId=3&level=UsersInCompany&from=2026-12-01&to=2026-12-31';

function makePage(options) {
    const o = Object.assign({ selection: '', href: HREF, drillable: true }, options || {});
    const page = createPage({ touch: false, pathname: '/Admin/Analytics' });
    const doc = page.doc;
    page.win.getSelection = () => ({ toString: () => o.selection });

    const arrow = node(doc, 'span', { class: 'drill-arr' });
    const link = node(doc, 'a', { href: '/Somewhere' });
    const nameText = node(doc, 'span', { class: 'row-name-text' });
    const nameCell = node(doc, 'td', {}, [node(doc, 'div', { class: 'row-name-cell' }, [nameText, arrow, link])]);
    const numCell = node(doc, 'td', { class: 'num' });
    const attrs = { class: o.drillable ? 'drillable table-row-anim' : 'locked table-row-anim', 'aria-label': 'Camps' };
    if (o.drillable) Object.assign(attrs, { tabindex: '0', role: 'row', 'data-drill-href': o.href });
    const row = node(doc, 'tr', attrs, [nameCell, numCell]);
    const table = node(doc, 'table', { class: 'jt' }, [node(doc, 'tbody', {}, [row])]);
    doc.body.appendChild(table);

    loadScripts(page, ['justice.js']);
    domContentLoaded(page);
    return Object.assign(page, { row, arrow, link, nameText, numCell });
}

describe('PT-11: a Justice drill row navigates on click and on the keyboard', () => {
    it('a click on the row (a cell) opens the row\'s drill level', () => {
        const p = makePage();
        const e = p.doc.dispatch('click', p.numCell);
        assert.deepEqual(e.errors, []);
        assert.equal(p.win.location.href, HREF);
    });

    it('a click on the drill arrow (a span inside the row) opens the drill level', () => {
        const p = makePage();
        p.doc.dispatch('click', p.arrow);
        assert.equal(p.win.location.href, HREF);
    });

    it('a click on a link inside the row is left to the link (no row navigation)', () => {
        const p = makePage();
        p.doc.dispatch('click', p.link);
        assert.equal(p.win.location.href, undefined);
    });

    it('a click that ends a text selection does not navigate', () => {
        const p = makePage({ selection: 'Camps' });
        p.doc.dispatch('click', p.nameText);
        assert.equal(p.win.location.href, undefined);
    });

    it('Enter on the focused row navigates (and the key is consumed)', () => {
        const p = makePage();
        const e = p.doc.dispatch('keydown', p.row, { key: 'Enter' });
        assert.deepEqual(e.errors, []);
        assert.equal(p.win.location.href, HREF);
        assert.equal(e.defaultPrevented, true);
    });

    it('Space on the focused row navigates; another key does not', () => {
        const p = makePage();
        p.doc.dispatch('keydown', p.row, { key: 'a' });
        assert.equal(p.win.location.href, undefined);
        const e = p.doc.dispatch('keydown', p.row, { key: ' ' });
        assert.equal(p.win.location.href, HREF);
        assert.equal(e.defaultPrevented, true);
    });

    it('a row without data-drill-href (locked, comparison-only) does nothing', () => {
        const p = makePage({ drillable: false });
        p.doc.dispatch('click', p.numCell);
        p.doc.dispatch('keydown', p.row, { key: 'Enter' });
        assert.equal(p.win.location.href, undefined);
    });

    it('only a same-site path is followed (a value that is not a path starting with a single slash is ignored)', () => {
        for (const bad of ['"/Admin/Analytics?x=1"', 'https://example.test/x', '//example.test/x', 'javascript:alert(1)']) {
            const p = makePage({ href: bad });
            p.doc.dispatch('click', p.numCell);
            p.doc.dispatch('keydown', p.row, { key: 'Enter' });
            assert.equal(p.win.location.href, undefined, bad);
        }
    });

    // Fix round 1 (M-1): browsers read a backslash as a slash and drop tabs / newlines inside a URL, so "/\host", "/<TAB>/host" and
    // "/<space>/host" can leave the site although they begin with a single "/". The only accepted target is "/" + a letter (what the
    // server builds with Url.Page), with no control character or space anywhere.
    it('a path that a browser would resolve to another host (backslash, tab, newline, space after the slash) is ignored', () => {
        for (const bad of ['/\\example.test/x', '/\t/example.test/x', '/\n/example.test/x', '/ /example.test/x', '/', '/?x=1', '/1abc', '/\u0000x', '/Admin/An\talytics']) {
            const p = makePage({ href: bad });
            p.doc.dispatch('click', p.numCell);
            p.doc.dispatch('keydown', p.row, { key: 'Enter' });
            assert.equal(p.win.location.href, undefined, JSON.stringify(bad));
        }
    });

    it('a server-built path ("/" + a letter, query string and all) is still followed', () => {
        for (const good of ['/Admin/Analytics', HREF, '/shifts/Admin/Analytics?scope=Company&scopeId=3']) {
            const p = makePage({ href: good });
            p.doc.dispatch('click', p.numCell);
            assert.equal(p.win.location.href, good);
        }
    });
});
