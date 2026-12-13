'use strict';
// UI-06: the DOM-free cores of wwwroot/js/calendar-draft-commit.js — the staging transport (what the Free Text editor's
// queue and the notes panel send while the page is in the caller's Draft session) and the commit flow (flush -> preview ->
// clash dialog -> commit -> 409 asks again). The staging transport is also run under the REAL runtime of
// calendar-annotations.js, so "an editor's save in a draft is a staged change" is shown end to end.
const test = require('node:test');
const assert = require('node:assert');
const { jsPath, loadCore, settle, deferred } = require('./helpers');

const draft = require(jsPath('calendar-draft-commit.js'));

const ANCHOR = { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100 };

/** A scripted server: route(method, url, body) -> { status, body }; every call is recorded. */
function server(route) {
    const calls = [];
    return {
        calls,
        request(method, url, body, signal) {
            calls.push({ method, url, body: body === undefined ? null : body });
            return Promise.resolve(route(method, url, body, signal));
        }
    };
}

function staging(route, options) {
    const srv = server(route);
    const notices = [];
    const staged = [];
    const s = draft.createStaging(Object.assign({
        sessionId: () => 7,
        request: srv.request,
        notify: (message) => notices.push(message),
        afterNoteStaged: (anchor) => staged.push(anchor)
    }, options || {}));
    return { s, srv, notices, staged };
}

// ---- overlayCell ---------------------------------------------------------------------------------------------------------

test('overlayCell: the staged Free Text replaces the text and keeps the LIVE version; without a staged value nothing changes', () => {
    const live = { freeText: { text: 'live', version: 4, updatedByName: 'Dana', updatedAt: 'x' }, notes: [], permissions: { canWriteFreeText: true } };
    assert.deepStrictEqual(draft.overlayCell(live), live);
    const body = Object.assign({}, live, { staged: { freeText: { changeId: 3, text: 'mine', baseVersion: 4 }, notes: [] } });
    const shown = draft.overlayCell(body);
    assert.strictEqual(shown.freeText.text, 'mine');
    assert.strictEqual(shown.freeText.version, 4);
    assert.strictEqual(shown.freeText.staged, true);
    assert.strictEqual(shown.freeText.liveChanged, false);
    assert.strictEqual(body.freeText.text, 'live', 'the answer itself is not mutated');
});

test('overlayCell: a staged text on a cell that never had one has version 0; a staged clear is an empty text; a moved live version is flagged', () => {
    const never = draft.overlayCell({ freeText: null, notes: [], staged: { freeText: { changeId: 1, text: 'first', baseVersion: 0 }, notes: [] } });
    assert.deepStrictEqual([never.freeText.text, never.freeText.version], ['first', 0]);
    const cleared = draft.overlayCell({ freeText: { text: 'live', version: 2 }, notes: [], staged: { freeText: { changeId: 1, text: '', baseVersion: 2 }, notes: [] } });
    assert.deepStrictEqual([cleared.freeText.text, cleared.freeText.version], ['', 2]);
    const moved = draft.overlayCell({ freeText: { text: 'theirs', version: 3 }, notes: [], staged: { freeText: { changeId: 1, text: 'mine', baseVersion: 2 }, notes: [] } });
    assert.strictEqual(moved.freeText.liveChanged, true);
});

test('overlayCell: staged notes — an add is listed as a draft note without actions, an edit shows the staged text, a delete is marked; restore is never offered in a draft', () => {
    const body = {
        freeText: null,
        notes: [
            { id: 11, text: 'old', version: 2, mine: true, deleted: false, canEdit: true, canDelete: true, canRestore: false },
            { id: 12, text: 'to go', version: 1, mine: true, deleted: false, canEdit: true, canDelete: true, canRestore: false },
            { id: 13, text: '', version: 3, mine: true, deleted: true, canEdit: false, canDelete: false, canRestore: true }
        ],
        staged: {
            freeText: null,
            notes: [
                { changeId: 5, op: 'noteAdd', noteId: null, stagedNoteKey: 'k1', text: 'brand new' },
                { changeId: 6, op: 'noteEdit', noteId: 11, stagedNoteKey: null, text: 'edited in draft' },
                { changeId: 7, op: 'noteDelete', noteId: 12, stagedNoteKey: null, text: null }
            ]
        }
    };
    const shown = draft.overlayCell(body);
    const byId = (id) => shown.notes.find((n) => n.id === id);
    assert.strictEqual(byId(11).text, 'edited in draft');
    assert.strictEqual(byId(11).staged, 'edit');
    assert.strictEqual(byId(11).version, 2);
    assert.strictEqual(byId(12).staged, 'delete');
    assert.strictEqual(byId(12).canEdit, false, 'a note staged for deletion is not edited');
    assert.strictEqual(byId(13).canRestore, false, 'restore is not a draft operation');
    const added = shown.notes.find((n) => n.staged === 'add');
    assert.strictEqual(added.text, 'brand new');
    assert.strictEqual(added.id, 'staged-5');
    assert.deepStrictEqual([added.canEdit, added.canDelete, added.canRestore, added.mine, added.deleted], [false, false, false, true, false]);
    assert.strictEqual(body.notes[0].text, 'old', 'the answer itself is not mutated');
});

// ---- the staging transport --------------------------------------------------------------------------------------------------

test('staging: inactive without a session id; active with one', () => {
    assert.strictEqual(staging(() => ({ status: 200, body: {} }), { sessionId: () => null }).s.isActive(), false);
    assert.strictEqual(staging(() => ({ status: 200, body: {} })).s.isActive(), true);
});

const CELL = { freeText: { text: 'live', version: 4, updatedByName: 'Dana', updatedAt: 'x' }, notes: [], permissions: { canWriteFreeText: true }, staged: { freeText: null, notes: [] } };

test('staging: a Free Text save goes to Draft/FreeText with the session id and never to the live endpoint; the answer is shaped for the queue', async () => {
    const { s, srv } = staging((method) => (method === 'GET' ? { status: 200, body: CELL } : { status: 200, body: { changeId: 9, staged: true } }));
    const answer = await s.postFreeText(ANCHOR, 'hello', 4);
    const posts = srv.calls.filter((c) => c.method === 'POST');
    assert.strictEqual(posts.length, 1);
    assert.strictEqual(posts[0].url, '/Api/Calendar/Annotations/Draft/FreeText');
    assert.deepStrictEqual(posts[0].body, { draftSessionId: 7, scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100, text: 'hello' });
    assert.ok(srv.calls.every((c) => c.url !== '/Api/Calendar/Annotations/FreeText'));
    assert.strictEqual(answer.status, 200);
    assert.strictEqual(answer.body.version, 4, 'the live version does not move: the queue keeps its base');
    assert.strictEqual(answer.body.staged, true);
    assert.strictEqual(answer.body.changeId, 9);
});

test('staging: text typed over an OLDER live version is not staged the first time — it comes back as the live conflict (the server would record the newer version as its base and the commit would not ask)', async () => {
    const { s, srv } = staging((method) => (method === 'GET' ? { status: 200, body: CELL } : { status: 200, body: { changeId: 9, staged: true } }));
    const answer = await s.postFreeText(ANCHOR, 'typed on v3', 3);
    assert.strictEqual(answer.status, 409);
    assert.deepStrictEqual(answer.body, { server: CELL.freeText });
    assert.strictEqual(srv.calls.filter((c) => c.method === 'POST').length, 0, 'nothing was staged');
    assert.match(srv.calls[0].url, /Cell\?.*draftSessionId=7$/);

    // The user saw the live text and chose to overwrite: the base is now the live version, and it is staged.
    assert.strictEqual((await s.postFreeText(ANCHOR, 'typed on v3', 4)).status, 200);
});

test('staging: once the anchor has a staged value its base is the first staging\'s — a later live change does not stop the drafter saving again (the commit asks)', async () => {
    const moved = Object.assign({}, CELL, { freeText: Object.assign({}, CELL.freeText, { version: 6 }), staged: { freeText: { changeId: 9, text: 'mine', baseVersion: 4 }, notes: [] } });
    const { s, srv } = staging((method) => (method === 'GET' ? { status: 200, body: moved } : { status: 200, body: { changeId: 9, staged: true } }));
    const answer = await s.postFreeText(ANCHOR, 'mine, again', 4);
    assert.strictEqual(answer.status, 200);
    assert.strictEqual(srv.calls.filter((c) => c.method === 'POST').length, 1);
});

test('staging: a cell that cannot be read is not staged blind', async () => {
    const { s, srv } = staging((method) => (method === 'GET' ? { status: 403, body: null } : { status: 200, body: { changeId: 9, staged: true } }));
    assert.strictEqual((await s.postFreeText(ANCHOR, 'x', 0)).status, 403);
    assert.strictEqual(srv.calls.filter((c) => c.method === 'POST').length, 0);
});

test('staging: DRAFT_INACTIVE on a save is handed back as a failure with the server message, said once; later saves still never go live', async () => {
    const { s, srv, notices } = staging(() => ({ status: 409, body: { error: 'DRAFT_INACTIVE', message: 'The draft is no longer active.' } }));
    const first = await s.postFreeText(ANCHOR, 'typed', 0);
    const second = await s.postFreeText(ANCHOR, 'typed more', 0);
    assert.strictEqual(first.status, 409);
    assert.strictEqual(first.body.error, 'DRAFT_INACTIVE');
    assert.strictEqual(second.status, 409);
    assert.deepStrictEqual(notices, ['The draft is no longer active.']);
    assert.ok(srv.calls.every((c) => c.url.indexOf('draftSessionId=7') !== -1 || c.url.indexOf('/Draft/') !== -1), 'nothing is asked of a live endpoint');
    assert.strictEqual(s.isActive(), true, 'the page still stages: nothing typed in a draft is ever written live');

    // The session ends between the read and the stage: the POST's refusal is handed back the same way.
    const late = staging((method) => (method === 'GET' ? { status: 200, body: CELL } : { status: 409, body: { error: 'DRAFT_INACTIVE', message: 'gone' } }));
    const answer = await late.s.postFreeText(ANCHOR, 'typed', 4);
    assert.strictEqual(answer.status, 409);
    assert.deepStrictEqual(late.notices, ['gone']);
    assert.ok(late.srv.calls.every((c) => c.url !== '/Api/Calendar/Annotations/FreeText'));
});

test('staging: GET Cell carries the session id and comes back overlaid; a session that ended reads the live cell instead', async () => {
    const live = { freeText: { text: 'live', version: 2 }, notes: [], permissions: { canWriteFreeText: true } };
    const a = staging((method, url) => ({ status: 200, body: Object.assign({}, live, { staged: { freeText: { changeId: 1, text: 'mine', baseVersion: 2 }, notes: [] } }) }));
    const cell = await a.s.fetchCell(ANCHOR);
    assert.match(a.srv.calls[0].url, /^\/Api\/Calendar\/Annotations\/Cell\?scope=shifts%3A1%3A1&kind=slot&date=2026-12-14&target=100&draftSessionId=7$/);
    assert.strictEqual(cell.body.freeText.text, 'mine');

    const b = staging((method, url) => (url.indexOf('draftSessionId') !== -1
        ? { status: 409, body: { error: 'DRAFT_INACTIVE', message: 'gone' } }
        : { status: 200, body: live }));
    const read = await b.s.fetchCell(ANCHOR);
    assert.strictEqual(read.status, 200);
    assert.strictEqual(read.body.freeText.text, 'live');
    assert.strictEqual(b.srv.calls.length, 2);
    assert.deepStrictEqual(b.notices, ['gone']);
    await b.s.fetchCell(ANCHOR);
    assert.strictEqual(b.srv.calls.length, 3, 'once the session is known to be over, reads go straight to the live cell');
});

test('staging: the fragment of a patch is fetched with the session id (and compact in the month view)', async () => {
    const { s, srv } = staging(() => ({ status: 200, body: { version: 2, html: '<div class="cal-annot cal-annot--draft"></div>', indicators: [] } }));
    const answer = await s.fetchFragment(ANCHOR, { compact: true });
    assert.match(srv.calls[0].url, /^\/Api\/Calendar\/Annotations\/CellFragment\?scope=shifts%3A1%3A1&kind=slot&date=2026-12-14&target=100&compact=1&draftSessionId=7$/);
    assert.strictEqual(answer.status, 200);
    await s.fetchFragment({ scope: 'shifts:1:1', kind: 'header', date: '2026-12-14', target: 0 }, { compact: true });
    assert.ok(srv.calls[1].url.indexOf('compact') === -1, 'a date header has no compact variant');
});

test('notes hook: create / edit / delete go to the Draft endpoints with the session id; the grid cell is refreshed; restore is refused locally', async () => {
    const { s, srv, staged } = staging(() => ({ status: 200, body: { changeId: 1, staged: true } }));
    const hook = s.notesHook;
    assert.strictEqual(hook.isActive(), true);
    assert.deepStrictEqual(hook.cellParams(), { draftSessionId: 7 });

    await hook.write('create', { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100, text: 'n' });
    await hook.write('edit', { noteId: 11, text: 'e', baseVersion: 2 });
    await hook.write('delete', { noteId: 12 });
    const refused = await hook.write('restore', { noteId: 13, version: 1 });

    assert.deepStrictEqual(srv.calls.map((c) => c.url), [
        '/Api/Calendar/Annotations/Draft/Note', '/Api/Calendar/Annotations/Draft/NoteEdit', '/Api/Calendar/Annotations/Draft/NoteDelete']);
    assert.deepStrictEqual(srv.calls[0].body, { draftSessionId: 7, scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100, text: 'n' });
    assert.deepStrictEqual(srv.calls[1].body, { draftSessionId: 7, noteId: 11, text: 'e' });
    assert.deepStrictEqual(srv.calls[2].body, { draftSessionId: 7, noteId: 12 });
    assert.strictEqual(refused.status, 409);
    assert.strictEqual(staged.length, 3);
    assert.deepStrictEqual(staged[0], { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100 });
    assert.strictEqual(staged[1], null, 'an edit names only the note: the page refreshes the open cell');
    assert.strictEqual(typeof hook.cellView, 'function');
});

test('notes hook: an edit typed over an OLDER version of the note is not staged the first time - it comes back as the live conflict; with the newer version as its base, or once the note has a staged edit, it is staged', async () => {
    const note = (version) => ({ id: 11, text: 'theirs v' + version, version, mine: true, deleted: false, canEdit: true, canDelete: true, canRestore: false });
    let cell = { freeText: null, notes: [note(3)], staged: { freeText: null, notes: [] } };
    const { s, srv, staged } = staging((method) => (method === 'GET' ? { status: 200, body: cell } : { status: 200, body: { changeId: 4, staged: true } }),
        { notesAnchor: () => ANCHOR });
    const stale = await s.notesHook.write('edit', { noteId: 11, text: 'typed on v2', baseVersion: 2 });
    assert.strictEqual(stale.status, 409);
    assert.deepStrictEqual(stale.body, { server: note(3) });
    assert.strictEqual(srv.calls.filter((c) => c.method === 'POST').length, 0, 'nothing was staged');
    assert.match(srv.calls[0].url, /Cell\?.*draftSessionId=7$/);
    assert.strictEqual(staged.length, 0);

    assert.strictEqual((await s.notesHook.write('edit', { noteId: 11, text: 'typed on v2', baseVersion: 3 })).status, 200);
    assert.deepStrictEqual(srv.calls.filter((c) => c.method === 'POST')[0].body, { draftSessionId: 7, noteId: 11, text: 'typed on v2' });

    // The note already has a staged edit (its base is the first staging's): a later live change does not stop the drafter.
    cell = { freeText: null, notes: [note(5)], staged: { freeText: null, notes: [{ changeId: 4, op: 'noteEdit', noteId: 11, text: 'typed on v2' }] } };
    assert.strictEqual((await s.notesHook.write('edit', { noteId: 11, text: 'again', baseVersion: 3 })).status, 200);

    // A cell that cannot be read is not staged blind; a note that is gone is left to the staging endpoint (404).
    const blind = staging((method) => (method === 'GET' ? { status: 500, body: null } : { status: 200, body: { changeId: 4, staged: true } }), { notesAnchor: () => ANCHOR });
    assert.strictEqual((await blind.s.notesHook.write('edit', { noteId: 11, text: 'x', baseVersion: 2 })).status, 500);
    assert.strictEqual(blind.srv.calls.filter((c) => c.method === 'POST').length, 0);
    const gone = staging((method) => (method === 'GET' ? { status: 200, body: { freeText: null, notes: [], staged: { freeText: null, notes: [] } } } : { status: 404, body: null }), { notesAnchor: () => ANCHOR });
    assert.strictEqual((await gone.s.notesHook.write('edit', { noteId: 11, text: 'x', baseVersion: 2 })).status, 404);
});

test('notes hook: a refused staging is passed through untouched and refreshes nothing', async () => {
    const { s, staged } = staging(() => ({ status: 403, body: null }));
    const answer = await s.notesHook.write('create', { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100, text: 'n' });
    assert.strictEqual(answer.status, 403);
    assert.strictEqual(staged.length, 0);
});

// ---- under the REAL runtime of calendar-annotations.js ---------------------------------------------------------------

function runtimeOver(route) {
    const core = loadCore();
    const st = staging(route);
    const applied = [];
    const runtime = core.createRuntime({
        post: (anchor, text, base, signal) => st.s.postFreeText(anchor, text, base, signal),
        fetchCell: (anchor, signal) => st.s.fetchCell(anchor, signal),
        fetchFragment: (anchor, view, signal) => st.s.fetchFragment(anchor, view, signal)
            .then((answer) => (answer.status === 200 && answer.body && typeof answer.body.version === 'number' ? answer.body : null)),
        getView: () => ({ scopeKey: 'shifts:1:1', calendarKey: 'shifts:1:1', tabId: null, startDate: '2026-12-13', endDate: '2026-12-19', compact: false }),
        dom: {
            cells: () => [{ version: null, hasContainer: false }],
            applyTo: (cell, fragment) => applied.push(fragment),
            applyIndicators: () => {}
        },
        refreshGrid: () => {}, refresh: () => {}, reload: () => {}, navigateTo: () => {}
    });
    return { runtime, st, applied };
}

test('runtime: an editor opened in a draft shows the staged text, and its save is ONE staged change (no live POST) followed by a draft fragment patch', async () => {
    let stagedText = 'earlier draft';
    const { runtime, st, applied } = runtimeOver((method, url, body) => {
        if (method === 'POST') { stagedText = body.text; return { status: 200, body: { changeId: 3, staged: true } }; }
        if (url.indexOf('/CellFragment?') !== -1) return { status: 200, body: { version: 5, html: '<div class="cal-annot cal-annot--draft">' + stagedText + '</div>', indicators: [] } };
        return { status: 200, body: { freeText: { text: 'live', version: 5 }, notes: [], permissions: { canWriteFreeText: true },
            staged: { freeText: { changeId: 3, text: stagedText, baseVersion: 5 }, notes: [] } } };
    });

    const cell = await runtime.readCell(ANCHOR);
    assert.strictEqual(cell.ok, true);
    assert.strictEqual(cell.text, 'earlier draft');
    assert.strictEqual(cell.version, 5);

    const result = await cell.opening.save('new draft text');
    await settle();
    assert.strictEqual(result.ok, true);
    assert.strictEqual(cell.opening.text, 'new draft text');
    const posts = st.srv.calls.filter((c) => c.method === 'POST');
    assert.strictEqual(posts.length, 1);
    assert.strictEqual(posts[0].url, '/Api/Calendar/Annotations/Draft/FreeText');
    assert.ok(st.srv.calls.every((c) => c.url !== '/Api/Calendar/Annotations/FreeText'), 'nothing is written live');
    assert.strictEqual(applied.length, 1, 'the cell is patched from the draft fragment');
    assert.match(applied[0].html, /new draft text/);
    assert.strictEqual(await runtime.guard.saveAll(), true);
});

test('runtime: a draft that ended keeps the typed text as a failed save (saveAll false), never a live write', async () => {
    const { runtime, st } = runtimeOver((method, url) => {
        if (method === 'POST') return { status: 409, body: { error: 'DRAFT_INACTIVE', message: 'The draft is no longer active.' } };
        return { status: 200, body: { freeText: null, notes: [], permissions: { canWriteFreeText: true }, staged: { freeText: null, notes: [] } } };
    });
    const cell = await runtime.readCell(ANCHOR);
    const result = await cell.opening.save('typed in a dead draft');
    assert.strictEqual(result.ok, false);
    assert.strictEqual(result.text, 'typed in a dead draft');
    assert.strictEqual(result.error, 'DRAFT_INACTIVE');
    assert.strictEqual(await runtime.guard.saveAll(), false, 'a commit or a navigation is held: the text is not stored anywhere');
    assert.deepStrictEqual(st.notices, ['The draft is no longer active.']);
    assert.ok(st.srv.calls.every((c) => c.url !== '/Api/Calendar/Annotations/FreeText'));
});

test('runtime: someone else\'s live change to an anchor with a staged value re-fetches the DRAFT fragment (the staged display is not overwritten)', async () => {
    const { runtime, st, applied } = runtimeOver((method, url) => {
        if (url.indexOf('/CellFragment?') !== -1) {
            return { status: 200, body: { version: 6, html: '<div class="cal-annot cal-annot--draft"><span class="cal-annot__draft cal-annot__draft--live-changed"></span></div>', indicators: [] } };
        }
        return { status: 500, body: null };
    });
    const verdict = runtime.patcher.onAnnotationChanged({
        scopeKey: 'shifts:1:1', calendarKey: 'shifts:1:1', tabId: null, anchorKind: 'slot', date: '2026-12-14', targetId: 100,
        kind: 'freeText', version: 6, changeType: 'saved'
    });
    await settle();
    assert.strictEqual(verdict, 'patched');
    assert.match(st.srv.calls[0].url, /CellFragment\?.*draftSessionId=7$/);
    assert.match(applied[0].html, /cal-annot__draft--live-changed/);
});

// ---- the commit flow ------------------------------------------------------------------------------------------------

const CLASH = {
    changeId: 31, op: 'freeTextSet', anchor: ANCHOR,
    live: { text: 'theirs', version: 6, updatedByName: 'Dana', updatedAt: '2026-12-14T08:00:00Z', deleted: false },
    draft: { text: 'mine' }, keepLiveOnly: false
};

function flowOver(route, options) {
    options = options || {};
    const srv = server(route);
    const dialogs = [];
    const order = [];
    const flow = draft.createCommitFlow({
        saveAll: () => { order.push('saveAll'); return Promise.resolve(options.saveAll === undefined ? true : options.saveAll); },
        sessionId: () => 7,
        request: (method, url, body) => { order.push(method + ' ' + url.split('?')[0]); return srv.request(method, url, body); },
        choose: (clashes, context) => {
            order.push('dialog');
            dialogs.push({ clashes, context });
            return Promise.resolve(options.choose ? options.choose(clashes, context, dialogs.length) : null);
        }
    });
    return { flow, srv, dialogs, order };
}

const COMMIT = { commitUrl: '/Calendar/Table?handler=CommitDraft', payload: { draftSessionId: 7 } };
const OK = { status: 200, body: { success: true, skipped: [], unauthorized: [], issues: [], annotationsApplied: 1, annotationsNotPublished: 0 } };

test('commit: flush, then preview, then the commit — in that order; no clash means no dialog and an empty resolution list', async () => {
    const { flow, srv, order, dialogs } = flowOver((method, url) => (method === 'GET' ? { status: 200, body: { clashes: [] } } : OK));
    const result = await flow.commit(COMMIT);
    assert.deepStrictEqual(order, ['saveAll', 'GET /Api/Calendar/Annotations/Draft/CommitPreview', 'POST /Calendar/Table']);
    assert.strictEqual(srv.calls[0].url, '/Api/Calendar/Annotations/Draft/CommitPreview?draftSessionId=7');
    assert.deepStrictEqual(srv.calls[1].body, { draftSessionId: 7, annotationResolutions: [] });
    assert.strictEqual(dialogs.length, 0);
    assert.strictEqual(result.committed, true);
    assert.strictEqual(result.data.annotationsApplied, 1);
});

test('commit: text that could not be saved holds the commit — nothing is asked of the server', async () => {
    const { flow, srv } = flowOver(() => OK, { saveAll: false });
    const result = await flow.commit(COMMIT);
    assert.deepStrictEqual(result, { committed: false, reason: 'unsaved' });
    assert.strictEqual(srv.calls.length, 0);
});

test('commit: a clash opens the dialog; Use draft echoes the live version the user was shown; Keep live sends none', async () => {
    const second = Object.assign({}, CLASH, { changeId: 32 });
    const { flow, srv, dialogs } = flowOver((method) => (method === 'GET' ? { status: 200, body: { clashes: [CLASH, second] } } : OK), {
        choose: () => [{ changeId: 31, choice: 'useDraft', liveVersion: 6 }, { changeId: 32, choice: 'keepLive' }]
    });
    const result = await flow.commit(COMMIT);
    assert.strictEqual(dialogs.length, 1);
    assert.strictEqual(dialogs[0].clashes.length, 2);
    assert.deepStrictEqual(srv.calls[1].body.annotationResolutions, [
        { changeId: 31, choice: 'useDraft', liveVersion: 6 }, { changeId: 32, choice: 'keepLive' }]);
    assert.strictEqual(result.committed, true);
});

test('commit: a cancelled dialog commits nothing', async () => {
    const { flow, srv } = flowOver((method) => (method === 'GET' ? { status: 200, body: { clashes: [CLASH] } } : OK), { choose: () => null });
    const result = await flow.commit(COMMIT);
    assert.deepStrictEqual(result, { committed: false, reason: 'cancelled' });
    assert.ok(srv.calls.every((c) => c.method === 'GET'), 'no commit was posted');
});

test('commit: 409 ANNOTATION_CLASHES (a live edit between preview and commit) asks again with the returned list; nothing was applied; the second answer commits', async () => {
    const moved = Object.assign({}, CLASH, { live: Object.assign({}, CLASH.live, { text: 'theirs again', version: 7 }) });
    let posts = 0;
    const { flow, srv, dialogs } = flowOver((method) => {
        if (method === 'GET') return { status: 200, body: { clashes: [CLASH] } };
        posts++;
        return posts === 1 ? { status: 409, body: { success: false, error: 'ANNOTATION_CLASHES', clashes: [moved] } } : OK;
    }, {
        choose: (clashes) => [{ changeId: 31, choice: 'useDraft', liveVersion: clashes[0].live.version }]
    });
    const result = await flow.commit(COMMIT);
    assert.strictEqual(dialogs.length, 2, 'the dialog asked again');
    assert.strictEqual(dialogs[1].clashes[0].live.version, 7);
    assert.strictEqual(dialogs[1].context.again, true);
    assert.deepStrictEqual(dialogs[1].context.previous, { 31: { choice: 'useDraft', seenVersion: 6 } });
    const bodies = srv.calls.filter((c) => c.method === 'POST').map((c) => c.body.annotationResolutions[0].liveVersion);
    assert.deepStrictEqual(bodies, [6, 7], 'each commit echoes exactly the version its dialog showed');
    assert.strictEqual(result.committed, true);
});

test('commit: a clash the preview did not see (409 on a commit sent without resolutions) opens the dialog', async () => {
    let posts = 0;
    const { flow, dialogs } = flowOver((method) => {
        if (method === 'GET') return { status: 200, body: { clashes: [] } };
        posts++;
        return posts === 1 ? { status: 409, body: { success: false, error: 'ANNOTATION_CLASHES', clashes: [CLASH] } } : OK;
    }, { choose: () => [{ changeId: 31, choice: 'keepLive' }] });
    const result = await flow.commit(COMMIT);
    assert.strictEqual(dialogs.length, 1);
    assert.strictEqual(result.committed, true);
});

test('commit: a second call while one is running is the same commit (double click, held Enter): one POST', async () => {
    const gate = deferred();
    const srvCalls = [];
    const flow = draft.createCommitFlow({
        saveAll: () => Promise.resolve(true), sessionId: () => 7, choose: () => Promise.resolve([]),
        request: (method, url, body) => {
            srvCalls.push(method);
            if (method === 'GET') return Promise.resolve({ status: 200, body: { clashes: [] } });
            return gate.promise.then(() => OK);
        }
    });
    const first = flow.commit(COMMIT);
    const again = flow.commit(COMMIT);
    await settle();
    const third = flow.commit(COMMIT);
    gate.resolve();
    const results = await Promise.all([first, again, third]);
    assert.strictEqual(srvCalls.filter((m) => m === 'POST').length, 1);
    assert.ok(results.every((r) => r === results[0]));
    assert.strictEqual(flow.isRunning(), false);
});

test('commit: a preview that cannot be read does not block — the commit itself is the authority (404 = notes switched off: NT-56)', async () => {
    const dropped = { status: 200, body: { success: true, skipped: [], unauthorized: [], issues: [], annotationsApplied: 0, annotationsNotPublished: 3 } };
    const { flow, srv } = flowOver((method) => (method === 'GET' ? { status: 404, body: null } : dropped));
    const result = await flow.commit(COMMIT);
    assert.strictEqual(result.committed, true);
    assert.strictEqual(result.data.annotationsNotPublished, 3);
    assert.deepStrictEqual(srv.calls[1].body.annotationResolutions, []);
});

test('commit: refusals are reported, never retried — 409 inactive (its message), 400 invalid resolutions, an unanswered POST', async () => {
    const inactive = await flowOver((method) => (method === 'GET' ? { status: 409, body: { error: 'DRAFT_INACTIVE' } }
        : { status: 409, body: { success: false, error: 'The draft is no longer active.' } })).flow.commit(COMMIT);
    assert.deepStrictEqual(inactive, { committed: false, reason: 'failed', status: 409, message: 'The draft is no longer active.' });

    const invalid = await flowOver((method) => (method === 'GET' ? { status: 200, body: { clashes: [] } }
        : { status: 400, body: { success: false, error: 'INVALID_ANNOTATION_RESOLUTIONS', changeIds: [] } })).flow.commit(COMMIT);
    assert.deepStrictEqual(invalid, { committed: false, reason: 'failed', status: 400, message: null });

    const flow = draft.createCommitFlow({
        saveAll: () => Promise.resolve(true), sessionId: () => 7, choose: () => Promise.resolve([]),
        request: (method) => (method === 'GET' ? Promise.resolve({ status: 200, body: { clashes: [] } }) : Promise.reject(new Error('offline')))
    });
    assert.deepStrictEqual(await flow.commit(COMMIT), { committed: false, reason: 'unknown', status: 0, message: null });
});

test('commit: a dialog answer that does not cover every clash, or a Use draft without the shown version, is not sent', async () => {
    const { flow, srv } = flowOver((method) => (method === 'GET' ? { status: 200, body: { clashes: [CLASH] } } : OK), {
        choose: () => [{ changeId: 31, choice: 'useDraft' }]
    });
    const result = await flow.commit(COMMIT);
    assert.deepStrictEqual(result, { committed: false, reason: 'cancelled' });
    assert.ok(srv.calls.every((c) => c.method === 'GET'));
});

// ---- what the user is told ----------------------------------------------------------------------------------------------

const LABELS = {
    skipped: 'Skipped:', unauthorized: 'No permission:', issue: 'Issue:', annotationUnauthorized: 'Note not published (no permission):',
    annotationRejected: 'Note not published:', notPublished: '{0} draft notes were not published.'
};

test('summary: a clean commit has no lines; skipped cells, refused notes and "not published" each get one', () => {
    assert.deepStrictEqual(draft.summaryLines(OK.body, LABELS), []);
    const lines = draft.summaryLines({
        success: true,
        skipped: [{ rowId: 'shift-1', date: '2026-12-14', label: 'Morning 14/12' }],
        unauthorized: [{ rowId: 'shift-2', date: '2026-12-15', label: null }],
        issues: [{ rowId: 'shift-3', date: '2026-12-16', message: 'overlap' }],
        annotationsUnauthorized: [{ changeId: 1, anchor: { scope: 'shifts:1:1', kind: 'slot', date: '2026-12-14', target: 100 }, reason: 'unauthorized' }],
        annotationsRejected: [{ changeId: 2, anchor: { scope: 'shifts:1:1', kind: 'header', date: '2026-12-15', target: 0 }, reason: 'ANNOTATION_TEXT_TOO_LONG' }],
        annotationsNotPublished: 3
    }, LABELS, (anchor) => anchor.kind + ' ' + anchor.date);
    assert.deepStrictEqual(lines, [
        'Skipped: Morning 14/12',
        'No permission: shift-2 @ 2026-12-15',
        'Issue: shift-3 @ 2026-12-16 — overlap',
        'Note not published (no permission): slot 2026-12-14',
        'Note not published: header 2026-12-15',
        '3 draft notes were not published.'
    ]);
});
