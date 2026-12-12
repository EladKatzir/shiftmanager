'use strict';
// UI-03a fix round 2 (re-review N-1 .. N-4): readCell waits for the anchor's own saves and never hides a handed-back
// text; "did my save land" compares normalised text; out-of-order GET Cell answers; a 5xx is an unknown outcome.
const test = require('node:test');
const assert = require('node:assert/strict');
const { makeWorld, deferred, settle } = require('./helpers');

const VIEW = { scopeKey: 'shifts:1:2:t5', calendarKey: 'shifts:1:2', tabId: 5, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };
const A = { scope: VIEW.scopeKey, kind: 'slot', date: '2026-01-05', target: 7 };
const NEVER = () => new Promise(() => {});
const world = (row) => makeWorld(row, VIEW);

function evt(overrides) {
    return Object.assign({
        scopeKey: VIEW.scopeKey, calendarKey: VIEW.calendarKey, tabId: 5, anchorKind: 'slot', date: '2026-01-05', targetId: 7,
        kind: 'freeText', version: 2, changeType: 'updated'
    }, overrides || {});
}

/** Holds every POST open; release(i) lets the i-th one reach the server. */
function gatePosts(w) {
    const gates = [];
    w.post = (anchor, text, baseVersion) => {
        const gate = deferred();
        gates.push(gate);
        return gate.promise.then((override) => override || w.answerPost(anchor, text, baseVersion));
    };
    return gates;
}

// ---- N-1: reopening an anchor while this tab's own save of it is not settled --------------------------------------------

test('N-1: reopening while the tab\'s own save is in flight — readCell waits for it, so the editor never opens on the text from before the save', async () => {
    const w = world({ text: 'old', version: 1 });
    const gates = gatePosts(w);
    const save = w.runtime.queue.enqueueSave(A, 'T', { baseVersion: 1 });     // editor 1 saved and closed (Tab); the POST is slow
    let opened = null;
    w.runtime.readCell(A).then((cell) => { opened = cell; });                // Shift+Tab: editor 2 opens the same anchor
    await settle();
    assert.equal(opened, null, 'not answered while the save is in flight');
    assert.equal(w.cellReads, 0, 'GET Cell is not even sent: its answer could precede the commit');

    gates[0].resolve();                                                      // the commit lands as v2
    assert.equal((await save).version, 2);
    await settle();
    assert.equal(opened.ok, true);
    assert.deepEqual([opened.version, opened.text], [2, 'T'], 'editor 2 opens on the saved text and its version');
    assert.equal(opened.unsaved, null);

    // The user edits what they see and saves on the base they were given: nothing is lost.
    gates.length = 0;
    const second = w.runtime.queue.enqueueSave(A, 'T, edited', { baseVersion: opened.version });
    await settle();
    gates[0].resolve();
    assert.equal((await second).ok, true);
    assert.equal(w.server.text, 'T, edited');
    assert.deepEqual(w.posts.map((p) => p.baseVersion), [1, 2]);
});

test('N-1: reopening while a save is still queued behind another — readCell waits for the whole chain', async () => {
    const w = world({ text: 'old', version: 1 });
    const gates = gatePosts(w);
    w.runtime.queue.enqueueSave(A, 'first', { baseVersion: 1 });
    const queued = w.runtime.queue.enqueueSave(A, 'second', { baseVersion: 1 });      // not sent yet
    let opened = null;
    w.runtime.readCell(A).then((cell) => { opened = cell; });
    await settle();
    gates[0].resolve();
    await settle();
    assert.equal(opened, null, 'the queued save has not been stored yet');
    assert.equal(w.cellReads, 0);
    gates[1].resolve();
    assert.equal((await queued).version, 3);
    await settle();
    assert.deepEqual([opened.version, opened.text], [3, 'second']);
});

test('N-1: a save enqueued while GET Cell is being read makes readCell read again', async () => {
    const w = world({ text: 'old', version: 1 });
    const firstRead = deferred();
    let reads = 0;
    w.fetchCell = () => (++reads === 1 ? firstRead.promise : Promise.resolve({ status: 200, body: w.cellBody() }));
    let opened = null;
    w.runtime.readCell(A).then((cell) => { opened = cell; });
    await settle();
    const stale = { status: 200, body: w.cellBody() };                       // (1, 'old'), captured before the save
    const save = w.runtime.queue.enqueueSave(A, 'T', { baseVersion: 1 });
    firstRead.resolve(stale);
    await save;
    await settle();
    assert.deepEqual([opened.version, opened.text], [2, 'T'], 'the answer from before the save is not used');
    assert.equal(w.cellReads, 2);
});

test('N-1: reopening after a failed save — the handed-back local text comes with the read and is never hidden by it', async () => {
    const w = world({ text: 'old', version: 1 });
    w.write('theirs');                                                       // someone else: v2
    assert.equal((await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 })).reason, 'conflict');
    const opened = await w.runtime.readCell(A);
    assert.equal(opened.ok, true);
    assert.deepEqual([opened.version, opened.text], [2, 'theirs'], 'what the server holds');
    assert.deepEqual(opened.unsaved, {
        text: 'mine', reason: 'conflict', baseVersion: 1, outcomeUnknown: false,
        server: { text: 'theirs', version: 2, updatedByName: 'Dana', updatedAt: 't' }
    }, 'and the text of this tab that is NOT saved, with the base it was written on');
    assert.equal(w.runtime.queue.failures().length, 1, 'reading does not clear the hand-back');
});

test('N-1: reopening after a failed save when the cell cannot be read — the unsaved text is still returned', async () => {
    const w = world({ text: 'old', version: 1 });
    w.post = async () => ({ status: 403, body: null });
    await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    w.fetchCell = async () => ({ status: 404, body: null });
    const opened = await w.runtime.readCell(A);
    assert.equal(opened.ok, false);
    assert.equal(opened.reason, 'notFound');
    assert.equal(opened.unsaved.text, 'mine');
    assert.equal(opened.unsaved.reason, 'forbidden');
});

test('N-1: reopening after a timed-out save that DID land — nothing is unsaved any more, and the tab knows its version', async () => {
    const w = world({ text: 'old', version: 1 });
    w.post = NEVER;
    const pending = w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    await settle();
    w.timers.advance(20000);
    assert.equal((await pending).reason, 'timeout');
    w.server.text = 'mine'; w.server.version = 2;                            // the request had reached the server
    const opened = await w.runtime.readCell(A);
    assert.deepEqual([opened.version, opened.text, opened.unsaved], [2, 'mine', null]);
    assert.equal(w.runtime.queue.failures().length, 0, 'the hand-back is moot: the text is stored');
    assert.equal(w.runtime.queue.lastSavedVersion(A), 2);
    assert.equal(await w.runtime.guard.saveAll(), true);
});

test('N-1: reopening after a timed-out save that did NOT land — the text is returned as unsaved with an unknown outcome', async () => {
    const w = world({ text: 'old', version: 1 });
    w.post = NEVER;
    const pending = w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
    await settle();
    w.timers.advance(20000);
    await pending;
    const opened = await w.runtime.readCell(A);
    assert.deepEqual([opened.version, opened.text], [1, 'old']);
    assert.deepEqual(opened.unsaved, { text: 'mine', reason: 'timeout', baseVersion: 1, outcomeUnknown: true, server: null });
});

test('N-1: readCell on an anchor that never stops being saved gives up as "busy" instead of answering with a stale read', async () => {
    const w = world({ text: 'old', version: 1 });
    let n = 0;
    w.fetchCell = async () => {                                              // every read is overtaken by another save
        const body = w.cellBody();
        w.runtime.queue.enqueueSave(A, 'text ' + (++n), { baseVersion: w.server.version });
        return { status: 200, body };
    };
    const opened = await w.runtime.readCell(A);
    assert.equal(opened.ok, false);
    assert.equal(opened.reason, 'busy');
    assert.equal(w.cellReads, 3, 'bounded');
});

test('N-1: the lift of a base to the tab\'s last saved version still serves a chain typed in ONE open editor', async () => {
    const w = world({ text: 'old', version: 1 });
    const gates = gatePosts(w);
    const first = w.runtime.queue.enqueueSave(A, 'Dana', { baseVersion: 1 });
    const second = w.runtime.queue.enqueueSave(A, 'Dana until 12', { baseVersion: 1 });   // typed on, same editor, base not yet known
    await settle();
    gates[0].resolve();
    await first; await settle();
    gates[1].resolve();
    assert.equal((await second).ok, true);
    assert.deepEqual(w.posts.map((p) => p.baseVersion), [1, 2]);
    assert.equal(w.server.text, 'Dana until 12');
});

// ---- N-2: the server normalises what it stores -------------------------------------------------------------------------

test('N-2: normalizeText mirrors AnnotationTextNormalizer.Normalize (the cases of the C# test table, and the edges of Trim)', () => {
    const { normalizeText } = makeWorld(null, VIEW).core;
    const table = [
        // CalendarAnnotationServiceTests.Normalize_TrimsUnifiesLineEndsAndDropsC0ControlsExceptLfAndTab
        ['a\r\nb', 'a\nb'],
        ['a\rb', 'a\nb'],
        ['  padded \t ', 'padded'],
        ['tab\tinside', 'tab\tinside'],
        ['bell\u0007null\u0000esc\u001b', 'bellnullesc'],
        ['\u0001 leading control', 'leading control'],
        ['\r\n\r\n', ''],
        [null, ''],
        ['עברית\r\nשורה', 'עברית\nשורה'],
        // .NET string.Trim() = char.IsWhiteSpace, which is not JavaScript's trim():
        [undefined, ''],
        [' nbsp ', 'nbsp'],
        [' em space　', 'em space'],
        ['\u0085next line\u0085', 'next line'],
        [' line separator ', 'line separator'],
        ['﻿bom is kept﻿', '﻿bom is kept﻿'],
        ['​zero width is kept​', '​zero width is kept​'],
        ['inner  spaces\n\nkept', 'inner  spaces\n\nkept'],
        ['x\u001c\u001f', 'x'],
        ['\n\ttext\t\n', 'text'],
        ['mixed\r\n\rends', 'mixed\n\nends']
    ];
    for (const [input, expected] of table) assert.equal(normalizeText(input), expected, JSON.stringify(input));
});

async function timedOut(w, text) {
    w.post = NEVER;
    const pending = w.runtime.queue.enqueueSave(A, text, { baseVersion: 1 });
    await settle();
    w.timers.advance(20000);
    assert.equal((await pending).reason, 'timeout');
    w.post = async (anchor, t, base) => w.answerPost(anchor, t, base);
}

for (const [sent, stored] of [['Meeting at ', 'Meeting at'], ['line one\r\nline two', 'line one\nline two'], ['  bell\u0007 ', 'bell'], [' padded ', 'padded']]) {
    test('N-2: a timed-out save of ' + JSON.stringify(sent) + ' that landed (stored normalised) is recognised as the tab\'s own', async () => {
        const w = world({ text: 'old', version: 1 });
        await timedOut(w, sent);
        w.server.text = stored; w.server.version = 2;
        const remote = [];
        w.runtime.guard.register({ isDirty: () => true, anchor: A, onRemoteChange: (anchor, state) => remote.push(state) });
        w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));          // its late echo
        await settle();
        assert.deepEqual(remote, [], 'not "changed elsewhere"');
        assert.equal(w.runtime.queue.lastSavedVersion(A), 2);
        const retry = await w.runtime.queue.enqueueSave(A, sent, { baseVersion: 1 });
        assert.equal(w.posts[1].baseVersion, 2, 'no 409 against the user\'s own text');
        assert.equal(w.posts[1].text, sent, 'what is sent is never normalised by the client');
        assert.equal(retry.ok, true);
    });
}

test('N-2: text that differs after normalisation is still someone else\'s', async () => {
    const w = world({ text: 'old', version: 1 });
    await timedOut(w, 'Meeting at ');
    w.server.text = 'Meeting at 9'; w.server.version = 2;
    assert.equal((await w.runtime.queue.enqueueSave(A, 'Meeting at ', { baseVersion: 1 })).reason, 'conflict');
    assert.equal(w.server.text, 'Meeting at 9');
});

// ---- N-3: out-of-order GET Cell answers --------------------------------------------------------------------------------

test('N-3: two foreign changes back to back with the GET Cell answers out of order — the older pair is dropped', async () => {
    const w = world({ text: 'opened', version: 1 });
    const gates = [];
    w.fetchCell = () => { const g = deferred(); gates.push(g); return g.promise; };
    const remote = [];
    w.runtime.guard.register({ isDirty: () => false, anchor: A, onRemoteChange: (anchor, state) => remote.push([state.state, state.version, state.text]) });
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    w.runtime.patcher.onAnnotationChanged(evt({ version: 3 }));
    await settle();
    assert.equal(gates.length, 2);
    const cell = (version, text) => ({ status: 200, body: { freeText: { text, version }, permissions: {} } });
    gates[1].resolve(cell(3, 'third'));                                      // the second read answers first
    await settle();
    gates[0].resolve(cell(2, 'second'));                                     // the first read answers late
    await settle();
    assert.deepEqual(remote, [['refresh', 3, 'third']], 'the editor is left on the newest pair');
});

test('N-3: the same version read twice is handed over once; a newer one still arrives', async () => {
    const w = world({ text: 'opened', version: 1 });
    const remote = [];
    w.runtime.guard.register({ isDirty: () => false, anchor: A, onRemoteChange: (anchor, state) => remote.push(state.version) });
    w.write('second');
    w.runtime.patcher.onAnnotationChanged(evt({ version: 2 }));
    w.runtime.patcher.onAnnotationChanged(evt({ kind: 'freeText', version: 2 }));
    await settle();
    w.write('third');
    w.runtime.patcher.onAnnotationChanged(evt({ version: 3 }));
    await settle();
    assert.deepEqual(remote, [2, 3]);
});

// ---- N-4: a 5xx may come after the commit ------------------------------------------------------------------------------

for (const status of [500, 502, 503, 504]) {
    test('N-4: HTTP ' + status + ' is an unknown outcome: the next save re-reads the cell and does not conflict with a save that landed', async () => {
        const w = world({ text: 'old', version: 1 });
        w.post = async (anchor, text, base) => { w.answerPost(anchor, text, base); return { status, body: null }; };   // committed, then failed
        const result = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
        assert.equal(result.reason, 'server');
        assert.equal(result.status, status);
        assert.equal(result.outcomeUnknown, true);
        assert.equal(w.server.version, 2);
        w.post = async (anchor, text, base) => w.answerPost(anchor, text, base);
        const retry = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
        assert.equal(w.cellReads, 1, 're-read first');
        assert.equal(w.posts[1].baseVersion, 2);
        assert.equal(retry.ok, true);
    });
}

for (const status of [400, 401, 403, 404, 409]) {
    test('N-4: HTTP ' + status + ' is a known outcome (nothing was stored): no re-read', async () => {
        const w = world({ text: 'old', version: 1 });
        w.post = async () => ({ status, body: null });
        const result = await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
        assert.equal('outcomeUnknown' in result, false);
        w.post = async (anchor, text, base) => w.answerPost(anchor, text, base);
        await w.runtime.queue.enqueueSave(A, 'mine', { baseVersion: 1 });
        assert.equal(w.cellReads, 0);
    });
}
