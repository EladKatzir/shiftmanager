'use strict';
// UI-03b: the editor's state machine (createEditor of calendar-freetext-editor.js) driven against the REAL runtime of
// calendar-annotations.js (save queue with openings, edit guard, patcher) over a small in-memory server with the real
// optimistic-concurrency rule. The view is a fake: the DOM wiring is browser code (phase B).
const test = require('node:test');
const assert = require('node:assert/strict');
const { loadCore, makeTimers, deferred, settle, jsPath } = require('./helpers');

const editorCore = () => require(jsPath('calendar-freetext-editor.js'));
const draftsCore = () => require(jsPath('calendar-annotation-drafts.js'));

const VIEW = { scopeKey: 'shifts:1:2:t5', calendarKey: 'shifts:1:2', tabId: 5, startDate: '2026-01-04', endDate: '2026-01-10', compact: false };
const anchor = (target, date) => ({ scope: VIEW.scopeKey, kind: 'slot', date: date || '2026-01-05', target });
const A = anchor(7), B = anchor(8), C = anchor(9);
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

/** Runtime + in-memory server (one row per anchor) + fake view + the editor under test. */
function makeWorld(options) {
    options = options || {};
    const core = loadCore();
    const timers = makeTimers();
    const rows = new Map();
    const w = {
        timers, rows, posts: [], cellReads: [], hints: [], marks: [], confirms: 0, confirmAnswer: true,
        canWrite: true, autoReopen: true, nextOf: {}, log: [],
        view: { text: '', shown: null, readOnly: false, model: null, closed: [], opened: [], tray: [] }
    };
    w.row = (a) => rows.get(keyOf(a)) || { text: '', version: 0, exists: false };
    w.write = (a, text, by) => {                       // another user saves
        const r = w.row(a);
        rows.set(keyOf(a), { text, version: r.version + 1, exists: true, by: by || 'Dana' });
        return r.version + 1;
    };
    w.answerPost = (a, text, baseVersion) => {
        const r = w.row(a);
        if (baseVersion !== r.version) {
            return { status: 409, body: { server: { text: r.text, version: r.version, updatedByName: r.by || 'Dana', updatedAt: 't' } } };
        }
        if (r.text === text) return { status: 200, body: { noChange: true } };
        rows.set(keyOf(a), { text, version: r.version + 1, exists: true, by: 'me' });
        return { status: 200, body: { version: r.version + 1, savedAt: 't' } };
    };
    w.post = async (a, text, baseVersion) => w.answerPost(a, text, baseVersion);
    w.fetchCell = async (a) => {
        const r = w.row(a);
        return {
            status: 200,
            body: {
                freeText: r.exists ? { text: r.text, version: r.version, updatedByName: r.by || 'Dana', updatedAt: 't' } : null,
                permissions: { canWriteFreeText: w.canWrite }
            }
        };
    };
    w.runtime = core.createRuntime({
        post(a, text, baseVersion, signal) { w.posts.push({ key: keyOf(a), text, baseVersion }); w.log.push('POST ' + a.target); return w.post(a, text, baseVersion, signal); },
        fetchCell(a, signal) { w.cellReads.push(keyOf(a)); w.log.push('GET ' + a.target); return w.fetchCell(a, signal); },
        fetchFragment: async (a) => ({ version: w.row(a).version, html: 'v', indicators: [] }),
        dom: { cells: () => [], applyTo() {}, applyIndicators() {} },
        getView: () => VIEW,
        refreshGrid() {}, refresh() {}, reload() {},
        navigateTo(url) { w.navigations.push(url); },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout,
        createAbort() { return { signal: { aborted: false }, abort() { this.signal.aborted = true; } }; }
    });
    w.navigations = [];
    w.api = {
        readCell: (a, o) => w.runtime.readCell(a, o),
        clearFailure: (a) => w.runtime.queue.clearFailure(a),
        setHooks: (h) => w.runtime.setHooks(h),
        failures: () => w.runtime.queue.failures(),
        isSaving: (a) => w.runtime.queue.isBusy(a)
    };
    const storage = options.storage || memoryStorage();
    w.storage = storage;
    w.now = 1000;
    w.drafts = options.noDrafts ? null : options.drafts ? options.drafts(storage)
        : draftsCore().createDraftStore({ storage, userId: 51, tabId: options.tabId || 'A', now: () => w.now });
    const view = {
        open(a, state) { w.view.shown = a; w.view.text = state.text; w.view.opened.push({ key: keyOf(a), text: state.text, viewOnly: !!state.viewOnly, retarget: !!state.retarget }); },
        close(reason, a) { w.view.shown = null; w.view.closed.push(reason + ':' + a.target); },
        getText() { return w.view.text; },
        setText(t) { w.view.text = t; },
        setReadOnly(on) { w.view.readOnly = on; },
        render(model) { w.view.model = model; },
        next(a, dir) { return w.nextOf[a.target + ':' + dir] || null; },
        markFailed(a, on) { w.marks.push((on ? '+' : '-') + a.target); },
        renderTray(entries) { w.view.tray = entries.map((e) => e.text); },
        canAutoReopen() { return w.autoReopen; },
        hint(kind) { w.hints.push(kind); }
    };
    w.editor = editorCore().createEditor({
        api: () => w.api, guard: () => w.runtime.guard, drafts: () => w.drafts, view,
        confirmDiscard: async () => { w.confirms++; return w.confirmAnswer; },
        setTimeout: timers.setTimeout, clearTimeout: timers.clearTimeout, draftDelayMs: 400
    });
    w.type = (text) => { w.view.text = text; w.editor.onInput(); };
    w.tick = async (ms) => { await settle(); timers.advance(ms || 0); await settle(); };
    return w;
}

// ---- open, type, save, close ------------------------------------------------------------------------------------------------

test('open: the editor shows the stored text read through GET Cell, registers with the guard and is clean', async () => {
    const w = makeWorld();
    w.write(A, 'stored');
    assert.equal(await w.editor.open(A), true);
    assert.equal(w.view.text, 'stored');
    assert.deepEqual(w.cellReads, [keyOf(A)]);
    assert.equal(w.editor.isOpen(), true);
    assert.equal(w.editor.isDirty(), false);
    assert.equal(w.runtime.guard.writersFor(keyOf(A)).length, 1);
    assert.equal(w.runtime.guard.shouldDeferRefresh(), false, 'a clean open editor never blocks live updates');
});

test('type + Tab: the save goes out through the opening BEFORE the next anchor is read; the editor moves on at once', async () => {
    const w = makeWorld();
    w.nextOf['7:next'] = B;
    await w.editor.open(A);
    w.type('Dana until 12:00; Avi afterward');
    assert.equal(w.editor.isDirty(), true);
    const moved = w.editor.move('next');
    assert.equal(w.runtime.guard.writersFor(keyOf(A)).length, 0, 'unregistered in the same tick');
    assert.equal(await moved, true);
    await w.tick();
    assert.equal(w.row(A).text, 'Dana until 12:00; Avi afterward');
    assert.equal(keyOf(w.editor.anchor()), keyOf(B));
    assert.equal(w.view.text, '');
    assert.deepEqual(w.log.filter((l) => !l.startsWith('GET 7')), ['POST 7', 'GET 8'], 'save first, then the read of the next anchor');
    assert.deepEqual(w.view.tray, [], 'no stale opening');
    assert.equal(await w.runtime.guard.saveAll(), true);
});

test('Enter at the column end: saved, the editor closes, nothing is left open', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('last row');
    assert.equal(await w.editor.move('down'), false);
    await w.tick();
    assert.equal(w.editor.isOpen(), false);
    assert.deepEqual(w.view.closed, ['end:7']);
    assert.equal(w.row(A).text, 'last row');
});

test('a clean editor that moves on sends nothing', async () => {
    const w = makeWorld();
    w.nextOf['7:next'] = B;
    w.write(A, 'stored');
    await w.editor.open(A);
    await w.editor.move('next');
    await w.tick();
    assert.equal(w.posts.length, 0);
});

test('Enter, then Shift+Enter back onto an anchor whose save is still in flight, and typing: no 409, never "changed elsewhere"', async () => {
    const w = makeWorld();
    w.nextOf['7:down'] = B;
    w.nextOf['8:up'] = A;
    const gate = deferred();
    let held = true;
    w.post = async (a, text, base) => { if (held && a.target === 7) await gate.promise; return w.answerPost(a, text, base); };
    await w.editor.open(A);
    w.type('first');
    const toB = w.editor.move('down');
    await settle();
    const back = w.editor.move('up');                 // A's save is still out: readCell waits for it
    await settle();
    assert.equal(w.editor.isOpen(), false, 'no editor on A before its own save is known');
    // the server publishes the event before it answers: the tab's own echo
    w.runtime.patcher.onAnnotationChanged({ scopeKey: VIEW.scopeKey, calendarKey: VIEW.calendarKey, tabId: 5, anchorKind: 'slot', date: A.date, targetId: 7, kind: 'freeText', version: 1, changeType: 'updated' });
    held = false; gate.resolve();
    await toB; await back; await w.tick();
    assert.equal(keyOf(w.editor.anchor()), keyOf(A));
    assert.equal(w.view.text, 'first', 'opened on its own saved text');
    w.type('first, second');
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.row(A).text, 'first, second');
    assert.equal(w.view.model.changedElsewhere, false);
    assert.equal(w.posts.filter((p) => p.key === keyOf(A)).length, 2);
    assert.equal(w.view.model.panel, null);
});

test('two saves queued on one anchor never conflict with each other', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('one');
    const first = w.editor.saveIfDirty();
    w.type('one two');
    const second = w.editor.saveIfDirty();
    assert.equal(await first, true);
    assert.equal(await second, true);
    assert.equal(w.row(A).text, 'one two');
    assert.equal(w.row(A).version, 2);
    assert.equal(w.editor.isDirty(), false);
});

test('opening the anchor that is already open (a mirrored cell) moves the ONE editor: no second read, same text', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('typing');
    assert.equal(await w.editor.open(Object.assign({ cell: 'mirror' }, A)), true);
    assert.equal(w.cellReads.length, 1);
    assert.equal(w.view.text, 'typing');
    assert.equal(w.view.opened[1].retarget, true);
    assert.equal(w.runtime.guard.writersFor(keyOf(A)).length, 1);
});

test('two opens in a row: only the last one shows an editor', async () => {
    const w = makeWorld();
    const first = w.editor.open(A);
    const second = w.editor.open(B);
    assert.equal(await first, false);
    assert.equal(await second, true);
    assert.equal(keyOf(w.editor.anchor()), keyOf(B));
    assert.equal(w.view.opened.length, 1);
});

test('pendingText: appended to the stored text, or replacing it; the editor is dirty', async () => {
    const w = makeWorld();
    w.write(A, 'stored');
    await w.editor.open(A, { pendingText: 'more' });
    assert.equal(w.view.text, 'stored\nmore');
    assert.equal(w.editor.isDirty(), true);
    w.editor.escape();
    await w.editor.open(A, { pendingText: 'instead', pendingMode: 'replace' });
    assert.equal(w.view.text, 'instead');
});

// ---- read-only, refused ---------------------------------------------------------------------------------------------------------

test('a cell the user cannot write opens as a read-only view: not registered, never saved', async () => {
    const w = makeWorld();
    w.write(A, 'stored');
    w.canWrite = false;
    assert.equal(await w.editor.open(A), true);
    assert.equal(w.view.opened[0].viewOnly, true);
    assert.equal(w.runtime.guard.inputs().length, 0);
    w.view.text = 'tampered';
    assert.equal(w.editor.isDirty(), false);
    assert.equal(await w.editor.saveIfDirty(), true);
    w.editor.close();
    await w.tick();
    assert.equal(w.posts.length, 0);
});

test('an anchor held by another Free Text writer is not opened: no editor, no opening dereferenced', async () => {
    const w = makeWorld();
    const other = { name: 'other', anchor: () => A, isDirty: () => false, saveIfDirty: async () => true };
    w.runtime.guard.register(other);
    assert.equal(await w.editor.open(A), false);
    assert.equal(w.editor.isOpen(), false);
    assert.deepEqual(w.hints, ['busy']);
    assert.equal(w.view.opened.length, 0);
});

test('a cell that cannot be read is not opened', async () => {
    const w = makeWorld();
    w.fetchCell = async () => ({ status: 500, body: null });
    assert.equal(await w.editor.open(A), false);
    assert.equal(w.editor.isOpen(), false);
    assert.deepEqual(w.hints, ['cannotOpen']);
});

// ---- conflicts ------------------------------------------------------------------------------------------------------------------

async function conflicted() {
    const w = makeWorld();
    w.write(A, 'base');
    await w.editor.open(A);
    w.type('mine');
    w.write(A, 'theirs', 'Avi');
    assert.equal(await w.editor.saveIfDirty(), false);
    return w;
}

test('a stale save ends in the conflict panel with both texts; the text stays and the editor is "unsaved"', async () => {
    const w = await conflicted();
    const panel = w.view.model.panel;
    assert.equal(panel.type, 'conflict');
    assert.equal(panel.server.text, 'theirs');
    assert.equal(panel.server.updatedByName, 'Avi');
    assert.equal(w.view.text, 'mine');
    assert.equal(w.view.model.unsaved, true);
    assert.equal(w.row(A).text, 'theirs', 'nothing was overwritten');
    assert.equal(await w.runtime.guard.saveAll(), false, 'navigation stays blocked');
    assert.equal(w.editor.outside(), false, 'a press outside does not close an editor with an unresolved conflict');
    assert.equal(w.editor.isOpen(), true);
});

test('Keep mine overwrites the version the user was shown', async () => {
    const w = await conflicted();
    assert.equal(await w.editor.keepMine(), true);
    assert.equal(w.row(A).text, 'mine');
    assert.equal(w.view.model.panel, null);
    assert.equal(w.editor.isDirty(), false);
    assert.equal(await w.runtime.guard.saveAll(), true);
});

test('Keep mine never overwrites a text stored AFTER the one shown: a new conflict with the newer text', async () => {
    const w = await conflicted();
    w.write(A, 'even newer', 'Noa');
    assert.equal(await w.editor.keepMine(), false);
    assert.equal(w.row(A).text, 'even newer');
    assert.equal(w.view.model.panel.server.text, 'even newer');
    assert.equal(w.view.text, 'mine');
});

test('Use theirs: the failure is cleared first, the stored text is taken, the editor is clean', async () => {
    const w = await conflicted();
    assert.equal(await w.editor.useTheirs(), true);
    assert.equal(w.view.text, 'theirs');
    assert.equal(w.editor.isDirty(), false);
    assert.equal(w.view.model.panel, null);
    assert.equal(w.runtime.queue.failureOf(A), null);
    assert.equal(await w.runtime.guard.saveAll(), true);
    assert.equal(w.posts.length, 1, 'nothing more was sent');
    w.type('theirs, and more');
    assert.equal(await w.editor.saveIfDirty(), true, 'the adopted base is the stored version');
    assert.equal(w.row(A).text, 'theirs, and more');
});

test('Edit merged: both texts in the textarea; saving it is not a conflict with the version the user saw', async () => {
    const w = await conflicted();
    assert.equal(w.editor.editMerged(), true);
    assert.equal(w.view.text, 'mine\ntheirs');
    assert.equal(w.view.model.panel, null);
    assert.equal(w.editor.isDirty(), true);
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.row(A).text, 'mine\ntheirs');
});

test('the conflict panel does nothing while its opening has a save in flight', async () => {
    const w = await conflicted();
    const gate = deferred();
    w.post = async (a, text, base) => { await gate.promise; return w.answerPost(a, text, base); };
    const keep = w.editor.keepMine();
    assert.equal(w.view.model.saving, true);
    assert.equal(await w.editor.keepMine(), false);
    assert.equal(await w.editor.useTheirs(), false);
    assert.equal(w.editor.editMerged(), false);
    gate.resolve();
    assert.equal(await keep, true);
    assert.equal(w.row(A).text, 'mine');
});

test('Use theirs when the opening cannot adopt: the cell is read again and the textarea is read-only meanwhile', async () => {
    const w = await conflicted();
    w.write(A, 'newest', 'Noa');
    const shown = w.view.model.panel.server;
    w.view.model.panel.opening.adopt = () => false;            // e.g. a version older than the opening's
    const gate = deferred();
    const read = w.fetchCell;
    w.fetchCell = async (a) => { await gate.promise; return read(a); };
    const done = w.editor.useTheirs();
    assert.equal(w.view.readOnly, true);
    assert.equal(w.editor.isBusy(), true);
    assert.equal(await w.editor.open(B), false, 'no other anchor is opened while the re-read is out');
    gate.resolve();
    assert.equal(await done, true);
    assert.equal(w.view.readOnly, false);
    assert.equal(w.view.text, 'newest');
    assert.equal(w.editor.isDirty(), false);
    assert.equal(shown.text, 'theirs');
    assert.equal(w.runtime.queue.failureOf(A), null, 'clearFailure came first: the discarded text does not come back');
});

test('someone else saves under a dirty editor: a notice, nothing changes; the notice goes when a save resolves ok', async () => {
    const w = makeWorld();
    w.write(A, 'base');
    await w.editor.open(A);
    w.type('same text');
    w.runtime.guard.inputsFor(keyOf(A))[0].onRemoteChange(A, { state: 'changedElsewhere', kind: 'freeText', dirty: true });
    assert.equal(w.view.model.changedElsewhere, true);
    assert.equal(w.view.text, 'same text');
    w.write(A, 'same text', 'Avi');                             // the other user stored exactly this text
    assert.equal(await w.editor.saveIfDirty(), true, 'a 409 on identical text is not a failure');
    assert.equal(w.view.model.changedElsewhere, false);
});

test('someone else saves under a CLEAN editor: version and text are adopted together', async () => {
    const w = makeWorld();
    w.write(A, 'base');
    await w.editor.open(A);
    const version = w.write(A, 'theirs', 'Avi');
    w.runtime.guard.inputsFor(keyOf(A))[0].onRemoteChange(A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'theirs' });
    assert.equal(w.view.text, 'theirs');
    assert.equal(w.editor.isDirty(), false);
    w.type('theirs + mine');
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.row(A).text, 'theirs + mine');
});

test('a refresh never replaces a dirty text, and a note event leaves the text alone', async () => {
    const w = makeWorld();
    w.write(A, 'base');
    await w.editor.open(A);
    w.type('typing');
    const input = w.runtime.guard.inputsFor(keyOf(A))[0];
    input.onRemoteChange(A, { state: 'refresh', kind: 'freeText', version: 5, text: 'theirs' });
    input.onRemoteChange(A, { state: 'refresh', kind: 'note', dirty: true });
    assert.equal(w.view.text, 'typing');
});

// ---- failed saves ---------------------------------------------------------------------------------------------------------------

test('a failing save keeps the text in the editor, marks it unsaved and blocks navigation; a retry stores it', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('keep me');
    w.post = async () => ({ status: 500, body: null });
    assert.equal(await w.runtime.guard.navigate('/elsewhere'), false);
    assert.deepEqual(w.navigations, []);
    assert.equal(w.view.text, 'keep me');
    assert.equal(w.view.model.failure, 'unknown');
    assert.equal(w.view.model.unsaved, true);
    assert.equal(w.editor.isDirty(), true);
    assert.equal(w.editor.outside(), false, 'sticky while unresolved');
    w.post = async (a, text, base) => w.answerPost(a, text, base);
    assert.equal(await w.editor.retry(), true);
    assert.equal(w.row(A).text, 'keep me');
    assert.equal(w.view.model.failure, null);
    assert.equal(await w.runtime.guard.navigate('/elsewhere'), true);
    assert.deepEqual(w.navigations, ['/elsewhere']);
});

test('NT-57: a 404 (calendar no longer viewable, or the switch turned off) keeps the text with "switched off - copy your text"', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('do not lose me');
    w.post = async () => ({ status: 404, body: null });
    assert.equal(await w.editor.saveIfDirty(), false);
    assert.equal(w.view.model.failure, 'switchedOff');
    assert.equal(w.view.text, 'do not lose me');
    assert.equal(w.editor.isOpen(), true);
    await w.editor.move('down');
    assert.equal(w.editor.isOpen(), true, 'Enter saves in place and the editor stays while the failure stands');
    assert.equal(w.view.text, 'do not lose me');
});

test('403 mid-session and a 400 keep the text with their own notices', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('text');
    w.post = async () => ({ status: 403, body: null });
    await w.editor.saveIfDirty();
    assert.equal(w.view.model.failure, 'forbidden');
    w.post = async () => ({ status: 400, body: { error: 'INVALID_ANCHOR', message: 'no' } });
    await w.editor.retry();
    assert.equal(w.view.model.failure, 'invalid');
    assert.equal(w.view.text, 'text');
});

test('a save that fails AFTER the editor moved on: the next anchor\'s text is untouched, the failed anchor is marked and reopened later with its text', async () => {
    const w = makeWorld();
    w.nextOf['7:next'] = B;
    const gate = deferred();
    w.post = async (a, text, base) => { if (a.target === 7) { await gate.promise; return { status: 500, body: null }; } return w.answerPost(a, text, base); };
    await w.editor.open(A);
    w.type('text of A');
    await w.editor.move('next');
    w.type('text of B');
    gate.resolve();
    await w.tick();
    assert.deepEqual(w.marks, ['+7']);
    assert.equal(keyOf(w.editor.anchor()), keyOf(B), 'the editor stays where the user types');
    assert.equal(w.view.text, 'text of B');
    assert.equal(await w.runtime.guard.saveAll(), false, 'B saved, A still failed');
    assert.equal(w.row(B).text, 'text of B');
    w.editor.outside();                                        // B is clean now: it closes
    await w.tick();
    assert.equal(keyOf(w.editor.anchor()), keyOf(A), 'the failed anchor reopens');
    assert.equal(w.view.text, 'text of A');
    assert.equal(w.editor.isDirty(), true, 'reopened from a failed save = dirty');
    assert.equal(w.view.model.failure, 'unknown');
});

test('an editor reopened after a failed save never discards on Escape without a confirmation', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('precious');
    w.post = async () => ({ status: 500, body: null });
    await w.editor.saveIfDirty();
    w.confirmAnswer = false;
    assert.equal(await w.editor.escape(), false);
    assert.equal(w.confirms, 1);
    assert.equal(w.view.text, 'precious');
    assert.equal(w.editor.isOpen(), true);
    w.confirmAnswer = true;
    assert.equal(await w.editor.escape(), true);
    assert.equal(w.editor.isOpen(), false);
    assert.equal(w.runtime.queue.failureOf(A), null, 'the discarded text does not come back as unsaved');
    assert.equal(await w.runtime.guard.saveAll(), true);
    assert.deepEqual(w.marks, ['+7', '-7']);
});

test('the failed anchor is not reopened over a dialog or another field; activating it later opens it with its text', async () => {
    const w = makeWorld();
    w.autoReopen = false;
    await w.editor.open(A);
    w.type('text of A');
    w.post = async () => ({ status: 503, body: null });
    w.editor.close();
    await w.tick();
    assert.equal(w.editor.isOpen(), false);
    assert.deepEqual(w.marks, ['+7']);
    assert.equal(await w.editor.open(A), true);
    assert.equal(w.view.text, 'text of A');
    assert.equal(w.editor.isDirty(), true);
});

test('Escape on a plain dirty editor discards the changes without a question and sends nothing', async () => {
    const w = makeWorld();
    w.write(A, 'stored');
    await w.editor.open(A);
    w.type('changed my mind');
    assert.equal(await w.editor.escape(), true);
    await w.tick();
    assert.equal(w.confirms, 0);
    assert.equal(w.posts.length, 0);
    assert.equal(w.row(A).text, 'stored');
    assert.deepEqual(w.view.closed, ['escape:7']);
});

test('a press outside saves and closes', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('autosaved');
    assert.equal(w.editor.outside(), true);
    assert.equal(w.editor.isOpen(), false);
    await w.tick();
    assert.equal(w.row(A).text, 'autosaved');
    assert.deepEqual(w.view.closed, ['outside:7']);
});

test('a text over the limit is not sent; the editor says so and stays', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('x'.repeat(1001));
    assert.equal(await w.editor.saveIfDirty(), false);
    assert.equal(w.posts.length, 0);
    assert.equal(w.view.model.tooLong, true);
    await w.editor.move('next');
    assert.equal(w.editor.isOpen(), true);
});

test('Ctrl+Enter / Save: closes only when the save is stored', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('text');
    w.post = async () => ({ status: 500, body: null });
    assert.equal(await w.editor.commit(), false);
    assert.equal(w.editor.isOpen(), true);
    w.post = async (a, text, base) => w.answerPost(a, text, base);
    assert.equal(await w.editor.commit(), true);
    assert.equal(w.editor.isOpen(), false);
    assert.equal(w.row(A).text, 'text');
});

// ---- NT-18 ----------------------------------------------------------------------------------------------------------------------

test('NT-18: what the mode switch awaits (guard.saveAll) saves a dirty editor through the queue; a failing save answers false and keeps the text', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('before the switch');
    assert.equal(await w.runtime.guard.saveAll(), true);
    assert.equal(w.row(A).text, 'before the switch');
    w.type('second');
    w.post = async () => ({ status: 500, body: null });
    assert.equal(await w.runtime.guard.saveAll(), false);
    assert.equal(w.view.text, 'second');
    assert.equal(w.editor.isOpen(), true);
});

// ---- the tray of 'staleOpening' texts ------------------------------------------------------------------------------------------------

test('a save through a superseded opening: the text goes to the tray, the editor closes, nothing is sent', async () => {
    const w = makeWorld();
    w.write(A, 'stored');
    await w.editor.open(A);
    w.type('typed before');
    w.runtime.guard.unregister(w.runtime.guard.inputsFor(keyOf(A))[0]);   // a broken module took the anchor ...
    await w.runtime.readCell(A);                                          // ... and read it: the editor's opening is stale
    assert.equal(await w.editor.saveIfDirty(), false);
    await w.tick();
    assert.deepEqual(w.view.tray, ['typed before']);
    assert.equal(w.posts.length, 0);
    assert.equal(w.editor.isOpen(), false);
    assert.equal(w.row(A).text, 'stored');
});

async function withTray() {
    const w = makeWorld();
    w.write(A, 'stored');
    await w.editor.open(A);
    w.type('typed before');
    w.runtime.guard.unregister(w.runtime.guard.inputsFor(keyOf(A))[0]);
    await w.runtime.readCell(A);
    await w.editor.saveIfDirty();
    await w.tick();
    return w;
}

test('the tray blocks mode switch and navigation and arms the unload warning while it holds text', async () => {
    const w = await withTray();
    assert.equal(w.runtime.guard.hasUnsavedWork(), true);
    assert.equal(await w.runtime.guard.saveAll(), false);
    assert.ok(w.hints.includes('trayBlocks'));
    assert.equal(await w.runtime.guard.navigate('/elsewhere'), false);
    assert.equal(w.editor.hasWork(), true);
});

test('the tray keeps its text after the anchor is saved again (the runtime drops its own copy then)', async () => {
    const w = await withTray();
    await w.editor.open(A);
    assert.equal(w.view.text, 'stored', 'a stale text is never loaded into an editor behind the user\'s back');
    assert.equal(w.editor.isDirty(), false);
    w.type('a newer save');
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.runtime.queue.failureOf(A), null);
    assert.deepEqual(w.view.tray, ['typed before']);
    assert.equal(await w.runtime.guard.saveAll(), false, 'still blocked: the tray holds text');
});

test('restoring a tray text shows it beside what is stored NOW; it is saved only after the user\'s choice', async () => {
    const w = await withTray();
    w.write(A, 'someone newer', 'Avi');
    const id = w.editor.tray()[0].id;
    assert.equal(await w.editor.restoreTray(id), true);
    const panel = w.view.model.panel;
    assert.equal(panel.type, 'tray');
    assert.equal(panel.text, 'typed before');
    assert.equal(panel.stored.text, 'someone newer');
    assert.equal(w.view.text, 'someone newer', 'not applied yet');
    assert.equal(w.posts.length, 0);
    assert.equal(w.editor.useTray(), true);
    assert.equal(w.view.text, 'typed before');
    assert.equal(w.editor.isDirty(), true);
    assert.deepEqual(w.view.tray, []);
    assert.equal(w.posts.length, 0, 'still nothing sent');
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.row(A).text, 'typed before');
    assert.equal(await w.runtime.guard.saveAll(), true);
    assert.equal(w.runtime.guard.hasUnsavedWork(), false, 'nothing is left unsaved');
});

test('a restored tray text that the user then drops needs a confirmation; discarding a tray entry empties the tray', async () => {
    const w = await withTray();
    const id = w.editor.tray()[0].id;
    await w.editor.restoreTray(id);
    w.editor.useTray();
    w.confirmAnswer = false;
    assert.equal(await w.editor.escape(), false);
    assert.equal(w.confirms, 1);
    assert.equal(w.view.text, 'typed before');

    const v = await withTray();
    assert.equal(v.editor.discardTray(v.editor.tray()[0].id), true);
    assert.deepEqual(v.view.tray, []);
    assert.equal(await v.runtime.guard.saveAll(), true);
});

test("a 'staleOpening' hand-back that arrives while the editor is open on that anchor again still goes to the tray", async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.runtime.queue.handBack(A, 'late text', 0, 'staleOpening');     // what a save through a superseded opening does
    await w.tick();
    assert.deepEqual(w.view.tray, ['late text']);
    assert.equal(w.editor.isOpen(), true);
    assert.equal(w.runtime.queue.failureOf(A), null, 'the tray owns the text; the runtime copy is not left to be dropped by the next save');
    assert.equal(await w.runtime.guard.saveAll(), false, 'and the tray blocks');
});

// ---- draft recovery ----------------------------------------------------------------------------------------------------------------

test('what is typed is written to the draft store (debounced) and removed once it is saved', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('draft text');
    assert.equal(w.storage.keys().length, 0, 'debounced');
    w.timers.advance(400);
    const stored = JSON.parse(w.storage.getItem('sm.annot.draft.v1:51:' + keyOf(A) + ':A'));
    assert.deepEqual(stored, { text: 'draft text', baseVersion: 0, savedAt: 1000 });
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.storage.keys().length, 0);
});

test('a text typed and left by closing the tab is offered on the next open, beside the stored text; using it makes the editor dirty', async () => {
    const storage = memoryStorage();
    const first = makeWorld({ storage, tabId: 'A' });
    first.write(A, 'stored');
    await first.editor.open(A);
    first.type('typed, then the tab was closed');
    first.timers.advance(400);

    const second = makeWorld({ storage, tabId: 'B' });
    second.write(A, 'stored');
    await second.editor.open(A);
    const panel = second.view.model.panel;
    assert.equal(panel.type, 'recovery');
    assert.equal(panel.draft.text, 'typed, then the tab was closed');
    assert.equal(panel.stored.text, 'stored');
    assert.equal(second.view.text, 'stored', 'never applied by itself');
    assert.equal(second.editor.useRecovery(), true);
    assert.equal(second.view.text, 'typed, then the tab was closed');
    assert.equal(second.editor.isDirty(), true);
    assert.deepEqual(storage.keys(), ['sm.annot.draft.v1:51:' + keyOf(A) + ':B'], 'the draft now belongs to this tab');
    assert.equal(await second.editor.saveIfDirty(), true);
    assert.equal(storage.keys().length, 0);
});

test('a draft written on an older version is offered and flagged as older; discarding it removes it', async () => {
    const storage = memoryStorage();
    const first = makeWorld({ storage, tabId: 'A' });
    first.write(A, 'v1');
    await first.editor.open(A);
    first.type('my draft on v1');
    first.timers.advance(400);

    const second = makeWorld({ storage, tabId: 'B' });
    second.write(A, 'v1'); second.write(A, 'v2', 'Avi');
    await second.editor.open(A);
    assert.equal(second.view.model.panel.older, true);
    assert.equal(second.view.model.panel.stored.text, 'v2');
    assert.equal(second.editor.discardRecovery(), true);
    assert.equal(storage.keys().length, 0);
    assert.equal(second.view.model.panel, null);
});

test('a draft equal to the stored text is nothing to offer', async () => {
    const storage = memoryStorage();
    const w = makeWorld({ storage });
    w.write(A, 'same');
    w.drafts.save(keyOf(A), 'same', 0);
    await w.editor.open(A);
    assert.equal(w.view.model.panel, null);
    assert.equal(storage.keys().length, 0);
});

test('a dirty editor that closes keeps its draft until the save is stored; a failed save keeps it', async () => {
    const w = makeWorld();
    w.autoReopen = false;
    await w.editor.open(A);
    w.type('text');
    w.post = async () => ({ status: 500, body: null });
    w.editor.close();
    assert.equal(w.storage.keys().length, 1, 'written at close, before the save is known');
    await w.tick();
    assert.equal(w.storage.keys().length, 1, 'the save failed: the draft stays');

    const ok = makeWorld();
    await ok.editor.open(A);
    ok.type('text');
    ok.editor.close();
    await ok.tick();
    assert.equal(ok.storage.keys().length, 0, 'stored: the draft goes');
});

test('"being edited in another tab" is shown only for the anchor that is open', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.editor.setOtherTab(keyOf(B), true);
    assert.equal(w.view.model.otherTab, false);
    w.editor.setOtherTab(keyOf(A), true);
    assert.equal(w.view.model.otherTab, true);
    w.editor.setOtherTab(keyOf(A), false);
    assert.equal(w.view.model.otherTab, false);
});

test('the editor works without a draft store', async () => {
    const w = makeWorld({ noDrafts: true });
    await w.editor.open(A);
    w.type('text');
    w.timers.advance(400);
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.row(A).text, 'text');
});

test('a row removed by a refresh: the editor says so and still saves', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('text');
    w.editor.setRowGone(true);
    assert.equal(w.view.model.rowGone, true);
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.row(A).text, 'text');
});

test('IME composition counts as "do not refresh" for the guard', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    assert.equal(w.runtime.guard.shouldDeferRefresh(), false);
    w.editor.setComposing(true);
    assert.equal(w.runtime.guard.shouldDeferRefresh(), true);
    w.editor.setComposing(false);
    assert.equal(w.runtime.guard.shouldDeferRefresh(), false);
    assert.ok(C);
});

// ---- an unresolved editor is not left behind ---------------------------------------------------------------------------------------

test('an editor with a failed save is not left for another anchor: the user resolves it first', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('unsaved');
    w.post = async () => ({ status: 500, body: null });
    await w.editor.saveIfDirty();
    assert.equal(await w.editor.open(B), false);
    assert.deepEqual(w.hints, ['resolveFirst']);
    assert.equal(keyOf(w.editor.anchor()), keyOf(A));
    assert.equal(w.view.text, 'unsaved');
    assert.equal(w.posts.length, 1, 'nothing was re-sent behind the user\'s back');
});

test('an editor with an open conflict is not left for another anchor', async () => {
    const w = await conflicted();
    assert.equal(await w.editor.open(B), false);
    assert.equal(w.view.model.panel.type, 'conflict');
    assert.equal(w.posts.length, 1);
});

test('a press outside does not send a text over the limit: the editor stays and says so', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('x'.repeat(1001));
    assert.equal(w.editor.outside(), false);
    assert.equal(w.editor.isOpen(), true);
    assert.equal(w.view.model.tooLong, true);
    assert.equal(await w.editor.open(B), false);
    await w.tick();
    assert.equal(w.posts.length, 0);
});

test('the draft is written at once when the page is being left (no debounce)', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('typed, then the page was hidden');
    assert.equal(w.storage.keys().length, 0);
    w.editor.flushDraft();
    assert.equal(JSON.parse(w.storage.getItem(w.storage.keys()[0])).text, 'typed, then the page was hidden');
    w.timers.advance(400);
    assert.equal(w.storage.keys().length, 1);
});

// ==== fix round 1 ====================================================================================================================

const remote = (w, a, state) => w.runtime.guard.inputsFor(keyOf(a))[0].onRemoteChange(a, state);

test('L-I1 a text stored by someone else while the RECOVERY panel is open is not adopted: "Use draft" then ends in a conflict, never an overwrite', async () => {
    const storage = memoryStorage();
    const first = makeWorld({ storage, tabId: 'A' });
    first.write(A, 'v1');
    await first.editor.open(A);
    first.type('my draft');
    first.timers.advance(400);

    const w = makeWorld({ storage, tabId: 'B' });
    w.write(A, 'v1');
    await w.editor.open(A);
    assert.equal(w.view.model.panel.type, 'recovery');
    const version = w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2 by Avi' });
    assert.equal(w.view.text, 'v1', 'not adopted behind the panel');
    assert.equal(w.view.model.changedElsewhere, true);
    assert.equal(w.view.model.panel.type, 'recovery');

    w.editor.useRecovery();
    assert.equal(await w.editor.saveIfDirty(), false);
    assert.equal(w.row(A).text, 'v2 by Avi', 'nothing was overwritten');
    assert.equal(w.view.model.panel.type, 'conflict');
    assert.equal(w.view.model.panel.server.text, 'v2 by Avi');
    assert.equal(w.view.text, 'my draft');
});

test('L-I1 a text stored by someone else while the TRAY panel is open is not adopted: "Use this text" then ends in a conflict', async () => {
    const w = await withTray();
    await w.editor.restoreTray(w.editor.tray()[0].id);
    assert.equal(w.view.model.panel.type, 'tray');
    const version = w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2 by Avi' });
    assert.equal(w.view.text, 'stored');
    assert.equal(w.view.model.changedElsewhere, true);

    w.editor.useTray();
    assert.equal(await w.editor.saveIfDirty(), false);
    assert.equal(w.row(A).text, 'v2 by Avi');
    assert.equal(w.view.model.panel.type, 'conflict');
    assert.equal(w.view.text, 'typed before');
});

test('L-I1 without a panel a clean editor still adopts the refresh (nothing else changed)', async () => {
    const w = makeWorld();
    w.write(A, 'v1');
    await w.editor.open(A);
    const version = w.write(A, 'v2', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2' });
    assert.equal(w.view.text, 'v2');
    assert.equal(w.view.model.changedElsewhere, false);
});

test('L-I2 (limit 5) a CLEAN editor told "changed elsewhere" (its read failed) shows the notice, keeps its base, and the next save is a conflict', async () => {
    const w = makeWorld();
    w.write(A, 'base');
    await w.editor.open(A);
    w.write(A, 'theirs', 'Avi');
    remote(w, A, { state: 'changedElsewhere', kind: 'freeText', dirty: false });
    assert.equal(w.view.model.changedElsewhere, true, 'the notice is shown although nothing is typed');
    assert.equal(w.view.text, 'base');
    assert.equal(w.editor.isDirty(), false);
    w.type('base, and mine');
    assert.equal(await w.editor.saveIfDirty(), false);
    assert.equal(w.view.model.panel.type, 'conflict');
    assert.equal(w.view.model.panel.server.text, 'theirs');
    assert.equal(w.row(A).text, 'theirs');
});

test('mutant C8: an editor opened on an unsaved text stays unsaved even when the user types the stored text back — only a save or a discard ends it', async () => {
    // (The runtime drops a hand-back whose text is exactly what is stored, so "reopened text equals stored text" cannot
    // arrive from readCell; what forcedDirty protects is the state after the reopen.)
    const w = makeWorld();
    w.autoReopen = false;
    w.write(A, 'base');
    await w.editor.open(A);
    w.type('my words');
    w.post = async () => ({ status: 403, body: null });
    w.editor.close();
    await w.tick();
    w.post = async (a, text, base) => w.answerPost(a, text, base);
    assert.equal(await w.editor.open(A), true);
    assert.equal(w.view.text, 'my words');
    w.type('base');                                             // exactly what is stored
    assert.equal(w.editor.isDirty(), true, 'it came back from a failed save: unsaved until the user saves or discards it');
    assert.equal(w.view.model.unsaved, true);
    assert.equal(await w.runtime.guard.saveAll(), true, 'saving it resolves it (the server answers "no change")');
    assert.equal(w.runtime.queue.failureOf(A), null);
    assert.equal(w.editor.isDirty(), false);
    assert.equal(w.marks[w.marks.length - 1], '-7', 'the "not saved" mark is gone');
});

test('L-M1 a save that lands does not remove the draft of a NEWER text of that anchor that is still queued', async () => {
    const w = makeWorld();
    const gates = [deferred(), deferred()];
    let sent = 0;
    w.post = async (a, text, base) => { await gates[sent++].promise; return w.answerPost(a, text, base); };
    await w.editor.open(A);
    w.type('one');
    const first = w.editor.saveIfDirty();
    w.type('one two');
    w.editor.close();                                          // the second save is queued behind the first
    assert.equal(w.storage.keys().length, 1);
    gates[0].resolve();
    await first; await settle();
    assert.equal(w.row(A).text, 'one');
    assert.equal(w.storage.keys().length, 1, 'the draft of "one two" is still there: its own save is not stored yet');
    gates[1].resolve();
    await w.tick();
    assert.equal(w.row(A).text, 'one two');
    assert.equal(w.storage.keys().length, 0, 'and it goes once its own save is stored');
});

test('L-M2 "Use this text" onto an editor with typed text never replaces it: both texts are kept', async () => {
    const w = await withTray();
    await w.editor.open(A);
    w.type('typed now');
    await w.editor.restoreTray(w.editor.tray()[0].id);
    assert.equal(w.view.model.panel.type, 'tray');
    w.editor.useTray();
    assert.equal(w.view.text, 'typed now\ntyped before');
    assert.equal(w.editor.isDirty(), true);
    assert.deepEqual(w.view.tray, []);
});

test('L-M3 close() never sends a text over the limit: the editor stays open and says so', async () => {
    const w = makeWorld();
    await w.editor.open(A);
    w.type('x'.repeat(1001));
    w.editor.close();
    await w.tick();
    assert.equal(w.posts.length, 0);
    assert.equal(w.editor.isOpen(), true);
    assert.equal(w.view.model.tooLong, true);
    assert.equal(w.view.text.length, 1001);
});

test('L-M4 Escape is refused while the editor\'s own save is in flight (a discard could not stop that save any more)', async () => {
    const w = makeWorld();
    const gate = deferred();
    w.post = async (a, text, base) => { await gate.promise; return w.answerPost(a, text, base); };
    await w.editor.open(A);
    w.type('going out');
    const save = w.editor.saveIfDirty();
    w.type('going out, more');
    assert.equal(await w.editor.escape(), false);
    assert.equal(w.editor.isOpen(), true);
    assert.equal(w.view.text, 'going out, more');
    gate.resolve();
    await save;
    assert.equal(await w.editor.escape(), true, 'once the save is back Escape works again');
});

test('L-M6 a draft that differs from the stored text only by what the server normalises away is not offered', async () => {
    const storage = memoryStorage();
    const w = makeWorld({ storage });
    w.write(A, 'same');
    w.drafts.save(keyOf(A), '  same\r\n', 1);
    await w.editor.open(A);
    assert.equal(w.view.model.panel, null);
    assert.equal(storage.keys().length, 0);

    const empty = makeWorld();
    empty.drafts.save(keyOf(A), ' \n ', 0);
    await empty.editor.open(A);
    assert.equal(empty.view.model.panel, null, 'a whitespace-only draft of an empty cell is nothing to recover');
});

// ==== follow-up after re-review 1 ====================================================================================================

async function recoveryDeclined() {
    const storage = memoryStorage();
    const first = makeWorld({ storage, tabId: 'A' });
    first.write(A, 'v1');
    await first.editor.open(A);
    first.type('my draft');
    first.timers.advance(400);
    const w = makeWorld({ storage, tabId: 'B' });
    w.write(A, 'v1');
    await w.editor.open(A);
    const version = w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2 by Avi' });
    assert.equal(w.view.model.changedElsewhere, true);
    return w;
}

test('N3 "Discard draft" after a declined refresh: the clean editor reads again and shows the current text, the notice goes', async () => {
    const w = await recoveryDeclined();
    assert.equal(w.editor.discardRecovery(), true);
    await w.tick();
    assert.equal(w.view.text, 'v2 by Avi');
    assert.equal(w.view.model.changedElsewhere, false);
    assert.equal(w.view.model.panel, null);
    w.type('v2 by Avi, and mine');
    assert.equal(await w.editor.saveIfDirty(), true, 'written on the current version: stored, no conflict');
    assert.equal(w.row(A).text, 'v2 by Avi, and mine');
});

test('N3 "Use draft" after a declined refresh keeps the notice: the next save must conflict', async () => {
    const w = await recoveryDeclined();
    w.editor.useRecovery();
    await w.tick();
    assert.equal(w.view.model.changedElsewhere, true);
    assert.equal(w.view.text, 'my draft');
    assert.equal(w.cellReads.filter((k) => k === keyOf(A)).length, 1, 'no re-read under the user\'s text');
});

test('N3 closing the TRAY panel after a declined refresh also reads again', async () => {
    const w = await withTray();
    await w.editor.restoreTray(w.editor.tray()[0].id);
    const version = w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2 by Avi' });
    assert.equal(w.editor.closePanel(), true);
    await w.tick();
    assert.equal(w.view.text, 'v2 by Avi');
    assert.equal(w.view.model.changedElsewhere, false);
    assert.equal(w.editor.tray().length, 1, 'the tray text is still in the tray');
});

test('N3 a refresh that IS adopted clears an older "changed elsewhere" notice', async () => {
    const w = makeWorld();
    w.write(A, 'base');
    await w.editor.open(A);
    remote(w, A, { state: 'changedElsewhere', kind: 'freeText', dirty: false });
    assert.equal(w.view.model.changedElsewhere, true);
    const version = w.write(A, 'theirs', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'theirs' });
    assert.equal(w.view.text, 'theirs');
    assert.equal(w.view.model.changedElsewhere, false, 'the text shown IS the current one');
});

test('R136 read-only view: Tab moves to the next cell (nothing to save)', async () => {
    const w = makeWorld();
    w.write(A, 'stored');
    w.write(B, 'next');
    w.canWrite = false;
    w.nextOf['7:next'] = B;
    await w.editor.open(A);
    await w.editor.move('next');
    assert.equal(w.posts.length, 0);
    assert.equal(w.editor.isOpen(), true);
    assert.equal(w.view.text, 'next');
    assert.equal(keyOf(w.view.shown), keyOf(B));
});

test('R136 after "Use draft" only Save / Cancel show: Tab saves and moves to the next cell', async () => {
    const storage = memoryStorage();
    const first = makeWorld({ storage, tabId: 'A' });
    await first.editor.open(A);
    first.type('my draft');
    first.timers.advance(400);
    const w = makeWorld({ storage, tabId: 'B' });
    w.nextOf['7:next'] = B;
    await w.editor.open(A);
    w.editor.useRecovery();
    assert.equal(w.view.model.failure, null);
    assert.equal(w.view.model.panel, null);
    await w.editor.move('next');
    await w.tick();
    assert.equal(w.row(A).text, 'my draft');
    assert.equal(keyOf(w.view.shown), keyOf(B));
});

test('N3 closing a panel over TYPED text never reads again: the text and the notice stay, the next save conflicts', async () => {
    const w = await withTray();
    await w.editor.open(A);
    w.type('typed now');
    await w.editor.restoreTray(w.editor.tray()[0].id);
    w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'changedElsewhere', kind: 'freeText', dirty: true });
    const reads = w.cellReads.length;
    assert.equal(w.editor.closePanel(), true);
    await w.tick();
    assert.equal(w.cellReads.length, reads);
    assert.equal(w.view.text, 'typed now');
    assert.equal(w.view.model.changedElsewhere, true);
    assert.equal(await w.editor.saveIfDirty(), false);
    assert.equal(w.view.model.panel.type, 'conflict');
});

// ==== follow-up 2: a draft the user did not explicitly discard is never removed by the editor ==========================================

// The SAME tab id: a reload of the tab that typed the draft.
async function sameTabRecovery() {
    const storage = memoryStorage();
    const first = makeWorld({ storage, tabId: 'A' });
    first.write(A, 'v1');
    await first.editor.open(A);
    first.type('my draft');
    first.timers.advance(400);
    const w = makeWorld({ storage, tabId: 'A' });
    w.write(A, 'v1');
    await w.editor.open(A);
    assert.equal(w.view.model.panel.type, 'recovery');
    return w;
}
const draftTexts = (w) => w.storage.keys().map((k) => JSON.parse(w.storage.getItem(k)).text).sort();

test('I1 "Close" (decide later) on the recovery panel after a declined refresh re-reads and KEEPS the draft of the same tab', async () => {
    const w = await sameTabRecovery();
    const version = w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2 by Avi' });
    assert.equal(w.editor.closePanel(), true);
    await w.tick();
    assert.equal(w.view.text, 'v2 by Avi');
    assert.deepEqual(draftTexts(w), ['my draft'], 'not discarded by the user: still stored');
    w.editor.escape();
    await w.tick();
    assert.deepEqual(draftTexts(w), ['my draft']);
    await w.editor.open(A);
    assert.equal(w.view.model.panel.type, 'recovery', 'and offered again at the next open');
    assert.equal(w.view.model.panel.draft.text, 'my draft');
});

test('I1 class: "Close" on the recovery panel, then leaving the clean editor (Escape, outside, close) keeps the draft', async () => {
    for (const leave of ['escape', 'outside', 'close']) {
        const w = await sameTabRecovery();
        w.editor.closePanel();
        w.editor[leave]();
        await w.tick();
        assert.equal(w.editor.isOpen(), false, leave);
        assert.deepEqual(draftTexts(w), ['my draft'], leave);
    }
});

test('I1 class: the page is hidden or left while the recovery panel is open — the offered draft is still there', async () => {
    const w = await sameTabRecovery();
    w.editor.flushDraft();
    assert.deepEqual(draftTexts(w), ['my draft']);
});

test('I1 class: typing something else after "decide later" keeps BOTH texts as drafts; saving the typed text keeps the undecided draft', async () => {
    const w = await sameTabRecovery();
    w.editor.closePanel();
    w.type('something else');
    w.timers.advance(400);
    assert.deepEqual(draftTexts(w), ['my draft', 'something else']);
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.deepEqual(draftTexts(w), ['my draft'], 'the saved text\'s draft goes; the undecided one stays for the user to decide');
});

test('I1 class: "Use draft" and "Discard draft" are the explicit ends of an offered draft of the same tab', async () => {
    const used = await sameTabRecovery();
    used.editor.useRecovery();
    assert.deepEqual(draftTexts(used), ['my draft'], 'one copy: the editor\'s own unsaved text');
    assert.equal(await used.editor.saveIfDirty(), true);
    assert.deepEqual(draftTexts(used), []);

    const discarded = await sameTabRecovery();
    discarded.editor.discardRecovery();
    assert.deepEqual(draftTexts(discarded), []);
});

test('M2 closing a panel WITHOUT a declined refresh reads nothing', async () => {
    const w = await sameTabRecovery();
    const reads = w.cellReads.length;
    w.editor.closePanel();
    await w.tick();
    assert.equal(w.cellReads.length, reads);
    assert.equal(w.view.text, 'v1');
    const tray = await withTray();
    await tray.editor.restoreTray(tray.editor.tray()[0].id);
    const before = tray.cellReads.length;
    tray.editor.closePanel();
    await tray.tick();
    assert.equal(tray.cellReads.length, before);
});

test('M2 the re-read after a declining panel closed FAILS: the clean editor closes with the hint, and the draft is kept', async () => {
    const w = await sameTabRecovery();
    const version = w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2 by Avi' });
    w.fetchCell = async () => ({ status: 500, body: null });
    w.editor.closePanel();
    await w.tick();
    assert.equal(w.editor.isOpen(), false);
    assert.ok(w.hints.includes('cannotOpen'));
    assert.deepEqual(draftTexts(w), ['my draft']);
    assert.equal(w.posts.length, 0);
});

// ==== fix round 4: the store the BROWSER really gets ===================================================================================

const { runScript } = require('./helpers');

/** Runs the REAL calendar-annotation-drafts.js as a page would (fake window, localStorage, data-user-id) and returns window.CalendarAnnotationDrafts. */
function browserDrafts(storage, tabId, clock) {
    const session = memoryStorage();
    session.setItem('sm.annot.tab', tabId || 'tababc1');       // the same tab id on every load: a reload of the tab
    const listeners = [];
    const win = { localStorage: storage, sessionStorage: session, addEventListener(type, fn) { listeners.push({ type, fn }); } };
    const doc = {
        currentScript: { hasAttribute: (n) => n === 'data-user-id', getAttribute: (n) => (n === 'data-user-id' ? '51' : null) },
        addEventListener(type, fn) { listeners.push({ type, fn }); }
    };
    win.window = win; win.document = doc;
    // clock: { t } — the script's Date.now(), so a test decides which draft is the newer one
    runScript('calendar-annotation-drafts.js', { window: win, document: doc, Date: clock ? { now: () => clock.t } : Date, JSON, Math, String });
    assert.ok(win.CalendarAnnotationDrafts, 'the script published its object');
    assert.equal(win.CalendarAnnotationDrafts.tabId, tabId || 'tababc1');
    return win.CalendarAnnotationDrafts;
}

async function browserRecovery(storage) {
    storage = storage || memoryStorage();
    const first = makeWorld({ storage, drafts: (st) => browserDrafts(st) });
    first.write(A, 'v1');
    await first.editor.open(A);
    first.type('my draft');
    first.timers.advance(400);
    assert.deepEqual(draftTexts(first), ['my draft']);
    const w = makeWorld({ storage, drafts: (st) => browserDrafts(st) });      // the same tab id: a reload
    w.write(A, 'v1');
    await w.editor.open(A);
    assert.equal(w.view.model.panel.type, 'recovery');
    return w;
}

test('B1 through window.CalendarAnnotationDrafts (the real script): "Close" after a declined refresh keeps the draft of the same tab', async () => {
    const w = await browserRecovery();
    const version = w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2 by Avi' });
    w.editor.closePanel();
    await w.tick();
    assert.equal(w.view.text, 'v2 by Avi');
    assert.deepEqual(draftTexts(w), ['my draft']);
});

test('B1 through window.CalendarAnnotationDrafts: a clean close after "Close" keeps the draft', async () => {
    const w = await browserRecovery();
    w.editor.closePanel();
    w.editor.escape();
    await w.tick();
    assert.deepEqual(draftTexts(w), ['my draft']);
});

test('B1 through window.CalendarAnnotationDrafts: pagehide with the recovery panel open keeps the draft', async () => {
    const w = await browserRecovery();
    w.editor.flushDraft();
    assert.deepEqual(draftTexts(w), ['my draft']);
});

test('B1 through window.CalendarAnnotationDrafts: typing after "decide later" keeps both texts', async () => {
    const w = await browserRecovery();
    w.editor.closePanel();
    w.type('something else');
    w.timers.advance(400);
    assert.deepEqual(draftTexts(w), ['my draft', 'something else']);
});

// ---- storage full: the draft cannot be parked -------------------------------------------------------------------------------------

function quotaStorage() {
    const storage = memoryStorage();
    const set = storage.setItem;
    storage.full = false;
    storage.setItem = function (k, v) { if (storage.full) throw new Error('QuotaExceededError'); return set.call(storage, k, v); };
    return storage;
}

async function unparkedRecovery() {
    const storage = quotaStorage();
    const first = makeWorld({ storage, tabId: 'A' });
    first.write(A, 'v1');
    await first.editor.open(A);
    first.type('my draft');
    first.timers.advance(400);
    storage.full = true;
    const w = makeWorld({ storage, tabId: 'A' });
    w.write(A, 'v1');
    await w.editor.open(A);
    assert.equal(w.view.model.panel.type, 'recovery');
    assert.equal(w.storage.keys().length, 1);
    assert.ok(!/\.held\./.test(w.storage.keys()[0]), 'it could not be parked: it is still in the tab\'s own slot');
    return w;
}

test('storage full: an offered draft that could not be parked survives Close + leaving, and pagehide', async () => {
    for (const leave of ['escape', 'outside', 'close', 'flushDraft']) {
        const w = await unparkedRecovery();
        if (leave !== 'flushDraft') w.editor.closePanel();
        w.editor[leave]();
        await w.tick();
        assert.deepEqual(draftTexts(w), ['my draft'], leave);
    }
});

test('storage full: typing and saving something else never overwrites or clears the undecided draft; it is offered again', async () => {
    const w = await unparkedRecovery();
    w.editor.closePanel();
    w.storage.full = false;                                     // room again: an overwrite of the slot would now succeed
    w.type('something else');
    w.timers.advance(400);
    assert.deepEqual(draftTexts(w), ['my draft'], 'the slot holds the undecided draft: the typed text is not drafted over it');
    w.nextOf['7:next'] = B;
    await w.editor.move('next');                               // saved through the queue after the editor left: onSaved
    await w.tick();
    assert.equal(w.row(A).text, 'something else');
    assert.deepEqual(draftTexts(w), ['my draft']);
    w.editor.escape();
    await w.editor.open(A);
    assert.equal(w.view.model.panel.type, 'recovery');
    assert.equal(w.view.model.panel.draft.text, 'my draft');
    assert.ok(/\.held\./.test(w.storage.keys()[0]), 'and now it is parked');
});

test('storage full: the re-read after a declining panel closed keeps the unparked draft too', async () => {
    const w = await unparkedRecovery();
    const version = w.write(A, 'v2 by Avi', 'Avi');
    remote(w, A, { state: 'refresh', kind: 'freeText', dirty: false, version, text: 'v2 by Avi' });
    w.editor.closePanel();
    await w.tick();
    assert.equal(w.view.text, 'v2 by Avi');
    assert.deepEqual(draftTexts(w), ['my draft']);
});

test('storage full: "Discard draft" still removes the unparked draft, and "Use draft" keeps the text in the editor and in the slot', async () => {
    const discarded = await unparkedRecovery();
    discarded.editor.discardRecovery();
    assert.deepEqual(draftTexts(discarded), []);
    const used = await unparkedRecovery();
    used.editor.useRecovery();
    assert.equal(used.view.text, 'my draft');
    assert.deepEqual(draftTexts(used), ['my draft']);
    used.storage.full = false;
    assert.equal(await used.editor.saveIfDirty(), true);
    assert.deepEqual(draftTexts(used), [], 'saved: the draft goes');
});

// ---- Use draft / onSaved ------------------------------------------------------------------------------------------------------------

test('"Use draft" removes the parked draft only once the text is in the editor AND stored as the editor\'s own draft', async () => {
    const w = await sameTabRecovery();
    const remove = w.storage.removeItem;
    const seen = [];                                            // recorded here, asserted AFTER the call: the store catches what removeItem throws
    w.storage.removeItem = function (k) {
        if (/\.held\./.test(k)) {
            seen.push({
                text: w.view.text,
                inOwnSlot: w.storage.keys().some((key) => !/\.held\./.test(key) && JSON.parse(w.storage.getItem(key)).text === 'my draft')
            });
        }
        return remove.call(w.storage, k);
    };
    w.editor.useRecovery();
    assert.deepEqual(seen, [{ text: 'my draft', inOwnSlot: true }], 'when the parked draft went, the text was in the editor and in the own slot');
});

test('"Use draft" when the own-slot write fails (storage full) keeps the parked draft', async () => {
    const storage = quotaStorage();
    const first = makeWorld({ storage, tabId: 'A' });
    first.write(A, 'v1');
    await first.editor.open(A);
    first.type('my draft');
    first.timers.advance(400);
    const w = makeWorld({ storage, tabId: 'A' });
    w.write(A, 'v1');
    await w.editor.open(A);                                     // parked
    storage.full = true;
    w.editor.useRecovery();
    assert.equal(w.view.text, 'my draft');
    assert.deepEqual(draftTexts(w), ['my draft'], 'still stored somewhere until the save lands');
});

test('"Use draft" onto text typed while the panel was open never replaces it: the draft is added below', async () => {
    const w = await sameTabRecovery();
    w.type('typed now');
    assert.equal(w.view.model.panel.type, 'recovery');
    w.editor.useRecovery();
    assert.equal(w.view.text, 'typed now\nmy draft');
    assert.equal(w.editor.isDirty(), true);
    assert.deepEqual(draftTexts(w), ['typed now\nmy draft']);
});

test('pinned: a save of another text that lands after the editor left (onSaved) keeps an undecided draft; it is offered again as OLDER', async () => {
    const w = await sameTabRecovery();
    w.editor.closePanel();
    w.type('something else');
    w.nextOf['7:next'] = B;
    await w.editor.move('next');
    await w.tick();
    assert.equal(w.row(A).text, 'something else');
    assert.deepEqual(draftTexts(w), ['my draft']);
    w.editor.escape();
    await w.editor.open(A);
    assert.equal(w.view.model.panel.type, 'recovery');
    assert.equal(w.view.model.panel.older, true);
});

// ==== fix round 5: an OLDER draft in this tab's own slot while another tab holds a newer one (rr4 I-1) ==================================
// All through the REAL window.CalendarAnnotationDrafts (vm-loaded script), two tab ids, one localStorage.

const X = 'X typed in tab A', Y = 'Y typed in tab B';

/** Tab A drafts X; tab B is offered X, presses Close and types Y; tab A comes back with the same tab id and opens the cell. */
async function twoTabs(options) {
    options = options || {};
    const storage = options.storage || memoryStorage();
    const clock = { t: 1000 };
    const tab = (id) => makeWorld({ storage, drafts: (st) => browserDrafts(st, id, clock) });
    const a1 = tab('tabaaa1');
    a1.write(A, 'v1');
    await a1.editor.open(A);
    a1.type(X);
    a1.timers.advance(400);
    clock.t = 2000;
    const b = tab('tabbbb2');
    b.write(A, 'v1');
    await b.editor.open(A);
    assert.equal(b.view.model.panel.draft.text, X);
    b.editor.closePanel();                                      // decide later
    b.type(Y);
    b.timers.advance(400);
    clock.t = 3000;
    if (options.beforeReturn) options.beforeReturn(storage);
    const w = tab('tabaaa1');                                   // back button / unload prompt / crash restore: the same tab id
    w.write(A, options.stored || 'v1');
    if (options.stored) w.rows.set(keyOf(A), { text: options.stored, version: 1, exists: true, by: 'Dana' });
    await w.editor.open(A);
    w.clock = clock; w.tab = tab;
    return w;
}

const FIVE = {
    'Use draft': async (w) => { w.editor.useRecovery(); },
    'Close + Escape': async (w) => { w.editor.closePanel(); w.editor.escape(); await w.tick(); },
    'Discard draft + Escape': async (w) => { w.editor.discardRecovery(); w.editor.escape(); await w.tick(); },
    'typing': async (w) => { w.type('new words'); w.timers.advance(400); },
    'pagehide': async (w) => { w.editor.flushDraft(); }
};

test('I-1 two tabs, end to end: the newer draft (Y) is offered first, the tab\'s own older draft (X) is kept and offered at the next open', async () => {
    const w = await twoTabs();
    assert.equal(w.view.model.panel.type, 'recovery');
    assert.equal(w.view.model.panel.draft.text, Y);
    assert.deepEqual(draftTexts(w), [X, Y]);
    assert.ok(w.storage.keys().some((k) => /tabaaa1\.held\.1000$/.test(k)), 'X left the tab\'s own slot, with its age: ' + w.storage.keys().join(' '));
    w.editor.discardRecovery();                                 // the user does not want Y
    w.editor.escape();
    await w.tick();
    assert.deepEqual(draftTexts(w), [X]);
    await w.editor.open(A);
    assert.equal(w.view.model.panel.type, 'recovery');
    assert.equal(w.view.model.panel.draft.text, X, 'now X is offered');
    w.editor.useRecovery();
    assert.equal(w.view.text, X);
    assert.equal(await w.editor.saveIfDirty(), true);
    assert.equal(w.row(A).text, X);
    assert.deepEqual(draftTexts(w), []);
});

for (const [name, act] of Object.entries(FIVE)) {
    test('I-1 two tabs: the own older draft survives "' + name + '" on the offered newer one', async () => {
        const w = await twoTabs();
        await act(w);
        assert.ok(draftTexts(w).includes(X), name + ': ' + JSON.stringify(draftTexts(w)));
        if (name !== 'Discard draft + Escape' && name !== 'Use draft') assert.ok(draftTexts(w).includes(Y), 'Y is undecided too: ' + JSON.stringify(draftTexts(w)));
    });
    test('I-1 two tabs, storage FULL (X cannot be parked): it is protected in its slot through "' + name + '"', async () => {
        const w = await twoTabs({ storage: quotaStorage(), beforeReturn: (st) => { st.full = true; } });
        assert.equal(w.view.model.panel.draft.text, Y);
        assert.ok(!w.storage.keys().some((k) => /\.held\./.test(k) && JSON.parse(w.storage.getItem(k)).text === X), 'X is still in the own slot');
        w.storage.full = false;                                 // room again: an overwrite of the slot would now succeed
        await act(w);
        assert.ok(draftTexts(w).includes(X), name + ': ' + JSON.stringify(draftTexts(w)));
    });
}

test('I-1 storage full, then room again: the protected own draft is parked at the next open and offered in its turn', async () => {
    const w = await twoTabs({ storage: quotaStorage(), beforeReturn: (st) => { st.full = true; } });
    w.storage.full = false;
    w.editor.useRecovery();                                     // Y goes into the editor; the own slot (X) may not be written
    assert.equal(w.view.text, Y);
    assert.deepEqual(draftTexts(w), [X, Y], 'Y stays stored too until it is saved');
    assert.equal(await w.editor.saveIfDirty(), true);
    w.editor.escape();
    await w.tick();
    assert.ok(draftTexts(w).includes(X));
    await w.editor.open(A);
    assert.equal(w.view.model.panel.draft.text, X);
    assert.ok(w.storage.keys().some((k) => /tabaaa1\.held\./.test(k)));
});

test('I-1 an own-slot draft that IS the stored text is removed, not parked', async () => {
    const w = await twoTabs({ stored: X });
    assert.deepEqual(draftTexts(w), [Y]);
    assert.equal(w.view.model.panel.draft.text, Y);
});

test('M-3 open(anchor, { pendingText }) on a cell with a draft of the same tab: the draft is parked and offered FIRST, the pending text never overwrites it', async () => {
    const storage = memoryStorage();
    const clock = { t: 1000 };
    const first = makeWorld({ storage, drafts: (st) => browserDrafts(st, 'tabaaa1', clock) });
    first.write(A, 'v1');
    await first.editor.open(A);
    first.type('my draft');
    first.timers.advance(400);
    clock.t = 2000;
    const w = makeWorld({ storage, drafts: (st) => browserDrafts(st, 'tabaaa1', clock) });
    w.write(A, 'v1');
    await w.editor.open(A, { pendingText: 'pending words' });
    assert.equal(w.view.text, 'v1\npending words');
    assert.equal(w.view.model.panel.type, 'recovery');
    assert.equal(w.view.model.panel.draft.text, 'my draft');
    assert.deepEqual(draftTexts(w), ['my draft', 'v1\npending words']);
});
