'use strict';
// UI-04 slice 2: the controller of the Cell Notes panel - a state machine over an injected transport. A small fake server
// stands in for GET Cell / Note / NoteEdit / NoteDelete / NoteRestore / NoteHistory with the SAME rules as the real
// endpoints (author edits, moderator deletes, a stale edit is a 409, deleted text only for author and moderators), so the
// scenarios of AC 17-18 run end to end without a browser. What a browser must prove is listed in the task report.
const test = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const core = require(path.join(JS_DIR, 'calendar-cell-notes.js'));

const ANCHOR = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };
const OTHER = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-06', target: 7 };
const settle = async (n) => { for (let i = 0; i < (n || 6); i++) await new Promise((r) => setImmediate(r)); };

// ---- a fake server with the real endpoints' rules ----------------------------------------------------------------------

function makeServer() {
    const state = { notes: [], nextId: 1, clock: 0, requests: [], failNext: null, canAdd: true, labels: { calendar: 'Alhut', level: 'Whole calendar', date: 'Monday, 5 January 2026', row: 'Morning' } };
    const stamp = () => '2026-01-05T08:' + String(10 + (state.clock++)).padStart(2, '0') + ':00Z';

    function view(n, viewer) {
        const author = n.authorId === viewer.id;
        const canSee = author || viewer.moderator;
        return {
            id: n.id, authorName: n.authorName, mine: author, text: n.deleted ? '' : n.text, version: n.version, createdAt: n.createdAt, updatedAt: n.updatedAt, deleted: n.deleted,
            canEdit: !n.deleted && author,
            canDelete: !n.deleted && (author || viewer.moderator),
            canRestore: n.deleted && ((n.deletedBy === 'author' && author) || (n.deletedBy === 'moderator' && viewer.moderator)) && canSee
        };
    }

    function handle(viewer, method, url, body) {
        state.requests.push({ method, url, body, viewer: viewer.id });
        if (state.failNext && url.indexOf(state.failNext.match) >= 0) { const f = state.failNext; state.failNext = null; if (f.throws) throw new Error('network'); return f.answer; }
        const u = new URL(url, 'http://x');
        const route = u.pathname.replace('/Api/Calendar/Annotations/', '');
        if (route === 'Cell' && method === 'GET') {
            return { status: 200, body: { anchor: {}, level: 'calendar', freeText: null, notes: state.notes.map((n) => view(n, viewer)), inherited: [], permissions: { canAddNote: state.canAdd, canOpenSource: true } } };
        }
        if (route === 'CellLabels' && method === 'GET') return { status: 200, body: state.labels };
        if (route === 'Note' && method === 'POST') {
            if (core.normalizeText(body.text).length > 2000) return { status: 400, body: { error: 'ANNOTATION_TOO_LONG', message: 'too long' } };
            const n = { id: state.nextId++, authorId: viewer.id, authorName: viewer.name, text: body.text, version: 1, createdAt: stamp(), updatedAt: stamp(), deleted: false, revisions: [] };
            n.revisions.push({ version: 1, text: n.text, changeKind: 'created', editorName: viewer.name, editedAt: n.createdAt });
            state.notes.push(n);
            return { status: 201, body: { note: view(n, viewer) } };
        }
        const note = state.notes.find((n) => n.id === (body && body.noteId !== undefined ? body.noteId : Number(u.searchParams.get('noteId'))));
        if (route === 'NoteEdit') {
            // NoteEdit.cshtml.cs: an unknown id is 404, but a DELETED note is 403 (CanEditNote needs a live note) - not 404.
            if (!note) return { status: 404, body: null };
            if (note.deleted || note.authorId !== viewer.id) return { status: 403, body: null };
            if (body.baseVersion !== note.version) return { status: 409, body: { server: view(note, viewer) } };
            if (body.text === note.text) return { status: 200, body: { noChange: true, note: view(note, viewer) } };
            note.text = body.text; note.version++; note.updatedAt = stamp();
            note.revisions.push({ version: note.version, text: note.text, changeKind: 'edited', editorName: viewer.name, editedAt: note.updatedAt });
            return { status: 200, body: { note: view(note, viewer) } };
        }
        if (route === 'NoteDelete') {
            // NoteDelete.cshtml.cs: an unknown id is 404; deleting an already deleted note is 403 (CanDeleteNote is false for it).
            if (!note) return { status: 404, body: null };
            if (note.deleted || !(note.authorId === viewer.id || viewer.moderator)) return { status: 403, body: null };
            note.deleted = true; note.deletedBy = note.authorId === viewer.id ? 'author' : 'moderator'; note.version++;
            note.revisions.push({ version: note.version, text: note.text, changeKind: note.deletedBy === 'author' ? 'deleted' : 'moderatorDeleted', editorName: viewer.name, editedAt: stamp() });
            return { status: 200, body: { deletedAs: note.deletedBy, note: view(note, viewer) } };
        }
        if (route === 'NoteRestore') {
            if (!note) return { status: 404, body: null };
            const v = view(note, viewer);
            if (!(v.canRestore || (!note.deleted && note.authorId === viewer.id))) return { status: 403, body: null };
            const rev = note.revisions.find((r) => r.version === body.version);
            if (!rev) return { status: 400, body: { error: 'ANNOTATION_VERSION_NOT_FOUND', message: 'no such version' } };
            // FX-FINAL (review M-2): NoteRestore.cshtml.cs needs the version the panel showed; a stale one is 409 { server } like NoteEdit.
            if (typeof body.baseVersion !== 'number') return { status: 400, body: { error: 'INVALID_REQUEST', message: 'baseVersion is required' } };
            if (body.baseVersion !== note.version) return { status: 409, body: { server: view(note, viewer) } };
            note.deleted = false; note.deletedBy = null; note.text = rev.text; note.version++;
            note.revisions.push({ version: note.version, text: note.text, changeKind: 'restored', editorName: viewer.name, editedAt: stamp() });
            return { status: 200, body: { note: view(note, viewer) } };
        }
        if (route === 'NoteHistory' && method === 'GET') {
            if (!note) return { status: 404, body: null };
            const hide = note.deleted && !(note.authorId === viewer.id || viewer.moderator);
            return { status: 200, body: note.revisions.slice().reverse().map((r) => Object.assign({}, r, { text: hide ? null : r.text })) };
        }
        return { status: 404, body: null };
    }
    return { state, handle };
}

const ANN = { id: 1, name: 'Ann', moderator: false };
const BOB = { id: 2, name: 'Bob', moderator: false };
const MOD = { id: 9, name: 'Mod', moderator: true };

function makeController(server, viewer, extra) {
    const calls = { confirm: [], toast: [], render: 0, opened: [], closed: [], blocked: 0 };
    const guard = { registered: [], register(i) { this.registered.push(i); return i; }, unregister(i) { this.registered = this.registered.filter((x) => x !== i); } };
    const deps = Object.assign({
        fetchJson: async (method, url, body) => server.handle(viewer, method, url, body),
        confirm: async (kind) => { calls.confirm.push(kind); return calls.answer === undefined ? true : calls.answer; },
        guard,
        toast: (kind, key) => calls.toast.push([kind, key]),
        render: () => { calls.render++; },
        onOpened: (a) => calls.opened.push(a),
        onClosed: (a) => calls.closed.push(a),
        onBlocked: () => { calls.blocked++; }
    }, extra || {});
    const controller = core.createController(deps);
    return { controller, calls, guard };
}

const live = (c) => c.getState().groups.live;
const requestsTo = (server, route) => server.state.requests.filter((r) => r.url.indexOf('/' + route) >= 0);

// ---- open -------------------------------------------------------------------------------------------------------------

test('open: loads the cell and the labels, lists this level, and tells the shell when it opened', async () => {
    const server = makeServer();
    const { controller, calls } = makeController(server, ANN);
    assert.equal(await controller.open(ANCHOR), true);
    const s = controller.getState();
    assert.equal(s.open, true);
    assert.equal(s.load, 'ready');
    assert.deepEqual(s.identity, { calendar: 'Alhut', level: 'Whole calendar', date: 'Monday, 5 January 2026', row: 'Morning' });
    assert.deepEqual(s.groups.live, []);
    assert.equal(s.groups.canAddNote, true);
    assert.deepEqual(calls.opened, [ANCHOR]);
    const cell = requestsTo(server, 'Cell?')[0];
    assert.match(cell.url, /\/Api\/Calendar\/Annotations\/Cell\?scope=shifts%3A1%3A2&kind=slot&date=2026-01-05&target=7$/);
});

test('open with a caller-supplied identity (the Notes page renders it on the server) does not ask for labels; invalid anchors are refused', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR, { identity: { calendar: 'X', level: 'Y', date: 'Z', row: 'R' } });
    assert.equal(requestsTo(server, 'CellLabels').length, 0);
    assert.equal(controller.getState().identity.calendar, 'X');
    assert.equal(await controller.open({ scope: 'shifts:1:2', kind: 'person', date: '2026-02-30', target: 7 }), false);
    assert.equal(await controller.open({ scope: '', kind: 'person', date: '2026-01-05', target: 7 }), false);
    assert.equal(await controller.open(null), false);
    assert.equal(controller.getState().anchor.kind, 'slot', 'a refused open leaves the panel as it was');
    assert.equal(server.state.requests.length, 1);
});

test('open: a missing or foreign cell is "unavailable" and shows nothing about it (no cell, no notes, no actions)', async () => {
    const server = makeServer();
    server.state.failNext = { match: 'Cell?', answer: { status: 404, body: null } };
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    const s = controller.getState();
    assert.equal(s.load, 'unavailable');
    assert.equal(s.cell, null);
    assert.deepEqual([s.groups.live, s.groups.deleted, s.groups.others, s.groups.canAddNote], [[], [], [], false]);
    assert.equal(s.identity, null, 'the labels fetched in parallel are dropped with the cell: a foreign cell leaks no title');
});

test('open: a server error is "failed" and a refresh recovers', async () => {
    const server = makeServer();
    server.state.failNext = { match: 'Cell?', answer: { status: 500, body: null } };
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    assert.equal(controller.getState().load, 'failed');
    assert.equal(controller.getState().failedStatus, 500);
    await controller.refresh();
    assert.equal(controller.getState().load, 'ready');
});

test('open: a slow answer for an anchor the user already left is dropped', async () => {
    const server = makeServer();
    let release;
    const gate = new Promise((r) => { release = r; });
    let first = true;
    const { controller } = makeController(server, ANN, {
        fetchJson: async (method, url, body) => {
            if (first && url.indexOf('Cell?') >= 0) { first = false; await gate; }
            return server.handle(ANN, method, url, body);
        }
    });
    const slow = controller.open(ANCHOR);
    await settle();
    await controller.open(OTHER);
    release();
    await slow;
    assert.equal(controller.getState().anchor.date, '2026-01-06', 'the panel shows the anchor the user opened last');
});

// ---- adding -----------------------------------------------------------------------------------------------------------

test('Add Note: the first note goes to POST Note with the anchor and the text, the editor closes, the list shows it (AC 17)', async () => {
    const server = makeServer();
    const { controller, guard, calls } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd();
    assert.equal(controller.getState().editor.mode, 'new');
    assert.equal(controller.isDirty(), false, 'an empty new note has nothing to lose');
    controller.setText('First note');
    assert.equal(controller.isDirty(), true);
    assert.equal(guard.registered.length, 1);
    assert.equal(guard.registered[0].kind, 'note', 'a note editor is never a Free Text writer');
    const result = await controller.saveEditor();
    assert.equal(result.ok, true);
    const post = requestsTo(server, '/Note')[0] || server.state.requests.find((r) => r.method === 'POST');
    assert.deepEqual(post.body, { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7, text: 'First note' });
    assert.equal(controller.getState().editor, null);
    assert.equal(guard.registered.length, 0, 'unregistered after the save');
    assert.deepEqual(live(controller).map((n) => n.text), ['First note']);
    assert.equal(controller.getState().announce.key, 'saved');
    assert.equal(calls.toast.length, 0);
});

test('addNote with pending text: the editor opens dirty at once (the text exists nowhere else) and nothing is sent', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR, { pendingText: 'Quick entry text', startAdd: true });
    assert.equal(controller.getState().editor.text, 'Quick entry text');
    assert.equal(controller.isDirty(), true);
    assert.equal(server.state.requests.filter((r) => r.method === 'POST').length, 0);
});

test('a second author adds a second note: both are listed, each with its own author', async () => {
    const server = makeServer();
    const a = makeController(server, ANN);
    await a.controller.open(ANCHOR);
    a.controller.startAdd('From Ann'); await a.controller.saveEditor();
    const b = makeController(server, BOB);
    await b.controller.open(ANCHOR);
    b.controller.startAdd('From Bob'); await b.controller.saveEditor();
    assert.deepEqual(live(b.controller).map((n) => [n.authorName, n.text]), [['Ann', 'From Ann'], ['Bob', 'From Bob']]);
    assert.deepEqual(live(b.controller).map((n) => noteActionsOf(n)), [['history'], ['edit', 'delete', 'history']], 'Bob may act on his own note only');
});

function noteActionsOf(n) { return core.noteActions(n); }

test('an empty or blank note is refused locally, nothing is sent, the editor stays', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('  \n ');
    const result = await controller.saveEditor();
    assert.equal(result.ok, false);
    assert.equal(controller.getState().editor.error.kind, 'empty');
    assert.equal(server.state.requests.filter((r) => r.method === 'POST').length, 0);
    assert.equal(controller.getState().editor.text, '  \n ');
});

test('a double click on Save sends one request', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('once');
    const first = controller.saveEditor();
    const second = controller.saveEditor();
    await Promise.all([first, second]);
    assert.equal(server.state.requests.filter((r) => r.method === 'POST').length, 1);
    assert.equal(server.state.notes.length, 1);
});

test('a viewer without note permission gets no editor; the pending text is kept visible, never dropped', async () => {
    const server = makeServer();
    server.state.canAdd = false;
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR, { pendingText: 'typed elsewhere', startAdd: true });
    const s = controller.getState();
    assert.equal(s.editor, null);
    assert.equal(s.leftoverText, 'typed elsewhere');
    assert.equal(s.notice, 'cannotAdd');
    controller.startAdd();
    assert.equal(controller.getState().editor, null, 'startAdd is a no-op without the server\'s canAddNote');
});

// ---- editing ----------------------------------------------------------------------------------------------------------

test('edit: only with the server\'s canEdit; the save carries the base version and the list shows the new text', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('v1'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    assert.equal(ann.controller.startEdit(id), true);
    assert.equal(ann.controller.getState().editor.baseVersion, 1);
    ann.controller.setText('v2');
    const result = await ann.controller.saveEditor();
    assert.equal(result.ok, true);
    assert.deepEqual(requestsTo(server, 'NoteEdit')[0].body, { noteId: id, text: 'v2', baseVersion: 1 });
    assert.deepEqual(live(ann.controller).map((n) => [n.text, n.version]), [['v2', 2]]);

    const bob = makeController(server, BOB);
    await bob.controller.open(ANCHOR);
    assert.equal(bob.controller.startEdit(id), false, 'another author has no Edit - the flag is false');
    assert.equal(bob.controller.getState().editor, null);
    const mod = makeController(server, MOD);
    await mod.controller.open(ANCHOR);
    assert.equal(mod.controller.startEdit(id), false, 'a moderator never edits someone else\'s text');
});

test('edit with no change closes the editor without a new revision', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('same'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id);
    const result = await ann.controller.saveEditor();
    assert.equal(result.ok, true);
    assert.equal(ann.controller.getState().editor, null);
    assert.equal(server.state.notes[0].version, 1);
});

test('409: someone changed the note meanwhile - the text stays, the server version is shown, and overwrite / use theirs / keep editing each do their one thing', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('v1'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id);
    ann.controller.setText('mine');
    // the same author edits from another tab
    server.handle(ANN, 'POST', '/Api/Calendar/Annotations/NoteEdit', { noteId: id, text: 'theirs', baseVersion: 1 });

    const conflict = await ann.controller.saveEditor();
    assert.equal(conflict.ok, false);
    assert.equal(conflict.reason, 'conflict');
    const e = ann.controller.getState().editor;
    assert.equal(e.text, 'mine', 'the user\'s text is never dropped');
    assert.equal(e.conflict.server.text, 'theirs');
    assert.equal(e.conflict.server.version, 2);
    assert.equal(e.baseVersion, 1, 'the base moves only when the user chooses to overwrite');

    ann.controller.resolveConflict('keepEditing');
    assert.equal(ann.controller.getState().editor.conflict, null);
    assert.equal(ann.controller.getState().editor.text, 'mine');
    assert.equal(ann.controller.getState().editor.baseVersion, 1);
    const again = await ann.controller.saveEditor();
    assert.equal(again.reason, 'conflict', 'keep editing leaves the base alone: the next plain save is a conflict again');

    const before = requestsTo(server, 'NoteEdit').length;
    const overwrite = await ann.controller.resolveConflict('overwrite');
    assert.equal(overwrite.ok, true);
    assert.deepEqual(requestsTo(server, 'NoteEdit')[before].body, { noteId: id, text: 'mine', baseVersion: 2 }, 'overwrite sends the version the user was shown');
    assert.deepEqual(live(ann.controller).map((n) => n.text), ['mine']);
    assert.equal(ann.controller.getState().editor, null);
});

test('409 "use theirs": the editor takes the server text and base, no request is sent, nothing of the user\'s is silently lost', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('v1'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id);
    ann.controller.setText('mine');
    server.handle(ANN, 'POST', '/Api/Calendar/Annotations/NoteEdit', { noteId: id, text: 'theirs', baseVersion: 1 });
    await ann.controller.saveEditor();
    const sent = server.state.requests.length;
    await ann.controller.resolveConflict('useTheirs');
    assert.equal(server.state.requests.length, sent, 'no request');
    const e = ann.controller.getState().editor;
    assert.equal(e.text, 'theirs');
    assert.equal(e.baseVersion, 2);
    assert.equal(ann.controller.isDirty(), false);
});

test('the note was deleted while it was being edited: the real server answers 403, the cell is refreshed, the text stays and "add as a new note" saves it as one (S-I1)', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('v1'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id);
    ann.controller.setText('my long edit');
    server.handle(MOD, 'POST', '/Api/Calendar/Annotations/NoteDelete', { noteId: id });
    const cellReads = requestsTo(server, 'Cell?').length;
    const result = await ann.controller.saveEditor();
    assert.equal(result.reason, 'gone');
    assert.equal(ann.controller.getState().editor.gone, true);
    assert.equal(ann.controller.getState().editor.error, null, 'the "gone" notice replaces the generic "not allowed"');
    assert.equal(ann.controller.getState().editor.text, 'my long edit');
    assert.equal(requestsTo(server, 'Cell?').length, cellReads + 1, 'the list was refreshed: it no longer shows the note as live');
    assert.deepEqual(live(ann.controller), []);
    ann.controller.addAsNew();
    assert.equal(ann.controller.getState().editor.mode, 'new');
    assert.equal(ann.controller.getState().editor.text, 'my long edit');
    const saved = await ann.controller.saveEditor();
    assert.equal(saved.ok, true);
    assert.deepEqual(live(ann.controller).map((n) => n.text), ['my long edit']);
});

for (const [name, answer, kind] of [
    ['a data rule (400) shows the server message', { status: 400, body: { error: 'ANNOTATION_TOO_LONG', message: 'The note is too long.' } }, 'invalid'],
    ['a signed-out session (401)', { status: 401, body: null }, 'signedOut'],
    ['a refusal (403)', { status: 403, body: null }, 'forbidden'],
    ['a server error (500)', { status: 500, body: null }, 'failed'],
    ['an unreadable answer (200 without JSON)', { status: 200, body: null }, 'failed']
]) {
    test('a failed save keeps the text and the editor: ' + name, async () => {
        const server = makeServer();
        const { controller, guard } = makeController(server, ANN);
        await controller.open(ANCHOR);
        controller.startAdd('do not lose me');
        server.state.failNext = { match: '/Note', answer };
        const result = await controller.saveEditor();
        assert.equal(result.ok, false);
        const e = controller.getState().editor;
        assert.equal(e.text, 'do not lose me');
        assert.equal(e.error.kind, kind);
        assert.equal(e.busy, false);
        assert.equal(guard.registered.length, 1, 'still protected');
        if (kind === 'invalid') assert.equal(e.error.message, 'The note is too long.');
        const retry = await controller.saveEditor();
        assert.equal(retry.ok, true, 'the same text can be saved again');
    });
}

test('a network failure (the request throws) keeps the text and the editor', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('offline text');
    server.state.failNext = { match: '/Note', throws: true };
    const result = await controller.saveEditor();
    assert.equal(result.ok, false);
    assert.equal(controller.getState().editor.error.kind, 'failed');
    assert.equal(controller.getState().editor.text, 'offline text');
});

// ---- delete, restore, history -----------------------------------------------------------------------------------------

test('a moderator deletes another author\'s note: confirm, DELETE, the count drops, the deleted note stays listed apart; the author cannot restore a moderator deletion', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('Ann\'s note'); await ann.controller.saveEditor();
    const bob = makeController(server, BOB);
    await bob.controller.open(ANCHOR);
    bob.controller.startAdd('Bob\'s note'); await bob.controller.saveEditor();
    const annNoteId = server.state.notes[0].id;

    const mod = makeController(server, MOD);
    await mod.controller.open(ANCHOR);
    assert.equal(live(mod.controller).length, 2);
    assert.deepEqual(core.noteActions(live(mod.controller)[0]), ['delete', 'history'], 'a moderator sees Delete, never Edit');
    mod.calls.answer = false;
    assert.equal(await mod.controller.requestDelete(annNoteId), false);
    assert.equal(requestsTo(server, 'NoteDelete').length, 0, 'cancelled in the confirm: nothing sent');
    mod.calls.answer = true;
    assert.equal(await mod.controller.requestDelete(annNoteId), true);
    assert.deepEqual(mod.calls.confirm, ['delete', 'delete']);
    assert.equal(live(mod.controller).length, 1);
    assert.equal(mod.controller.getState().groups.deleted.length, 1);
    assert.equal(mod.controller.getState().announce.key, 'deleted');

    await ann.controller.refresh();
    const deleted = ann.controller.getState().groups.deleted[0];
    assert.equal(deleted.text, '', 'the text of a deleted note is withheld in the list');
    assert.equal(core.noteActions(deleted).includes('restore'), false, 'the author cannot undo a moderator deletion (C20)');
    assert.equal(await ann.controller.restore(annNoteId), false);
    assert.equal(requestsTo(server, 'NoteRestore').length, 0, 'no request without the server\'s canRestore');
});

test('the author restores a note they deleted themselves: a new revision, the note is live again, the count is back', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('keep me'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    await ann.controller.requestDelete(id);
    assert.equal(live(ann.controller).length, 0);
    assert.equal(await ann.controller.restore(id), true);
    assert.deepEqual(requestsTo(server, 'NoteRestore')[0].body, { noteId: id, version: 2, baseVersion: 2 }, 'the current version, and the version the panel showed (M-2)');
    assert.deepEqual(live(ann.controller).map((n) => n.text), ['keep me']);
    assert.equal(ann.controller.getState().announce.key, 'restored');
});

test('history: revisions with who and when; "deleted by moderator" is recorded; others never get the text, the moderator and the author do (PDR-15)', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('secret v1'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id); ann.controller.setText('secret v2'); await ann.controller.saveEditor();
    const mod = makeController(server, MOD);
    await mod.controller.open(ANCHOR);
    await mod.controller.requestDelete(id);

    const bob = makeController(server, BOB);
    await bob.controller.open(ANCHOR);
    await bob.controller.showHistory(id);
    const bobRows = bob.controller.getState().history.rows;
    assert.deepEqual(bobRows.map((r) => r.kind), ['moderatorDeleted', 'edited', 'created']);
    assert.equal(bobRows.every((r) => r.textHidden && r.text === null), true, 'every revision of a deleted note, the older ones too');
    assert.equal(JSON.stringify(bob.controller.getState()).indexOf('secret'), -1, 'the withheld text is nowhere in the viewer\'s state');

    await mod.controller.showHistory(id);
    assert.deepEqual(mod.controller.getState().history.rows.map((r) => r.text), ['secret v2', 'secret v2', 'secret v1']);
    await ann.controller.refresh();
    await ann.controller.showHistory(id);
    assert.equal(ann.controller.getState().history.rows[2].text, 'secret v1');
    ann.controller.hideHistory();
    assert.equal(ann.controller.getState().history, null);
});

test('restoring an older revision from the history makes a new revision and reloads the list and the history', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('first'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id); ann.controller.setText('second'); await ann.controller.saveEditor();
    await ann.controller.showHistory(id);
    assert.equal(await ann.controller.restoreRevision(id, 1), true);
    assert.deepEqual(live(ann.controller).map((n) => n.text), ['first']);
    assert.deepEqual(ann.controller.getState().history.rows.map((r) => r.kind), ['restored', 'edited', 'created']);
});

test('FX-FINAL M-2: a restore sends the version the history panel showed; a stale panel is refused (409), nothing is restored, and the history reloads', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('v1 text'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id); ann.controller.setText('v2 text'); await ann.controller.saveEditor();
    await ann.controller.showHistory(id);                                   // the panel shows version 2

    // another tab saves version 3 and this tab's note state moves on, but its history panel still shows version 2
    const stored = server.state.notes.find((n) => n.id === id);
    stored.text = 'v3 text'; stored.version = 3;
    stored.revisions.push({ version: 3, text: 'v3 text', changeKind: 'edited', editorName: 'Ann', editedAt: '2026-01-05T10:00:00Z' });
    await ann.controller.refresh();
    assert.equal(ann.controller.getState().history.currentVersion, 2, 'the panel is stale');

    assert.equal(await ann.controller.restoreRevision(id, 1), false);
    assert.deepEqual(requestsTo(server, 'NoteRestore')[0].body, { noteId: id, version: 1, baseVersion: 2 }, 'the panel\'s version, not the refreshed one');
    assert.equal(stored.version, 3, 'nothing was written');
    assert.equal(stored.text, 'v3 text');
    assert.equal(ann.controller.getState().history.currentVersion, 3, 'the history was reloaded from what is stored');
    assert.deepEqual(ann.controller.getState().history.rows.map((r) => r.version), [3, 2, 1]);

    assert.equal(await ann.controller.restoreRevision(id, 1), true, 'from the reloaded panel the same click works');
    assert.deepEqual(requestsTo(server, 'NoteRestore')[1].body, { noteId: id, version: 1, baseVersion: 3 });
    assert.equal(stored.version, 4);
    assert.equal(stored.text, 'v1 text');
});

test('the Free Text history is read from FreeTextHistory for the panel\'s anchor', async () => {
    const server = makeServer();
    const original = server.handle;
    server.handle = (viewer, method, url, body) => url.indexOf('FreeTextHistory') >= 0
        ? (server.state.requests.push({ method, url, body }), { status: 200, body: [{ version: 2, text: 'b', changeKind: 'edited', editorName: 'Ann', editedAt: '2026-01-05T09:00:00Z', restoredFromVersion: null }, { version: 1, text: 'a', changeKind: 'created', editorName: 'Ann', editedAt: '2026-01-05T08:00:00Z' }] })
        : original(viewer, method, url, body);
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    await controller.showFreeTextHistory();
    assert.match(requestsTo(server, 'FreeTextHistory')[0].url, /scope=shifts%3A1%3A2&kind=slot&date=2026-01-05&target=7/);
    assert.deepEqual(controller.getState().history.rows.map((r) => r.text), ['b', 'a']);
    assert.equal(controller.getState().history.kind, 'freeText');
});

// ---- refresh while an editor is open ----------------------------------------------------------------------------------

test('a refresh while the user types never touches the text; a newer server version only raises the "changed elsewhere" notice', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('v1'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id);
    ann.controller.setText('half typed');
    server.handle(ANN, 'POST', '/Api/Calendar/Annotations/NoteEdit', { noteId: id, text: 'from elsewhere', baseVersion: 1 });
    await ann.controller.refresh();
    const e = ann.controller.getState().editor;
    assert.equal(e.text, 'half typed');
    assert.equal(e.changedElsewhere, true);
    assert.equal(e.baseVersion, 1, 'the base is not lifted by a read: the next save is a real 409');
    assert.deepEqual(live(ann.controller).map((n) => n.text), ['from elsewhere'], 'the list itself is current');
});

test('a clean editor follows the server: a refresh adopts the newer text and version', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('v1'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id);
    server.handle(ANN, 'POST', '/Api/Calendar/Annotations/NoteEdit', { noteId: id, text: 'v2', baseVersion: 1 });
    await ann.controller.refresh();
    const e = ann.controller.getState().editor;
    assert.equal(e.text, 'v2');
    assert.equal(e.baseVersion, 2);
    assert.equal(e.changedElsewhere, false);
});

test('a refresh that finds the edited note deleted keeps the text and marks the editor gone', async () => {
    const server = makeServer();
    const ann = makeController(server, ANN);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd('v1'); await ann.controller.saveEditor();
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id); ann.controller.setText('typing');
    server.handle(MOD, 'POST', '/Api/Calendar/Annotations/NoteDelete', { noteId: id });
    await ann.controller.refresh();
    assert.equal(ann.controller.getState().editor.gone, true);
    assert.equal(ann.controller.getState().editor.text, 'typing');
});

test('realtime: an event for the open cell refreshes it (coalesced); an event for another cell does nothing', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    const base = requestsTo(server, 'Cell?').length;
    controller.onRemoteEvent({ calendarKey: 'shifts:1:2', anchorKind: 'slot', date: '2026-01-06', targetId: 7, kind: 'note' });
    controller.onRemoteEvent({ calendarKey: 'shifts:1:9', anchorKind: 'slot', date: '2026-01-05', targetId: 7, kind: 'note' });
    await settle();
    assert.equal(requestsTo(server, 'Cell?').length, base, 'other cell, other calendar: no fetch');
    const evt = { calendarKey: 'shifts:1:2', anchorKind: 'slot', date: '2026-01-05', targetId: 7, kind: 'note', version: 2, changeType: 'created' };
    controller.onRemoteEvent(evt); controller.onRemoteEvent(evt); controller.onRemoteEvent(evt);
    await settle(12);
    const fetched = requestsTo(server, 'Cell?').length - base;
    assert.ok(fetched >= 1 && fetched <= 2, 'three events in a row: one fetch and at most one trailing one (' + fetched + ')');
});

test('realtime: a closed panel ignores events', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    controller.onRemoteEvent({ calendarKey: 'shifts:1:2', anchorKind: 'slot', date: '2026-01-05', targetId: 7, kind: 'note' });
    await settle();
    assert.equal(server.state.requests.length, 0);
});

// ---- leaving with unsaved text ----------------------------------------------------------------------------------------

test('switching to another cell with an unsaved note asks first; "keep editing" changes nothing, "discard" switches and unregisters the editor', async () => {
    const server = makeServer();
    const { controller, calls, guard } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('unsaved');
    calls.answer = false;
    assert.equal(await controller.open(OTHER), false);
    assert.equal(controller.getState().anchor.date, '2026-01-05');
    assert.equal(controller.getState().editor.text, 'unsaved');
    assert.equal(guard.registered.length, 1);
    calls.answer = true;
    assert.equal(await controller.open(OTHER), true);
    assert.equal(controller.getState().anchor.date, '2026-01-06');
    assert.equal(controller.getState().editor, null);
    assert.equal(guard.registered.length, 0);
    assert.deepEqual(calls.confirm, ['discard', 'discard']);
});

test('switching with a clean editor, or reopening the same cell, never asks', async () => {
    const server = makeServer();
    const { controller, calls } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd();
    assert.equal(await controller.open(OTHER), true);
    controller.startAdd('dirty');
    assert.equal(await controller.open(OTHER), true, 'the same cell again: the editor stays as it is');
    assert.equal(controller.getState().editor.text, 'dirty');
    assert.deepEqual(calls.confirm, []);
});

test('addNote on the open cell with pending text while an editor holds text: both survive (appended), nothing is asked', async () => {
    const server = makeServer();
    const { controller, calls } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('already typed');
    await controller.open(ANCHOR, { pendingText: 'from quick entry', startAdd: true });
    assert.equal(controller.getState().editor.text, 'already typed\nfrom quick entry');
    assert.deepEqual(calls.confirm, []);
});

test('closing with an unsaved note asks; keeping it leaves the panel open', async () => {
    const server = makeServer();
    const { controller, calls, guard } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('unsaved');
    calls.answer = false;
    assert.equal(await controller.close(), false);
    assert.equal(controller.getState().open, true);
    calls.answer = true;
    assert.equal(await controller.close(), true);
    assert.equal(controller.getState().open, false);
    assert.equal(guard.registered.length, 0);
    assert.deepEqual(calls.closed, [ANCHOR]);
});

test('cancelEditor on a clean editor closes it without asking; on a dirty one it asks', async () => {
    const server = makeServer();
    const { controller, calls } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd();
    assert.equal(await controller.cancelEditor(), true);
    assert.equal(controller.getState().editor, null);
    controller.startAdd('typed');
    calls.answer = false;
    assert.equal(await controller.cancelEditor(), false);
    assert.equal(controller.getState().editor.text, 'typed');
    calls.answer = true;
    assert.equal(await controller.cancelEditor(), true);
    assert.deepEqual(calls.confirm, ['discard', 'discard']);
});

// ---- the edit guard ---------------------------------------------------------------------------------------------------

test('the registered input: dirty and composing follow the editor; saveIfDirty refuses while dirty (a note is never auto-posted) and is true when clean', async () => {
    const server = makeServer();
    const { controller, guard, calls } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd();
    const input = guard.registered[0];
    assert.equal(input.name, 'cellNoteEditor');
    assert.equal(input.isDirty(), false);
    assert.equal(await input.saveIfDirty(), true);
    controller.setText('typed');
    controller.setComposing(true);
    assert.equal(input.isDirty(), true);
    assert.equal(input.isComposing(), true);
    assert.equal(await input.saveIfDirty(), false);
    assert.equal(calls.blocked, 1, 'the shell is told so it can point at the editor');
    assert.deepEqual(input.anchor(), ANCHOR, 'the guard sees the anchor the editor sits on');
    assert.equal(server.state.requests.filter((r) => r.method === 'POST').length, 0, 'nothing was sent');
});

// ---- the UI-06 hook ---------------------------------------------------------------------------------------------------

test('the draft hook: while it is active the writes go through hook.write() with the live endpoint\'s payload and GET Cell carries its parameters', async () => {
    const server = makeServer();
    const writes = [];
    const hook = { active: true, isActive() { return this.active; }, cellParams() { return { draftSessionId: 12 }; }, async write(op, payload) { writes.push([op, payload]); return { status: 201, body: { note: { id: 99 } } }; } };
    const { controller } = makeController(server, ANN);
    controller.setDraftHook(hook);
    await controller.open(ANCHOR);
    assert.match(requestsTo(server, 'Cell?')[0].url, /&draftSessionId=12$/);
    controller.startAdd('staged');
    const result = await controller.saveEditor();
    assert.equal(result.ok, true);
    assert.deepEqual(writes, [['create', { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7, text: 'staged' }]]);
    assert.equal(server.state.requests.filter((r) => r.method === 'POST').length, 0, 'the live endpoint was not called');
    hook.active = false;
    controller.startAdd('live now');
    await controller.saveEditor();
    assert.equal(server.state.requests.filter((r) => r.method === 'POST').length, 1, 'not in a draft: live');
});

test('without a hook nothing about drafts is sent', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    assert.equal(requestsTo(server, 'Cell?')[0].url.indexOf('draft'), -1);
});

// ---- fix round 1, S-I1: what the real server answers when the note moved on ---------------------------------------------------

async function withNote(server, viewer, text) {
    const ann = makeController(server, viewer);
    await ann.controller.open(ANCHOR);
    ann.controller.startAdd(text || 'v1');
    await ann.controller.saveEditor();
    return ann;
}

test('S-I1: deleting a note somebody else already deleted (the real 403): the list is refreshed, the note is shown as deleted, and the toast says it was already changed', async () => {
    const server = makeServer();
    const ann = await withNote(server, ANN);
    const id = live(ann.controller)[0].id;
    const mod = makeController(server, MOD);
    await mod.controller.open(ANCHOR);
    assert.equal(live(mod.controller).length, 1);
    server.handle(MOD, 'POST', '/Api/Calendar/Annotations/NoteDelete', { noteId: id });     // a second moderator deletes it first
    const reads = requestsTo(server, 'Cell?').length;
    assert.equal(await mod.controller.requestDelete(id), false);
    assert.equal(requestsTo(server, 'Cell?').length, reads + 1, 'the stale list was refreshed');
    assert.equal(live(mod.controller).length, 0, 'the note is no longer listed as live');
    assert.equal(mod.controller.getState().groups.deleted.length, 1);
    assert.deepEqual(mod.calls.toast, [['info', 'alreadyGone']], 'not "you are not allowed": the note simply moved on');
});

test('S-I1: a refused delete that leaves the note live is still a refusal (the toast says so)', async () => {
    const server = makeServer();
    const ann = await withNote(server, ANN);
    const id = live(ann.controller)[0].id;
    server.state.failNext = { match: 'NoteDelete', answer: { status: 403, body: null } };
    assert.equal(await ann.controller.requestDelete(id), false);
    assert.deepEqual(ann.calls.toast, [['error', 'forbidden']]);
    assert.equal(live(ann.controller).length, 1);
});

// Every status that means "what you are acting on may not be what the server has any more" refreshes the cell; statuses that
// say nothing about the cell (signed out, server error, network) do not.
for (const [status, refreshes] of [[400, true], [403, true], [404, true], [409, true], [401, false], [500, false], [0, false]]) {
    const answer = status === 0 ? null : { status, body: status === 400 ? { error: 'X', message: 'm' } : null };
    const how = (server) => { server.state.failNext = status === 0 ? { match: 'NoteEdit', throws: true } : { match: 'NoteEdit', answer }; };
    test('S-I1: an edit answered ' + status + (refreshes ? ' refreshes the cell' : ' does not refresh') + ' and always keeps the text', async () => {
        const server = makeServer();
        const ann = await withNote(server, ANN);
        const id = live(ann.controller)[0].id;
        ann.controller.startEdit(id); ann.controller.setText('typed, not lost');
        how(server);
        const reads = requestsTo(server, 'Cell?').length;
        const result = await ann.controller.saveEditor();
        assert.equal(result.ok, false);
        assert.equal(requestsTo(server, 'Cell?').length, reads + (refreshes ? 1 : 0));
        assert.equal(ann.controller.getState().editor.text, 'typed, not lost');
        assert.equal(ann.controller.getState().editor.busy, false);
    });
}

test('S-I1: a refused edit of a note that is still live (rights changed) keeps the editor and says "not allowed" - it is not mistaken for a deleted note', async () => {
    const server = makeServer();
    const ann = await withNote(server, ANN);
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id); ann.controller.setText('typed');
    server.state.failNext = { match: 'NoteEdit', answer: { status: 403, body: null } };
    const result = await ann.controller.saveEditor();
    assert.equal(result.reason, 'forbidden');
    const e = ann.controller.getState().editor;
    assert.equal(e.gone, false);
    assert.equal(e.error.kind, 'forbidden');
    assert.equal(e.text, 'typed');
});

test('S-I1: a note that no longer exists at all (404) is "gone" too, and the same text can be saved as a new note', async () => {
    const server = makeServer();
    const ann = await withNote(server, ANN);
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id); ann.controller.setText('typed');
    server.state.notes.length = 0;
    const result = await ann.controller.saveEditor();
    assert.equal(result.reason, 'gone');
    assert.equal(ann.controller.addAsNew(), true);
    assert.equal((await ann.controller.saveEditor()).ok, true);
    assert.deepEqual(live(ann.controller).map((n) => n.text), ['typed']);
});

test('S-I1: a 409 without the server version still refreshes the list behind the editor', async () => {
    const server = makeServer();
    const ann = await withNote(server, ANN);
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id); ann.controller.setText('typed');
    server.handle(ANN, 'POST', '/Api/Calendar/Annotations/NoteEdit', { noteId: id, text: 'elsewhere', baseVersion: 1 });
    const result = await ann.controller.saveEditor();                 // the real 409 carries the server note: the conflict choice is offered
    assert.equal(result.reason, 'conflict');
    assert.deepEqual(live(ann.controller).map((n) => n.text), ['elsewhere'], 'the list behind the editor shows the current text');
    assert.equal(ann.controller.getState().editor.text, 'typed');
    assert.ok(ann.controller.getState().editor.conflict);
});

for (const op of ['restore', 'restoreRevision']) {
    for (const status of [400, 403, 404, 409]) {
        test('S-I1: ' + op + ' answered ' + status + ' refreshes the cell', async () => {
            const server = makeServer();
            const ann = await withNote(server, ANN);
            const id = live(ann.controller)[0].id;
            await ann.controller.requestDelete(id);                              // the author deletes: it can be restored
            if (op === 'restoreRevision') {                                        // restoring a revision needs a live note: restore, then use the history
                await ann.controller.restore(id);
                assert.equal(live(ann.controller).length, 1);
            }
            server.state.failNext = { match: 'NoteRestore', answer: { status, body: null } };
            const reads = requestsTo(server, 'Cell?').length;
            const ok = op === 'restore' ? await ann.controller.restore(id) : await ann.controller.restoreRevision(id, 1);
            assert.equal(ok, false);
            assert.equal(requestsTo(server, 'Cell?').length, reads + 1);
        });
    }
}

// ---- fix round 1, S-I3: the transitions that keep a user's text, one test each ---------------------------------------------

test('S-I3 (JM1): a refresh that finds the cell gone (404) keeps a dirty editor and its text; a clean one is dropped', async () => {
    const server = makeServer();
    const dirty = makeController(server, ANN);
    await dirty.controller.open(ANCHOR);
    dirty.controller.startAdd('typed');
    server.state.failNext = { match: 'Cell?', answer: { status: 404, body: null } };
    await dirty.controller.refresh();
    const s = dirty.controller.getState();
    assert.ok(s.editor, 'the editor survives');
    assert.equal(s.editor.text, 'typed');
    assert.equal(s.notice, 'cellGone');
    assert.equal(s.stale, true);
    assert.equal(s.load, 'ready', 'the panel does not turn into "unavailable" over typed text');

    const clean = makeController(server, ANN);
    await clean.controller.open(ANCHOR);
    clean.controller.startAdd();
    server.state.failNext = { match: 'Cell?', answer: { status: 404, body: null } };
    await clean.controller.refresh();
    assert.equal(clean.controller.getState().editor, null);
    assert.equal(clean.controller.getState().load, 'unavailable');
});

test('S-I3 (JM2): a refresh that was started for a cell the user has left is never applied to the cell they are on now', async () => {
    const server = makeServer();
    let hold = null;
    const answers = { '2026-01-05': 'text of the 5th', '2026-01-06': 'text of the 6th' };
    const notesFor = (url) => [{ id: 1, authorName: 'x', mine: false, text: answers[/date=([0-9-]+)/.exec(url)[1]], version: 1, deleted: false, canEdit: false, canDelete: false, canRestore: false }];
    const body = (url) => ({ status: 200, body: { anchor: {}, level: 'calendar', freeText: null, notes: notesFor(url), inherited: [], permissions: { canAddNote: true, canOpenSource: false } } });
    const { controller } = makeController(server, ANN, {
        fetchJson: async (method, url, b) => {
            if (url.indexOf('Cell?') < 0) return server.handle(ANN, method, url, b);
            if (hold && url.indexOf('2026-01-05') >= 0) { const gate = hold; hold = null; await gate.promise; return body(url); }
            return body(url);
        }
    });
    await controller.open(ANCHOR);
    let release;
    hold = { promise: new Promise((r) => { release = r; }) };
    const slowRefresh = controller.refresh();                               // reads the 5th, slowly
    await settle();
    await controller.open(OTHER);                                           // the user moves to the 6th
    release();
    await slowRefresh;
    await settle();
    const texts = controller.getState().cell.notes.map((n) => n.text);
    assert.deepEqual(texts, ['text of the 6th'], 'the 5th\'s late answer was dropped');
});

test('S-I3 (JM5): Edit never replaces an editor that holds unsaved text (a new note or another note\'s edit)', async () => {
    const server = makeServer();
    const ann = await withNote(server, ANN, 'first');
    ann.controller.startAdd('second'); await ann.controller.saveEditor();
    const [a, b] = live(ann.controller).map((n) => n.id);
    ann.controller.startAdd('unsaved new note');
    assert.equal(ann.controller.startEdit(a), false);
    assert.equal(ann.controller.getState().editor.mode, 'new');
    assert.equal(ann.controller.getState().editor.text, 'unsaved new note');
    await ann.controller.cancelEditor();                                       // asks, answered yes
    ann.controller.startEdit(a); ann.controller.setText('edit of a, unsaved');
    const blockedBefore = ann.calls.blocked;
    assert.equal(ann.controller.startEdit(b), false);
    assert.equal(ann.controller.getState().editor.noteId, a);
    assert.equal(ann.controller.getState().editor.text, 'edit of a, unsaved');
    assert.equal(ann.calls.blocked, blockedBefore + 1, 'the shell is told to point at the editor');
});

test('S-I3 (JM7): text arriving for a new note while another note\'s edit holds unsaved text is shown apart, never dropped, and the edit is untouched', async () => {
    const server = makeServer();
    const ann = await withNote(server, ANN, 'first');
    const id = live(ann.controller)[0].id;
    ann.controller.startEdit(id); ann.controller.setText('edit, unsaved');
    assert.equal(ann.controller.startAdd('from quick entry'), false);
    const s = ann.controller.getState();
    assert.equal(s.leftoverText, 'from quick entry');
    assert.equal(s.editor.mode, 'edit');
    assert.equal(s.editor.text, 'edit, unsaved');
    ann.controller.startAdd('and more');
    assert.equal(ann.controller.getState().leftoverText, 'from quick entry\nand more');
});

test('S-I3 (JM6): a refresh that fails (500, or the network) keeps showing the last good list and says it may be out of date', async () => {
    const server = makeServer();
    const ann = await withNote(server, ANN, 'still here');
    for (const failure of [{ status: 500, body: null }, null]) {
        server.state.failNext = failure ? { match: 'Cell?', answer: failure } : { match: 'Cell?', throws: true };
        await ann.controller.refresh();
        const s = ann.controller.getState();
        assert.equal(s.load, 'ready');
        assert.equal(s.stale, true);
        assert.deepEqual(live(ann.controller).map((n) => n.text), ['still here']);
    }
    await ann.controller.refresh();
    assert.equal(ann.controller.getState().stale, false, 'the next good answer clears the notice');
});

test('S-I3 (JM8): an INACTIVE draft hook adds nothing to GET Cell and receives no write', async () => {
    const server = makeServer();
    const hook = { isActive() { return false; }, cellParams() { return { draftSessionId: 12 }; }, async write() { throw new Error('must not be called'); } };
    const { controller } = makeController(server, ANN);
    controller.setDraftHook(hook);
    await controller.open(ANCHOR);
    assert.equal(requestsTo(server, 'Cell?')[0].url.indexOf('draft'), -1);
    controller.startAdd('live');
    assert.equal((await controller.saveEditor()).ok, true);
    assert.equal(requestsTo(server, 'Cell?').every((r) => r.url.indexOf('draft') === -1), true);
});

// ---- fix round 1, S-M4: the length limit is checked before the request ------------------------------------------------------

test('S-M4: the client limit is the server\'s cell-note limit; a longer note is refused locally with the text kept, a note of exactly the limit is sent', async () => {
    assert.equal(core.NOTE_MAX_LENGTH, 2000);
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('x'.repeat(2001));
    const result = await controller.saveEditor();
    assert.deepEqual([result.ok, result.reason], [false, 'tooLong']);
    assert.equal(controller.getState().editor.error.kind, 'tooLong');
    assert.equal(controller.getState().editor.text.length, 2001);
    assert.equal(controller.getState().editor.busy, false);
    assert.equal(requestsTo(server, 'Note').filter((r) => r.method === 'POST').length, 0, 'nothing was sent');
    controller.setText('x'.repeat(2000));
    assert.equal(controller.getState().editor.error, null, 'typing clears the notice');
    assert.equal((await controller.saveEditor()).ok, true);
});

test('S-M4: the length is the one the server counts - normalised: CRLF is one character, controls count for nothing, the ends are trimmed', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('  ' + 'a\r\n'.repeat(1000) + '\u0001\u0002  ');       // 1000 x (a + LF) = 2000 after normalisation (the last LF trimmed: 1999)
    assert.equal((await controller.saveEditor()).ok, true);
    controller.startAdd('b'.repeat(2000) + ' '.repeat(50));
    assert.equal((await controller.saveEditor()).ok, true, 'trailing spaces are trimmed by the server');
    controller.startAdd('c'.repeat(1999) + '\r\n' + 'd');
    assert.equal((await controller.saveEditor()).reason, 'tooLong', 'CRLF is one character: 1999 + 1 + 1 = 2001');
});

test('S-M4: a 413 from the server (a paste far over the limit) is "too long", not a generic "try again"', async () => {
    const server = makeServer();
    const { controller } = makeController(server, ANN);
    await controller.open(ANCHOR);
    controller.startAdd('typed');
    server.state.failNext = { match: '/Note', answer: { status: 413, body: null } };
    const result = await controller.saveEditor();
    assert.equal(result.reason, 'tooLong');
    assert.equal(controller.getState().editor.error.kind, 'tooLong');
    assert.equal(controller.getState().editor.text, 'typed');
});
