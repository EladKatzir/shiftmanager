'use strict';
/**
 * Plan 11, batch A1 (A.3.1 / A.3.3): the DOM-free half of wwwroot/js/shift-type-colors.js, the browser mirror of
 * ColorUtilities.ReadableTextOn (the text colour on a coloured shift type) plus the decisions of the live preview in Blueprints.
 *
 * The rule is held to the SAME fixture as the C# helper (tests/js/fixtures/shift-type-readable-text.json, asserted by
 * ShiftManager.Tests/UnitTests/Services/ColorUtilitiesReadableTextTests.cs): the 26 golden rows of plan 5.5.1, the 4,096-colour
 * channel grid and the 127 colours next to the black/white switch point. The DOM wiring is tested in shift-type-colors-bind.test.js.
 * `tests/js/index.js` loads only *.test.js, so the fixture folder is not picked up as a test.
 *
 * Run (Node 22, no packages):   node --test tests/js/shift-type-colors.test.js
 */
const { describe, it } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const JS_DIR = process.env.SM_TEST_JS_DIR || path.join(__dirname, '..', '..', 'wwwroot', 'js');
const SCRIPT = path.join(JS_DIR, 'shift-type-colors.js');
const core = require(SCRIPT);
const fixture = JSON.parse(fs.readFileSync(path.join(__dirname, 'fixtures', 'shift-type-readable-text.json'), 'utf8'));

const BLACK = '#000000';
const WHITE = '#FFFFFF';

describe('A1 shift-type-colors.js: the golden rows of plan 5.5.1 (text colour, luminance, contrast, distance to the page)', () => {
    assert.equal(fixture.golden.length, 26, 'the fixture holds the 26 golden rows');
    for (const row of fixture.golden) {
        it('golden ' + row.hex, () => {
            assert.equal(core.readableTextOn(row.hex), row.text, 'text colour on ' + row.hex);
            assert.ok(Math.abs(core.relativeLuminance(row.hex) - row.luminance) < 0.00005, 'luminance of ' + row.hex);
            assert.ok(Math.abs(core.contrastRatio(row.hex, row.text) - row.solid) < 0.005, 'contrast of ' + row.text + ' on ' + row.hex);
            assert.ok(core.contrastRatio(row.hex, row.text) >= 4.5825, 'the guarantee of the rule');
            assert.equal(Math.round(core.rgbDistance(row.hex, WHITE)), row.distanceToLightSurface, 'distance to the light page');
            assert.equal(Math.round(core.rgbDistance(row.hex, '#1A2332')), row.distanceToDarkSurface, 'distance to the dark page');
        });
    }
});

describe('A1 shift-type-colors.js: parity with the server rule', () => {
    it('answers like the fixture on the 4,096-colour channel grid (0,17,...,255; R, then G, then B)', () => {
        assert.equal(fixture.grid.length, 4096);
        assert.equal(fixture.gridStep, 17);
        let wrong = '';
        let i = 0;
        for (let r = 0; r <= 255; r += 17) {
            for (let g = 0; g <= 255; g += 17) {
                for (let b = 0; b <= 255; b += 17) {
                    const hex = '#' + [r, g, b].map((v) => v.toString(16).padStart(2, '0')).join('').toUpperCase();
                    const answer = core.readableTextOn(hex) === BLACK ? 'b' : 'w';
                    if (answer !== fixture.grid[i]) wrong += hex + ' ';
                    i++;
                }
            }
        }
        assert.equal(wrong, '', 'grid colours where the JS and the fixture disagree');
    });

    it('answers like the fixture on the 127 colours next to the black/white switch point', () => {
        assert.equal(fixture.nearThreshold.length, 127);
        const wrong = fixture.nearThreshold.filter((row) => core.readableTextOn(row.hex) !== row.text).map((row) => row.hex);
        assert.deepEqual(wrong, [], 'no colour next to the switch point may flip between the two implementations');
        assert.equal(fixture.nearThreshold.filter((row) => row.text === BLACK).length, 66);
        assert.equal(fixture.nearThreshold.filter((row) => row.text === WHITE).length, 61);
    });

    it('has no readable text for an invalid value (the 20 injection payloads, null, empty, blank)', () => {
        const marker = 'zz-injected-zz';
        const invalid = [
            'red; outline: 4px dashed #ff0000', 'red; outline:4px dashed ' + marker, 'x; y ' + marker, '} body { display: none } ' + marker, '}', 'url(',
            'url(https://example.invalid/' + marker + '.png)', '"quoted" \'single\' ' + marker, '" onmouseover="alert(1)" ' + marker,
            '#112233; outline: 4px dashed ' + marker, '#112233 ' + marker, 'אדום; צבע ' + marker, '#fff', '#12345', '#1234567', '#12345' + marker,
            '#GGGGGG', '#ＡＢＣＤＥＦ', 'red', 'rgb(1,2,3)',
            null, '', '   '
        ];
        assert.equal(invalid.length, 23);
        for (const value of invalid) {
            assert.equal(core.readableTextOn(value), null, String(value));
            assert.equal(core.isHexColor(value), false, String(value));
        }
        assert.equal(core.readableTextOn(undefined), null);
        assert.equal(core.readableTextOn(12), null);
        assert.equal(core.readableTextOn(' #ffff00 '), BLACK, 'surrounding spaces are trimmed, as the server does');
    });

    it('has a symmetric contrast ratio that is exactly 1 for equal colours', () => {
        for (const [a, b] of [['#FFFF00', '#0000FF'], [BLACK, WHITE], ['#3B82F6', '#1A2332']]) {
            assert.equal(core.contrastRatio(a, b), core.contrastRatio(b, a), a + ' / ' + b);
        }
        for (const colour of [BLACK, WHITE, '#CF0DCC', '#3B82F6']) assert.equal(core.contrastRatio(colour, colour), 1, colour);
        assert.ok(Math.abs(core.contrastRatio(BLACK, WHITE) - 21) < 1e-9);
    });
});

describe('A1 shift-type-colors.js: the "does it stand out" warnings (distance in RGB space, below 64)', () => {
    it('warns for #E8EDF5 against the light page (distance 31), not against the dark page', () => {
        assert.equal(core.STAND_OUT_MIN_DISTANCE, 64, 'the limit');
        assert.equal(core.LIGHT_SURFACE, WHITE, 'the light page background');
        assert.equal(core.DARK_SURFACE, '#1A2332', 'the dark page background');
        const s = core.previewState('#E8EDF5', false, 'x', 'y', false, '');
        assert.equal(Math.round(core.rgbDistance('#E8EDF5', WHITE)), 31);
        assert.deepEqual([s.warnLight, s.warnDark], [true, false]);
    });

    it('warns for #F8F8F8 against the light page (distance 12)', () => {
        const s = core.previewState('#F8F8F8', false, 'x', 'y', false, '');
        assert.equal(Math.round(core.rgbDistance('#F8F8F8', WHITE)), 12);
        assert.deepEqual([s.warnLight, s.warnDark], [true, false]);
    });

    it('warns for #202A3A against the dark page (distance 12), not against the light page', () => {
        const s = core.previewState('#202A3A', false, 'x', 'y', false, '');
        assert.equal(Math.round(core.rgbDistance('#202A3A', '#1A2332')), 12);
        assert.deepEqual([s.warnLight, s.warnDark], [false, true]);
    });

    it('does not warn for black against the dark page (distance 66)', () => {
        const s = core.previewState(BLACK, false, 'x', 'y', false, '');
        assert.equal(Math.round(core.rgbDistance(BLACK, '#1A2332')), 66);
        assert.deepEqual([s.warnLight, s.warnDark], [false, false]);
    });

    it('does not warn for the HOME yellow #F8E7B1 against the light page (distance 82)', () => {
        const s = core.previewState('#F8E7B1', false, 'x', 'y', false, '');
        assert.equal(Math.round(core.rgbDistance('#F8E7B1', WHITE)), 82);
        assert.deepEqual([s.warnLight, s.warnDark], [false, false]);
    });
});

describe('A1 shift-type-colors.js: previewState', () => {
    it('describes a colour: fill, readable text, contrast to one decimal, the name and the time', () => {
        const s = core.previewState('#ffff00', false, 'Late', 'מאוחר', false, '09:00–17:00', 'Shift name');
        assert.equal(s.colored, true);
        assert.equal(s.fill, '#FFFF00', 'the fill is normalised to upper case, as the server stores it');
        assert.equal(s.text, BLACK);
        assert.ok(Math.abs(s.ratio - 19.56) < 0.005);
        assert.equal(s.ratioText, '19.6');
        assert.deepEqual([s.warnLight, s.warnDark], [false, false]);
        assert.equal(s.name, 'Late', 'an English page shows the English name');
        assert.equal(s.time, '09:00–17:00');
    });

    it('with "No colour" ticked shows today\'s look whatever colour is in the picker', () => {
        const s = core.previewState('#FFFF00', true, 'Late', 'מאוחר', false, '09:00–17:00');
        assert.equal(s.colored, false);
        assert.equal(s.fill, null);
        assert.equal(s.text, null);
        assert.equal(s.ratio, null);
        assert.equal(s.ratioText, '');
        assert.deepEqual([s.warnLight, s.warnDark], [false, false], 'no colour, no warning');
        assert.equal(s.name, 'Late', 'the name is still shown');
    });

    it('shows the placeholder, which the page supplies, while both names are empty', () => {
        for (const [en, he] of [['', ''], ['   ', '\t'], [null, undefined]]) {
            assert.equal(core.previewState('#3B82F6', false, en, he, false, '', 'Shift name').name, 'Shift name');
            assert.equal(core.previewState('#3B82F6', false, en, he, true, '', 'שם המשמרת').name, 'שם המשמרת');
        }
        assert.equal(core.previewState('#3B82F6', false, '', '', false, '').name, '', 'without a placeholder the name is empty: the script holds no wording of its own');
    });

    it('picks the name of the page language and keeps what was typed (a Hebrew name stays Hebrew, markup stays text)', () => {
        const typed = 'משמרת "ערב" <b>x</b> & Co';
        assert.equal(core.previewState('#3B82F6', false, 'Evening', typed, true, '').name, typed, 'a Hebrew page shows the Hebrew name as typed');
        assert.equal(core.previewState('#3B82F6', false, 'Evening', typed, false, '').name, 'Evening', 'an English page shows the English name');
        assert.equal(core.previewState('#3B82F6', false, '', typed, false, '').name, typed, 'English page, only a Hebrew name typed: the Hebrew name, kept as typed');
        assert.equal(core.previewState('#3B82F6', false, 'Evening', '', true, '').name, 'Evening', 'Hebrew page, only an English name typed: the English name');
        assert.equal(core.previewState('#3B82F6', false, '  Evening  ', '', false, '').name, 'Evening', 'surrounding blanks are trimmed, as the server does');
    });

    it('treats an invalid colour as no colour', () => {
        for (const bad of ['#12345', 'red', null, undefined, '', 'red; outline: 1px', '#GGGGGG', '#fff', 12]) {
            const s = core.previewState(bad, false, 'x', 'y', false, '');
            assert.equal(s.colored, false, String(bad));
            assert.equal(s.fill, null, String(bad));
            assert.equal(s.text, null, String(bad));
            assert.deepEqual([s.warnLight, s.warnDark], [false, false], String(bad));
        }
    });

    it('writes the contrast with exactly one decimal', () => {
        for (const [hex, expected] of [['#0000FF', '8.6'], ['#CF0DCC', '4.6'], [BLACK, '21.0'], [WHITE, '21.0'], ['#00FF00', '15.3'], ['#FF0000', '5.3']]) {
            const s = core.previewState(hex, false, 'x', 'y', false, '');
            assert.equal(s.ratioText, expected, hex);
            assert.match(s.ratioText, /^\d+\.\d$/);
        }
    });
});

describe('A1 shift-type-colors.js: source', () => {
    it('writes with textContent only (no innerHTML) and holds no wording of its own', () => {
        const source = fs.readFileSync(SCRIPT, 'utf8');
        // comments are documentation; strip them so a sentence in a comment is not read as UI text
        const code = source.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"])\/\/.*$/gm, '$1');
        for (const forbidden of ['innerHTML', 'outerHTML', 'insertAdjacentHTML', 'document.write']) {
            assert.equal(code.includes(forbidden), false, 'the script must not use ' + forbidden);
        }
        const literals = (code.match(/'(?:[^'\\\n]|\\.)*'|"(?:[^"\\\n]|\\.)*"/g) || []).map((l) => l.slice(1, -1));
        assert.ok(literals.length >= 5, 'the scan found the script\'s string literals');
        for (const literal of literals.filter((l) => l !== 'use strict')) {
            assert.equal(/[֐-׿]/.test(literal), false, 'no Hebrew text in the script: ' + literal);
            assert.equal(/[A-Za-z]{2,}[ ]+[A-Za-z]{2,}/.test(literal), false, 'no sentence in the script, every wording comes from a data attribute: ' + literal);
        }
    });
});
