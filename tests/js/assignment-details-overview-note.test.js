'use strict';
// OV-01 fix round 2 (N-2): an Overview chip's details never carry the source row's note (the server answers note = null),
// so the popover must not print "no note" there (it would say the row has none when it may). Other scopes keep the line.
//   node --test tests/js/assignment-details-overview-note.test.js
const test = require('node:test');
const assert = require('node:assert/strict');
const core = require('../../wwwroot/js/calendar-assignment-details.js');

test('the module exports offersNoteLine', () => {
    assert.equal(typeof core.offersNoteLine, 'function');
});

test('no note line on an overview: scope', () => {
    assert.equal(core.offersNoteLine('overview:1'), false);
    assert.equal(core.offersNoteLine('overview:42'), false);
});

test('the note line stays on every other scope, and when the scope is unknown', () => {
    for (const scope of ['shifts:1:2', 'shifts:1:tech', 'shifts:1:2:tab3', 'chores:1', 'onduty:1', '', null, undefined]) {
        assert.equal(core.offersNoteLine(scope), true, String(scope));
    }
});
