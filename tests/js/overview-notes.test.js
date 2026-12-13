'use strict';
/**
 * OV-01: the Overview calendar's double-click, and its legacy note editor.
 *
 * Before: an inline script of Overview.cshtml bound `dblclick` to every cell that existed at DOMContentLoaded and opened the legacy
 * note modal ("C"); a cell swapped in later had no handler, and Delete emptied the textarea BEFORE the request, so a failed delete
 * lost what the user saw (C3).
 * Now: wwwroot/js/calendar-overview-notes.js registers ONE delegated `dblclick` handler on the document.
 *   - switch off (no <html data-calendar-modes="on">): the legacy modal, on any cell, also one added after load;
 *   - switch on: the router decides (`CalendarModes.routeFor`): Regular mode -> the Free Text editor of the cell; Quick Entry mode
 *     keeps the cell (its commands are unchanged); a double-click on a stored legacy note still opens the legacy editor (edit /
 *     delete of an existing note stays possible until LEG-02 moves it).
 *   - Delete clears the textarea only after the server confirmed the delete (C3).
 *
 * The REAL calendar-modes.js and calendar-overview-notes.js run in the fake page (tests/js/helpers/page_dom.js). The Free Text
 * editor itself is not loaded: a recording handler stands in for it through the router's own registerActivation.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const MODES = 'calendar-modes.js';
const NOTES = 'calendar-overview-notes.js';

const MESSAGES = {
    saveFailed: 'Save failed', unknownError: 'Unknown error', deleteTitle: 'Delete', deleteConfirm: 'Delete this note?',
    deleteOk: 'Delete', cancel: 'Cancel', legacyWriteDisabled: 'Write a free text instead'
};

function tick() { return new Promise((resolve) => setImmediate(resolve)); }

/**
 *   modesOn    the server rendered <html data-calendar-modes="on"> and the selector (the annotation switch)
 *   mode       the stored mode: 'regular' | 'quickEntry' | 'freeText'
 *   calendar   'overview' | 'team' | 'shifts' (the selector's calendar key and the grid's type)
 *   canEdit    the viewer holds WriteOverviewNotes (the modal exists)
 *   writable   the row's anchor is writable for the viewer
 *   editor     the Free Text editor registered with the router
 */
function makePage(options) {
    const o = Object.assign({ modesOn: true, mode: 'regular', calendar: 'overview', canEdit: true, writable: true, editor: true, modal: true },
        options || {});
    const page = createPage({ touch: false, pathname: '/Calendar/Overview' });
    const doc = page.doc;
    page.win.matchMedia = (query) => ({ matches: /any-pointer:\s*fine/.test(query) });   // a desktop: a mouse is present
    const key = o.calendar === 'shifts' ? 'shifts:1:1' : o.calendar + ':1';
    if (o.modesOn) {
        doc.documentElement.setAttribute('data-calendar-modes', 'on');
        const option = (mode) => node(doc, 'button', { type: 'button', role: 'radio', 'data-calendar-mode-option': mode });
        doc.body.appendChild(node(doc, 'div', {
            id: 'calendarModeSelector', class: 'cal-mode-selector', 'data-scope': key, 'data-calendar-key': key, 'data-mode': o.mode,
            'data-free-text-available': 'true', 'data-quick-entry-available': 'true', 'data-can-assign': 'true'
        }, [option('regular'), option('quickEntry'), option('freeText')]));
    }
    const token = node(doc, 'input', { type: 'hidden', name: '__RequestVerificationToken' });
    token.value = 'TOKEN';                // the fake element does not reflect the value attribute into the property
    doc.body.appendChild(token);

    const tbody = node(doc, 'tbody', {}, []);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': o.calendar === 'shifts' ? 'shifts' : 'overview' },
        [node(doc, 'table', {}, [tbody])]);
    if (o.modesOn) grid.setAttribute('data-annotation-scope', key);
    doc.body.appendChild(grid);

    /** A row of the grid as _CalendarRow.cshtml draws it; `note` = the stored legacy note of its one cell. */
    function addRow(userId, name, note, chip) {
        const content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, []);
        let chipEl = null;
        let noteEl = null;
        if (chip) {
            chipEl = node(doc, 'div', { class: 'excel-calendar__assignment' }, []);
            content.appendChild(chipEl);
        }
        const cellAttrs = { class: 'excel-calendar__cell', 'data-date': '2026-12-21' };
        if (note) {
            cellAttrs['data-legacy-overview-note'] = note;
            noteEl = node(doc, 'span', { class: 'excel-calendar__note', title: note }, []);
            noteEl.textContent = note;
            content.appendChild(noteEl);
        }
        const plus = node(doc, 'button', { type: 'button', class: 'excel-calendar__add-btn' });
        const cell = node(doc, 'td', cellAttrs, [content, plus]);
        const label = node(doc, 'span', { class: 'excel-calendar__row-label-name' });
        label.textContent = name;
        const rowAttrs = { 'data-row-id': o.calendar === 'shifts' ? 'shift-' + userId : 'user-' + userId };
        if (o.modesOn) {
            rowAttrs['data-anchor-kind'] = 'person';
            rowAttrs['data-anchor-target'] = String(userId);
            rowAttrs['data-anchor-writable'] = o.writable ? 'true' : 'false';
        }
        const row = node(doc, 'tr', rowAttrs, [node(doc, 'td', { class: 'excel-calendar__row-label' }, [label]), cell]);
        tbody.appendChild(row);
        return { row, cell, content, plus, chip: chipEl, note: noteEl };
    }

    const el = {};
    if (o.canEdit && o.modal) {
        const mk = (tag, id, attrs) => { el[id] = node(doc, tag, Object.assign({ id }, attrs || {})); return el[id]; };
        doc.body.appendChild(node(doc, 'div', { id: 'noteModal', class: 'modal--fullscreen-wrapper' }, [
            mk('input', 'noteUserId', { type: 'hidden' }), mk('input', 'noteDate', { type: 'hidden' }), mk('strong', 'noteUserName'),
            mk('span', 'noteDateDisplay'), mk('textarea', 'noteText'), mk('button', 'deleteNoteBtn', { hidden: '' })
        ]));
        el.noteModal = doc.getElementById('noteModal');
        el.noteText.value = '';
    }

    const posted = [];
    const shown = [];
    const editorOpened = [];
    const state = { response: { ok: true, status: 200, body: { success: true } }, confirm: true, reloads: 0 };
    page.win.fetch = (url, init) => {
        posted.push({ url: String(url), init, body: init && init.body ? JSON.parse(init.body) : null });
        const r = state.response;
        if (r === 'network') return Promise.reject(new Error('offline'));
        return Promise.resolve({ ok: r.ok, status: r.status, json: () => Promise.resolve(r.body) });
    };
    page.win.FeedbackModal = {
        show: (severity, message) => { shown.push({ severity, message }); },
        confirm: () => Promise.resolve(state.confirm)
    };
    page.win.location.reload = () => { state.reloads++; };
    page.win.console = { error() { }, warn() { }, log() { } };

    const first = addRow(20, 'Alice', o.note || '', o.chip);
    loadScripts(page, o.modesOn ? [MODES, NOTES] : [NOTES]);
    if (o.modesOn && o.editor) page.win.CalendarModes.registerActivation('freeText', (event, cell) => { editorOpened.push(cell); });
    page.win.CalendarOverviewNotes.init({ canEditLegacy: o.canEdit, messages: MESSAGES });
    domContentLoaded(page);

    return Object.assign(page, first, {
        el, posted, shown, editorOpened, state, addRow, grid,
        modalOpen: () => !!el.noteModal && el.noteModal.classList.contains('is-open'),
        dbl: (target) => doc.dispatch('dblclick', target, { pointerType: 'mouse' })
    });
}

describe('OV-01: switch off - one delegated double-click opens the legacy note editor', () => {
    it('a double-click on a cell opens the modal for that person and day, with the stored note', () => {
        const p = makePage({ modesOn: false, note: 'stored note' });
        const e = p.dbl(p.content);
        assert.deepEqual(e.errors, []);
        assert.equal(p.modalOpen(), true);
        assert.equal(p.el.noteUserId.value, 20);
        assert.equal(p.el.noteDate.value, '2026-12-21');
        assert.equal(p.el.noteUserName.textContent, 'Alice');
        assert.equal(p.el.noteText.value, 'stored note');
        assert.equal(p.el.deleteNoteBtn.hidden, false, 'an existing note can be deleted');
    });

    it('an empty cell opens blank, without Delete', () => {
        const p = makePage({ modesOn: false });
        p.dbl(p.cell);
        assert.equal(p.modalOpen(), true);
        assert.equal(p.el.noteText.value, '');
        assert.equal(p.el.deleteNoteBtn.hidden, true);
    });

    it('a cell swapped in AFTER load is handled too (the handler is delegated, not bound per cell)', () => {
        const p = makePage({ modesOn: false });
        const later = p.addRow(22, 'Carol', 'late note');
        p.dbl(later.content);
        assert.equal(p.modalOpen(), true);
        assert.equal(p.el.noteUserId.value, 22);
        assert.equal(p.el.noteText.value, 'late note');
    });

    it('a double-click on a chip inside the cell still opens the modal (today\'s behaviour: the per-cell handler saw every dblclick in the cell)', () => {
        const p = makePage({ modesOn: false, chip: true });
        p.dbl(p.chip);
        assert.equal(p.modalOpen(), true);
    });

    it('a row that is not a person is ignored; so is a viewer without the grant', () => {
        const shifts = makePage({ modesOn: false, calendar: 'shifts' });
        shifts.dbl(shifts.content);
        assert.equal(shifts.modalOpen(), false);

        const reader = makePage({ modesOn: false, canEdit: false });
        const e = reader.dbl(reader.content);
        assert.deepEqual(e.errors, []);
        assert.equal(reader.posted.length, 0);
    });

    it('the cells keep today\'s editable marking, and a cell swapped in later gets it on the grid\'s refresh event', () => {
        const p = makePage({ modesOn: false });
        assert.equal(p.cell.classList.contains('excel-calendar-cell--editable'), true);
        const later = p.addRow(22, 'Carol', '');
        assert.equal(later.cell.classList.contains('excel-calendar-cell--editable'), false);
        p.doc.dispatch('calendar:grid-refreshed', p.doc.body);
        assert.equal(later.cell.classList.contains('excel-calendar-cell--editable'), true);
    });

    it('a reader\'s cells are not marked', () => {
        const p = makePage({ modesOn: false, canEdit: false });
        assert.equal(p.cell.classList.contains('excel-calendar-cell--editable'), false);
    });

    it('nothing asks the router with the switch off (calendar-modes.js is not even on the page)', () => {
        const p = makePage({ modesOn: false });
        assert.equal(p.win.CalendarModes, undefined);
        p.dbl(p.content);
        assert.equal(p.modalOpen(), true);
    });
});

describe('OV-01: switch on - the double-click asks the router', () => {
    it('Regular mode: a double-click on an Overview cell opens the Free Text editor of THAT cell, not the legacy modal', () => {
        const p = makePage();
        const e = p.dbl(p.content);
        assert.deepEqual(e.errors, []);
        assert.equal(p.editorOpened.length, 1);
        assert.equal(p.editorOpened[0], p.cell);
        assert.equal(p.modalOpen(), false);
        assert.equal(e.defaultPrevented, true, 'the browser does not also select the word under the pointer');
    });

    it('the router\'s answer: dblclick is "freeText" on an Overview calendar in Regular mode only', () => {
        const regular = makePage();
        assert.equal(regular.win.CalendarModes.routeFor({ type: 'dblclick' }, regular.cell), 'freeText');
        const quick = makePage({ mode: 'quickEntry' });
        assert.equal(quick.win.CalendarModes.effective(), 'quickEntry');
        assert.equal(quick.win.CalendarModes.routeFor({ type: 'dblclick' }, quick.cell), 'none');
        const free = makePage({ mode: 'freeText' });
        assert.equal(free.win.CalendarModes.routeFor({ type: 'dblclick' }, free.cell), 'none',
            'Free Text mode: the first click already opened the editor');
    });

    it('the router gives a double-click nothing on Shifts and on Team', () => {
        const shifts = makePage({ calendar: 'shifts' });
        assert.equal(shifts.win.CalendarModes.routeFor({ type: 'dblclick' }, shifts.cell), 'none');
        const team = makePage({ calendar: 'team' });
        assert.equal(team.win.CalendarModes.routeFor({ type: 'dblclick' }, team.cell), 'none');
    });

    it('without a registered editor the route is "none" and nothing opens', () => {
        const p = makePage({ editor: false });
        assert.equal(p.win.CalendarModes.routeFor({ type: 'dblclick' }, p.cell), 'none');
        p.dbl(p.content);
        assert.equal(p.modalOpen(), false, 'the legacy modal is not a fallback: it would create a legacy note');
    });

    it('Quick Entry mode: the double-click is left alone (time-off commands unchanged, no editor, no modal)', () => {
        const p = makePage({ mode: 'quickEntry' });
        const e = p.dbl(p.content);
        assert.equal(p.editorOpened.length, 0);
        assert.equal(p.modalOpen(), false);
        assert.equal(e.defaultPrevented, false);
        assert.equal(e.cancelBubble, false);
    });

    it('a double-click on a chip, a button or a field inside the cell is not a Free Text request', () => {
        const p = makePage({ chip: true });
        p.dbl(p.chip);
        p.dbl(p.plus);
        const field = node(p.doc, 'textarea', {});
        p.content.appendChild(field);
        const e = p.dbl(field);
        assert.equal(p.editorOpened.length, 0);
        assert.equal(e.defaultPrevented, false, 'selecting a word inside an open editor still works');
    });

    it('a row the viewer cannot write: nothing opens and nothing is swallowed', () => {
        const p = makePage({ writable: false });
        const e = p.dbl(p.content);
        assert.equal(p.editorOpened.length, 0);
        assert.equal(p.modalOpen(), false);
        assert.equal(e.defaultPrevented, false);
    });

    it('a cell swapped in after load is routed too', () => {
        const p = makePage();
        const later = p.addRow(22, 'Carol', '');
        p.dbl(later.content);
        assert.equal(p.editorOpened.length, 1);
        assert.equal(p.editorOpened[0], later.cell);
    });

    it('a stored legacy note: a double-click ON the note opens the legacy editor (edit / delete of an existing note)', () => {
        const p = makePage({ note: 'old note' });
        p.dbl(p.note);
        assert.equal(p.modalOpen(), true);
        assert.equal(p.el.noteText.value, 'old note');
        assert.equal(p.el.deleteNoteBtn.hidden, false);
        assert.equal(p.editorOpened.length, 0);
    });

    it('...while a double-click beside the note, in the same cell, is the Free Text editor', () => {
        const p = makePage({ note: 'old note' });
        p.dbl(p.content);
        assert.equal(p.editorOpened.length, 1);
        assert.equal(p.modalOpen(), false);
    });

    it('a reader double-clicking a stored legacy note gets nothing', () => {
        const p = makePage({ note: 'old note', canEdit: false, writable: false });
        const e = p.dbl(p.note);
        assert.deepEqual(e.errors, []);
        assert.equal(p.editorOpened.length, 0);
    });

    it('the editable marking follows the writable rows', () => {
        const writer = makePage();
        assert.equal(writer.cell.classList.contains('excel-calendar-cell--editable'), true);
        const reader = makePage({ canEdit: false, writable: false });
        assert.equal(reader.cell.classList.contains('excel-calendar-cell--editable'), false);
    });

    it('the server\'s refusal to create a legacy note is shown as its own message', async () => {
        const p = makePage({ note: 'old note' });
        p.dbl(p.note);
        p.state.response = { ok: false, status: 400, body: { success: false, error: 'LEGACY_WRITE_DISABLED' } };
        p.win.saveNote();
        await tick();
        assert.equal(p.shown.length, 1);
        assert.equal(p.shown[0].message, MESSAGES.legacyWriteDisabled);
        assert.equal(p.modalOpen(), true);
        assert.equal(p.state.reloads, 0);
    });
});

describe('OV-01: the legacy editor - save, delete (C3), close', () => {
    it('Save posts the note of the open cell with the antiforgery token, then closes and reloads', async () => {
        const p = makePage({ modesOn: false });
        p.dbl(p.content);
        p.el.noteText.value = 'typed';
        p.win.saveNote();
        await tick();
        assert.equal(p.posted.length, 1);
        assert.equal(p.posted[0].url, '/Calendar/Overview?handler=SaveNote');
        assert.equal(p.posted[0].init.method, 'POST');
        assert.equal(p.posted[0].init.headers.RequestVerificationToken, 'TOKEN');
        assert.deepEqual(p.posted[0].body, { userId: 20, date: '2026-12-21', note: 'typed' });
        assert.equal(p.modalOpen(), false);
        assert.equal(p.state.reloads, 1);
    });

    it('a failed save keeps the editor open with the text, and says so', async () => {
        const p = makePage({ modesOn: false });
        p.dbl(p.content);
        p.el.noteText.value = 'typed';
        p.state.response = { ok: false, status: 500, body: { success: false, error: 'Failed to save note' } };
        p.win.saveNote();
        await tick();
        assert.equal(p.modalOpen(), true);
        assert.equal(p.el.noteText.value, 'typed');
        assert.equal(p.shown.length, 1);
        assert.equal(p.shown[0].severity, 'error');
        assert.equal(p.state.reloads, 0);
    });

    it('C3: Delete sends an empty note WITHOUT emptying the textarea first', async () => {
        const p = makePage({ modesOn: false, note: 'keep me' });
        p.dbl(p.content);
        let textWhenPosted = null;
        const realFetch = p.win.fetch;
        p.win.fetch = (url, init) => { textWhenPosted = p.el.noteText.value; return realFetch(url, init); };
        p.win.deleteNote();
        await tick();
        assert.deepEqual(p.posted[0].body, { userId: 20, date: '2026-12-21', note: '' });
        assert.equal(textWhenPosted, 'keep me', 'the text is still on screen while the request is under way');
        assert.equal(p.modalOpen(), false);
        assert.equal(p.state.reloads, 1);
    });

    it('C3: a delete the server refuses leaves the text in the editor', async () => {
        const p = makePage({ modesOn: false, note: 'keep me' });
        p.dbl(p.content);
        p.state.response = { ok: false, status: 403, body: { success: false, error: 'Forbidden' } };
        p.win.deleteNote();
        await tick();
        assert.equal(p.el.noteText.value, 'keep me');
        assert.equal(p.modalOpen(), true);
        assert.equal(p.shown.length, 1);
        assert.equal(p.state.reloads, 0);
    });

    it('C3: a delete that never reaches the server leaves the text in the editor', async () => {
        const p = makePage({ modesOn: false, note: 'keep me' });
        p.dbl(p.content);
        p.state.response = 'network';
        p.win.deleteNote();
        await tick();
        assert.equal(p.el.noteText.value, 'keep me');
        assert.equal(p.modalOpen(), true);
        assert.equal(p.shown.length, 1);
    });

    it('a cancelled delete sends nothing and keeps the text', async () => {
        const p = makePage({ modesOn: false, note: 'keep me' });
        p.dbl(p.content);
        p.state.confirm = false;
        p.win.deleteNote();
        await tick();
        assert.equal(p.posted.length, 0);
        assert.equal(p.el.noteText.value, 'keep me');
        assert.equal(p.modalOpen(), true);
    });

    it('Escape closes the editor, but not from inside a feedback dialog', () => {
        const p = makePage({ modesOn: false });
        p.dbl(p.content);
        const dialog = node(p.doc, 'div', { class: 'modal--feedback' }, [node(p.doc, 'button', {})]);
        p.doc.body.appendChild(dialog);
        p.doc.dispatch('keydown', dialog.children[0], { key: 'Escape' });
        assert.equal(p.modalOpen(), true);
        p.doc.dispatch('keydown', p.el.noteText, { key: 'Escape' });
        assert.equal(p.modalOpen(), false);
    });

    it('the page\'s inline handlers exist as globals (the modal markup calls them by name)', () => {
        const p = makePage({ modesOn: false });
        for (const name of ['openNoteModal', 'closeNoteModal', 'saveNote', 'deleteNote']) {
            assert.equal(typeof p.win[name], 'function', name);
        }
    });

    it('a page whose grid has no rows has no modal: nothing throws', () => {
        const p = makePage({ modesOn: false, modal: false });
        const e = p.dbl(p.content);
        assert.deepEqual(e.errors, []);
        const k = p.doc.dispatch('keydown', p.content, { key: 'Escape' });
        assert.deepEqual(k.errors, []);
    });
});
