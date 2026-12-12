'use strict';
// UI-04 slice 3: the panel as DATA (buildPanel: state -> a tree of {tag, key, attrs, text, children}) and the mount that turns
// the tree into DOM without ever using markup strings (patch: reuses elements, so a refresh never moves the textarea).
const test = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');
const { FakeDocument, FakeEvent, findAll } = require('./fake-dom');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const core = require(path.join(JS_DIR, 'calendar-cell-notes.js'));
const T = core.labels();

const ANCHOR = { scope: 'shifts:1:2', kind: 'slot', date: '2026-01-05', target: 7 };
const note = (id, extra) => Object.assign({ id, authorName: 'Ann', mine: false, text: 'text ' + id, version: 1, createdAt: '2026-01-05T08:00:00Z', updatedAt: '2026-01-05T08:00:00Z', deleted: false, canEdit: false, canDelete: false, canRestore: false }, extra || {});

function stateOf(extra) {
    const s = Object.assign({
        open: true, load: 'ready', failedStatus: null, stale: false, anchor: ANCHOR,
        identity: { calendar: 'Alhut / Tech', level: 'Whole calendar', date: 'Monday, 5 January 2026', row: 'Morning' },
        cell: { level: 'calendar', freeText: null, notes: [], inherited: [], permissions: { canAddNote: true, canOpenSource: false } },
        editor: null, history: null, announce: null, leftoverText: null, notice: null
    }, extra || {});
    s.groups = core.groupCell(s.cell);
    return s;
}
const withNotes = (notes, extra) => stateOf(Object.assign({ cell: { level: 'calendar', freeText: null, notes, inherited: [], permissions: { canAddNote: true, canOpenSource: false } } }, extra));
const ctx = (extra) => Object.assign({ t: T, surface: 'aside', formatTime: (iso) => 'T(' + iso + ')', sourceHref: null }, extra || {});

function walk(node, visit) { visit(node); (node.children || []).forEach((c) => walk(c, visit)); }
function all(tree, test) { const out = []; walk(tree, (n) => { if (test(n)) out.push(n); }); return out; }
const byAct = (tree, act) => all(tree, (n) => n.attrs && n.attrs['data-act'] === act);
const textOf = (tree) => { let s = ''; walk(tree, (n) => { if (typeof n.text === 'string') s += n.text + '\n'; }); return s; };

// ---- safety of the tree ---------------------------------------------------------------------------------------------------

const TAGS = new Set(['section', 'header', 'div', 'p', 'h2', 'h3', 'h4', 'ul', 'ol', 'li', 'button', 'textarea', 'form', 'label', 'span', 'bdi', 'time', 'a', 'pre', 'dl', 'dt', 'dd']);

test('hostile text only ever reaches `text` and attribute VALUES; no tag, attribute or href comes from user data', () => {
    const evil = '<img src=x onerror=alert(1)><script>alert(1)</script>"\'`&amp;';
    const state = stateOf({
        identity: { calendar: evil, level: evil, date: evil, row: evil },
        leftoverText: evil,
        cell: {
            level: 'tab', freeText: { text: evil, version: 1, updatedByName: evil },
            notes: [note(1, { authorName: evil, text: evil, mine: true, canEdit: true, canDelete: true }), note(2, { authorName: evil, deleted: true, text: '' })],
            inherited: [{ level: 'tab', tabId: 5, tabName: evil, removed: false, freeText: { text: evil, version: 1 }, notes: [note(3, { authorName: evil, text: evil })] }],
            permissions: { canAddNote: true, canOpenSource: true }
        },
        editor: { mode: 'new', noteId: null, baseVersion: null, text: evil, original: '', busy: false, error: { kind: 'invalid', message: evil }, conflict: { server: note(1, { text: evil }) }, gone: false, changedElsewhere: true, composing: false },
        history: { kind: 'note', noteId: 1, load: 'ready', canRestore: true, currentVersion: 3, rows: core.historyRows([{ version: 2, text: evil, changeKind: 'edited', editorName: evil, editedAt: '2026-01-05T08:00:00Z' }]) }
    });
    const tree = core.buildPanel(state, ctx({ sourceHref: '/Calendar/Overview?x=1' }));
    let seenText = 0;
    walk(tree, (n) => {
        assert.ok(TAGS.has(n.tag), 'tag ' + n.tag);
        for (const [name, value] of Object.entries(n.attrs || {})) {
            assert.match(name, /^(class|id|type|rows|dir|href|role|for|disabled|hidden|tabindex|datetime|lang|rel|readonly|autocomplete|maxlength|aria-[a-z]+|data-[a-z-]+)$/, 'attribute ' + name);
            if (name === 'href') assert.match(value, /^\/[A-Za-z]/, 'only a server-given local path');
        }
        assert.ok(!(n.text && n.children && n.children.length), 'a node has text OR children');
        if (typeof n.text === 'string' && n.text.indexOf('<script>') >= 0) seenText++;
    });
    assert.ok(seenText >= 5, 'the hostile strings are present, as text (' + seenText + ')');
});

test('every node that shows a user\'s words isolates its direction (dir=auto or <bdi>)', () => {
    const tree = core.buildPanel(withNotes([note(1, { authorName: 'דנה', text: 'שלום world' })]), ctx());
    const withText = all(tree, (n) => typeof n.text === 'string' && /שלום|דנה/.test(n.text));
    assert.ok(withText.length >= 2);
    for (const n of withText) assert.ok(n.tag === 'bdi' || (n.attrs && n.attrs.dir === 'auto'), n.tag + ' must carry dir=auto or be a bdi');
});

// ---- the states -----------------------------------------------------------------------------------------------------------

test('loading, unavailable and failed show one message each; unavailable shows no identity and no notes, failed offers retry', () => {
    const loading = core.buildPanel(stateOf({ load: 'loading', cell: null }), ctx());
    assert.match(textOf(loading), new RegExp(T.loading));
    assert.equal(byAct(loading, 'add').length, 0);
    const unavailable = core.buildPanel(stateOf({ load: 'unavailable', cell: null, identity: null }), ctx());
    assert.match(textOf(unavailable), new RegExp(T.unavailable));
    assert.doesNotMatch(textOf(unavailable), /Alhut|Morning/);
    assert.equal(byAct(unavailable, 'add').length, 0);
    const failed = core.buildPanel(stateOf({ load: 'failed', failedStatus: 500, cell: null }), ctx());
    assert.match(textOf(failed), new RegExp(T.loadFailed));
    assert.equal(byAct(failed, 'retry').length, 1);
    const signedOut = core.buildPanel(stateOf({ load: 'failed', failedStatus: 401, cell: null }), ctx());
    assert.match(textOf(signedOut), new RegExp(T.signedOut));
});

test('the head: title, the identity lines from the server, and Close (the full-screen page has no head of its own)', () => {
    const tree = core.buildPanel(stateOf(), ctx());
    const text = textOf(tree);
    for (const part of ['Alhut / Tech', 'Whole calendar', 'Monday, 5 January 2026', 'Morning', T.title]) assert.ok(text.indexOf(part) >= 0, part);
    assert.equal(byAct(tree, 'close').length, 1);
    assert.equal(byAct(tree, 'close')[0].attrs['aria-label'], T.close);
    const page = core.buildPanel(stateOf(), ctx({ surface: 'page', head: false }));
    assert.equal(byAct(page, 'close').length, 0);
    assert.equal(all(page, (n) => n.tag === 'header').length, 0, 'the page has its own h1 and header: the panel prints no head');
    const noIdentity = core.buildPanel(stateOf({ identity: null }), ctx());
    assert.ok(textOf(noIdentity).indexOf('2026-01-05') >= 0, 'without labels the date is still said');
});

test('a polite status region is always present and says what just happened', () => {
    const quiet = core.buildPanel(stateOf(), ctx());
    const region = all(quiet, (n) => n.attrs && n.attrs.role === 'status' && n.attrs['aria-live'] === 'polite');
    assert.equal(region.length, 1);
    assert.equal(region[0].text || '', '');
    const loud = core.buildPanel(stateOf({ announce: { key: 'saved', n: 1 } }), ctx());
    assert.equal(all(loud, (n) => n.attrs && n.attrs.role === 'status' && n.attrs['aria-live'] === 'polite')[0].text, T.saved);
});

// ---- actions follow the server's flags ------------------------------------------------------------------------------------

test('the buttons of a note are exactly its flags: Edit and Delete for the author, Delete only for a moderator, History for everybody', () => {
    const tree = core.buildPanel(withNotes([
        note(1, { authorName: 'Me', mine: true, canEdit: true, canDelete: true }),
        note(2, { authorName: 'Other' }),
        note(3, { authorName: 'Third', canDelete: true })
    ]), ctx());
    const li = (id) => all(tree, (n) => n.tag === 'li' && n.attrs && n.attrs['data-note-id'] === String(id))[0];
    const acts = (id) => all(li(id), (n) => n.tag === 'button').map((n) => n.attrs['data-act']);
    assert.deepEqual(acts(1), ['edit:1', 'delete:1', 'history:1']);
    assert.deepEqual(acts(2), ['history:2']);
    assert.deepEqual(acts(3), ['delete:3', 'history:3'], 'a moderator: Delete, never Edit');
    for (const id of [1, 2, 3]) for (const b of all(li(id), (n) => n.tag === 'button')) assert.ok(b.attrs['aria-describedby'], 'a button is described by its note\'s author and time');
});

test('a deleted note shows no text, says who may see it, offers Restore only with the flag; the live list does not include it', () => {
    const tree = core.buildPanel(withNotes([note(1), note(2, { deleted: true, text: '', canRestore: true, authorName: 'Gone' }), note(4, { deleted: true, text: '', authorName: 'Hidden' })]), ctx());
    const live = all(tree, (n) => n.tag === 'li' && n.attrs && n.attrs['data-note-id'] === '1');
    assert.equal(live.length, 1);
    const deleted2 = all(tree, (n) => n.tag === 'li' && n.attrs && n.attrs['data-note-id'] === '2')[0];
    assert.deepEqual(all(deleted2, (n) => n.tag === 'button').map((n) => n.attrs['data-act']), ['restore:2', 'history:2']);
    const deleted4 = all(tree, (n) => n.tag === 'li' && n.attrs && n.attrs['data-note-id'] === '4')[0];
    assert.deepEqual(all(deleted4, (n) => n.tag === 'button').map((n) => n.attrs['data-act']), ['history:4']);
    assert.match(textOf(deleted4), new RegExp(T.deletedHidden));
    assert.equal(all(deleted4, (n) => n.attrs && n.attrs.class && /cal-note__text/.test(n.attrs.class)).length, 0, 'no text node for a deleted note');
});

test('Add note: shown with canAddNote and no open editor; otherwise the read-only hint', () => {
    assert.equal(byAct(core.buildPanel(stateOf(), ctx()), 'add').length, 1);
    const editing = core.buildPanel(stateOf({ editor: { mode: 'new', text: '', original: '', busy: false, error: null, conflict: null, gone: false, changedElsewhere: false } }), ctx());
    assert.equal(byAct(editing, 'add').length, 0);
    const readOnly = core.buildPanel(stateOf({ cell: { level: 'calendar', notes: [note(1)], inherited: [], permissions: { canAddNote: false } } }), ctx());
    assert.equal(byAct(readOnly, 'add').length, 0);
    assert.match(textOf(readOnly), new RegExp(T.readOnly));
});

test('the read-only banner can be left to the page (the Notes page prints it from the server): once, never twice', () => {
    const state = stateOf({ cell: { level: 'calendar', notes: [note(1)], inherited: [], permissions: { canAddNote: false } } });
    assert.match(textOf(core.buildPanel(state, ctx())), new RegExp(T.readOnly), 'default: the panel says it');
    assert.doesNotMatch(textOf(core.buildPanel(state, Object.assign(ctx(), { readOnlyBanner: false }))), new RegExp(T.readOnly));
    assert.equal(byAct(core.buildPanel(state, Object.assign(ctx(), { readOnlyBanner: false })), 'add').length, 0, 'the write controls stay off either way');
});

test('other levels are listed read-only with their own labels: "from All", "from tab X", "from a removed tab"; their notes get History only', () => {
    const cell = {
        level: 'tab', freeText: null, notes: [],
        inherited: [
            { level: 'calendar', tabId: null, tabName: null, removed: false, freeText: { text: 'all text', version: 1 }, notes: [note(10, { canEdit: true, canDelete: true })] },
            { level: 'tab', tabId: 6, tabName: 'Geo', removed: false, freeText: null, notes: [note(11)] },
            { level: 'tab', tabId: 7, tabName: 'Old', removed: true, freeText: null, notes: [note(12)] }
        ],
        permissions: { canAddNote: true, canOpenSource: false }
    };
    const tree = core.buildPanel(stateOf({ cell }), ctx());
    const text = textOf(tree);
    assert.ok(text.indexOf(T.fromAll) >= 0);
    assert.ok(text.indexOf(T.fromTab.replace('{0}', 'Geo')) >= 0);
    assert.ok(text.indexOf(T.fromRemovedTab) >= 0);
    assert.deepEqual(all(tree, (n) => n.tag === 'button' && /^(edit|delete):1[0-2]$/.test(n.attrs['data-act'] || '')).length, 0, 'a note of another level is read-only even if a flag says otherwise');
    assert.equal(byAct(tree, 'history:10').length, 1);
});

test('"Open in Overview" is a link only when the shell gave a server-approved local address and the server said canOpenSource', () => {
    const state = stateOf({ cell: { level: 'calendar', notes: [], inherited: [], permissions: { canAddNote: false, canOpenSource: true } } });
    const link = all(core.buildPanel(state, ctx({ sourceHref: '/Calendar/Overview?x=1' })), (n) => n.tag === 'a');
    assert.equal(link.length, 1);
    assert.equal(link[0].attrs.href, '/Calendar/Overview?x=1');
    assert.equal(link[0].text, T.openInOverview);
    assert.equal(all(core.buildPanel(state, ctx({ sourceHref: null })), (n) => n.tag === 'a').length, 0);
    const denied = stateOf({ cell: { level: 'calendar', notes: [], inherited: [], permissions: { canAddNote: false, canOpenSource: false } } });
    assert.equal(all(core.buildPanel(denied, ctx({ sourceHref: '/Calendar/Overview' })), (n) => n.tag === 'a').length, 0);
    assert.equal(all(core.buildPanel(state, ctx({ sourceHref: 'javascript:alert(1)' })), (n) => n.tag === 'a').length, 0, 'never a non-local address');
    assert.equal(all(core.buildPanel(state, ctx({ sourceHref: '//evil.example/x' })), (n) => n.tag === 'a').length, 0);
});

// ---- the editor ------------------------------------------------------------------------------------------------------------

const editorOf = (extra) => Object.assign({ mode: 'new', noteId: null, baseVersion: null, text: 'typed', original: '', busy: false, error: null, conflict: null, gone: false, changedElsewhere: false, composing: false }, extra);

test('a new note: label, ONE textarea (named, auto direction, holds the text), Save and Cancel', () => {
    const tree = core.buildPanel(stateOf({ editor: editorOf() }), ctx());
    const area = all(tree, (n) => n.tag === 'textarea');
    assert.equal(area.length, 1);
    assert.equal(area[0].value, 'typed');
    assert.equal(area[0].attrs.dir, 'auto');
    assert.equal(area[0].attrs['data-fk'], 'composer');
    const label = all(tree, (n) => n.tag === 'label')[0];
    assert.equal(label.attrs.for, area[0].attrs.id);
    assert.equal(label.text, T.newNote);
    assert.equal(byAct(tree, 'save').length, 1);
    assert.equal(byAct(tree, 'cancel').length, 1);
    assert.equal(byAct(tree, 'save')[0].attrs.disabled, undefined);
});

test('editing a note replaces the note\'s text in place; the editor says Edit note', () => {
    const state = withNotes([note(1, { mine: true, canEdit: true, canDelete: true, text: 'old' })], { editor: editorOf({ mode: 'edit', noteId: 1, baseVersion: 1, text: 'old', original: 'old' }) });
    const tree = core.buildPanel(state, ctx());
    const li = all(tree, (n) => n.tag === 'li' && n.attrs['data-note-id'] === '1')[0];
    assert.equal(all(li, (n) => n.tag === 'textarea').length, 1);
    assert.equal(all(li, (n) => n.attrs && /cal-note__text/.test(n.attrs.class || '')).length, 0);
    assert.equal(all(li, (n) => n.tag === 'label')[0].text, T.editNote);
});

test('a busy editor cannot be saved twice; an error is announced and the text stays', () => {
    const busy = core.buildPanel(stateOf({ editor: editorOf({ busy: true }) }), ctx());
    assert.equal(byAct(busy, 'save')[0].attrs.disabled, true);
    const failed = core.buildPanel(stateOf({ editor: editorOf({ error: { kind: 'failed', status: 500 } }) }), ctx());
    const alert = all(failed, (n) => n.attrs && n.attrs.role === 'alert');
    assert.equal(alert.length, 1);
    assert.equal(alert[0].text, T.errFailed);
    assert.equal(all(failed, (n) => n.tag === 'textarea')[0].value, 'typed');
    const invalid = core.buildPanel(stateOf({ editor: editorOf({ error: { kind: 'invalid', message: 'Too long.' } }) }), ctx());
    assert.equal(all(invalid, (n) => n.attrs && n.attrs.role === 'alert')[0].text, 'Too long.');
    const empty = core.buildPanel(stateOf({ editor: editorOf({ error: { kind: 'empty' } }) }), ctx());
    assert.equal(all(empty, (n) => n.attrs && n.attrs.role === 'alert')[0].text, T.errEmpty);
    assert.equal(all(empty, (n) => n.tag === 'textarea')[0].attrs['aria-invalid'], 'true');
});

test('a 409 shows the other version as text and exactly three ways out; Save waits for the choice', () => {
    const tree = core.buildPanel(withNotes([note(1, { mine: true, canEdit: true })], { editor: editorOf({ mode: 'edit', noteId: 1, baseVersion: 1, text: 'mine', original: 'old', conflict: { server: note(1, { text: 'theirs', version: 2 }) } }) }), ctx());
    assert.ok(textOf(tree).indexOf('theirs') >= 0);
    assert.deepEqual(['conflict:overwrite', 'conflict:useTheirs', 'conflict:keepEditing'].map((a) => byAct(tree, a).length), [1, 1, 1]);
    assert.equal(byAct(tree, 'save')[0].attrs.disabled, true);
    assert.equal(all(tree, (n) => n.tag === 'textarea')[0].value, 'mine');
});

test('a deleted-meanwhile note keeps the text and offers "Save as a new note"; "changed elsewhere" is a notice', () => {
    const gone = core.buildPanel(stateOf({ editor: editorOf({ mode: 'edit', noteId: 9, baseVersion: 1, text: 'my edit', original: 'old', gone: true }) }), ctx());
    assert.equal(byAct(gone, 'addAsNew').length, 1);
    assert.equal(all(gone, (n) => n.tag === 'textarea')[0].value, 'my edit');
    assert.equal(byAct(gone, 'save')[0].attrs.disabled, true);
    const changed = core.buildPanel(stateOf({ editor: editorOf({ mode: 'edit', noteId: 1, baseVersion: 1, text: 'mine', original: 'old', changedElsewhere: true }) }), ctx());
    assert.ok(textOf(changed).indexOf(T.changedElsewhere) >= 0);
});

test('text that could not be added (no permission) stays visible as text with its own notice, never in a form control', () => {
    const tree = core.buildPanel(stateOf({ notice: 'cannotAdd', leftoverText: 'quick entry text', cell: { level: 'calendar', notes: [], inherited: [], permissions: { canAddNote: false } } }), ctx());
    assert.ok(textOf(tree).indexOf('quick entry text') >= 0);
    assert.ok(textOf(tree).indexOf(T.cannotAdd) >= 0);
    assert.equal(all(tree, (n) => n.tag === 'textarea').length, 0);
});

// ---- history ---------------------------------------------------------------------------------------------------------------

test('history: a row per revision with who, when and what happened; withheld text says so; restore only where allowed', () => {
    const rows = core.historyRows([
        { version: 4, text: null, changeKind: 'moderatorDeleted', editorName: 'Mod', editedAt: '2026-01-05T10:00:00Z' },
        { version: 3, text: 'second', changeKind: 'edited', editorName: 'Ann', editedAt: '2026-01-05T09:00:00Z' },
        { version: 2, text: 'first', changeKind: 'created', editorName: 'Ann', editedAt: '2026-01-05T08:00:00Z' }
    ]);
    const base = { kind: 'note', noteId: 1, load: 'ready', rows, canRestore: false, currentVersion: 4 };
    const tree = core.buildPanel(withNotes([note(1)], { history: base }), ctx());
    const items = all(tree, (n) => n.tag === 'li' && /cal-rev\b/.test(n.attrs.class || ''));
    assert.equal(items.length, 3);
    assert.ok(textOf(items[0]).indexOf(T.revModeratorDeleted) >= 0);
    assert.ok(textOf(items[0]).indexOf(T.textHidden) >= 0);
    assert.ok(textOf(items[1]).indexOf('second') >= 0 && textOf(items[1]).indexOf('T(2026-01-05T09:00:00Z)') >= 0);
    assert.equal(byAct(tree, 'restoreRev:1:3').length, 0, 'not for someone else\'s note');
    const mine = core.buildPanel(withNotes([note(1, { mine: true, canEdit: true })], { history: Object.assign({}, base, { canRestore: true, currentVersion: 4 }) }), ctx());
    assert.equal(byAct(mine, 'restoreRev:1:3').length, 1);
    assert.equal(byAct(mine, 'restoreRev:1:2').length, 1);
    assert.equal(byAct(mine, 'restoreRev:1:4').length, 0, 'the current version is not restorable onto itself, and withheld text cannot be');
    assert.equal(byAct(mine, 'closeHistory').length, 1);
});

test('Free Text history is shown for the cell; loading and failure of the history are messages, not crashes', () => {
    const rows = core.historyRows([{ version: 2, text: 'b', changeKind: 'edited', editorName: 'Ann', editedAt: '2026-01-05T09:00:00Z' }]);
    const tree = core.buildPanel(stateOf({ history: { kind: 'freeText', noteId: null, load: 'ready', rows, canRestore: false, currentVersion: null } }), ctx());
    assert.ok(textOf(tree).indexOf(T.freeText) >= 0);
    assert.equal(byAct(tree, 'restoreRev:null:2').length, 0);
    const loading = core.buildPanel(stateOf({ history: { kind: 'note', noteId: 1, load: 'loading', rows: [], canRestore: false } }), ctx());
    assert.ok(textOf(loading).indexOf(T.loading) >= 0);
    const failed = core.buildPanel(stateOf({ history: { kind: 'note', noteId: 1, load: 'failed', rows: [], canRestore: false } }), ctx());
    assert.ok(textOf(failed).indexOf(T.loadFailed) >= 0);
});

test('Free Text of this level is shown read-only with a History button', () => {
    const tree = core.buildPanel(stateOf({ cell: { level: 'calendar', freeText: { text: 'plan for the day', version: 3, updatedByName: 'Dana' }, notes: [], inherited: [], permissions: { canAddNote: true } } }), ctx());
    assert.ok(textOf(tree).indexOf('plan for the day') >= 0);
    assert.equal(byAct(tree, 'freeTextHistory').length, 1);
});

// ---- actions ---------------------------------------------------------------------------------------------------------------

test('parseAction: the data-act values the tree writes, and nothing else', () => {
    assert.deepEqual(core.parseAction('close'), { type: 'close' });
    assert.deepEqual(core.parseAction('edit:12'), { type: 'edit', id: 12 });
    assert.deepEqual(core.parseAction('restoreRev:12:3'), { type: 'restoreRev', id: 12, version: 3 });
    assert.deepEqual(core.parseAction('conflict:overwrite'), { type: 'conflict', choice: 'overwrite' });
    for (const bad of ['', null, 'edit', 'edit:x', 'edit:-1', 'edit:1:2', 'nope:1', 'conflict:bad', 'restoreRev:1', 'constructor', '__proto__:1', 42]) assert.equal(core.parseAction(bad), null, String(bad));
});

// ---- the mount: tree -> DOM, no markup strings -------------------------------------------------------------------------------

function mountOf() {
    const doc = new FakeDocument();
    const root = doc.createElement('div');
    root.setAttribute('tabindex', '-1');
    doc.body.appendChild(root);
    return { doc, root, view: core.createMount(root, doc) };
}

test('mount: a hostile string becomes ONE text node; no element is ever created from user data', () => {
    const { root, view } = mountOf();
    view.render(core.buildPanel(withNotes([note(1, { authorName: '<b>x</b>', text: '<img src=x onerror=alert(1)>' })]), ctx()));
    assert.equal(findAll(root, (n) => n.tagName === 'IMG' || n.tagName === 'B' || n.tagName === 'SCRIPT').length, 0);
    const textEl = findAll(root, (n) => (n.className || '').indexOf('cal-note__text') >= 0)[0];
    assert.equal(textEl.textContent, '<img src=x onerror=alert(1)>');
    assert.equal(textEl.childNodes.length, 1);
    assert.equal(textEl.childNodes[0].nodeType, 3);
    assert.ok(!('innerHTML' in root), 'the fake DOM has no innerHTML; a module that used it would throw');
});

test('mount: a re-render keeps the SAME textarea element, its value and its focus (a refresh never moves what the user is typing in)', () => {
    const { doc, root, view } = mountOf();
    const state = () => withNotes([note(1)], { editor: editorOf({ text: 'half' }) });
    view.render(core.buildPanel(state(), ctx()));
    const area = findAll(root, (n) => n.tagName === 'TEXTAREA')[0];
    area.focus();
    area.value = 'half typed more';                       // what the user typed since the last render
    assert.equal(doc.activeElement, area);
    view.render(core.buildPanel(withNotes([note(1), note(2, { authorName: 'New' })], { editor: editorOf({ text: 'half typed more', error: { kind: 'failed' } }) }), ctx()));
    const again = findAll(root, (n) => n.tagName === 'TEXTAREA')[0];
    assert.equal(again, area, 'same element');
    assert.equal(area.value, 'half typed more');
    assert.equal(doc.activeElement, area, 'still focused');
    assert.equal(findAll(root, (n) => (n.className || '').indexOf('cal-note__author') >= 0 || n.tagName === 'BDI').length > 0, true);
});

test('mount: the textarea value is not overwritten while the user composes (IME) and the node is dropped when the editor closes', () => {
    const { root, view } = mountOf();
    view.render(core.buildPanel(stateOf({ editor: editorOf({ text: 'a' }) }), ctx()));
    const area = findAll(root, (n) => n.tagName === 'TEXTAREA')[0];
    area.value = 'ab';
    view.render(core.buildPanel(stateOf({ editor: editorOf({ text: 'a', composing: true }) }), ctx()));
    assert.equal(area.value, 'ab', 'composition text is not clobbered by a stale state');
    view.render(core.buildPanel(stateOf(), ctx()));
    assert.equal(findAll(root, (n) => n.tagName === 'TEXTAREA').length, 0);
});

test('mount: stale attributes are removed and keyed list items follow their keys when notes are added or removed', () => {
    const { root, view } = mountOf();
    view.render(core.buildPanel(withNotes([note(1), note(2)]), ctx()));
    const li = (id) => findAll(root, (n) => n.tagName === 'LI' && n.getAttribute('data-note-id') === String(id))[0];
    const two = li(2);
    view.render(core.buildPanel(withNotes([note(2), note(3)]), ctx()));
    assert.equal(li(1), undefined);
    assert.equal(li(2), two, 'the surviving item is the same element');
    assert.ok(li(3));
    const busy = core.buildPanel(stateOf({ editor: editorOf({ busy: true }) }), ctx());
    view.render(busy);
    const save = findAll(root, (n) => n.getAttribute('data-act') === 'save')[0];
    assert.equal(save.hasAttribute('disabled'), true);
    view.render(core.buildPanel(stateOf({ editor: editorOf({ busy: false }) }), ctx()));
    assert.equal(findAll(root, (n) => n.getAttribute('data-act') === 'save')[0].hasAttribute('disabled'), false, 'a removed attribute is removed from the element');
});

test('mount: when the focused button is removed by a render, focus goes to the same control if it is still there, else to the panel - never to the body', () => {
    const { doc, root, view } = mountOf();
    const mine = (id) => note(id, { mine: true, canEdit: true, canDelete: true });
    view.render(core.buildPanel(withNotes([mine(1), mine(2)]), ctx()));
    const del2 = findAll(root, (n) => n.getAttribute('data-act') === 'delete:2')[0];
    del2.focus();
    view.render(core.buildPanel(withNotes([mine(1), mine(2), mine(3)]), ctx()));
    assert.equal(doc.activeElement, del2, 'untouched: kept');
    view.render(core.buildPanel(withNotes([mine(1)]), ctx()));
    assert.notEqual(doc.activeElement, doc.body);
    assert.equal(doc.activeElement, root, 'the control is gone: the panel itself takes the focus');
});

test('mount: a click on a data-act control (or inside it) reports the parsed action once; clicks elsewhere report nothing', () => {
    const { root, view } = mountOf();
    const seen = [];
    view.onAction((action, element) => seen.push([action, element.getAttribute('data-act')]));
    view.render(core.buildPanel(withNotes([note(1, { mine: true, canEdit: true, canDelete: true })]), ctx()));
    const edit = findAll(root, (n) => n.getAttribute('data-act') === 'edit:1')[0];
    edit.dispatch(new FakeEvent('click'));
    findAll(root, (n) => n.tagName === 'P')[0].dispatch(new FakeEvent('click'));
    assert.deepEqual(seen, [[{ type: 'edit', id: 1 }, 'edit:1']]);
});

// ---- fix round 1 -------------------------------------------------------------------------------------------------------------

test('S-M3: a tab name is put into "From tab {0}" as it is - $&, $\', $`, $$ and $1 are text, not replacement patterns', () => {
    for (const name of ['$&', "$'", '$`', '$$', '$1', 'a$&b']) {
        const state = stateOf({ cell: { level: 'calendar', freeText: null, notes: [], inherited: [{ level: 'tab', tabId: 5, tabName: name, removed: false, freeText: null, notes: [note(3)] }], permissions: { canAddNote: true, canOpenSource: false } } });
        const heading = all(core.buildPanel(state, ctx()), (n) => /cal-notes-section__title/.test((n.attrs && n.attrs.class) || '') && n.attrs.dir === 'auto')[0];
        assert.equal(heading.text, T.fromTab.replace('{0}', () => name), name);
    }
});

test('S-M4: the editor carries maxlength, a counter from 90 percent of the limit (red over it), and a "too long" message that names the limit', () => {
    const max = core.NOTE_MAX_LENGTH;
    const counterOf = (tree) => all(tree, (n) => /cal-note-editor__counter/.test((n.attrs && n.attrs.class) || ''))[0];
    const at = (length, extra) => core.buildPanel(stateOf({ editor: editorOf(Object.assign({ text: 'x'.repeat(length) }, extra || {})) }), ctx());
    assert.equal(all(at(5), (n) => n.tag === 'textarea')[0].attrs.maxlength, String(max));
    assert.equal(counterOf(at(1799)), undefined, 'quiet while there is room');
    assert.equal(counterOf(at(1800)).text, '1800 / 2000');
    assert.equal(counterOf(at(1800)).attrs.dir, 'ltr');
    assert.ok(!/--over/.test(counterOf(at(2000)).attrs.class));
    assert.match(counterOf(at(2001)).attrs.class, /cal-note-editor__counter--over/);
    assert.equal(counterOf(at(3000, { text: '  ' + 'y'.repeat(1700) + '  ' })), undefined, 'the length is the normalised one (trimmed), as the server counts');
    const tooLong = at(2001, { error: { kind: 'tooLong' } });
    const alert = all(tooLong, (n) => n.attrs && n.attrs.role === 'alert')[0];
    assert.equal(alert.text, T.errTooLong.replace('{0}', () => String(max)));
    assert.equal(alert.text.indexOf('{0}'), -1);
    assert.equal(all(tooLong, (n) => n.tag === 'textarea')[0].attrs['aria-invalid'], 'true');
});

test('U-5: the polite region, the identity block and the body are KEYED, so a patch never re-purposes the live region when the identity block disappears', () => {
    const keyed = (tree, key) => all(tree, (n) => n.key === key);
    for (const load of ['ready', 'loading']) {
        const tree = core.buildPanel(stateOf({ load }), ctx());
        assert.equal(keyed(tree, 'status').length, 1);
        assert.equal(keyed(tree, 'identity').length, 1);
        assert.equal(keyed(tree, 'body').length, 1);
    }
    const unavailable = core.buildPanel(stateOf({ load: 'unavailable', cell: null }), ctx());
    assert.equal(keyed(unavailable, 'identity').length, 0);
    assert.equal(keyed(unavailable, 'status').length, 1, 'the region stays when the identity block goes');
    assert.equal(keyed(unavailable, 'status')[0].attrs.role, 'status');
    assert.equal(keyed(core.buildPanel(stateOf(), ctx()), 'identity')[0].attrs.id, 'calCellNotesIdentity', 'the aside is described by it (U-8)');
});

test('U-5 (mount): when the identity block goes away the live region keeps the SAME element', () => {
    const doc = new FakeDocument();
    const root = doc.createElement('div'); doc.body.appendChild(root);
    const mount = core.createMount(root, doc);
    mount.render(core.buildPanel(stateOf(), ctx()));
    const region = root.querySelector('[role="status"]');
    assert.ok(region);
    mount.render(core.buildPanel(stateOf({ load: 'unavailable', cell: null }), ctx()));
    assert.equal(root.querySelector('[role="status"]'), region);
    assert.equal(root.querySelector('.cal-notes-panel__identity'), null);
});

test('U-8: the headings never skip a level - aside: h2 title, h3 sections, h4 below them; page (the server has the h1): h2 sections, h3 below them', () => {
    const rich = (extra) => stateOf(Object.assign({
        cell: {
            level: 'tab', freeText: { text: 'plan', version: 1, updatedByName: 'D' },
            notes: [note(1, { mine: true, canEdit: true, canDelete: true }), note(2, { deleted: true, text: '' })],
            inherited: [{ level: 'calendar', freeText: { text: 'all', version: 1 }, notes: [note(3)] }],
            permissions: { canAddNote: true, canOpenSource: false }
        },
        history: { kind: 'note', noteId: 1, load: 'ready', canRestore: false, currentVersion: 1, rows: [] }
    }, extra || {}));
    const levels = (tree) => all(tree, (n) => /^h[1-6]$/.test(n.tag)).map((n) => Number(n.tag[1]));
    const asideLevels = levels(core.buildPanel(rich(), ctx()));
    assert.equal(asideLevels[0], 2);
    assert.ok(asideLevels.includes(3) && asideLevels.includes(4));
    asideLevels.reduce((prev, level) => { assert.ok(level <= prev + 1, 'aside: h' + level + ' after h' + prev); return level; }, 1);
    const pageLevels = levels(core.buildPanel(rich(), ctx({ surface: 'page', head: false })));
    assert.equal(pageLevels[0], 2, 'the page has the server\'s h1, so the first section is an h2');
    assert.ok(pageLevels.includes(3));
    assert.equal(pageLevels.includes(4), false);
    pageLevels.reduce((prev, level) => { assert.ok(level <= prev + 1, 'page: h' + level + ' after h' + prev); return level; }, 1);
});

test('U-9: the Free Text history says created / edited / cleared / restored with its OWN (masculine in Hebrew) labels; the notes\' history keeps the note labels', () => {
    const T2 = Object.assign({}, T, { revCreated: 'N-created', revEdited: 'N-edited', revCleared: 'N-cleared', revRestored: 'N-restored', revUnknown: 'N-changed',
        ftRevCreated: 'F-created', ftRevEdited: 'F-edited', ftRevCleared: 'F-cleared', ftRevRestored: 'F-restored', ftRevUnknown: 'F-changed' });
    const rows = core.historyRows(['created', 'edited', 'cleared', 'restored', 'surprise'].map((kind, i) => ({ version: i + 1, text: 'x', changeKind: kind, editorName: 'Ann', editedAt: '2026-01-05T09:00:00Z' })));
    const labelsOf = (history) => all(core.buildPanel(stateOf({ history }), ctx({ t: T2 })), (n) => /cal-rev__kind/.test((n.attrs && n.attrs.class) || '')).map((n) => n.text);
    assert.deepEqual(labelsOf({ kind: 'freeText', noteId: null, load: 'ready', rows, canRestore: false, currentVersion: null }), ['F-created', 'F-edited', 'F-cleared', 'F-restored', 'F-changed']);
    assert.deepEqual(labelsOf({ kind: 'note', noteId: 1, load: 'ready', rows, canRestore: false, currentVersion: 9 }), ['N-created', 'N-edited', 'N-cleared', 'N-restored', 'N-changed']);
});

test('U-3: a <time> element carries a datetime that has a zone, even when the server\'s timestamp had none', () => {
    const tree = core.buildPanel(withNotes([note(1, { createdAt: '2026-01-05T08:10:00', updatedAt: '2026-01-05T08:10:00' })]), ctx());
    const time = all(tree, (n) => n.tag === 'time')[0];
    assert.equal(time.attrs.datetime, '2026-01-05T08:10:00Z');
});
