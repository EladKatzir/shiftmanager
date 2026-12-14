'use strict';
// FX-6 (SH-03 review M2): Quick Entry's "Add day note" hands its text to the header Free Text editor as a pending suggestion. When the
// page's marker said "writable" but the SERVER answers canWriteFreeText = false for this caller (a stale DOM: the grant or the write window
// changed since the render), the editor used to open VIEW-ONLY and the suggestion was dropped without a word: Quick Entry had already
// closed its input on the "opened" answer. Now the editor says so (the read-only hint) and answers false, which Quick Entry reads as "it
// did not open (it said why); the text stays here" - the typed text is not lost.
// The state machine runs against the REAL runtime of calendar-annotations.js over an in-memory server (the world is the one of
// freetext-pending.test.js, trimmed); the view is a fake - the DOM wiring is browser code.
const test = require('node:test');
const assert = require('node:assert/strict');
const { loadCore, makeTimers, settle, jsPath } = require('./helpers');

const editorCore = () => require(jsPath('calendar-freetext-editor.js'));
const draftsCore = () => require(jsPath('calendar-annotation-drafts.js'));

const VIEW = { scopeKey: 'shifts:1:2', calendarKey: 'shifts:1:2', tabId: null, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };
const HEADER = { scope: VIEW.scopeKey, kind: 'header', date: '2026-01-05', target: 0 };
const keyOf = (a) => a.scope + '|' + a.kind + '|' + a.date + '|' + a.target;

function memoryStorage() {
    const map = new Map();
    return {
        get length() { return map.size; },
        key(i) { const k = Array.from(map.keys())[i]; return k === undefined ? null : k; },
        getItem(k) { return map.has(k) ? map.get(k) : null; },
        setItem(k, v) { map.set(k, String(v)); },
        removeItem(k) { map.delete(k); },
        keys() { return Array.from(map.keys()); }
    };
}

function makeWorld(options) {
    options = options || {};
    const core = loadCore();
    const timers = makeTimers();
    const rows = new Map();
    const w = { timers, rows, posts: [], hints: [], confirms: 0, view: { text: '', shown: null, readOnly: false, model: null, closed: [], opened: [] } };
    w.row = (a) => rows.get(keyOf(a)) || { text: '', version: 0, exists: false };
    w.write = (a, text) => { const r = w.row(a); rows.set(keyOf(a), { text, version: r.version + 1, exists: true, by: 'Dana' }); return r.version + 1; };
    w.answerPost = (a, text, baseVersion) => {
        const r = w.row(a);
        if (baseVersion !== r.version) return { status: 409, body: { server: { text: r.text, version: r.version, updatedByName: 'Dana', updatedAt: 't' } } };
        if (r.text === text) return { status: 200, body: { noChange: true } };
        rows.set(keyOf(a), { text, version: r.version + 1, exists: true, by: 'me' });
        return { status: 200, body: { version: r.version + 1, savedAt: 't' } };
    };
    w.runtime = core.createRuntime({
        post(a, text, baseVersion) { w.posts.push({ key: keyOf(a), text, baseVersion }); return Promise.resolve(w.answerPost(a, text, baseVersion)); },
        fetchCell: async (a) => {
            const r = w.row(a);
            return { status: 200, body: { freeText: r.exists ? { text: r.text, version: r.version, updatedByName: 'Dana', updatedAt: 't' } : null, permissions: { canWriteFreeText: options.canWrite !== false } } };
        },
        fetchFragment: async (a) => ({ version: w.row(a).version, html: 'v', indicators: [] }),
        dom: { cells: () => [], applyTo() {}, applyIndicators() {} },
        getView: () => VIEW,
        refreshGrid() {}, refresh() {}, reload() {}, navigateTo() {},
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout,
        createAbort() { return { signal: { aborted: false }, abort() { this.signal.aborted = true; } }; }
    });
    w.api = {
        readCell: (a, o) => w.runtime.readCell(a, o),
        clearFailure: (a) => w.runtime.queue.clearFailure(a),
        setHooks: (h) => w.runtime.setHooks(h),
        failures: () => w.runtime.queue.failures(),
        isSaving: (a) => w.runtime.queue.isBusy(a)
    };
    w.storage = memoryStorage();
    w.drafts = options.drafts ? draftsCore().createDraftStore({ storage: w.storage, userId: 51, tabId: 'A', now: () => 1000 }) : null;
    const view = {
        open(a, state) { w.view.shown = a; w.view.text = state.text; w.view.readOnly = !!state.viewOnly; w.view.opened.push({ key: keyOf(a), retarget: !!state.retarget }); },
        close(reason, a) { w.view.shown = null; w.view.closed.push(reason + ':' + a.kind); },
        getText() { return w.view.text; },
        setText(t) { w.view.text = t; },
        setReadOnly(on) { w.view.readOnly = !!on; },
        render(model) { w.view.model = model; },
        next() { return null; },
        markFailed() {},
        renderTray() {},
        canAutoReopen() { return true; },
        hint(kind) { w.hints.push(kind); }
    };
    w.editor = editorCore().createEditor({
        api: () => w.api, guard: () => w.runtime.guard, drafts: () => w.drafts, view,
        confirmDiscard: async () => { w.confirms++; return true; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, draftDelayMs: 400
    });
    w.type = (text) => { w.view.text = text; w.editor.onInput(); };
    w.panel = () => (w.view.model && w.view.model.panel) || null;
    return w;
}

const ASK = (text) => ({ pendingText: text, pendingMode: 'ask' });

test('server says not writable + a pending suggestion: no editor opens, the read-only hint is shown, nothing is posted or drafted', async () => {
    const w = makeWorld({ canWrite: false, drafts: true });
    assert.equal(await w.editor.open(HEADER, ASK('Fire drill 10:00')), false, 'false = it did not open; the opener keeps the typed text');
    assert.deepEqual(w.hints, ['readOnly']);
    assert.deepEqual(w.view.opened, [], 'no (view-only) editor behind the hint');
    assert.deepEqual(w.posts, []);
    assert.equal(w.editor.isDirty(), false);
    assert.deepEqual(w.storage.keys(), [], 'no draft of the suggestion is written either');
});

test('the same for every pending mode (append, replace): the suggestion is never silently dropped', async () => {
    for (const pendingMode of ['append', 'replace', undefined]) {
        const w = makeWorld({ canWrite: false });
        w.write(HEADER, 'Exercise day');
        assert.equal(await w.editor.open(HEADER, { pendingText: 'more', pendingMode }), false, String(pendingMode));
        assert.deepEqual(w.hints, ['readOnly'], String(pendingMode));
        assert.equal(w.row(HEADER).text, 'Exercise day', 'the stored text is untouched');
    }
});

test('an explicit readOnly opener with a pending suggestion is refused the same way', async () => {
    const w = makeWorld();
    assert.equal(await w.editor.open(HEADER, { pendingText: 'x', pendingMode: 'ask', readOnly: true }), false);
    assert.deepEqual(w.hints, ['readOnly']);
});

test('without a pending suggestion a not-writable cell still opens view-only, with no hint (reading is unchanged)', async () => {
    const w = makeWorld({ canWrite: false });
    w.write(HEADER, 'Exercise day');
    assert.equal(await w.editor.open(HEADER, {}), true);
    assert.equal(w.view.readOnly, true);
    assert.equal(w.view.text, 'Exercise day');
    assert.deepEqual(w.hints, []);
});

test('a writable cell with a pending suggestion is unchanged (the ask flow opens the editor)', async () => {
    const w = makeWorld();
    assert.equal(await w.editor.open(HEADER, ASK('Fire drill 10:00')), true);
    assert.equal(w.view.text, 'Fire drill 10:00');
    assert.deepEqual(w.hints, []);
});
