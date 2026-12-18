'use strict';
/**
 * Final fix wave (I3, whole-branch review): a FeedbackModal opened UNDER the Justice drawer (the drawer is z-index 1100, the dialog 1052).
 * The shared component now marks the root element (`feedback-modal-open`) for exactly as long as one of its dialogs locks the page, and
 * justice-panel.css lowers the drawer below the dialog's backdrop under that mark (JusticeDrawerStackingTests pins the stylesheet half).
 *
 * The REAL feedback-modal.js runs against a small hand-made DOM (it builds its dialogs with innerHTML and looks them up with
 * querySelector, which the shared fake DOM does not parse).
 *
 * Also pinned: Escape on a dialog is CONSUMED (preventDefault), so the drawer's own document-level Escape handler, which skips a key that
 * is already defaultPrevented, does not close the drawer behind the dialog at the same time.
 *
 * Run (Node 22, no packages):   node --test tests/js/feedback-modal-stacking.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const SOURCE = fs.readFileSync(path.join(__dirname, '..', '..', 'wwwroot', 'js', 'feedback-modal.js'), 'utf8');

function world() {
    const byId = new Map();
    const doc = { activeElement: null, byId };
    function element(tag) {
        const classes = new Set();
        const queried = new Map();
        const el = {
            tagName: String(tag).toUpperCase(), id: '', className: '', textContent: '', innerHTML: '', style: {}, attrs: {}, listeners: [],
            classList: { add: (c) => classes.add(c), remove: (c) => classes.delete(c), contains: (c) => classes.has(c) },
            setAttribute(k, v) { this.attrs[k] = String(v); },
            getAttribute(k) { return k in this.attrs ? this.attrs[k] : null; },
            appendChild(child) { if (child.id) byId.set(child.id, child); return child; },
            addEventListener(type, fn) { this.listeners.push({ type, fn }); },
            removeEventListener(type, fn) { this.listeners = this.listeners.filter((l) => !(l.type === type && l.fn === fn)); },
            focus() { doc.activeElement = this; },
            querySelector(sel) { if (!queried.has(sel)) queried.set(sel, element('x')); return queried.get(sel); },
            querySelectorAll() { return []; },
            fire(type, event) { for (const l of this.listeners.slice()) if (l.type === type) l.fn.call(this, event); }
        };
        return el;
    }
    doc.createElement = element;
    doc.documentElement = element('html');
    doc.documentElement.lang = 'en';
    doc.body = element('body');
    doc.body.style.overflow = '';
    doc.body.appendChild = (child) => { if (child.id) byId.set(child.id, child); return child; };
    doc.getElementById = (id) => byId.get(id) || null;
    const win = { document: doc, navigator: {}, setTimeout, clearTimeout, console, Promise, AppLocalizer: {} };
    win.window = win;
    vm.createContext(win);
    vm.runInContext(SOURCE, win, { filename: 'feedback-modal.js' });
    return { win, doc, modal: () => doc.getElementById('js-feedback-modal'), confirmModal: () => doc.getElementById('js-feedback-confirm') };
}

const marked = (w) => w.doc.documentElement.classList.contains('feedback-modal-open');
const esc = () => { const e = { key: 'Escape', defaultPrevented: false, preventDefault() { this.defaultPrevented = true; } }; return e; };

describe('FeedbackModal marks the root while a dialog locks the page', () => {
    it('show: marked from open to close, and the page scroll lock comes and goes with it', () => {
        const w = world();
        assert.equal(marked(w), false, 'not before');
        w.win.FeedbackModal.show('error', 'x');
        assert.equal(marked(w), true, 'open');
        assert.equal(w.doc.body.style.overflow, 'hidden');
        w.modal().fire('keydown', esc());
        assert.equal(marked(w), false, 'closed');
        assert.equal(w.doc.body.style.overflow, '', 'the scroll lock is given back');
    });

    it('confirm: marked while it waits for an answer, cleared when it is answered', async () => {
        const w = world();
        const answer = w.win.FeedbackModal.confirm('warning', { title: 't', message: 'm' });
        assert.equal(marked(w), true);
        w.confirmModal().fire('keydown', esc());
        assert.equal(await answer, false);
        assert.equal(marked(w), false);
    });

    it('a dialog opened over a dialog keeps the mark until the LAST one is closed', async () => {
        const w = world();
        w.win.FeedbackModal.show('error', 'first');
        const answer = w.win.FeedbackModal.confirm('warning', { title: 't', message: 'm' });
        w.confirmModal().fire('keydown', esc());
        await answer;
        assert.equal(marked(w), true, 'the error dialog is still open');
        w.modal().fire('keydown', esc());
        assert.equal(marked(w), false);
    });

    it('opening the same dialog again does not unbalance the mark', () => {
        const w = world();
        w.win.FeedbackModal.show('error', 'a');
        w.win.FeedbackModal.show('error', 'b');
        w.modal().fire('keydown', esc());
        assert.equal(marked(w), false, 'one close ends it, as the scroll lock always did');
    });
});

describe('Escape on a dialog is consumed', () => {
    it('show: preventDefault is called, so the document-level Escape handlers (the drawer) skip the key', () => {
        const w = world();
        w.win.FeedbackModal.show('error', 'x');
        const e = esc();
        w.modal().fire('keydown', e);
        assert.equal(e.defaultPrevented, true);
    });

    it('confirm: preventDefault is called as well', async () => {
        const w = world();
        const answer = w.win.FeedbackModal.confirm('warning', { title: 't', message: 'm' });
        const e = esc();
        w.confirmModal().fire('keydown', e);
        await answer;
        assert.equal(e.defaultPrevented, true);
    });
});
