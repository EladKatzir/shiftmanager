// =====================================================================
// Colours for custom shift types (plan 11, batch A1): the browser mirror of ColorUtilities.ReadableTextOn
// (Services/ColorUtilities.cs) and the live preview of the colour picker in Blueprints (create form and "Edit color" dialog).
//
// The rule (WCAG 2.x): the text on a coloured shift is black or white, whichever has the higher contrast on the fill. Black wins
// when (L + 0.05) / 0.05 >= 1.05 / (L + 0.05), ties go to black. The two contrasts multiply to 21, so the better one is always
// at least sqrt(21) = 4.5826 : 1, for every colour, so the result does not depend on the page theme.
//
// Vanilla JS, no framework, no inline handlers (CSP). The decisions are DOM-free functions exported for Node
// (tests/js/shift-type-colors.test.js), held to the same fixture as the C# helper
// (tests/js/fixtures/shift-type-readable-text.json). The DOM part (bindPreview) writes only textContent, the `hidden` flag and CSS custom
// properties: it never parses anything as HTML. Every wording it shows comes from data-* attributes the Razor partial renders
// (Pages/Owner/_ShiftColorPreview.cshtml); there is no UI text in this file.
// =====================================================================

(function () {
    'use strict';

    // A colour that is closer than this (distance in RGB space) to the page background may not stand out; it only warns, never blocks.
    var STAND_OUT_MIN_DISTANCE = 64;
    // The page backgrounds of the two themes (tokens.css --surface, light and dark).
    var LIGHT_SURFACE = '#FFFFFF';
    var DARK_SURFACE = '#1A2332';
    var BLACK = '#000000';
    var WHITE = '#FFFFFF';
    var HEX = /^#[0-9A-Fa-f]{6}$/;

    /** The trimmed value when it is a strict #RRGGBB (the rule of ColorUtilities.SanitizeHexColor), else null. */
    function cleanHex(value) {
        if (typeof value !== 'string') return null;
        var trimmed = value.trim();
        return HEX.test(trimmed) ? trimmed : null;
    }

    function isHexColor(value) {
        return cleanHex(value) !== null;
    }

    function channels(hex) {
        var c = cleanHex(hex);
        if (c === null) throw new TypeError('invalid_hex_colour');
        return [parseInt(c.slice(1, 3), 16), parseInt(c.slice(3, 5), 16), parseInt(c.slice(5, 7), 16)];
    }

    function linear(channel) {
        var c = channel / 255;
        return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
    }

    /** WCAG relative luminance of a #RRGGBB colour (0 = black, 1 = white). */
    function relativeLuminance(hex) {
        var rgb = channels(hex);
        return 0.2126 * linear(rgb[0]) + 0.7152 * linear(rgb[1]) + 0.0722 * linear(rgb[2]);
    }

    /** WCAG contrast ratio of two #RRGGBB colours, 1 to 21, the same both ways round. */
    function contrastRatio(a, b) {
        var la = relativeLuminance(a);
        var lb = relativeLuminance(b);
        return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05);
    }

    /** '#000000' or '#FFFFFF' for the text on this fill, or null when the value is not a strict #RRGGBB. */
    function readableTextOn(hex) {
        var c = cleanHex(hex);
        if (c === null) return null;
        var l = relativeLuminance(c);
        return (l + 0.05) / 0.05 >= 1.05 / (l + 0.05) ? BLACK : WHITE;
    }

    /** Distance of two #RRGGBB colours in RGB space (0 to about 441.7). */
    function rgbDistance(a, b) {
        var p = channels(a);
        var q = channels(b);
        var dr = p[0] - q[0];
        var dg = p[1] - q[1];
        var db = p[2] - q[2];
        return Math.sqrt(dr * dr + dg * dg + db * db);
    }

    function typed(value) {
        return value === null || value === undefined ? '' : String(value).trim();
    }

    /**
     * Everything the preview shows, from what the person typed. The name is the one of the page language (Hebrew page: the Hebrew
     * name, else the English one; English page: the English name, else the Hebrew one), kept as typed apart from surrounding blanks;
     * while both are empty it is `placeholder` (the page supplies that wording). An invalid colour, or "No colour" ticked, is "no colour".
     */
    function previewState(hex, noColor, nameEn, nameHe, uiIsHebrew, timeText, placeholder) {
        var fill = noColor ? null : cleanHex(hex);
        var en = typed(nameEn);
        var he = typed(nameHe);
        var name = uiIsHebrew ? (he || en) : (en || he);
        var state = {
            colored: fill !== null,
            fill: null,
            text: null,
            ratio: null,
            ratioText: '',
            warnLight: false,
            warnDark: false,
            name: name || typed(placeholder),
            time: typed(timeText)
        };
        if (fill !== null) {
            state.fill = fill.toUpperCase();
            state.text = readableTextOn(state.fill);
            state.ratio = contrastRatio(state.fill, state.text);
            state.ratioText = state.ratio.toFixed(1);
            state.warnLight = rgbDistance(state.fill, LIGHT_SURFACE) < STAND_OUT_MIN_DISTANCE;
            state.warnDark = rgbDistance(state.fill, DARK_SURFACE) < STAND_OUT_MIN_DISTANCE;
        }
        return state;
    }

    var core = {
        STAND_OUT_MIN_DISTANCE: STAND_OUT_MIN_DISTANCE,
        LIGHT_SURFACE: LIGHT_SURFACE,
        DARK_SURFACE: DARK_SURFACE,
        isHexColor: isHexColor,
        relativeLuminance: relativeLuminance,
        contrastRatio: contrastRatio,
        readableTextOn: readableTextOn,
        rgbDistance: rgbDistance,
        previewState: previewState
    };

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
})();
