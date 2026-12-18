'use strict';
/**
 * Batch B5 (plan 10, sections 5.1 / 5.2 / 7.7): the REAL wwwroot/js/justice-panel.js on the fake page of helpers/page_dom.js.
 *
 * The fake DOM has no HTML parser: `innerHTML` is a plain property. So the tests do two things:
 *   (a) assert what the script FETCHED and that `[data-justice-content].innerHTML` equals the response text (what the browser parses);
 *   (b) for behaviour AFTER the insertion they build the fragment's nodes by hand (a fragment root with data-fair-from / -to / -jt, a tab
 *       link, focus items, a form) and dispatch the clicks, exactly what the real fragment's markup would give the script.
 * The default `fetch` of createPage never answers, so every test replaces `page.win.fetch` (the script reads `window.fetch` at call time).
 */
const test = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const FRAGMENT = '/Admin/Analytics?handler=Fragment&host=shifts&tab=shifts&period=week&from=2026-12-13&fmol=1';
const HELPER = '/Calendar/Shifts?MoleculeId=1&Start=2026-12-13&ViewMode=week';
const FRAGMENT_HTML = '<div class="justice-tabs" data-justice-fragment-root data-fair-tab="shifts" data-fair-from="2026-12-13" data-fair-to="2026-12-19" data-fair-jt="3"></div>';

const LOCALIZER = {
    Justice_Panel_LoadFailed: 'Could not load Justice data.',
    Justice_Panel_FewestFirst: 'Fewest first',
    Justice_Panel_OutsideAverage: 'Outside the average',
    Justice_Panel_AfterThis: 'after this',
    Justice_Panel_MakeItReal: 'Make it real',
    Justice_Panel_Blocked: 'Blocked',
    Justice_Panel_NoCandidates: 'No eligible candidates.'
};

const tick = () => new Promise((resolve) => setImmediate(resolve));
async function settle() { for (let i = 0; i < 4; i++) await tick(); }

/** A response the script accepts as a real fragment (or JSON). */
function ok(body, extra) {
    return Object.assign({
        ok: true, redirected: false, status: 200,
        text: () => Promise.resolve(typeof body === 'string' ? body : JSON.stringify(body)),
        json: () => Promise.resolve(typeof body === 'string' ? JSON.parse(body) : body)
    }, extra || {});
}

/** The drawer shell of _JusticePanel.cshtml (just the hooks the script binds to) inside a page, the script loaded and initialised. */
function setup(options) {
    const o = Object.assign({ kind: 'shifts', respond: null, localizer: LOCALIZER }, options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Shifts', localizer: o.localizer });
    const doc = page.doc;
    const n = (tag, attrs, children) => node(doc, tag, attrs, children);

    const trigger = n('button', {
        'data-justice-trigger': '', 'data-justice-kind': o.kind, 'aria-expanded': 'false',
        'data-justice-fragment-url': FRAGMENT, 'data-justice-helper-url': o.helperUrl === undefined ? HELPER : o.helperUrl
    });
    const loading = n('div', { 'data-justice-loading': '' });
    const errorMsg = n('p', { 'data-justice-error-msg': '' });
    const retry = n('button', { 'data-justice-retry': '' });
    const error = n('div', { 'data-justice-error': '', hidden: '' }, [errorMsg, retry]);
    const content = n('div', { 'data-justice-content': '', hidden: '' });
    const headerLabel = n('span', { 'data-justice-candidates-header-label': '' });
    const back = n('button', { 'data-justice-candidates-back': '' });
    const list = n('ul', { 'data-justice-candidates-list': '', class: 'justice-candidates' });
    const choreForm = n('div', { 'data-justice-chore-form': '', hidden: '' });
    const candidates = n('div', { 'data-justice-candidates-view': '', hidden: '' }, [n('header', {}, [back, headerLabel]), choreForm, list]);
    const closeBtn = n('button', { 'data-justice-close': '' });
    const body = n('div', { 'data-justice-body': '' }, [loading, error, candidates, content]);
    const drawer = n('aside', { id: 'justice-panel-drawer', class: 'justice-drawer', 'data-justice-drawer': '', hidden: '' }, [closeBtn, body]);
    doc.body.appendChild(trigger);
    doc.body.appendChild(drawer);

    const calls = [];
    page.win.fetch = function (url, init) {
        calls.push({ url: String(url), init: init || {} });
        return o.respond ? o.respond(String(url), init || {}) : Promise.resolve(ok(FRAGMENT_HTML));
    };
    loadScripts(page, ['justice-panel.js']);
    domContentLoaded(page);
    return { page, doc, n, trigger, drawer, content, error, errorMsg, retry, closeBtn, back, loading, candidates, list, headerLabel, choreForm, calls, win: page.win };
}

/** What the fragment's markup gives the script after the browser parsed it, built by hand: a root with the period and the job type. */
function fragmentRoot(s, children) {
    const root = s.n('div', {
        class: 'justice-tabs', 'data-justice-fragment-root': '', 'data-fair-tab': 'shifts',
        'data-fair-from': '2026-12-13', 'data-fair-to': '2026-12-19', 'data-fair-jt': '3'
    }, children || []);
    s.content.appendChild(root);
    return root;
}

function focusItem(s, parent, attrs) {
    const item = s.n('button', Object.assign({ type: 'button', class: 'justice-focus-list__item' }, attrs));
    parent.appendChild(item);
    return item;
}

function click(s, target) { return s.doc.dispatch('click', target); }

test('the trigger click fetches the FragmentUrl as text/html and puts the response text into [data-justice-content]', async () => {
    const s = setup();

    click(s, s.trigger);
    await settle();

    assert.equal(s.calls.length, 1);
    assert.equal(s.calls[0].url, FRAGMENT);
    assert.equal(s.calls[0].init.headers.Accept, 'text/html');
    assert.equal(s.calls[0].init.credentials, 'same-origin');
    assert.equal(s.content.innerHTML, FRAGMENT_HTML, 'the content is exactly what the server rendered');
    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is shown');
    assert.equal(s.error.hasAttribute('hidden'), true);
    assert.equal(s.trigger.getAttribute('aria-expanded'), 'true');
});

test('a [data-justice-fragment-link] click refetches its href and does not navigate', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    const tab = s.n('a', { 'data-justice-fragment-link': '', href: '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=chores&period=week&from=2026-12-13' });
    root.appendChild(tab);

    const event = click(s, tab);
    await settle();

    assert.equal(event.defaultPrevented, true, 'the link stays inside the drawer');
    assert.equal(s.calls.length, 2);
    assert.equal(s.calls[1].url, '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=chores&period=week&from=2026-12-13');
});

test('a shift focus item asks JusticeEligibility with the shift instance, the fragment period and the job type', async () => {
    const hole = { kind: 'shift', shiftInstanceId: 7, shiftTypeId: 3, date: '2026-12-15', moleculeId: 1, candidates: [], hardBlocked: [] };
    const s = setup({ respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(hole) : ok(FRAGMENT_HTML)) });
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    const item = focusItem(s, root, { 'data-justice-hole-kind': 'shift', 'data-justice-hole-date': '2026-12-15', 'data-justice-hole-shift-instance': '7', 'data-justice-hole-rowid': '' });

    click(s, item);
    await settle();

    const url = s.calls[s.calls.length - 1].url;
    assert.equal(url, HELPER + '&handler=JusticeEligibility&shiftInstanceId=7&date=2026-12-15&from=2026-12-13&to=2026-12-19&JobTypeId=3');
    assert.equal(s.candidates.hasAttribute('hidden'), false, 'the candidates view is shown');
    assert.match(s.headerLabel.innerHTML, /2026-12-15/);
});

test('an on-call focus item asks JusticeEligibility with rowId=dutytype-0', async () => {
    const hole = { kind: 'onduty', shiftInstanceId: 0, shiftTypeId: 0, date: '2026-12-16', moleculeId: 1, dutyTypeValue: 0, candidates: [], hardBlocked: [] };
    const s = setup({ kind: 'onduty', respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(hole) : ok(FRAGMENT_HTML)) });
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    const item = focusItem(s, root, { 'data-justice-hole-kind': 'onduty', 'data-justice-hole-date': '2026-12-16', 'data-justice-hole-rowid': 'dutytype-0', 'data-justice-hole-duty-type': '0' });

    click(s, item);
    await settle();

    const url = s.calls[s.calls.length - 1].url;
    assert.ok(url.indexOf(HELPER + '&handler=JusticeEligibility') === 0, url);
    assert.ok(url.indexOf('&rowId=dutytype-0&date=2026-12-16') > 0, url);
    assert.ok(url.indexOf('&from=2026-12-13&to=2026-12-19') > 0, url);
    assert.ok(url.indexOf('undefined') < 0, 'never "undefined" in a URL');
});

test('a grid cell [data-justice-hole="1"] outside the drawer opens the candidates even before any fragment has loaded', async () => {
    const hole = { kind: 'shift', shiftInstanceId: 9, shiftTypeId: 3, date: '2026-12-14', moleculeId: 1, candidates: [], hardBlocked: [] };
    const s = setup({
        respond: (url) => url.indexOf('handler=JusticeEligibility') >= 0 ? Promise.resolve(ok(hole)) : new Promise(function () { })      // the fragment never answers
    });
    const cell = s.n('td', { 'data-justice-hole': '1', 'data-row-id': 'shiftinstance-9', 'data-date': '2026-12-14' });
    s.doc.body.appendChild(cell);

    click(s, cell);
    await settle();

    const eligibility = s.calls.filter((c) => c.url.indexOf('handler=JusticeEligibility') >= 0);
    assert.equal(eligibility.length, 1);
    assert.equal(eligibility[0].url, HELPER + '&handler=JusticeEligibility&rowId=shiftinstance-9&date=2026-12-14',
        'no fragment root yet: no from / to / JobTypeId, and never "undefined"');
    assert.equal(s.candidates.hasAttribute('hidden'), false);
    assert.equal(s.calls[0].url, FRAGMENT, 'opening the drawer also starts the fragment load');
});

test('a Shifts grid cell of row "shift-60" asks JusticeEligibility for the ShiftType id (the handler binds rowId as an int); the other calendars keep the raw row id' , async () => {
    const hole = { kind: 'shift', shiftInstanceId: 9, shiftTypeId: 60, date: '2026-12-19', moleculeId: 1, candidates: [], hardBlocked: [] };
    const shifts = setup({ respond: (url) => url.indexOf('handler=JusticeEligibility') >= 0 ? Promise.resolve(ok(hole)) : Promise.resolve(ok(FRAGMENT_HTML)) });
    const cell = shifts.n('td', { 'data-justice-hole': '1', 'data-row-id': 'shift-60', 'data-date': '2026-12-19' });
    shifts.doc.body.appendChild(cell);
    click(shifts, cell);
    await settle();
    const shiftUrls = shifts.calls.filter((c) => c.url.indexOf('handler=JusticeEligibility') >= 0).map((c) => c.url);
    assert.equal(shiftUrls.length, 1);
    assert.ok(/[?&]rowId=60&date=2026-12-19(&|$)/.test(shiftUrls[0]), 'the Shifts cell sends the bare ShiftType id: ' + shiftUrls[0]);
    assert.equal(cell.classList.contains('js-hole-active'), true, 'the originating cell is still found by its raw row id');

    const chores = setup({ kind: 'chores', respond: (url) => url.indexOf('handler=JusticeEligibility') >= 0 ? Promise.resolve(ok(hole)) : Promise.resolve(ok(FRAGMENT_HTML)) });
    const choreCell = chores.n('td', { 'data-justice-hole': '1', 'data-row-id': 'user-5', 'data-date': '2026-12-19' });
    chores.doc.body.appendChild(choreCell);
    click(chores, choreCell);
    await settle();
    const choreUrls = chores.calls.filter((c) => c.url.indexOf('handler=JusticeEligibility') >= 0).map((c) => c.url);
    assert.ok(choreUrls[0].indexOf('&rowId=user-5&date=2026-12-19') > 0, 'the Chores handler keeps its user-N row id: ' + choreUrls[0]);
});

test('activateChoreHoles promotes the grid cells that match the rendered chore focus items and resets them when the drawer closes', async () => {
    const s = setup({ kind: 'chores' });
    const cellA = s.n('td', { 'data-justice-row-kind': 'chore', 'data-justice-hole': '0', 'data-justice-cell-eligible': '1', 'data-row-id': 'user-5', 'data-date': '2026-12-15' });
    const cellB = s.n('td', { 'data-justice-row-kind': 'chore', 'data-justice-hole': '0', 'data-justice-cell-eligible': '1', 'data-row-id': 'user-6', 'data-date': '2026-12-15' });
    const stale = s.n('td', { 'data-justice-row-kind': 'chore', 'data-justice-hole': '1', 'data-justice-cell-eligible': '1', 'data-row-id': 'user-9', 'data-date': '2026-12-20' });
    [cellA, cellB, stale].forEach((c) => s.doc.body.appendChild(c));
    // The fake DOM has no parser, so the focus item the fragment would contain is built by hand BEFORE the "response" is inserted;
    // setContent then runs activateChoreHoles over it, as it does in the browser after the parsed insert.
    const root = fragmentRoot(s);
    const list = s.n('ul', { 'data-justice-focus-list': '' });
    root.appendChild(list);
    focusItem(s, list, { 'data-justice-hole-kind': 'chore', 'data-justice-hole-date': '2026-12-15', 'data-justice-hole-rowid': 'user-5' });

    click(s, s.trigger);
    await settle();

    assert.equal(cellA.getAttribute('data-justice-hole'), '1', 'the cell of the ranked chore hole is promoted');
    assert.equal(cellB.getAttribute('data-justice-hole'), '0', 'a cell with no focus item stays plain');
    assert.equal(stale.getAttribute('data-justice-hole'), '0', 'a stale marker is reset first');

    click(s, s.drawer.querySelector('[data-justice-close]'));

    assert.equal(cellA.getAttribute('data-justice-hole'), '0', 'closing the drawer resets the markers');
});

test('the inPool:false divider renders before the first non-member, after the members', async () => {
    const hole = {
        kind: 'shift', shiftInstanceId: 7, shiftTypeId: 3, date: '2026-12-15', moleculeId: 1,
        candidates: [
            { userId: 11, displayName: 'Ann Lee', avatarUrl: null, totalLabel: '4', differenceLabel: '−2.0', averageLabel: '6.0', flag: 'under', inPool: true, warnings: [] },
            { userId: 12, displayName: 'Bo Ray', avatarUrl: null, totalLabel: '9', differenceLabel: '+3.0', averageLabel: '6.0', flag: 'over', inPool: false, warnings: [] }
        ],
        hardBlocked: []
    };
    const s = setup({ respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(hole) : ok(FRAGMENT_HTML)) });
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    click(s, focusItem(s, root, { 'data-justice-hole-kind': 'shift', 'data-justice-hole-date': '2026-12-15', 'data-justice-hole-shift-instance': '7' }));
    await settle();

    const html = s.list.innerHTML;
    assert.ok(html.indexOf('Fewest first') >= 0, 'a heading above the list');
    assert.ok(html.indexOf('data-justice-candidate-user="11"') >= 0 && html.indexOf('justice-candidate__row') >= 0);
    const member = html.indexOf('Ann Lee');
    const divider = html.indexOf('Outside the average');
    const outsider = html.indexOf('Bo Ray');
    assert.ok(member >= 0 && divider > member && outsider > divider, 'member, then the divider, then the non-member');
    assert.ok(html.indexOf('<span class="justice-candidate__total" dir="ltr">4</span>') >= 0, 'the total of the member is printed as its own figure');
    assert.ok(html.indexOf('<span class="fair-chip fair-chip--under"><span aria-hidden="true">▼</span> <span dir="ltr">−2.0</span></span>') >= 0, 'the flagged difference is the shared chip');
});

test('the preview renders totalText, averageText and chipAfter with the "after this" label', async () => {
    const hole = {
        kind: 'shift', shiftInstanceId: 7, shiftTypeId: 3, date: '2026-12-15', moleculeId: 1,
        candidates: [{ userId: 11, displayName: 'Ann Lee', avatarUrl: null, totalLabel: '4', differenceLabel: '−2.0', averageLabel: '6.0', flag: 'under', inPool: true, warnings: [] }],
        hardBlocked: []
    };
    const preview = { totalText: 'Total 4 → 5', averageText: 'Average 6.0 → 6.2', chipAfter: '+1', flagAfter: 'over', inPool: true };
    const s = setup({
        respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(hole)
            : url.indexOf('handler=JusticePreview') >= 0 ? ok(preview) : ok(FRAGMENT_HTML))
    });
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    click(s, focusItem(s, root, { 'data-justice-hole-kind': 'shift', 'data-justice-hole-date': '2026-12-15', 'data-justice-hole-shift-instance': '7' }));
    await settle();
    const pane = s.n('div', { 'data-justice-preview': '', hidden: '' });
    const row = s.n('button', { type: 'button', class: 'justice-candidate__row' });
    const li = s.n('li', { class: 'justice-candidate', 'data-justice-candidate-user': '11', 'data-justice-candidate-blocked': '0' }, [row, pane]);
    s.list.appendChild(li);

    click(s, row);
    await settle();

    const url = s.calls[s.calls.length - 1].url;
    assert.equal(url, HELPER + '&handler=JusticePreview&userId=11&date=2026-12-15&shiftInstanceId=7&from=2026-12-13&to=2026-12-19&JobTypeId=3');
    assert.ok(pane.innerHTML.indexOf('Total 4 → 5') >= 0, pane.innerHTML);
    assert.ok(pane.innerHTML.indexOf('Average 6.0 → 6.2') >= 0);
    assert.ok(pane.innerHTML.indexOf('+1') >= 0 && pane.innerHTML.indexOf('after this') >= 0, 'the chip and its label');
    assert.ok(pane.innerHTML.indexOf('data-justice-make-real') >= 0 && pane.innerHTML.indexOf('data-justice-user="11"') >= 0);
});

test('Esc closes the drawer and, when the focus was inside it, the focus returns to the trigger', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    assert.equal(s.drawer.classList.contains('justice-drawer--open'), true);
    s.closeBtn.focus();
    assert.equal(s.doc.activeElement, s.closeBtn);

    s.doc.dispatch('keydown', s.doc.body, { key: 'Escape' });

    assert.equal(s.drawer.classList.contains('justice-drawer--open'), false);
    assert.equal(s.doc.activeElement, s.trigger, 'the focus is back on the trigger');
    assert.equal(s.trigger.getAttribute('aria-expanded'), 'false');
});

test('the drawer compare <select data-justice-fragment-select> refetches with cmp=prev and keeps the basis; an empty cmp is sent as cmp=', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    const select = s.n('select', { name: 'cmp', 'data-justice-fragment-select': '' });
    select.value = 'prev';
    const form = s.n('form', { method: 'get', action: '/Admin/Analytics', class: 'justice-form justice-form--compare', 'data-justice-fragment-form': '' }, [
        s.n('input', { type: 'hidden', name: 'handler', value: 'Fragment' }),
        s.n('input', { type: 'hidden', name: 'host', value: 'shifts' }),
        s.n('input', { type: 'hidden', name: 'basis', value: 'equalshare' }),
        select,
        s.n('input', { type: 'date', name: 'cmpFrom', value: '' }),
        s.n('input', { type: 'date', name: 'cmpTo', value: '2026-11-30' })
    ]);
    root.appendChild(form);

    s.doc.dispatch('change', select);
    await settle();
    assert.equal(s.calls[s.calls.length - 1].url, '/Admin/Analytics?handler=Fragment&host=shifts&basis=equalshare&cmp=prev&cmpFrom=&cmpTo=2026-11-30');

    select.value = '';      // "No comparison": an explicit empty cmp, which the server reads as "none" even with dates present
    s.doc.dispatch('change', select);
    await settle();
    assert.equal(s.calls[s.calls.length - 1].url, '/Admin/Analytics?handler=Fragment&host=shifts&basis=equalshare&cmp=&cmpFrom=&cmpTo=2026-11-30');
});

test('a basis link inside the drawer refetches its href (it carries data-justice-fragment-link)', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    const basis = s.n('a', { 'data-justice-fragment-link': '', href: '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=shifts&rows=desks&basis=equalshare' });
    root.appendChild(basis);

    click(s, basis);
    await settle();

    assert.equal(s.calls[s.calls.length - 1].url, '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=shifts&rows=desks&basis=equalshare');
});

test('submitting a [data-justice-fragment-form] (custom period Apply, Enter in a date) serializes every named input, hidden ones included', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    const form = s.n('form', { method: 'get', action: '/Admin/Analytics', class: 'justice-form justice-form--period', 'data-justice-fragment-form': '' }, [
        s.n('input', { type: 'hidden', name: 'handler', value: 'Fragment' }),
        s.n('input', { type: 'hidden', name: 'host', value: 'shifts' }),
        s.n('input', { type: 'hidden', name: 'fmol', value: '1' }),
        s.n('input', { type: 'hidden', name: 'tab', value: 'shifts' }),
        s.n('input', { type: 'hidden', name: 'period', value: 'custom' }),
        s.n('input', { type: 'date', name: 'from', value: '2026-12-03' }),
        s.n('input', { type: 'date', name: 'to', value: '2026-12-09' }),
        s.n('input', { type: 'text', value: 'ignored: no name' })
    ]);
    root.appendChild(form);

    const event = s.doc.dispatch('submit', form);
    await settle();

    assert.equal(event.defaultPrevented, true, 'the form does not navigate the calendar away');
    assert.equal(s.calls[s.calls.length - 1].url, '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=shifts&period=custom&from=2026-12-03&to=2026-12-09');
});

test('never insert a non-fragment: a redirect to the login page leaves the content untouched and shows the error', async () => {
    const s = setup({
        // the body IS a valid fragment: only the redirect flag can stop it (deleting the `resp.redirected` guard turns this test red)
        respond: () => Promise.resolve(ok(FRAGMENT_HTML, { redirected: true, url: '/Auth/Login?ReturnUrl=%2FAdmin%2FAnalytics' }))
    });
    s.content.innerHTML = 'BEFORE';

    click(s, s.trigger);
    await settle();

    assert.equal(s.content.innerHTML, 'BEFORE');
    assert.equal(s.error.hasAttribute('hidden'), false, 'the error state is shown');
    assert.equal(s.errorMsg.textContent, 'Could not load Justice data.');
});

test('never insert a non-fragment: a 200 body without data-justice-fragment-root leaves the content untouched and shows the error', async () => {
    const s = setup({ respond: () => Promise.resolve(ok('<div>Access denied page</div>')) });
    s.content.innerHTML = 'BEFORE';

    click(s, s.trigger);
    await settle();

    assert.equal(s.content.innerHTML, 'BEFORE');
    assert.equal(s.error.hasAttribute('hidden'), false);
});

test('never insert a non-fragment: a 403 leaves the content untouched and shows the error', async () => {
    // the body IS a valid fragment: only the status can stop it (deleting the `!resp.ok` guard turns this test red)
    const s = setup({ respond: () => Promise.resolve({ ok: false, status: 403, redirected: false, text: () => Promise.resolve(FRAGMENT_HTML) }) });
    s.content.innerHTML = 'BEFORE';

    click(s, s.trigger);
    await settle();

    assert.equal(s.content.innerHTML, 'BEFORE');
    assert.equal(s.error.hasAttribute('hidden'), false);
});

// ---------------------------------------------------------------------------------------------------------------------------------
// Fix round 1 (M6): the guards above pin THEMSELVES (their bodies are real fragments); the sequence guard, Back and Retry are pinned here.
// ---------------------------------------------------------------------------------------------------------------------------------

/** A response with a distinguishing marker inside a valid fragment root. */
function marked(marker) { return FRAGMENT_HTML.replace('data-fair-tab="shifts"', 'data-fair-tab="shifts" data-marker="' + marker + '"'); }
const failing = () => Promise.resolve({ ok: false, status: 500, redirected: false, text: () => Promise.resolve('Server error'), json: () => Promise.reject(new Error('no json')) });
const HOLE_SHIFT = { kind: 'shift', shiftInstanceId: 7, shiftTypeId: 3, date: '2026-12-15', moleculeId: 1, candidates: [], hardBlocked: [] };
const FOCUS_SHIFT = { 'data-justice-hole-kind': 'shift', 'data-justice-hole-date': '2026-12-15', 'data-justice-hole-shift-instance': '7', 'data-justice-hole-rowid': '' };

test('a late answer of an older load never overwrites a newer one (the first fetch resolves after the second)', async () => {
    const pending = [];
    const s = setup({ respond: (url) => new Promise((resolve) => pending.push({ url, resolve })) });
    click(s, s.trigger);                                    // load 1: the drawer opens and asks for the fragment
    const tab = s.n('a', { 'data-justice-fragment-link': '', href: '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=chores' });
    s.content.appendChild(tab);
    click(s, tab);                                          // load 2 starts while load 1 is still open
    await settle();
    assert.equal(pending.length, 2, 'two loads are in flight');

    pending[1].resolve(ok(marked('second')));
    await settle();
    assert.equal(s.content.innerHTML, marked('second'));
    pending[0].resolve(ok(marked('first')));
    await settle();

    assert.equal(s.content.innerHTML, marked('second'), 'the older answer arrived last and is dropped (deleting the `seq !== loadSeq` guard turns this red)');
});

test('Back in the candidates view shows the main view again, and a candidate answer that arrives later does not bring the list back', async () => {
    const pending = [];
    const s = setup({
        respond: (url) => url.indexOf('handler=JusticeEligibility') >= 0 ? new Promise((resolve) => pending.push({ resolve })) : Promise.resolve(ok(FRAGMENT_HTML))
    });
    const cell = s.n('td', { 'data-justice-hole': '1', 'data-row-id': 'shiftinstance-7', 'data-date': '2026-12-15' });
    s.doc.body.appendChild(cell);
    click(s, cell);
    await settle();
    assert.equal(pending.length, 1, 'the eligibility answer is still open');

    const event = click(s, s.back);
    await settle();

    assert.equal(event.defaultPrevented, true);
    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is back');
    assert.equal(s.candidates.hasAttribute('hidden'), true);
    assert.equal(s.loading.hasAttribute('hidden'), true);
    assert.equal(cell.classList.contains('js-hole-active'), false, 'the highlight of the cell is gone');

    pending[0].resolve(ok(HOLE_SHIFT));
    await settle();

    assert.equal(s.candidates.hasAttribute('hidden'), true, 'the late answer does not pop the candidates back open (deleting the `holeSeq++` of Back turns this red)');
    assert.equal(s.content.hasAttribute('hidden'), false);
});

test('Back from a listed candidates view returns to the main view', async () => {
    const s = setup({ respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(HOLE_SHIFT) : ok(FRAGMENT_HTML)) });
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    click(s, focusItem(s, root, FOCUS_SHIFT));
    await settle();
    assert.equal(s.candidates.hasAttribute('hidden'), false, 'the list is shown');
    assert.equal(s.content.hasAttribute('hidden'), true);

    click(s, s.back);

    assert.equal(s.candidates.hasAttribute('hidden'), true);
    assert.equal(s.content.hasAttribute('hidden'), false);
    assert.equal(s.error.hasAttribute('hidden'), true);
});

test('Retry after a failed first load asks for the fragment again and shows it', async () => {
    let n = 0;
    const s = setup({ respond: () => (++n === 1 ? failing() : Promise.resolve(ok(FRAGMENT_HTML))) });
    click(s, s.trigger);
    await settle();
    assert.equal(s.error.hasAttribute('hidden'), false, 'the first load failed: the error state is shown');
    assert.equal(s.errorMsg.textContent, 'Could not load Justice data.');

    const event = click(s, s.retry);
    await settle();

    assert.equal(event.defaultPrevented, true);
    assert.equal(s.calls.length, 2);
    assert.equal(s.calls[1].url, FRAGMENT);
    assert.equal(s.content.innerHTML, FRAGMENT_HTML);
    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is shown');
    assert.equal(s.error.hasAttribute('hidden'), true);
});

// ---------------------------------------------------------------------------------------------------------------------------------
// Fix round 1 (I3): the custom compare period inside the drawer.
// ---------------------------------------------------------------------------------------------------------------------------------

/** The compare form of the drawer (_JusticeTabs.cshtml, drawer mode): the list, and the custom dates with their Apply inside a <details>. */
function compareForm(s, selectValue, dates) {
    const root = fragmentRoot(s);
    const select = s.n('select', { name: 'cmp', 'data-justice-fragment-select': '' });
    select.value = selectValue;
    const from = s.n('input', { type: 'date', name: 'cmpFrom', value: dates.from });
    const to = s.n('input', { type: 'date', name: 'cmpTo', value: dates.to });
    const apply = s.n('button', { type: 'submit', class: 'btn btn-ghost btn-sm justice-form__apply' });
    const details = s.n('details', { class: 'justice-compare__custom' }, [s.n('summary'), from, to, apply]);
    const form = s.n('form', { method: 'get', action: '/Admin/Analytics', class: 'justice-form justice-form--compare', 'data-justice-fragment-form': '' }, [
        s.n('input', { type: 'hidden', name: 'handler', value: 'Fragment' }),
        s.n('input', { type: 'hidden', name: 'host', value: 'shifts' }),
        s.n('input', { type: 'hidden', name: 'basis', value: 'equalshare' }),
        select, details
    ]);
    root.appendChild(form);
    return { form, select, details, from, to, apply };
}

test('choosing "Custom" in the drawer compare list fetches nothing: it opens the dates and puts the cursor in the first one', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const c = compareForm(s, 'custom', { from: '', to: '' });
    assert.equal(c.details.hasAttribute('open'), false, 'the dates start closed');
    const before = s.calls.length;

    s.doc.dispatch('change', c.select);
    await settle();

    assert.equal(s.calls.length, before, 'nothing is fetched until the dates are applied (a request with cmp=custom and no dates would read as "no comparison")');
    assert.equal(c.details.hasAttribute('open'), true, 'the dates are opened');
    assert.equal(s.doc.activeElement, c.from, 'the first date input has the focus');
});

test('Apply inside the custom dates sends cmp=custom with both dates, even when the list still says "No comparison"', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const c = compareForm(s, '', { from: '2026-11-01', to: '2026-11-07' });

    const event = s.doc.dispatch('submit', c.form, { submitter: c.apply });
    await settle();

    assert.equal(event.defaultPrevented, true);
    assert.equal(s.calls[s.calls.length - 1].url, '/Admin/Analytics?handler=Fragment&host=shifts&basis=equalshare&cmp=custom&cmpFrom=2026-11-01&cmpTo=2026-11-07');
});

test('Apply inside the custom dates after "Custom" was chosen in the list keeps cmp=custom, and Enter in a date (no submitter, focus in the dates) does the same', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const c = compareForm(s, 'custom', { from: '2026-11-01', to: '2026-11-07' });

    s.doc.dispatch('submit', c.form, { submitter: c.apply });
    await settle();
    const expected = '/Admin/Analytics?handler=Fragment&host=shifts&basis=equalshare&cmp=custom&cmpFrom=2026-11-01&cmpTo=2026-11-07';
    assert.equal(s.calls[s.calls.length - 1].url, expected);

    const d = compareForm(s, 'prev', { from: '2026-11-01', to: '2026-11-07' });
    d.to.focus();
    s.doc.dispatch('submit', d.form);                     // a browser without event.submitter: the focused control tells where it came from
    await settle();
    assert.equal(s.calls[s.calls.length - 1].url, expected, 'cmp=custom wins over a preset still selected in the list');
});

test('Apply inside the custom dates with a date missing does not turn the comparison into a custom one', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const c = compareForm(s, 'prev', { from: '', to: '2026-11-07' });

    s.doc.dispatch('submit', c.form, { submitter: c.apply });
    await settle();

    assert.equal(s.calls[s.calls.length - 1].url, '/Admin/Analytics?handler=Fragment&host=shifts&basis=equalshare&cmp=prev&cmpFrom=&cmpTo=2026-11-07',
        'the form is sent as it stands: the server reads the list');
});

// ---------------------------------------------------------------------------------------------------------------------------------
// Fix round 1 (I4): error recovery of the drawer.
// ---------------------------------------------------------------------------------------------------------------------------------

const BAD_TAB = '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=chores&period=week&from=2026-12-13';

test('after the candidate list failed to load, Retry brings the main view back (the candidates flag no longer holds the fragment back)', async () => {
    const s = setup({ respond: (url) => (url.indexOf('handler=JusticeEligibility') >= 0 ? failing() : Promise.resolve(ok(FRAGMENT_HTML))) });
    click(s, s.trigger);
    await settle();
    const root = fragmentRoot(s);
    click(s, focusItem(s, root, FOCUS_SHIFT));
    await settle();
    assert.equal(s.error.hasAttribute('hidden'), false, 'the candidates failed: the error state is shown');
    assert.equal(s.errorMsg.textContent, 'Couldn’t load candidates.');

    click(s, s.retry);
    await settle();

    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is shown again');
    assert.equal(s.error.hasAttribute('hidden'), true, 'the error is gone');
    assert.equal(s.loading.hasAttribute('hidden'), true);
    assert.equal(s.candidates.hasAttribute('hidden'), true);
});

test('a failed in-drawer navigation: Retry asks for the last GOOD view, not for the address that failed', async () => {
    const s = setup({ respond: (url) => (url === BAD_TAB ? failing() : Promise.resolve(ok(FRAGMENT_HTML))) });
    click(s, s.trigger);
    await settle();
    const tab = s.n('a', { 'data-justice-fragment-link': '', href: BAD_TAB });
    s.content.appendChild(tab);
    click(s, tab);
    await settle();
    assert.equal(s.calls[s.calls.length - 1].url, BAD_TAB);
    assert.equal(s.error.hasAttribute('hidden'), false, 'the tab did not load: the error state is shown');

    click(s, s.retry);
    await settle();

    assert.equal(s.calls[s.calls.length - 1].url, FRAGMENT, 'Retry goes back to the last good address');
    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is shown');
    assert.equal(s.error.hasAttribute('hidden'), true);
    assert.equal(s.content.innerHTML, FRAGMENT_HTML);
});

test('a failed in-drawer navigation: closing and opening the drawer again returns to the last good view', async () => {
    const s = setup({ respond: (url) => (url === BAD_TAB ? failing() : Promise.resolve(ok(FRAGMENT_HTML))) });
    click(s, s.trigger);
    await settle();
    const tab = s.n('a', { 'data-justice-fragment-link': '', href: BAD_TAB });
    s.content.appendChild(tab);
    click(s, tab);
    await settle();
    assert.equal(s.error.hasAttribute('hidden'), false);

    click(s, s.closeBtn);
    click(s, s.trigger);
    await settle();

    assert.equal(s.calls[s.calls.length - 1].url, FRAGMENT, 'opening again reloads the last good view');
    assert.equal(s.content.hasAttribute('hidden'), false);
    assert.equal(s.error.hasAttribute('hidden'), true);
});

test('opening the drawer again after a SUCCESSFUL load does not fetch again (the failure path is the only one that reloads)', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    click(s, s.closeBtn);
    click(s, s.trigger);
    await settle();

    assert.equal(s.calls.length, 1);
    assert.equal(s.content.hasAttribute('hidden'), false);
});

// ---------------------------------------------------------------------------------------------------------------------------------
// Fix round 1 (M7): the keyboard focus survives the drawer replacing its own content, and Esc respects who handled it.
// ---------------------------------------------------------------------------------------------------------------------------------

const TAB_HREF = '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=chores&period=week&from=2026-12-13';

/**
 * The fake DOM has no HTML parser: this makes `[data-justice-content].innerHTML = text` behave like the browser, REPLACING the children with
 * what `build()` returns (so the focused element is really removed, and the fake document forgets its focus, as a browser does).
 */
function parsingContent(s, build) {
    let html = '';
    Object.defineProperty(s.content, 'innerHTML', {
        configurable: true,
        get: () => html,
        set: (value) => {
            html = value;
            s.content.children.slice().forEach((c) => s.content.removeChild(c));
            build().forEach((c) => s.content.appendChild(c));
        }
    });
}

/** A fragment as the browser would parse it: the root with a tab link, a Where-to-focus item and a plain button. */
function parsedFragment(s) {
    return () => [s.n('div', {
        class: 'justice-tabs', 'data-justice-fragment-root': '', 'data-fair-from': '2026-12-13', 'data-fair-to': '2026-12-19', 'data-fair-jt': '3'
    }, [
        s.n('a', { 'data-justice-fragment-link': '', href: TAB_HREF }),
        s.n('button', Object.assign({ type: 'button', class: 'justice-focus-list__item' }, FOCUS_SHIFT)),
        s.n('button', { type: 'button', class: 'fair-toggle' })
    ])];
}

const q = (s, selector) => s.content.querySelector(selector);

test('focus: after a tab navigation the focus stays in the drawer, on the new link with the same address', async () => {
    const s = setup();
    parsingContent(s, parsedFragment(s));
    click(s, s.trigger);
    await settle();
    const oldLink = q(s, 'a[data-justice-fragment-link]');
    oldLink.focus();
    assert.equal(s.doc.activeElement, oldLink);

    click(s, oldLink);
    await settle();

    const newLink = q(s, 'a[data-justice-fragment-link]');
    assert.notEqual(newLink, oldLink, 'the content was replaced');
    assert.equal(s.doc.activeElement, newLink, 'the keyboard focus is on the link that replaced the one that had it');
});

test('focus: an element with no counterpart in the new fragment hands the focus to the fragment root (tabindex -1)', async () => {
    const s = setup();
    parsingContent(s, parsedFragment(s));
    click(s, s.trigger);
    await settle();
    q(s, 'button.fair-toggle').focus();

    click(s, q(s, 'a[data-justice-fragment-link]'));
    await settle();

    const root = q(s, '[data-justice-fragment-root]');
    assert.equal(s.doc.activeElement, root, 'the focus did not fall to the page body');
    assert.equal(root.getAttribute('tabindex'), '-1', 'focusable by script, not a new tab stop');
});

test('focus: a focus outside the drawer is never taken when the drawer loads or replaces its content', async () => {
    const s = setup();
    parsingContent(s, parsedFragment(s));
    const outside = s.n('button', { type: 'button', id: 'calendar-outside' });
    s.doc.body.appendChild(outside);
    outside.focus();

    click(s, s.trigger);
    await settle();
    // Final fix wave (M3), a deliberate change of this pin: the toolbar button moves the focus into the drawer (its Close button); a grid cell that opens it does not (the hole tests).
    assert.equal(s.doc.activeElement, s.closeBtn, 'opening from the toolbar button moves the focus to Close');
    outside.focus();

    click(s, q(s, 'a[data-justice-fragment-link]'));
    await settle();
    assert.equal(s.doc.activeElement, outside, 'a navigation inside the drawer does not pull the focus in');
    assert.equal(q(s, '[data-justice-fragment-root]').hasAttribute('tabindex'), false);
});

test('focus: a Where-to-focus item opens the candidates with the focus on Back, and Back returns the focus to that item', async () => {
    const s = setup({ respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(HOLE_SHIFT) : ok(FRAGMENT_HTML)) });
    parsingContent(s, parsedFragment(s));
    click(s, s.trigger);
    await settle();
    const item = q(s, '.justice-focus-list__item');
    item.focus();

    click(s, item);
    await settle();
    assert.equal(s.candidates.hasAttribute('hidden'), false);
    assert.equal(s.doc.activeElement, s.back, 'the focus follows into the candidates view');

    click(s, s.back);
    assert.equal(s.content.hasAttribute('hidden'), false);
    assert.equal(s.doc.activeElement, item, 'Back returns to the item that was opened');
});

test('focus: Esc in the candidates view returns to the main view, the focus on the item, the drawer still open', async () => {
    const s = setup({ respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(HOLE_SHIFT) : ok(FRAGMENT_HTML)) });
    parsingContent(s, parsedFragment(s));
    click(s, s.trigger);
    await settle();
    const item = q(s, '.justice-focus-list__item');
    item.focus();
    click(s, item);
    await settle();
    assert.equal(s.doc.activeElement, s.back);

    s.doc.dispatch('keydown', s.back, { key: 'Escape' });

    assert.equal(s.drawer.classList.contains('justice-drawer--open'), true, 'the first Esc only leaves the candidates');
    assert.equal(s.content.hasAttribute('hidden'), false);
    assert.equal(s.doc.activeElement, item);
});

test('focus: a grid cell hole does not take the focus from the grid; Back then lands on the fragment root', async () => {
    const s = setup({ respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(HOLE_SHIFT) : ok(FRAGMENT_HTML)) });
    parsingContent(s, parsedFragment(s));
    const cell = s.n('td', { 'data-justice-hole': '1', 'data-row-id': 'shiftinstance-7', 'data-date': '2026-12-15', tabindex: '0' });
    s.doc.body.appendChild(cell);
    cell.focus();

    click(s, cell);
    await settle();
    assert.equal(s.candidates.hasAttribute('hidden'), false);
    assert.equal(s.doc.activeElement, cell, 'the person is working in the grid: the focus stays there');

    s.back.focus();
    click(s, s.back);
    assert.equal(s.doc.activeElement, q(s, '[data-justice-fragment-root]'), 'no item to return to: the fragment root');
});

test('Esc with the focus OUTSIDE the drawer closes it without pulling the focus to the trigger', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    const outside = s.n('button', { type: 'button' });
    s.doc.body.appendChild(outside);
    outside.focus();

    s.doc.dispatch('keydown', outside, { key: 'Escape' });

    assert.equal(s.drawer.classList.contains('justice-drawer--open'), false);
    assert.equal(s.doc.activeElement, outside, 'the focus stays where the person had it');
});

test('Esc that something else already handled (defaultPrevented) does not close the drawer', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    s.closeBtn.focus();

    s.doc.dispatch('keydown', s.closeBtn, { key: 'Escape', defaultPrevented: true });

    assert.equal(s.drawer.classList.contains('justice-drawer--open'), true);
    assert.equal(s.trigger.getAttribute('aria-expanded'), 'true');
});

// ---------------------------------------------------------------------------------------------------------------------------------
// Final fix wave (client review of the whole branch): the drawer in a REAL browser.
// ---------------------------------------------------------------------------------------------------------------------------------

/**
 * A browser blurs a focused element that stops being rendered (display:none through the hidden attribute); the fake DOM never does.
 * This makes the four views do it, so the order "remember the focus, THEN hide" is observable.
 */
function blurOnHide(s) {
    [s.content, s.candidates, s.error, s.loading].forEach((el) => {
        const set = el.setAttribute.bind(el);
        el.setAttribute = function (name, value) {
            set(name, value);
            if (name === 'hidden' && el.contains(s.doc.active)) s.doc.active = null;
        };
    });
}

/** A manual clock: nothing runs until `run()`, and a cleared timer never runs. */
function manualTimers(s) {
    const queue = [];
    let next = 0;
    s.win.setTimeout = (fn, ms) => { queue.push({ id: ++next, fn, ms }); return next; };
    s.win.clearTimeout = (handle) => { const i = queue.findIndex((t) => t.id === handle); if (i >= 0) queue.splice(i, 1); };
    return { pending: () => queue.length, delays: () => queue.map((t) => t.ms), run: () => queue.splice(0).forEach((t) => t.fn()) };
}

/** A fragment request that answers when the test says so. */
function deferredRespond() {
    const pending = [];
    return { pending, respond: (url) => new Promise((resolve) => pending.push({ url, resolve })) };
}

test('I1: the focus survives the loading swap of a tab navigation (the browser blurs a link whose content is hidden)', async () => {
    const s = setup();
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await settle();
    const oldLink = q(s, 'a[data-justice-fragment-link]');
    oldLink.focus();

    click(s, oldLink);
    assert.notEqual(s.doc.activeElement, oldLink, 'precondition: the loading swap hid the content and the browser blurred the link');
    await settle();

    const newLink = q(s, 'a[data-justice-fragment-link]');
    assert.notEqual(newLink, oldLink, 'the content was replaced');
    assert.equal(s.doc.activeElement, newLink, 'the focus is on the link that replaced the one that had it, not on <body>');
});

test('I1: a second navigation started while the first one is still loading keeps the focus the person had', async () => {
    const d = deferredRespond();
    const s = setup({ respond: d.respond });
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await tick();
    d.pending[0].resolve(ok(FRAGMENT_HTML));
    await settle();
    const first = q(s, 'a[data-justice-fragment-link]');
    first.focus();
    click(s, first);                                         // load 2: the link is blurred by the loading swap
    const second = s.n('a', { 'data-justice-fragment-link': '', href: '/Admin/Analytics?handler=Fragment&host=shifts&fmol=1&tab=oncall' });
    s.content.appendChild(second);
    click(s, second);                                        // load 3 starts while the focus is already gone
    await settle();
    assert.equal(d.pending.length, 3);

    d.pending[1].resolve(ok(FRAGMENT_HTML));                 // the older answer is dropped
    d.pending[2].resolve(ok(FRAGMENT_HTML));
    await settle();

    assert.equal(s.doc.activeElement, q(s, 'a[data-justice-fragment-link]'), 'the link with the first link\'s address has the focus again');
    assert.equal(s.doc.activeElement.getAttribute('href'), TAB_HREF);
});

test('I1: a navigation that fails hands the focus to Retry, not to <body>', async () => {
    const s = setup({ respond: (url) => (url === TAB_HREF ? failing() : Promise.resolve(ok(FRAGMENT_HTML))) });
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await settle();
    const link = q(s, 'a[data-justice-fragment-link]');
    link.focus();

    click(s, link);
    await settle();

    assert.equal(s.error.hasAttribute('hidden'), false);
    assert.equal(s.doc.activeElement, s.retry, 'the error state shows Retry and the keyboard lands on it');
});

test('I1: after Make it real the focus does not fall to <body> when the candidates view is hidden', async () => {
    const s = setup({ respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(HOLE_SHIFT) : ok(FRAGMENT_HTML)) });
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    s.win.quickAddShift = () => Promise.resolve();
    click(s, s.trigger);
    await settle();
    const item = q(s, '.justice-focus-list__item');
    item.focus();
    click(s, item);
    await settle();
    assert.equal(s.candidates.hasAttribute('hidden'), false, 'the candidates view is open');
    const make = s.n('button', { type: 'button', 'data-justice-make-real': '', 'data-justice-user': '11' });
    s.list.appendChild(make);
    make.focus();

    click(s, make);
    await settle();

    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is back');
    assert.equal(s.doc.activeElement, q(s, '[data-justice-fragment-root]'), 'the fragment root has the focus: the person stays in the drawer');
});

test('I2: closing makes the drawer inert at once and hidden when the slide-out has ended; opening again cancels that', async () => {
    const s = setup();
    const timers = manualTimers(s);
    click(s, s.trigger);
    await settle();
    assert.equal(s.drawer.hasAttribute('hidden'), false, 'open: shown');
    assert.equal(s.drawer.hasAttribute('inert'), false);

    click(s, s.closeBtn);

    assert.equal(s.drawer.classList.contains('justice-drawer--open'), false);
    assert.equal(s.drawer.getAttribute('aria-hidden'), 'true');
    assert.equal(s.drawer.hasAttribute('inert'), true, 'nothing inside is reachable by Tab or a pointer while it slides out');
    assert.equal(s.drawer.hasAttribute('hidden'), false, 'it keeps sliding for the 220 ms of its transition');
    assert.equal(timers.pending(), 1);
    assert.ok(timers.delays()[0] >= 220, 'the hide waits for the slide-out: ' + timers.delays());

    timers.run();
    assert.equal(s.drawer.hasAttribute('hidden'), true, 'after the transition the drawer is hidden for good');

    click(s, s.trigger);
    assert.equal(s.drawer.hasAttribute('hidden'), false, 'opening again shows it');
    assert.equal(s.drawer.hasAttribute('inert'), false);
    assert.equal(s.drawer.getAttribute('aria-hidden'), 'false');
});

test('I2: opening again before the slide-out ended cancels the hide, so the open drawer is never hidden under the person', async () => {
    const s = setup();
    const timers = manualTimers(s);
    click(s, s.trigger);
    await settle();
    click(s, s.closeBtn);
    assert.equal(timers.pending(), 1);

    click(s, s.trigger);
    assert.equal(timers.pending(), 0, 'the pending hide was cleared');
    timers.run();

    assert.equal(s.drawer.hasAttribute('hidden'), false);
    assert.equal(s.drawer.classList.contains('justice-drawer--open'), true);
    assert.equal(s.drawer.hasAttribute('inert'), false);
});

test('M3: opening from the toolbar button moves the focus to the drawer\'s Close button; Esc and the button give it back to the trigger', async () => {
    const s = setup();
    click(s, s.trigger);
    await settle();
    assert.equal(s.doc.activeElement, s.closeBtn, 'the focus is in the drawer the person just opened');

    s.doc.dispatch('keydown', s.closeBtn, { key: 'Escape' });
    assert.equal(s.doc.activeElement, s.trigger, 'Esc returns the focus to the button that opened it');

    click(s, s.trigger);
    assert.equal(s.doc.activeElement, s.closeBtn, 'and again on the next open');
    click(s, s.closeBtn);
    assert.equal(s.doc.activeElement, s.trigger, 'the Close button returns it too');
});

test('M3: the focus stays on the Close button when the fragment arrives (the view swap does not take it)', async () => {
    const s = setup();
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);

    click(s, s.trigger);
    await settle();

    assert.equal(s.doc.activeElement, s.closeBtn);
});

test('M2: the content container is aria-busy while a fragment loads and not before or after', async () => {
    const d = deferredRespond();
    const s = setup({ respond: d.respond });
    assert.notEqual(s.content.getAttribute('aria-busy'), 'true', 'not busy before anything was asked');

    click(s, s.trigger);
    await tick();
    assert.equal(s.content.getAttribute('aria-busy'), 'true', 'busy while the fragment is on its way');

    d.pending[0].resolve(ok(FRAGMENT_HTML));
    await settle();
    assert.equal(s.content.getAttribute('aria-busy'), 'false', 'not busy once it is shown');
});

test('M2: a failed load is not left busy', async () => {
    const s = setup({ respond: () => failing() });

    click(s, s.trigger);
    await settle();

    assert.equal(s.error.hasAttribute('hidden'), false);
    assert.equal(s.content.getAttribute('aria-busy'), 'false');
});

test('M5: the preview shows a localized sentence for a known server code, never the code', async () => {
    const hole = HOLE_SHIFT;
    const L = Object.assign({}, LOCALIZER, {
        Justice_Panel_Err_NoScope: 'No access to this part.',
        Justice_Panel_Err_NoInstance: 'This shift is gone.',
        Justice_Panel_Err_OutOfArea: 'Outside your view.',
        Justice_Panel_PreviewLoadFailed: 'Preview unavailable.'
    });
    for (const [code, expected] of [['no_scope', 'No access to this part.'], ['no_instance', 'This shift is gone.'], ['no_molecule', 'Outside your view.'], ['other_area', 'Outside your view.'], ['something_new', 'Preview unavailable.']]) {
        const s = setup({
            localizer: L,
            respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(hole)
                : url.indexOf('handler=JusticePreview') >= 0 ? ok({ error: code }) : ok(FRAGMENT_HTML))
        });
        click(s, s.trigger);
        await settle();
        const root = fragmentRoot(s);
        click(s, focusItem(s, root, FOCUS_SHIFT));
        await settle();
        const pane = s.n('div', { 'data-justice-preview': '', hidden: '' });
        const row = s.n('button', { type: 'button', class: 'justice-candidate__row' });
        s.list.appendChild(s.n('li', { class: 'justice-candidate', 'data-justice-candidate-user': '11', 'data-justice-candidate-blocked': '0' }, [row, pane]));

        click(s, row);
        await settle();

        assert.ok(pane.innerHTML.indexOf(expected) >= 0, code + ' -> ' + pane.innerHTML);
        assert.ok(pane.innerHTML.indexOf(code) < 0, 'the raw code ' + code + ' is never shown: ' + pane.innerHTML);
    }
});

test('M5: the built-in fallback of an unreachable candidate helper is a localized sentence, not an English literal', async () => {
    const L = Object.assign({}, LOCALIZER, { Justice_Panel_CandidatesLoadFailed: 'Candidates: sorry.' });
    const s = setup({ localizer: L, helperUrl: '' });      // a calendar page without a helper address: a grid hole has nowhere to ask
    const cell = s.n('td', { 'data-justice-hole': '1', 'data-row-id': 'shiftinstance-7', 'data-date': '2026-12-15' });
    s.doc.body.appendChild(cell);

    click(s, cell);
    await settle();

    assert.equal(s.errorMsg.textContent, 'Candidates: sorry.');
});

// ---------------------------------------------------------------------------------------------------------------------
// Final fix wave, closeout round: Make it real, and the paths that still dropped the focus onto <body>
// ---------------------------------------------------------------------------------------------------------------------

/** A browser blurs a focused control that becomes disabled (Chromium's focus fixup); the fake DOM never does. */
function blurWhenDisabled(s, el) {
    let disabled = false;
    Object.defineProperty(el, 'disabled', {
        configurable: true,
        get() { return disabled; },
        set(value) { disabled = !!value; if (disabled && s.doc.active === el) s.doc.active = null; }
    });
}

/** The drawer with the candidates view open from a "Where to focus" item, and a "Make it real" button (user 11) focused in it. */
async function candidatesWithMakeItReal(options) {
    const s = setup(options);
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await settle();
    const item = q(s, '.justice-focus-list__item');
    item.focus();
    click(s, item);
    await settle();
    assert.equal(s.candidates.hasAttribute('hidden'), false, 'precondition: the candidates view is open');
    const make = s.n('button', { type: 'button', 'data-justice-make-real': '', 'data-justice-user': '11' });
    s.list.appendChild(make);
    make.focus();
    blurWhenDisabled(s, make);
    return { s, make, item };
}

const eligibilityThenFragment = (hole) => (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok(hole) : ok(FRAGMENT_HTML));

test('F1: Make it real keeps the keyboard in the drawer when the browser blurs the button that was disabled (plain assignment)', async () => {
    const { s, make } = await candidatesWithMakeItReal({ respond: eligibilityThenFragment(HOLE_SHIFT) });
    s.win.quickAddShift = () => Promise.resolve();

    click(s, make);
    assert.equal(s.doc.activeElement === make, false, 'precondition: disabling the focused button took the focus from it');
    await settle();

    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is back');
    assert.equal(s.doc.activeElement, q(s, '[data-justice-fragment-root]'), 'the focus is on the fragment root, not on <body>');
});

test('F1: Make it real keeps the keyboard in the drawer when an override confirm took the focus and gave it up again', async () => {
    const { s, make } = await candidatesWithMakeItReal({ respond: eligibilityThenFragment(HOLE_SHIFT) });
    const dialogButton = s.n('button', { type: 'button', 'data-action': 'cancel' });
    s.doc.body.appendChild(dialogButton);
    // FeedbackModal.confirm: the dialog takes the focus (its Cancel button), the person answers, the dialog is hidden and the focus falls to <body>
    s.win.quickAddShift = () => Promise.resolve().then(() => { dialogButton.focus(); }).then(() => { s.doc.active = null; });

    click(s, make);
    await settle();

    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is back, as it is after a declined or failed assignment too');
    assert.equal(s.doc.activeElement, q(s, '[data-justice-fragment-root]'), 'the focus is on the fragment root, not on <body>');
});

test('F1: Make it real does not take a focus the person had already moved to the calendar', async () => {
    const { s, make } = await candidatesWithMakeItReal({ respond: eligibilityThenFragment(HOLE_SHIFT) });
    const cell = s.n('td', { id: 'calendar-cell', tabindex: '0' });
    s.doc.body.appendChild(cell);
    s.win.quickAddShift = () => Promise.resolve().then(() => { cell.focus(); });

    click(s, make);
    await settle();

    assert.equal(s.doc.activeElement, cell, 'the person clicked a calendar cell while the assignment was running: the drawer leaves the focus there');
});

test('F1: when the helper rejects, the button is enabled again and has the focus back', async () => {
    const { s, make } = await candidatesWithMakeItReal({ respond: eligibilityThenFragment(HOLE_SHIFT) });
    s.win.quickAddShift = () => Promise.reject(new Error('network'));

    click(s, make);
    await settle();

    assert.equal(make.disabled, false);
    assert.equal(s.doc.activeElement, make, 'the person can press it again');
});

test('F2: a load that fails does not move a focus the person put outside the drawer to Retry', async () => {
    let answer = null;
    const s = setup({ respond: (url) => (answer ? answer(url) : Promise.resolve(ok(FRAGMENT_HTML))) });
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await settle();
    const link = q(s, 'a[data-justice-fragment-link]');
    link.focus();
    let fail = null;
    answer = () => new Promise((resolve, reject) => { fail = reject; });
    click(s, link);
    const outside = s.n('button', { type: 'button', id: 'calendar-outside' });
    s.doc.body.appendChild(outside);
    outside.focus();

    fail(new Error('network'));
    await settle();

    assert.equal(s.error.hasAttribute('hidden'), false, 'the error is shown');
    assert.equal(s.doc.activeElement, outside, 'the focus stays where the person put it');
});

test('F3: Esc during a loading swap returns the focus to the toolbar button (the swap had already blurred the person\'s link)', async () => {
    let answer = null;
    const s = setup({ respond: (url) => (answer ? answer(url) : Promise.resolve(ok(FRAGMENT_HTML))) });
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await settle();
    const link = q(s, 'a[data-justice-fragment-link]');
    link.focus();
    answer = () => new Promise(() => {});
    click(s, link);
    assert.equal(s.doc.activeElement === link, false, 'precondition: the loading swap blurred the link');

    s.doc.dispatch('keydown', s.doc.body, { key: 'Escape' });

    assert.equal(s.drawer.classList.contains('justice-drawer--open'), false, 'Esc closed the drawer');
    assert.equal(s.doc.activeElement, s.trigger, 'the focus went back to the toolbar button, not to <body>');
});

test('F3: Esc with the focus on the calendar and a load running closes the drawer without taking the focus', async () => {
    let answer = null;
    const s = setup({ respond: (url) => (answer ? answer(url) : Promise.resolve(ok(FRAGMENT_HTML))) });
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await settle();
    const link = q(s, 'a[data-justice-fragment-link]');
    link.focus();
    answer = () => new Promise(() => {});
    click(s, link);
    const outside = s.n('button', { type: 'button', id: 'calendar-outside' });
    s.doc.body.appendChild(outside);
    outside.focus();

    s.doc.dispatch('keydown', outside, { key: 'Escape' });

    assert.equal(s.drawer.classList.contains('justice-drawer--open'), false);
    assert.equal(s.doc.activeElement, outside);
});

test('F4: a candidate list that answers with an error hands the focus back to the item that was opened', async () => {
    const s = setup({
        respond: (url) => Promise.resolve(url.indexOf('handler=JusticeEligibility') >= 0 ? ok({ error: 'no_instance' }) : ok(FRAGMENT_HTML))
    });
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await settle();
    const item = q(s, '.justice-focus-list__item');
    item.focus();

    click(s, item);
    assert.equal(s.doc.activeElement === item, false, 'precondition: the loading swap blurred the item');
    await settle();

    assert.equal(s.content.hasAttribute('hidden'), false, 'the main view is back');
    assert.equal(s.doc.activeElement, item, 'the item is the focus again, not <body>');
});

test('F4: a candidate list that cannot be loaded hands the focus to Retry', async () => {
    const s = setup({
        respond: (url) => (url.indexOf('handler=JusticeEligibility') >= 0 ? failing() : Promise.resolve(ok(FRAGMENT_HTML)))
    });
    parsingContent(s, parsedFragment(s));
    blurOnHide(s);
    click(s, s.trigger);
    await settle();
    const item = q(s, '.justice-focus-list__item');
    item.focus();

    click(s, item);
    await settle();

    assert.equal(s.error.hasAttribute('hidden'), false, 'the error is shown');
    assert.equal(s.doc.activeElement, s.retry, 'Retry has the focus, not <body>');
});

test('F4: a grid cell that opens the candidates takes no focus when its list fails (the person is on the calendar)', async () => {
    const s = setup({
        respond: (url) => (url.indexOf('handler=JusticeEligibility') >= 0 ? failing() : Promise.resolve(ok(FRAGMENT_HTML)))
    });
    const cell = s.n('td', { 'data-justice-hole': '1', 'data-row-id': 'shiftinstance-7', 'data-date': '2026-12-15', tabindex: '0' });
    s.doc.body.appendChild(cell);
    cell.focus();

    click(s, cell);
    await settle();

    assert.equal(s.doc.activeElement, cell, 'the focus stays on the grid cell');
});
