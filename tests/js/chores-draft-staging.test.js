'use strict';
// CH-01 fix round 1 (after the merge of UI-06): on the Chores calendar in the caller's own Draft session, the Free Text that a
// plain click opens (CH-01) is STAGED - it goes to the Draft staging endpoint with the session id and never to the live
// FreeText endpoint. The routing is in the transports of the REAL calendar-annotations.js (it asks CalendarModes.config()
// for the page's draft session id), so it holds for a Chores person-day anchor exactly as for a Shifts slot; this file pins
// that for the Chores anchor, and pins that the Chores page hands its draft session to the page configuration.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { makePage } = require('./helpers/fake_page');
const { settle } = require('./helpers');

const ANCHOR = { scope: 'chores:1', kind: 'person', date: '2026-12-21', target: 51 };
const LIVE = '/Api/Calendar/Annotations/FreeText';
const STAGED = '/Api/Calendar/Annotations/Draft/FreeText';
const liveCell = { freeText: { text: 'live', version: 5 }, notes: [], permissions: { canWriteFreeText: true } };

function page(draftSessionId, scripts) {
    const calls = [];
    const fetch = async (url, init) => {
        const method = (init && init.method) || 'GET';
        const body = init && init.body ? JSON.parse(init.body) : null;
        calls.push({ method, url: String(url), body });
        let answer = { status: 404, body: null };
        if (method === 'POST' && String(url) === STAGED) answer = { status: 200, body: { changeId: 3, staged: true } };
        else if (method === 'POST' && String(url) === LIVE) answer = { status: 200, body: { version: 6, savedAt: 'x' } };
        else if (String(url).indexOf('/Cell?') !== -1) answer = { status: 200, body: liveCell };
        return { status: answer.status, ok: answer.status === 200, headers: { get: () => 'application/json' }, json: async () => answer.body, text: async () => JSON.stringify(answer.body) };
    };
    const p = makePage({ window: { fetch, CalendarModes: { config: () => ({ draftSessionId, calendarKey: 'chores:1', scopeKey: 'chores:1' }) } } });
    p.context.fetch = fetch;
    for (const name of scripts || ['calendar-annotations.js', 'calendar-clash-dialog.js', 'calendar-draft-commit.js']) p.load(name);
    return { win: p.window, calls };
}

test('Chores in Draft Mode: the save of a person-day Free Text is staged, never written live', async () => {
    const { win, calls } = page(7);
    const cell = await win.CalendarAnnotations.readCell(ANCHOR);
    assert.equal(cell.ok, true);
    assert.match(calls[0].url, /\/Api\/Calendar\/Annotations\/Cell\?.*draftSessionId=7$/);
    const result = await cell.opening.save('typed on Chores in the draft');
    await settle();
    assert.equal(result.ok, true);
    const posts = calls.filter((c) => c.method === 'POST');
    assert.deepEqual(posts.map((c) => c.url), [STAGED]);
    assert.deepEqual(posts[0].body, {
        draftSessionId: 7, scope: 'chores:1', kind: 'person', date: '2026-12-21', target: 51, text: 'typed on Chores in the draft', baseVersion: 5
    });
    assert.equal(calls.some((c) => c.url.split('?')[0] === LIVE), false, 'no live FreeText request at all');
});

test('Chores in Draft Mode without the staging script: the save is refused, nothing is posted', async () => {
    const { win, calls } = page(7, ['calendar-annotations.js']);
    const cell = await win.CalendarAnnotations.readCell(ANCHOR);
    const result = await cell.opening.save('typed');
    assert.equal(result.ok, false);
    assert.equal(calls.filter((c) => c.method === 'POST').length, 0);
});

test('Chores off draft: the same anchor is written live, as before', async () => {
    const { win, calls } = page(null);
    const cell = await win.CalendarAnnotations.readCell(ANCHOR);
    await cell.opening.save('live text');
    await settle();
    assert.deepEqual(calls.filter((c) => c.method === 'POST').map((c) => c.url), [LIVE]);
});

test('the Chores page hands its Draft session to the page configuration, and the staging script is one of the mode assets', () => {
    const root = path.join(__dirname, '..', '..');
    const chores = fs.readFileSync(path.join(root, 'Pages', 'Calendar', 'Chores.cshtml'), 'utf8');
    assert.match(chores, /ForChoresAsync\([^)]*Model\.ActiveDraftId\)/);
    const selector = fs.readFileSync(path.join(root, 'Pages', 'Shared', '_CalendarModeSelector.cshtml'), 'utf8');
    assert.match(selector, /data-draft-session-id="@\(Model\.DraftSessionId/);
    const assets = fs.readFileSync(path.join(root, 'Pages', 'Shared', '_CalendarModeAssets.cshtml'), 'utf8');
    assert.match(assets, /calendar-draft-commit\.js/);
    assert.match(chores, /_CalendarModeAssets/);
});
