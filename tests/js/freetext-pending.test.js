'use strict';
// SH-03: Quick Entry "Add day note" hands its typed text to the header Free Text editor as a PENDING addition
// (open(anchor, { pendingText, pendingMode: 'ask' })). The editor never auto-overwrites:
//   - an empty header: the text is prefilled (the editor is dirty; the user saves it);
//   - a header with text: the saved text and the suggested addition are shown SEPARATELY in a panel with
//     Append / Replace / Cancel, the textarea is read-only until the user chooses, and nothing is typed, saved or dropped
//     behind the user's back (Enter / Ctrl+Enter do not move on or close; the held-key repeat of Enter is ignored).
// The state machine runs against the REAL runtime of calendar-annotations.js over an in-memory server (the world is a trimmed
// copy of freetext-editor.test.js's); the view is a fake - the DOM wiring is browser code (phase B).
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

// ---- an empty header: prefilled -----------------------------------------------------------------------------------------

test('ask, empty header: the pending text is prefilled, the editor is dirty, there is no panel, nothing is posted', async () => {
    const w = makeWorld();
    assert.equal(await w.editor.open(HEADER, ASK('Fire drill 10:00')), true);
    assert.equal(w.view.text, 'Fire drill 10:00');
    assert.equal(w.editor.isDirty(), true);
    assert.equal(w.panel(), null);
    assert.equal(w.view.readOnly, false);
    assert.deepEqual(w.posts, []);
});

test('ask, empty header: Ctrl+Enter / commit saves the prefilled text as version 1', async () => {
    const w = makeWorld();
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    assert.equal(await w.editor.commit(), true);
    assert.deepEqual(w.posts, [{ key: keyOf(HEADER), text: 'Fire drill 10:00', baseVersion: 0 }]);
    assert.equal(w.row(HEADER).text, 'Fire drill 10:00');
    assert.deepEqual(w.view.closed, ['commit:header']);
});

test('ask, a header holding only spaces or line breaks counts as empty: prefilled, no panel', async () => {
    const w = makeWorld();
    w.write(HEADER, '  \n ');
    await w.editor.open(HEADER, ASK('new words'));
    assert.equal(w.view.text, 'new words');
    assert.equal(w.panel(), null);
});

// ---- a header with text: saved text and the suggestion side by side ---------------------------------------------------------

test('ask, header with text: the saved text is untouched, the suggestion is in a panel, the textarea is read-only, nothing is dirty or posted', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    const panel = w.panel();
    assert.equal(panel.type, 'pending');
    assert.equal(panel.text, 'Fire drill 10:00', 'the suggested addition');
    assert.equal(panel.stored.text, 'Exercise day', 'the saved text, shown separately');
    assert.equal(w.view.text, 'Exercise day', 'never auto-overwritten');
    assert.equal(w.view.readOnly, true, 'no typing until the user chooses');
    assert.equal(w.editor.isDirty(), false);
    assert.deepEqual(w.posts, []);
});

test('pending panel: Append keeps both (saved text first), the editor is dirty, the textarea is editable again, nothing is posted yet', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    assert.equal(w.editor.pendingAppend(), true);
    assert.equal(w.view.text, 'Exercise day\nFire drill 10:00');
    assert.equal(w.panel(), null);
    assert.equal(w.view.readOnly, false);
    assert.equal(w.editor.isDirty(), true);
    assert.deepEqual(w.posts, []);
    await w.editor.commit();
    assert.deepEqual(w.posts, [{ key: keyOf(HEADER), text: 'Exercise day\nFire drill 10:00', baseVersion: 1 }]);
});

test('pending panel: Replace puts the suggestion in place of the saved text; the user still has to save', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    assert.equal(w.editor.pendingReplace(), true);
    assert.equal(w.view.text, 'Fire drill 10:00');
    assert.equal(w.panel(), null);
    assert.equal(w.view.readOnly, false);
    assert.equal(w.editor.isDirty(), true);
    assert.deepEqual(w.posts, []);
    await w.editor.commit();
    assert.deepEqual(w.posts, [{ key: keyOf(HEADER), text: 'Fire drill 10:00', baseVersion: 1 }]);
    assert.equal(w.row(HEADER).text, 'Fire drill 10:00');
});

test('pending panel: Cancel (Escape) closes the editor, the saved text is untouched and nothing is posted or kept as a draft', async () => {
    const w = makeWorld({ drafts: true });
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    assert.equal(await w.editor.escape(), true);
    assert.deepEqual(w.view.closed, ['escape:header']);
    assert.deepEqual(w.posts, []);
    assert.equal(w.row(HEADER).text, 'Exercise day');
    assert.deepEqual(w.storage.keys(), [], 'the declined suggestion is not parked as a draft');
    assert.equal(w.confirms, 0, 'a clean editor needs no discard confirmation');
});

test('pending panel: no draft is written while the panel waits (the suggestion is not typed text)', async () => {
    const w = makeWorld({ drafts: true });
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    w.timers.advance(1000);
    assert.deepEqual(w.storage.keys(), []);
});

test('pending panel: Append and Replace need a pending panel; without one they do nothing', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, {});
    assert.equal(w.editor.pendingAppend(), false);
    assert.equal(w.editor.pendingReplace(), false);
    assert.equal(w.view.text, 'Exercise day');
});

test('pending panel: Enter / Shift+Enter (move) and Ctrl+Enter (commit) neither move on nor close - a choice is required', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Exercise day');
    w.view.next = () => null;
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    assert.equal(await w.editor.move('down'), false);
    assert.equal(await w.editor.commit(), false);
    assert.deepEqual(w.view.closed, [], 'still open');
    assert.equal(w.panel().type, 'pending', 'the suggestion is still there');
    assert.deepEqual(w.posts, []);
});

test('pending panel: the suggestion equal to the saved text (as the server compares) is nothing to ask - no panel, not dirty', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Fire drill 10:00');
    await w.editor.open(HEADER, ASK('Fire drill 10:00 \n'));
    assert.equal(w.panel(), null);
    assert.equal(w.view.text, 'Fire drill 10:00');
    assert.equal(w.editor.isDirty(), false);
});

test('pending panel: a read-only header (the caller cannot write it) shows no panel and no text is added', async () => {
    const w = makeWorld({ canWrite: false });
    w.write(HEADER, 'Exercise day');
    // FX-6 (SH-03 review M2): it used to open view-only and drop the suggestion without a word; now it says so (read-only hint) and answers
    // false, so Quick Entry keeps the typed text. See fx6-freetext-pending-readonly.test.js.
    assert.equal(await w.editor.open(HEADER, ASK('Fire drill 10:00')), false);
    assert.equal(w.panel(), null);
    assert.equal(w.view.text, '', 'no editor was opened over the saved text, and nothing was added to it');
    assert.equal(w.row(HEADER).text, 'Exercise day');
    assert.deepEqual(w.hints, ['readOnly']);
});

test('pending panel: a second suggestion for the open anchor replaces the first one in the panel (the newest wins), nothing is lost from the saved text', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, ASK('first'));
    await w.editor.open(HEADER, ASK('second'));
    assert.equal(w.panel().type, 'pending');
    assert.equal(w.panel().text, 'second');
    assert.equal(w.view.text, 'Exercise day');
    assert.equal(w.view.opened.length, 2);
    assert.equal(w.view.opened[1].retarget, true, 'the one editor, not a second one');
});

// ---- other states: the pending text never replaces what the user has ----------------------------------------------------------

test('ask while the editor holds typed text: the pending text is appended below it (no panel); nothing typed is lost', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, {});
    w.type('Exercise day, typed on');
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    assert.equal(w.view.text, 'Exercise day, typed on\nFire drill 10:00');
    assert.equal(w.panel(), null);
});

test('ask while a draft of this tab is offered (recovery panel): the draft stays offered, the pending text is added below the saved text - never in place of the draft', async () => {
    const w = makeWorld({ drafts: true });
    w.write(HEADER, 'v1');
    w.drafts.save(keyOf(HEADER), 'my draft', 1);
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    assert.equal(w.panel().type, 'recovery');
    assert.equal(w.panel().draft.text, 'my draft');
    assert.equal(w.view.text, 'v1\nFire drill 10:00');
    assert.equal(w.view.readOnly, false);
});

test('a change saved by someone else while the panel waits is not adopted underneath it; Append then saves into the conflict panel, never over their text', async () => {
    const w = makeWorld();
    w.write(HEADER, 'Exercise day');
    await w.editor.open(HEADER, ASK('Fire drill 10:00'));
    const version = w.write(HEADER, 'Changed by Dana');
    w.runtime.guard.inputsFor(keyOf(HEADER))[0].onRemoteChange(HEADER, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'Changed by Dana' });
    await settle();
    assert.equal(w.view.text, 'Exercise day', 'the saved text the user is choosing against stays on screen');
    assert.equal(w.panel().type, 'pending');
    w.editor.pendingAppend();
    await w.editor.commit();
    assert.equal(w.row(HEADER).text, 'Changed by Dana', 'their text was not overwritten');
    assert.equal(w.panel().type, 'conflict');
});

test('the pre-existing pendingMode values are unchanged: default appends silently, replace replaces silently', async () => {
    const w = makeWorld();
    w.write(HEADER, 'stored');
    await w.editor.open(HEADER, { pendingText: 'more' });
    assert.equal(w.view.text, 'stored\nmore');
    assert.equal(w.panel(), null);
    w.editor.escape();
    await w.editor.open(HEADER, { pendingText: 'instead', pendingMode: 'replace' });
    assert.equal(w.view.text, 'instead');
    assert.equal(w.panel(), null);
});

// ---- the key table: a held Enter never acts twice ----------------------------------------------------------------------------

const key = (k, extra) => Object.assign({ key: k, shiftKey: false, altKey: false, ctrlKey: false, metaKey: false, isComposing: false, repeat: false }, extra || {});

test('key table: the auto-repeat of Enter is ignored (it must not save and move on right after Enter opened the editor)', () => {
    const { keyAction } = editorCore();
    assert.deepEqual(keyAction(key('Enter', { repeat: true }), {}), { action: 'ignore' });
    assert.deepEqual(keyAction(key('Enter', { repeat: true, shiftKey: true }), {}), { action: 'ignore' });
    assert.deepEqual(keyAction(key('Enter', { repeat: true, ctrlKey: true }), {}), { action: 'ignore' });
    assert.deepEqual(keyAction(key('Enter', { repeat: true, metaKey: true }), {}), { action: 'ignore' });
});

test('key table: a first Enter is unchanged, Alt+Enter still repeats its newline, the full-screen editor keeps its native Enter, Tab and Escape repeat as before', () => {
    const { keyAction } = editorCore();
    assert.deepEqual(keyAction(key('Enter'), {}), { action: 'move', dir: 'down' });
    assert.deepEqual(keyAction(key('Enter', { ctrlKey: true }), {}), { action: 'commit' });
    assert.deepEqual(keyAction(key('Enter', { altKey: true, repeat: true }), {}), { action: 'newline' });
    assert.deepEqual(keyAction(key('Enter', { repeat: true }), { fullscreen: true }), { action: 'none' });
    assert.deepEqual(keyAction(key('Tab', { repeat: true }), {}), { action: 'move', dir: 'next' });
    assert.deepEqual(keyAction(key('Escape', { repeat: true }), {}), { action: 'escape' });
});

test('key table: an Enter that is part of an IME composition is the input method\'s, repeat or not', () => {
    const { keyAction } = editorCore();
    assert.deepEqual(keyAction(key('Enter', { repeat: true, isComposing: true }), {}), { action: 'none' });
});

// ---- the render signature changes with the suggestion --------------------------------------------------------------------------

test('renderSignatures: a pending panel and the text it carries are part of the panel signature (a new suggestion redraws it)', () => {
    const { renderSignatures } = editorCore();
    const base = { viewOnly: false, busy: false, tooLong: false, changedElsewhere: false, otherTab: false, rowGone: false, failure: null };
    const a = renderSignatures(Object.assign({}, base, { panel: { type: 'pending', text: 'one', stored: { text: 's' } } }));
    const b = renderSignatures(Object.assign({}, base, { panel: { type: 'pending', text: 'two', stored: { text: 's' } } }));
    const none = renderSignatures(Object.assign({}, base, { panel: null }));
    assert.notEqual(a.panel, b.panel);
    assert.notEqual(a.panel, none.panel);
});
