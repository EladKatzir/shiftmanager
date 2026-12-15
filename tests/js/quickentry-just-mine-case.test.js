'use strict';
/**
 * PT-04 fix round 1, M-2 (review of batch 2): Quick Entry must recognise the Just mine filter however the URL spells it.
 *
 * The Shifts filter dialog wrote `JustMine=true` (lower case: `.ToString().ToLowerInvariant()`), the toolbar link wrote `JustMine=True`
 * (the C# bool), and calendar-quick-entry.js asked `location.search.indexOf('JustMine=True')`. Reaching Just mine through the dialog left
 * Quick Entry enabled on a view that hides other people's chips (a person entered there would vanish). ASP.NET binds a bool from either
 * spelling, so the script must treat either as the filter being on - and must not treat a longer word that merely starts with it, or the
 * name inside another name, as the filter.
 *
 * The REAL calendar-quick-entry.js runs in the fake page (tests/js/helpers/page_dom.js); the page's location.search is the input.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded } = require('./helpers/page_dom.js');

/** The script on a Shifts page whose address has the given query string. */
function quickEntryAt(search) {
    const page = createPage({ touch: false, pathname: '/Calendar/Shifts' });
    page.win.MutationObserver = function MutationObserver() { this.observe = () => { }; this.disconnect = () => { }; };
    page.win.localStorage = { getItem: () => null, setItem() { } };
    page.win.location.search = search;
    loadScripts(page, ['calendar-quick-entry.js']);
    domContentLoaded(page);
    const api = page.win.CalendarQuickEntry;
    assert.ok(api && typeof api.canActivate === 'function', 'the script exposes canActivate');
    return api;
}

describe('PT-04 M-2: Quick Entry reads the Just mine filter in any case', () => {
    const ON = [
        '?JustMine=True',
        '?JustMine=true',
        '?JustMine=TRUE',
        '?MoleculeId=1&JobTypeId=2&JustMine=true&Mode=shift',
        '?MoleculeId=1&JustMine=True',
        '?JustMine=true&CapacityMode=True'
    ];
    const OFF = [
        '',
        '?MoleculeId=1&JobTypeId=2',
        '?JustMine=False',
        '?JustMine=false',
        '?JustMine=',
        '?JustMine=Truest',          // not a bool: the server binds it as off
        '?NotJustMine=true',         // another name that ends with it
        '?JustMine2=true'
    ];

    for (const search of ON) {
        it('"' + search + '" = Just mine is on: Quick Entry cannot be activated', () => {
            const api = quickEntryAt(search);
            assert.equal(api.canActivate(), false);
        });
    }

    for (const search of OFF) {
        it('"' + search + '" = Just mine is off: Quick Entry can be activated', () => {
            const api = quickEntryAt(search);
            assert.equal(api.canActivate(), true);
        });
    }

    it('a stored Quick Entry is quietly refused under the lower-case spelling too (setActive)', () => {
        const api = quickEntryAt('?JustMine=true');
        assert.equal(api.setActive(true), false);
        assert.equal(api.isActive(), false, 'and it stays off');
    });
});
