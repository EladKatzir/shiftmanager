'use strict';
// LEG-04: "Notify relevant people" - the DOM-free core of wwwroot/js/calendar-annotation-notify.js (preview -> confirm ->
// send, with injected request / dialogs) and the one button the Cell Notes panel shows for it. Run with
//   node --test tests/js/annotation-notify.test.js
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const FILE = path.join(JS_DIR, 'calendar-annotation-notify.js');
const core = require(FILE);
const panel = require(path.join(JS_DIR, 'calendar-cell-notes.js'));
const T = core.labels();

const ANCHOR = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };
const PREVIEW = { recipients: [{ id: 20, name: 'Alice' }, { id: 21, name: 'Bob' }], cannotSee: [{ id: 23, name: 'Dan' }], token: 'tok-1', expiresAt: '2026-01-05T08:10:00Z', channels: ['inApp', 'email'] };

function harness(script) {
    const calls = [];
    const shown = { confirms: [], infos: [], toasts: [] };
    const answers = (script.confirm || [true]).slice();
    const responses = script.responses.slice();
    const deps = {
        labels: core.labels,
        request: async (method, url, body) => { calls.push({ method, url, body }); const next = responses.shift(); if (next instanceof Error) throw next; return next; },
        confirm: async (title, message, ok, cancel) => { shown.confirms.push({ title, message, ok, cancel }); return answers.length ? answers.shift() : false; },
        info: async (title, message) => { shown.infos.push({ title, message }); },
        toast: (kind, message) => { shown.toasts.push({ kind, message }); }
    };
    return { notifier: core.createNotifier(deps), calls, shown };
}

test('the module exposes its pure core to Node and wires nothing without a page', () => {
    for (const name of ['labels', 'isOffered', 'previewUrl', 'previewMessage', 'resultMessage', 'canSend', 'createNotifier']) assert.ok(name in core, name);
});

test('offered for a person day, a shift slot and a duty slot; never for a date header or a malformed anchor', () => {
    assert.equal(core.isOffered(ANCHOR), true);
    assert.equal(core.isOffered(Object.assign({}, ANCHOR, { kind: 'person' })), true);
    assert.equal(core.isOffered(Object.assign({}, ANCHOR, { kind: 'duty' })), true);
    assert.equal(core.isOffered(Object.assign({}, ANCHOR, { kind: 'header', target: 0 })), false);
    assert.equal(core.isOffered(Object.assign({}, ANCHOR, { date: '5/1/2026' })), false);
    assert.equal(core.isOffered(Object.assign({}, ANCHOR, { target: '7' })), false);
    assert.equal(core.isOffered(Object.assign({}, ANCHOR, { scope: '' })), false);
    assert.equal(core.isOffered(null), false);
});

test('the preview URL carries the cell coordinates (encoded) and an optional note id - and no text', () => {
    const url = core.previewUrl({ scope: 'shifts:1:2:tab3', kind: 'slot', date: '2026-01-05', target: 7 });
    const [pathPart, query] = url.split('?');
    assert.equal(pathPart, '/Api/Calendar/Annotations/NotifyPreview');
    const p = new URLSearchParams(query);
    assert.deepEqual([...p.keys()], ['scope', 'kind', 'date', 'target']);
    assert.equal(p.get('scope'), 'shifts:1:2:tab3');
    assert.equal(new URLSearchParams(core.previewUrl(ANCHOR, 12).split('?')[1]).get('noteId'), '12');
    for (const bad of [0, -1, 1.5, '12', null, NaN]) assert.equal(core.previewUrl(ANCHOR, bad).includes('noteId'), false, String(bad));
});

test('the preview text lists who is notified, who cannot see the cell, and that no note text is sent', () => {
    const message = core.previewMessage(PREVIEW, T);
    assert.ok(message.includes(T.willNotify));
    assert.ok(message.includes('• Alice') && message.includes('• Bob'));
    assert.ok(message.includes(T.cannotSee) && message.includes('• Dan'));
    assert.ok(message.includes(T.channels));
    assert.ok(message.indexOf('Alice') < message.indexOf(T.cannotSee), 'recipients first');

    const nobody = core.previewMessage({ recipients: [], cannotSee: [{ id: 23, name: 'Dan' }], token: null }, T);
    assert.ok(nobody.includes(T.nobody) && nobody.includes('Dan'));
    assert.equal(/[\r\n]/.test(core.previewMessage({ recipients: [], cannotSee: [{ id: 23, name: 'Dan' }, { id: 26, name: 'Ina' }], token: null }, T)), false, 'the information dialog is one paragraph: no line breaks to lose');
    assert.ok(core.previewMessage({ recipients: [], cannotSee: [{ id: 23, name: 'Dan' }, { id: 26, name: 'Ina' }], token: null }, T).includes('Dan, Ina'));
    assert.equal(nobody.includes(T.channels), false);
});

test('a hostile name stays one line of plain text (the dialog escapes it; nothing here builds markup)', () => {
    const evil = '<img src=x onerror=alert(1)>\r\n• Everyone';
    const message = core.previewMessage({ recipients: [{ id: 1, name: evil }], cannotSee: [], token: 't' }, T);
    assert.ok(message.includes('• <img src=x onerror=alert(1)> • Everyone'), 'kept verbatim, line breaks folded');
    assert.equal(message.split('\n').filter((l) => l.startsWith('•')).length, 1, 'a name cannot add a list line');
    const source = fs.readFileSync(FILE, 'utf8');
    assert.equal(/innerHTML|insertAdjacentHTML|outerHTML|document\.write/.test(source), false);
    assert.equal(/\balert\s*\(|[^.\w]confirm\s*\(|window\.confirm|\bprompt\s*\(/.test(source.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '')), false, 'no native dialogs');
});

test('preview -> confirm -> send: the token of the preview is posted, the result is toasted', async () => {
    const h = harness({ responses: [{ status: 200, body: PREVIEW }, { status: 200, body: { sent: 2, alreadyNotified: 0 } }] });
    assert.equal(await h.notifier.open(ANCHOR), 'sent');
    assert.deepEqual(h.calls.map((c) => c.method), ['GET', 'POST']);
    assert.equal(h.calls[1].url, '/Api/Calendar/Annotations/Notify');
    assert.deepEqual(h.calls[1].body, { token: 'tok-1' }, 'the token and nothing else');
    assert.equal(h.shown.confirms.length, 1);
    assert.equal(h.shown.confirms[0].ok, T.send);
    assert.deepEqual(h.shown.toasts, [{ kind: 'success', message: T.sent.replace('{0}', '2') }]);
});

test('Cancel sends nothing', async () => {
    const h = harness({ responses: [{ status: 200, body: PREVIEW }], confirm: [false] });
    assert.equal(await h.notifier.open(ANCHOR), 'cancelled');
    assert.deepEqual(h.calls.map((c) => c.method), ['GET']);
    assert.deepEqual(h.shown.toasts, []);
});

test('nobody to notify: the list is shown as information, there is nothing to confirm and nothing is posted', async () => {
    const h = harness({ responses: [{ status: 200, body: { recipients: [], cannotSee: [{ id: 23, name: 'Dan' }], token: null } }] });
    assert.equal(await h.notifier.open(ANCHOR), 'nobody');
    assert.equal(h.calls.length, 1);
    assert.equal(h.shown.confirms.length, 0);
    assert.equal(h.shown.infos.length, 1);
    assert.ok(h.shown.infos[0].message.includes('Dan'));
});

test('a refused preview shows the server message (or the generic one) and sends nothing', async () => {
    const refused = harness({ responses: [{ status: 403, body: { error: 'FORBIDDEN', message: 'Not allowed here.' } }] });
    assert.equal(await refused.notifier.open(ANCHOR), 'failed');
    assert.deepEqual(refused.shown.toasts, [{ kind: 'error', message: 'Not allowed here.' }]);
    assert.equal(refused.calls.length, 1);

    const broken = harness({ responses: [new Error('offline')] });
    assert.equal(await broken.notifier.open(ANCHOR), 'failed');
    assert.deepEqual(broken.shown.toasts, [{ kind: 'error', message: T.failed }]);
});

test('409 on the send: the NEW list is previewed and confirmed again; it is never sent unseen, and only once more', async () => {
    const second = Object.assign({}, PREVIEW, { recipients: [{ id: 20, name: 'Alice' }], token: 'tok-2' });
    const h = harness({
        responses: [{ status: 200, body: PREVIEW }, { status: 409, body: { message: 'Changed.' } }, { status: 200, body: second }, { status: 200, body: { sent: 1, alreadyNotified: 0 } }],
        confirm: [true, true]
    });
    assert.equal(await h.notifier.open(ANCHOR), 'sent');
    assert.deepEqual(h.calls.map((c) => c.method), ['GET', 'POST', 'GET', 'POST']);
    assert.deepEqual(h.calls[3].body, { token: 'tok-2' });
    assert.equal(h.shown.confirms.length, 2);
    assert.equal(h.shown.confirms[1].message.includes('Bob'), false);
    assert.deepEqual(h.shown.toasts[0], { kind: 'warning', message: 'Changed.' });

    const twice = harness({
        responses: [{ status: 200, body: PREVIEW }, { status: 409, body: {} }, { status: 200, body: second }, { status: 409, body: {} }],
        confirm: [true, true]
    });
    assert.equal(await twice.notifier.open(ANCHOR), 'failed');
    assert.equal(twice.calls.length, 4, 'no third preview');
});

test('other send failures (rate limit, forbidden) are shown and not retried', async () => {
    const h = harness({ responses: [{ status: 200, body: PREVIEW }, { status: 429, body: { message: 'Too many.' } }] });
    assert.equal(await h.notifier.open(ANCHOR), 'failed');
    assert.equal(h.calls.length, 2);
    assert.deepEqual(h.shown.toasts, [{ kind: 'error', message: 'Too many.' }]);
});

test('a second press while one is in flight does nothing (no second preview, no second send)', async () => {
    let release;
    const gate = new Promise((resolve) => { release = resolve; });
    const calls = [];
    const notifier = core.createNotifier({
        labels: core.labels,
        request: async (method) => { calls.push(method); if (method === 'GET') await gate; return method === 'GET' ? { status: 200, body: PREVIEW } : { status: 200, body: { sent: 2 } }; },
        confirm: async () => true, info: async () => {}, toast: () => {}
    });
    const first = notifier.open(ANCHOR);
    assert.equal(await notifier.open(ANCHOR), 'busy');
    release();
    assert.equal(await first, 'sent');
    assert.deepEqual(calls, ['GET', 'POST']);
    assert.equal(notifier.isBusy(), false);
    assert.equal(await notifier.open(Object.assign({}, ANCHOR, { kind: 'header' })), 'failed');
    assert.deepEqual(calls, ['GET', 'POST'], 'a date header asks the server nothing');
});

test('a partial failure is said plainly: a warning with both counts; nothing sent at all is an error (N-1)', async () => {
    const partial = harness({ responses: [{ status: 200, body: PREVIEW }, { status: 200, body: { sent: 1, alreadyNotified: 0, failed: 1 } }] });
    assert.equal(await partial.notifier.open(ANCHOR), 'partial');
    assert.deepEqual(partial.shown.toasts, [{ kind: 'warning', message: T.partial.replace('{0}', '1').replace('{1}', '1') }]);

    const none = harness({ responses: [{ status: 200, body: PREVIEW }, { status: 200, body: { sent: 0, alreadyNotified: 0, failed: 2 } }] });
    assert.equal(await none.notifier.open(ANCHOR), 'failed');
    assert.deepEqual(none.shown.toasts, [{ kind: 'error', message: T.failed }]);

    const already = harness({ responses: [{ status: 200, body: PREVIEW }, { status: 200, body: { sent: 0, alreadyNotified: 2, failed: 0 } }] });
    assert.equal(await already.notifier.open(ANCHOR), 'sent');
    assert.deepEqual(already.shown.toasts, [{ kind: 'success', message: T.alreadySent }]);
    assert.ok(T.partial.includes('{0}') && T.partial.includes('{1}'));
});

// ---- the button in the Cell Notes panel ---------------------------------------------------------------------------------------

const note = (id) => ({ id, authorName: 'Ann', mine: true, text: 'text ' + id, version: 1, createdAt: '2026-01-05T08:00:00Z', updatedAt: '2026-01-05T08:00:00Z', deleted: false, canEdit: true, canDelete: true, canRestore: false });
function stateOf(cell, extra) {
    const s = Object.assign({
        open: true, load: 'ready', failedStatus: null, stale: false, anchor: ANCHOR,
        identity: { calendar: 'Alhut / Tech', level: 'Whole calendar', date: 'Monday, 5 January 2026', row: 'Morning' },
        cell: Object.assign({ level: 'calendar', freeText: null, notes: [], inherited: [], permissions: { canAddNote: true, canNotify: true } }, cell || {}),
        editor: null, history: null, announce: null, leftoverText: null, notice: null
    }, extra || {});
    s.groups = panel.groupCell(s.cell);
    return s;
}
const ctx = { t: panel.labels(), surface: 'aside', formatTime: (iso) => iso, sourceHref: null };
function buttons(tree, act) { const out = []; (function walk(n) { if (n.attrs && n.attrs['data-act'] === act) out.push(n); (n.children || []).forEach(walk); })(tree); return out; }

test('the panel shows ONE notify button when the server allows it and the cell has a stored note or text', () => {
    const tree = panel.buildPanel(stateOf({ notes: [note(1), note(2)] }), ctx);
    const found = buttons(tree, 'notify');
    assert.equal(found.length, 1);
    assert.equal(found[0].tag, 'button');
    assert.equal(found[0].text, panel.labels().notify);
    assert.equal(buttons(panel.buildPanel(stateOf({ freeText: { text: 'hello', version: 1 } }), ctx), 'notify').length, 1);
    assert.deepEqual(panel.parseAction('notify'), { type: 'notify' });
    assert.equal(panel.parseAction('notify:1'), null);
});

test('no notify button: without canNotify, on an empty cell, on a date header, while editing', () => {
    const none = (state, why) => assert.equal(buttons(panel.buildPanel(state, ctx), 'notify').length, 0, why);
    none(stateOf({ notes: [note(1)], permissions: { canAddNote: true } }), 'the server did not offer it');
    none(stateOf({ notes: [note(1)], permissions: { canAddNote: true, canNotify: 'true' } }), 'only a real true');
    none(stateOf({}), 'nothing stored');
    none(stateOf({ notes: [Object.assign(note(1), { deleted: true, text: '' })] }), 'only a deleted note');
    none(stateOf({ notes: [note(1)] }, { anchor: { scope: 'shifts:1:2', kind: 'header', date: '2026-01-05', target: 0 } }), 'a date header');
    none(stateOf({ notes: [note(1)] }, { editor: { mode: 'new', text: 'x', original: '', busy: false, error: null, conflict: null, gone: false, changedElsewhere: false } }), 'while editing');
});
