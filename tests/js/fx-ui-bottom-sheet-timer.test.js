'use strict';
/**
 * FX-UI item 3: the mobile bottom sheet (calendar-bottom-sheet.js) and its 300 ms close timer.
 *
 * `close()` hides the sheet 300 ms later (the slide-out animation) and `open()` never cancelled that pending hide: a tap that opened the
 * sheet again within ~0.1 s of closing it left the sheet INVISIBLE (the timer set `hidden`, dropped the body class and forgot the cell)
 * while `isOpen()` stayed true - the next tap on the cell then did nothing visible and the page behind kept its scroll lock off by one.
 * The same family, the other way round: `open()` turns `isOpen` on only in the next animation frame, and a `close()` in between was
 * ignored (`if (!isOpen) return`), so the sheet then opened although it had just been closed.
 *
 * The fix is state, not timing: a pending close is cancelled (and its animation leftovers are reset) when the sheet opens again, and a
 * `close()` before the opening frame cancels that frame. The REAL script runs in a fake touch page with MANUAL timers and frames.
 *
 * Run (Node 22, no packages):   node --test tests/js/
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const { makeTimers } = require('./helpers');
const { createPage, loadScripts, domContentLoaded, node } = require('./helpers/page_dom.js');

const DATE = '2026-12-21';
const ANIMATION = 300;          // calendar-bottom-sheet.js ANIMATION_DURATION

function makePage(options) {
    const o = Object.assign({ reducedMotion: false }, options || {});
    const page = createPage({ touch: true });
    const doc = page.doc;
    const timers = makeTimers();
    let frames = [];
    page.win.setTimeout = timers.setTimeout;
    page.win.clearTimeout = timers.clearTimeout;
    page.win.requestAnimationFrame = (fn) => { frames.push(fn); return frames.length; };
    page.win.matchMedia = (query) => ({ matches: /prefers-reduced-motion/.test(query) ? o.reducedMotion : /pointer:\s*coarse/.test(query) });
    const content = node(doc, 'div', { class: 'excel-calendar__cell-content' }, []);
    const cell = node(doc, 'td', { class: 'excel-calendar__cell', 'data-date': DATE }, [content]);
    const row = node(doc, 'tr', { 'data-row-id': 'shift-1' },
        [node(doc, 'td', { class: 'excel-calendar__row-label' }, [node(doc, 'span', { class: 'excel-calendar__row-label-name' }, [])]), cell]);
    const grid = node(doc, 'div', { class: 'excel-calendar', 'data-calendar-type': 'shifts' },
        [node(doc, 'table', {}, [node(doc, 'tbody', {}, [row])])]);
    doc.body.appendChild(grid);
    loadScripts(page, ['calendar-bottom-sheet.js']);
    domContentLoaded(page);
    const sheet = () => doc.querySelector('.bottom-sheet');
    const api = page.win.CalendarBottomSheet;
    return Object.assign(page, {
        timers, cell, api,
        sheet,
        content: () => doc.querySelector('.bottom-sheet__content'),
        backdrop: () => doc.querySelector('.bottom-sheet__backdrop'),
        /** A tap on the cell, as the document's capture handler sees it; the opening frame has not run yet. */
        tap() { return doc.tap(cell); },
        /** The pending animation frames run (what the browser does before the next paint). */
        frame() { const run = frames; frames = []; run.forEach((fn) => fn()); },
        frames: () => frames.length,
        visible: () => !!sheet() && !sheet().hasAttribute('hidden'),
        bodyLocked: () => doc.body.classList.contains('bottom-sheet-open'),
        has: (cls) => !!sheet() && sheet().classList.contains(cls),
        openAndSettle() { page.tap(); page.frame(); },
        advance(ms) { timers.advance(ms); }
    });
}

describe('bottom sheet: open / close as they behave without a quick re-open (unchanged)', () => {
    it('a tap opens the sheet in the next frame; close() slides it out and hides it after the animation', () => {
        const p = makePage();
        p.tap();
        assert.equal(p.visible(), true, 'shown at once (the slide-in is a class added in the next frame)');
        assert.equal(p.api.isOpen(), false, 'isOpen turns on in the opening frame');
        p.frame();
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.has('bottom-sheet--open'), true);
        assert.equal(p.bodyLocked(), true);

        p.api.close();
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.has('bottom-sheet--open'), false);
        assert.equal(p.has('bottom-sheet--closing'), true);
        assert.equal(p.visible(), true, 'still there while it slides out');
        p.advance(ANIMATION - 1);
        assert.equal(p.visible(), true);
        p.advance(1);
        assert.equal(p.visible(), false, 'hidden when the animation is over');
        assert.equal(p.bodyLocked(), false);
        assert.equal(p.has('bottom-sheet--closing'), false);
        assert.equal(p.timers.count(), 0, 'nothing is left pending');
    });

    it('with reduced motion the sheet is hidden on the next tick (duration 0), not after 300 ms', () => {
        const p = makePage({ reducedMotion: true });
        p.openAndSettle();
        p.api.close();
        p.advance(0);
        assert.equal(p.visible(), false);
        assert.equal(p.bodyLocked(), false);
    });

    it('close() on a sheet that is not open does nothing (and starts no timer)', () => {
        const p = makePage();
        p.api.close();
        assert.equal(p.timers.count(), 0);
        p.openAndSettle();
        p.api.close();
        p.api.close();
        assert.equal(p.timers.count(), 1, 'the second close() while closing is ignored: still one pending hide');
    });
});

describe('bottom sheet: re-opened while the close animation is still pending', () => {
    it('open() within ~0.1 s of close() keeps the sheet visible and open - the old hide must not fire', () => {
        const p = makePage();
        p.openAndSettle();
        p.api.close();
        p.advance(100);
        p.openAndSettle();                                                   // the user taps the cell again

        assert.equal(p.api.isOpen(), true, 'the premise: it counts as open');
        p.advance(ANIMATION * 2);                                            // far past the old timer
        assert.equal(p.visible(), true, 'and it is VISIBLE: the pending hide of the first close() was cancelled');
        assert.equal(p.bodyLocked(), true, 'the page behind stays locked while the sheet is open');
        assert.equal(p.has('bottom-sheet--open'), true);
        assert.equal(p.has('bottom-sheet--closing'), false, 'no slide-out class on an open sheet');
        assert.equal(p.api.isOpen(), true);
    });

    it('the animation leftovers of a swipe-to-dismiss are reset by the re-open (the sheet does not come back displaced)', () => {
        const p = makePage();
        p.openAndSettle();
        // what onTouchMove / onTouchEnd leave on the elements of a swipe that dismisses the sheet
        p.content().style.transform = 'translateY(140px)';
        p.content().style.transition = 'none';
        p.backdrop().style.opacity = '0.3';
        p.api.close();
        p.advance(50);
        p.openAndSettle();

        assert.equal(p.content().style.transform, '', 'no leftover translateY');
        assert.equal(p.content().style.transition, '');
        assert.equal(p.backdrop().style.opacity, '');
    });

    it('a close() AFTER the quick re-open works normally: one new hide, the sheet goes away after its own animation', () => {
        const p = makePage();
        p.openAndSettle();
        p.api.close();
        p.advance(100);
        p.openAndSettle();
        p.advance(500);
        assert.equal(p.visible(), true);

        p.api.close();
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.has('bottom-sheet--closing'), true);
        p.advance(ANIMATION - 1);
        assert.equal(p.visible(), true);
        p.advance(1);
        assert.equal(p.visible(), false);
        assert.equal(p.bodyLocked(), false);
        assert.equal(p.timers.count(), 0, 'no timer is left over from either close()');
    });

    it('open, close, open, close in quick succession ends closed after ONE animation (the first hide never double-fires)', () => {
        const p = makePage();
        p.openAndSettle();
        p.api.close();
        p.advance(30);
        p.openAndSettle();
        p.api.close();
        p.advance(ANIMATION);
        assert.equal(p.visible(), false);
        assert.equal(p.bodyLocked(), false);
        assert.equal(p.api.isOpen(), false);
        assert.equal(p.timers.count(), 0);
    });

    it('the re-open shows the NEW cell data (the pending hide does not wipe it)', () => {
        const p = makePage();
        p.openAndSettle();
        p.api.close();
        p.advance(100);
        p.api.open({ date: DATE, rowLabel: 'Evening', rowId: 'shift-2', isReadOnly: true, assignments: [] });
        p.frame();
        p.advance(ANIMATION * 2);
        assert.match(p.sheet().querySelector('.bottom-sheet__title').textContent, /Evening/);
        assert.equal(p.visible(), true);
    });
});

describe('bottom sheet: closed before its opening frame ran', () => {
    it('close() right after open(), before the frame, ends closed: the opening frame must not open it afterwards', () => {
        const p = makePage();
        p.tap();                                    // opens: the slide-in class and isOpen wait for the next frame
        p.api.close();
        p.frame();
        p.advance(ANIMATION * 2);
        assert.equal(p.api.isOpen(), false, 'the sheet was closed: it is not open');
        assert.equal(p.visible(), false, 'and it is not shown');
        assert.equal(p.bodyLocked(), false);
        assert.equal(p.has('bottom-sheet--open'), false);
        assert.equal(p.timers.count(), 0);
    });

    it('two taps before the frame open the sheet once: the same end state as one tap', () => {
        const p = makePage();
        p.tap();
        p.tap();
        p.frame();
        assert.equal(p.api.isOpen(), true);
        assert.equal(p.visible(), true);
        assert.equal(p.has('bottom-sheet--open'), true);
        p.api.close();
        p.advance(ANIMATION);
        assert.equal(p.visible(), false);
        assert.equal(p.bodyLocked(), false);
    });
});
