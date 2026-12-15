'use strict';
/**
 * PT-08 / PT-09 (owner ruling R165, planner decisions PD-5): the ONE truth table of the "Excel-like arrows" rule, shared by the Free
 * Text editor test (tests/js/freetext-arrow-keys.test.js) and the Quick Entry test (tests/js/quickentry-arrow-keys.test.js), so the two
 * editors cannot drift apart.
 *
 * The rule: while the editor's box is EMPTY an arrow key moves to the neighbouring cell and opens it there, as Tab / Shift+Tab / Enter /
 * Shift+Enter do. ArrowUp / ArrowDown = the same date in the previous / next row ('up' / 'down'); ArrowRight / ArrowLeft = the later /
 * earlier date in reading direction, mirrored in right-to-left pages ('next' / 'prev': Tab / Shift+Tab, same skip rules). Once something
 * is typed the arrows are the box's own (caret, suggestion list). Never routed: during an IME composition, with Alt / Ctrl / Meta / Shift
 * held (Alt+Arrow is the period shortcut, Shift+Arrow selects), and where the editor is busy with something else (the full-screen editor,
 * a failure notice or conflict panel, Quick Entry's inline prompt). A Quick Entry slash-command chip with an empty value counts as TYPED.
 *
 * A row says what the key press looks like and what the rule answers:
 *   key        the KeyboardEvent.key
 *   rtl        the page / grid direction is right-to-left
 *   empty      the box holds ''
 *   composing  false | 'flag' (event.isComposing) | 'keycode' (event.keyCode === 229) | 'state' (the editor's own composition state,
 *              between compositionstart and compositionend, with neither flag on the event)
 *   chip       Quick Entry: a slash-command / chore-type chip stands before the (empty) input
 *   alt / ctrl / shift / meta   the modifier keys
 *   fullscreen / alert / panel  Free Text only: the mobile editor / the failure notice / a conflict, recovery or tray panel is showing
 *   prompt     Quick Entry only: its inline Enter-yes / Esc-no prompt is showing
 *   only       null (both editors) | 'ft' | 'qe': a row that exists in one editor only
 *   expected   'next' | 'prev' | 'up' | 'down' | null (null = the arrow is NOT routed: the box keeps it)
 *
 * `cases.eventOf(row)` builds the key event of a row.
 */
const DEFAULTS = {
    rtl: false, empty: true, composing: false, chip: false, alt: false, ctrl: false, shift: false, meta: false,
    fullscreen: false, alert: false, panel: false, prompt: false, only: null
};

const cases = [];
function add(name, spec) { cases.push(Object.assign({ name }, DEFAULTS, spec)); }

// 1. An empty box: every arrow moves; Left / Right are Tab / Shift+Tab and flip in right-to-left pages (8 rows).
add('LTR empty ArrowRight = next (Tab)', { key: 'ArrowRight', expected: 'next' });
add('LTR empty ArrowLeft = prev (Shift+Tab)', { key: 'ArrowLeft', expected: 'prev' });
add('LTR empty ArrowDown = down', { key: 'ArrowDown', expected: 'down' });
add('LTR empty ArrowUp = up', { key: 'ArrowUp', expected: 'up' });
add('RTL empty ArrowLeft = next: the later date is on the left', { key: 'ArrowLeft', rtl: true, expected: 'next' });
add('RTL empty ArrowRight = prev: the earlier date is on the right', { key: 'ArrowRight', rtl: true, expected: 'prev' });
add('RTL empty ArrowDown = down (vertical keys are not mirrored)', { key: 'ArrowDown', rtl: true, expected: 'down' });
add('RTL empty ArrowUp = up', { key: 'ArrowUp', rtl: true, expected: 'up' });

// 2. Something typed: the arrows are the box's own, in both directions (8 rows).
for (const rtl of [false, true]) {
    for (const key of ['ArrowRight', 'ArrowLeft', 'ArrowDown', 'ArrowUp']) {
        add((rtl ? 'RTL' : 'LTR') + ' typed ' + key + ' is not routed (caret / suggestions)', { key, rtl, empty: false, expected: null });
    }
}

// 3. IME composition (Hebrew / CJK / dead keys): never routed - the arrow picks the candidate (6 rows).
for (const composing of ['flag', 'keycode', 'state']) {
    add('LTR empty ArrowDown during composition (' + composing + ') is not routed', { key: 'ArrowDown', composing, expected: null });
    add('RTL empty ArrowLeft during composition (' + composing + ') is not routed', { key: 'ArrowLeft', rtl: true, composing, expected: null });
}

// 4. Modifiers: Alt+Arrow is the period shortcut, Shift+Arrow selects, Ctrl / Meta+Arrow are word / line jumps (6 rows).
add('Alt+ArrowLeft is the period shortcut', { key: 'ArrowLeft', alt: true, expected: null });
add('Alt+ArrowRight is the period shortcut', { key: 'ArrowRight', alt: true, expected: null });
add('Alt+ArrowDown is not routed', { key: 'ArrowDown', alt: true, expected: null });
add('Ctrl+ArrowRight is not routed', { key: 'ArrowRight', ctrl: true, expected: null });
add('Shift+ArrowRight is not routed (selection)', { key: 'ArrowRight', shift: true, expected: null });
add('Meta+ArrowUp is not routed', { key: 'ArrowUp', meta: true, expected: null });

// 5. Keys that are not arrows are never routed by this rule (3 rows).
add('Home is not routed', { key: 'Home', expected: null });
add('PageDown is not routed', { key: 'PageDown', expected: null });
add('a letter is not routed', { key: 'a', expected: null });

// 6. Free Text only: the editor is busy with something other than its text (3 rows).
add('FT: the full-screen editor keeps its arrows', { key: 'ArrowDown', fullscreen: true, only: 'ft', expected: null });
add('FT: a failure notice is showing: the arrows stay in the box', { key: 'ArrowDown', alert: true, only: 'ft', expected: null });
add('FT: a conflict / recovery / tray panel is showing: the arrows stay in the box', { key: 'ArrowRight', panel: true, only: 'ft', expected: null });

// 7. Quick Entry only: a slash-command chip with an empty value counts as typed; the inline prompt owns the keys (5 rows).
for (const key of ['ArrowDown', 'ArrowUp', 'ArrowLeft', 'ArrowRight']) {
    add('QE: a chip with an empty value counts as typed: ' + key + ' is not routed', { key, chip: true, only: 'qe', expected: null });
}
add('QE: the inline prompt is showing: arrows are not routed', { key: 'ArrowDown', prompt: true, only: 'qe', expected: null });

/** The key event of a row (the fields a real KeyboardEvent carries that the rule reads). */
cases.eventOf = function eventOf(row) {
    return {
        key: row.key,
        altKey: row.alt, ctrlKey: row.ctrl, shiftKey: row.shift, metaKey: row.meta,
        isComposing: row.composing === 'flag',
        keyCode: row.composing === 'keycode' ? 229 : 0,
        repeat: false,
        preventDefault() { this.defaultPrevented = true; },
        stopPropagation() { this.propagationStopped = true; }
    };
};

module.exports = cases;
