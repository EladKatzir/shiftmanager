/**
 * Calendar interaction modes — Regular / Quick Entry / Free Text (UI-01, 05 §9).
 *
 * Loaded only while FF_CALENDAR_ANNOTATIONS is on (Pages/Shared/_CalendarModeAssets.cshtml); the server then renders
 * <html data-calendar-modes="on"> and the selector #calendarModeSelector, whose data-* attributes are the page
 * configuration (05 §9 AnnotationConfig, mode part): data-scope, data-calendar-key, data-tab-id, data-user-id,
 * data-mode (the STORED mode), data-free-text-available, data-quick-entry-available, data-can-assign,
 * data-legacy-chore-note-mode, data-draft-session-id, and the localized messages data-msg-save-failed /
 * data-msg-just-mine (so this file reads no AppLocalizer key).
 *
 * window.CalendarModes = {
 *   current()                    — the stored mode ('regular' | 'quickEntry' | 'freeText');
 *   effective()                  — the stored mode limited by device and surface (Quick Entry needs a fine pointer
 *                                  and is off under Just Mine; an unavailable mode falls back to 'regular'); the stored
 *                                  value is never rewritten by this narrowing;
 *   set(mode)                    — Promise<boolean>: awaits CalendarEditGuard.saveAll() (when present) first, then
 *                                  switches locally at once and stores the choice (POST /Api/Calendar/Annotations/Mode,
 *                                  FND-06); a failed store keeps the local choice, shows a toast and is retried by the
 *                                  next change;
 *   onChange(fn)                 — fn(effective, previousEffective) after every effective change; returns an unsubscribe;
 *   registerActivation(mode, h)  — h(event, cell) for 'freeText' (UI-03) or 'quickEntry'; returns an unregister;
 *   routeFor(event, cell)        — 'sheet' | 'quickEntry' | 'freeText' | 'none', for the bottom sheet, keyboard
 *                                  navigation and the Overview double-click (UI-05, OV-01); on Chores a Regular click
 *                                  or tap on a person's day answers 'freeText' too (CH-01: editor or Add note); on the
 *                                  Overview a Regular Enter does where the editor would open (OV-02);
 *   activate(event, cell)        — routeFor + the registered handler of that route; returns the route;
 *   config()                     — the page configuration read from #calendarModeSelector.
 * }
 *
 * Quick Entry is driven through its idempotent, silent CalendarQuickEntry.setActive(bool); every cross-module global
 * is looked up at call time. Selector handlers are delegated on document, so the copies the Tools overflow sheet
 * clones (no ids) work too and close the sheet.
 */
(function () {
    'use strict';

    var MODES = ['regular', 'quickEntry', 'freeText'];
    var ROOT_ID = 'calendarModeSelector';
    var OPTION_ATTR = 'data-calendar-mode-option';
    var MODE_URL = '/Api/Calendar/Annotations/Mode';

    var stored = 'regular';
    var lastEffective = null;
    var listeners = [];
    var handlers = {};
    var lastPointerType = '';
    var changeChain = Promise.resolve();
    var persistChain = Promise.resolve();
    var started = false;

    // ---- configuration ----------------------------------------------------------------------------------------------

    function modesOn() {
        return document.documentElement.getAttribute('data-calendar-modes') === 'on';
    }

    function root() {
        return document.getElementById(ROOT_ID);
    }

    function attr(el, name) {
        return el ? el.getAttribute(name) : null;
    }

    function flag(el, name) {
        return attr(el, name) === 'true';
    }

    function positiveInt(value) {
        var n = parseInt(value, 10);
        return isFinite(n) && n > 0 ? n : null;
    }

    function isMode(mode) {
        return MODES.indexOf(mode) !== -1;
    }

    function config() {
        var el = root();
        return {
            scopeKey: attr(el, 'data-scope') || '',
            calendarKey: attr(el, 'data-calendar-key') || '',
            tabId: positiveInt(attr(el, 'data-tab-id')),
            enabled: !!el && modesOn(),
            userId: positiveInt(attr(el, 'data-user-id')),
            mode: stored,
            freeTextModeAvailable: flag(el, 'data-free-text-available'),
            quickEntryAvailable: flag(el, 'data-quick-entry-available'),
            canAssign: flag(el, 'data-can-assign'),
            legacyChoreNoteMode: flag(el, 'data-legacy-chore-note-mode'),
            draftSessionId: positiveInt(attr(el, 'data-draft-session-id'))
        };
    }

    function log(message, err) {
        if (window.Logger && typeof window.Logger.warn === 'function') {
            window.Logger.warn('CalendarModes', message, err);
        }
    }

    // ---- availability and the effective mode ----------------------------------------------------------------------

    // "A fine pointer is present" (mouse, trackpad): a touchscreen laptop used with a mouse keeps Quick Entry.
    function finePointerPresent() {
        if (typeof window.matchMedia !== 'function') return true;
        return window.matchMedia('(any-pointer: fine)').matches;
    }

    // Surface limit owned by Quick Entry itself (today: Just Mine). Unknown → allowed.
    function quickEntryCanActivate() {
        var qe = window.CalendarQuickEntry;
        return !(qe && typeof qe.canActivate === 'function') || qe.canActivate() !== false;
    }

    function isAvailable(mode) {
        var cfg = config();
        if (!cfg.enabled) return mode === 'regular';
        switch (mode) {
            case 'regular': return true;
            case 'quickEntry': return cfg.quickEntryAvailable && finePointerPresent();
            case 'freeText': return cfg.freeTextModeAvailable;
            default: return false;
        }
    }

    function effective() {
        if (!isAvailable(stored)) return 'regular';
        if (stored === 'quickEntry' && !quickEntryCanActivate()) return 'regular';
        return stored;
    }

    // ---- rendering the state --------------------------------------------------------------------------------------

    function syncQuickEntry(eff) {
        var qe = window.CalendarQuickEntry;
        if (qe && typeof qe.setActive === 'function') {
            qe.setActive(eff === 'quickEntry');
        }
    }

    function notify(eff, previous) {
        listeners.slice().forEach(function (fn) {
            try {
                fn(eff, previous);
            } catch (e) {
                log('onChange listener failed', e);
            }
        });
    }

    function apply() {
        var eff = effective();
        // Every copy: the toolbar original and a clone in an open Tools sheet.
        var options = document.querySelectorAll('[' + OPTION_ATTR + ']');
        for (var i = 0; i < options.length; i++) {
            var on = options[i].getAttribute(OPTION_ATTR) === eff;
            options[i].setAttribute('aria-checked', on ? 'true' : 'false');
            options[i].setAttribute('tabindex', on ? '0' : '-1');
        }

        var el = root();
        if (el) {
            el.setAttribute('data-effective-mode', eff);
            // A one-option group is not offered (e.g. Regular + Quick Entry on a touch-only device).
            var offered = 0;
            var own = el.querySelectorAll('[' + OPTION_ATTR + ']');
            for (var j = 0; j < own.length; j++) {
                if (isAvailable(own[j].getAttribute(OPTION_ATTR))) offered++;
            }
            el.hidden = offered < 2;
        }

        syncQuickEntry(eff);

        if (eff !== lastEffective) {
            var previous = lastEffective;
            lastEffective = eff;
            notify(eff, previous);
        }
    }

    // ---- changing and storing the mode --------------------------------------------------------------------------

    // NT-18: a dirty editor is saved before the mode changes. The guard (UI-03, calendar-annotations.js) is optional
    // until it exists; a refused or failed save keeps the current mode.
    function saveOpenEditors() {
        var guard = window.CalendarEditGuard;
        if (!guard || typeof guard.saveAll !== 'function') return Promise.resolve(true);
        try {
            return Promise.resolve(guard.saveAll()).then(function (ok) {
                return ok !== false;
            }, function (err) {
                log('saveAll failed; mode unchanged', err);
                return false;
            });
        } catch (e) {
            log('saveAll threw; mode unchanged', e);
            return Promise.resolve(false);
        }
    }

    function warn(attrName) {
        var message = attr(root(), attrName);
        if (!message) return;
        if (window.Toast && typeof window.Toast.warning === 'function') {
            window.Toast.warning(message);
        }
    }

    function persist(mode) {
        var scope = config().scopeKey;
        if (!scope) return; // no storable calendar on this page: the choice lives on this page only
        persistChain = persistChain.then(function () {
            return fetch(MODE_URL, {
                method: 'POST',
                credentials: 'same-origin',
                headers: {
                    'Content-Type': 'application/json',
                    'X-Requested-With': 'XMLHttpRequest'
                },
                body: JSON.stringify({ scope: scope, mode: mode })
            }).then(function (response) {
                if (!response.ok) throw new Error('HTTP ' + response.status);
            }).catch(function (err) {
                // The mode still changed locally; the next change stores again.
                log('storing the mode failed', err);
                warn('data-msg-save-failed');
            });
        });
    }

    function set(mode) {
        var run = function () {
            if (!isMode(mode) || !isAvailable(mode)) return false;
            if (mode === 'quickEntry' && !quickEntryCanActivate()) return false;
            return saveOpenEditors().then(function (ok) {
                if (!ok) return false;
                var changed = stored !== mode;
                stored = mode;
                apply();
                if (changed) persist(mode);
                return true;
            });
        };
        // One change at a time, in the order asked.
        var result = changeChain.then(run, run);
        changeChain = result.then(function () { }, function () { });
        return result;
    }

    // A user's pick in the selector (toolbar or Tools sheet).
    function choose(mode, fromSheet) {
        var done = function () {
            if (fromSheet && window.CalendarToolsOverflow && typeof window.CalendarToolsOverflow.close === 'function') {
                window.CalendarToolsOverflow.close();
            }
        };
        if (mode === 'quickEntry' && isAvailable(mode) && !quickEntryCanActivate()) {
            // Today's toggle refuses under Just Mine with this toast; only on a click, never on load (no loop).
            warn('data-msg-just-mine');
            done();
            return;
        }
        set(mode).then(done, done);
    }

    // ---- activation router -----------------------------------------------------------------------------------------

    function hasHandler(route) {
        return typeof handlers[route] === 'function';
    }

    function pointerTypeOf(event) {
        if (event && typeof event.pointerType === 'string' && event.pointerType) return event.pointerType;
        var type = event && event.type;
        // click / dblclick are not PointerEvents everywhere: use the type captured on the preceding pointerdown.
        if (type === 'click' || type === 'dblclick' || type === 'pointerup' || type === 'tap') return lastPointerType;
        return '';
    }

    // CH-01 (05 section 9, "Regular click / tap per calendar"): on the Chores calendar a Regular click or tap on a person's
    // day writes - the Free Text editor on a row the caller may write, Add note on any other row (the editor's activation
    // decides which from the row's data-anchor-writable). Only a cell of an annotation row of a calendar the caller may
    // view (the page configuration names its scope); the + button, chips and the annotation controls never get here
    // (their own handlers return first), so "+" still opens the sheet.
    function choresWritesOnPress(cell) {
        var cfg = config();
        if (!cfg.scopeKey || cfg.calendarKey.indexOf('chores:') !== 0) return false;
        return !!(cell && typeof cell.closest === 'function' && cell.closest('tr[data-anchor-kind]'));
    }

    // OV-02: on the Overview calendar Enter on a focused cell in Regular mode opens the Free Text editor - the keyboard twin of the
    // double-click (OV-01) - but ONLY where the editor would open: the day of a person row the viewer may write, inside the write
    // window (asked of the annotation runtime, which reads the same row and grid attributes as the editor; no runtime, no claim).
    // Everywhere else Enter keeps its answer, the sheet: a viewer who only enters time off keeps the + sheet on Enter, a reader
    // is shown no read-only hint for pressing Enter. Shift+Enter is never claimed (it is the sheet's key). Other calendars: no.
    function overviewEnterWrites(event, cell) {
        if (event && event.shiftKey) return false;
        var cfg = config();
        if (!cfg.scopeKey || cfg.calendarKey.indexOf('overview:') !== 0) return false;
        if (!cell || typeof cell.closest !== 'function' || !cell.closest('tr[data-anchor-kind]')) return false;
        var annotations = window.CalendarAnnotations;
        if (!annotations || typeof annotations.anchorOf !== 'function') return false;
        var anchor = annotations.anchorOf(cell);
        return !!(anchor && anchor.writable && anchor.inWriteWindow);
    }

    function routeFor(event, cell) {
        if (!cell || !modesOn()) return 'none';
        var type = (event && event.type) || '';
        var key = (event && event.key) || '';
        var eff = effective();

        // F2 opens the Free Text editor in any mode without changing it; Shift+F2 is Add note (UI-04, not a route).
        if (key === 'F2') {
            return !event.shiftKey && hasHandler('freeText') ? 'freeText' : 'none';
        }
        var isKey = type === 'keydown' || type === 'keyup' || type === 'keypress';
        if (isKey && key !== 'Enter') return 'none';
        var touch = !isKey && (function (pt) {
            if (pt === 'touch' || pt === 'pen') return true;
            // UI-05 fix round 1 (I-1): a click that no pointer press announced and that names no pointer type (TalkBack,
            // switch access, a script's click()). Where no fine pointer exists at all, a press can only be a touch: it is
            // routed as one, so a cell activated by assistive technology on a phone still opens the sheet. With a mouse
            // or trackpad present the unknown stays "not touch", as before. (A double-click follows the same rule.)
            return !pt && (type === 'click' || type === 'dblclick' || type === 'tap' || type === 'pointerup') && !finePointerPresent();
        })(pointerTypeOf(event));

        // Double-click (OV-01): on an Overview calendar in Regular mode it opens the Free Text editor of the cell. Quick Entry
        // keeps the cell for its own commands, in Free Text mode the first click already opened the editor, and no other
        // calendar gives a double-click a meaning (Team's key is "team:…"). A touch double-tap is never one: on a touch
        // the sheet route wins (its first tap already opened the sheet), so the editor must not open as well.
        if (type === 'dblclick') {
            return !touch && eff === 'regular' && config().calendarKey.indexOf('overview:') === 0 && hasHandler('freeText')
                ? 'freeText' : 'none';
        }

        if (eff === 'freeText' && hasHandler('freeText')) return 'freeText';
        // Chores, Regular: a click and a tap alike (Enter keeps the sheet; F2 / Shift+F2 are the keyboard's way in).
        if (eff === 'regular' && !isKey && hasHandler('freeText') && choresWritesOnPress(cell)) return 'freeText';
        // Routing by pointerType in every mode (touchscreen laptops): a tap opens the sheet, as today.
        if (touch) return 'sheet';
        if (eff === 'quickEntry') return 'quickEntry';
        // Overview, Regular (OV-02): Enter writes where the editor opens (see overviewEnterWrites).
        if (isKey && hasHandler('freeText') && overviewEnterWrites(event, cell)) return 'freeText';
        // Regular: Enter opens the sheet; a mouse click only selects (today's behaviour).
        return isKey ? 'sheet' : 'none';
    }

    function activate(event, cell) {
        var route = routeFor(event, cell);
        var handler = handlers[route];
        if (typeof handler === 'function') {
            try {
                handler(event, cell);
            } catch (e) {
                log('activation handler failed: ' + route, e);
            }
        }
        return route;
    }

    function registerActivation(mode, handler) {
        if ((mode !== 'freeText' && mode !== 'quickEntry') || typeof handler !== 'function') {
            return function () { };
        }
        handlers[mode] = handler;
        return function () {
            if (handlers[mode] === handler) delete handlers[mode];
        };
    }

    function onChange(fn) {
        if (typeof fn !== 'function') return function () { };
        listeners.push(fn);
        return function () {
            var i = listeners.indexOf(fn);
            if (i !== -1) listeners.splice(i, 1);
        };
    }

    // ---- delegated selector handlers ------------------------------------------------------------------------------

    function optionFrom(target) {
        return target && typeof target.closest === 'function' ? target.closest('[' + OPTION_ATTR + ']') : null;
    }

    function inSheet(el) {
        return !!(el && typeof el.closest === 'function' && el.closest('#calendarToolsSheet'));
    }

    function onClick(e) {
        var option = optionFrom(e.target);
        if (!option) return;
        e.preventDefault();
        choose(option.getAttribute(OPTION_ATTR), inSheet(option));
    }

    // Radio-group keys: arrows move AND select (WAI-ARIA radio group); reading direction follows the group (RTL).
    function onKeydown(e) {
        var option = optionFrom(e.target);
        if (!option) return;
        var group = option.closest('.cal-mode-selector');
        if (!group) return;
        var rtl = window.getComputedStyle && window.getComputedStyle(group).direction === 'rtl';
        var step = 0;
        switch (e.key) {
            case 'ArrowRight': step = rtl ? -1 : 1; break;
            case 'ArrowLeft': step = rtl ? 1 : -1; break;
            case 'ArrowDown': step = 1; break;
            case 'ArrowUp': step = -1; break;
            case 'Home': step = -Infinity; break;
            case 'End': step = Infinity; break;
            default: return;
        }
        e.preventDefault();
        var all = group.querySelectorAll('[' + OPTION_ATTR + ']');
        var visible = [];
        for (var i = 0; i < all.length; i++) {
            if (all[i].offsetParent !== null || all[i] === option) visible.push(all[i]);
        }
        if (visible.length < 2) return;
        var index = visible.indexOf(option);
        var next;
        if (step === -Infinity) next = 0;
        else if (step === Infinity) next = visible.length - 1;
        else next = (index + step + visible.length) % visible.length;
        visible[next].focus();
        choose(visible[next].getAttribute(OPTION_ATTR), inSheet(visible[next]));
    }

    function onPointerDown(e) {
        lastPointerType = e.pointerType || '';
    }

    // UI-05: a browser without Pointer Events never fires pointerdown, so a tap would be routed as "no touch" and the
    // bottom sheet (which asks routeFor) would never open there. A touch is then known from touchstart. The mouse events
    // such a browser makes up after a touch follow it at once; a mousedown later than that is a real mouse. "After a
    // touch" is counted from the moment the finger lifts too (fix round 1, M-1): a tap held longer than the window is
    // still a tap.
    var lastTouchAt = 0;

    function onTouchStart() {
        lastPointerType = 'touch';
        lastTouchAt = Date.now();
    }

    function onTouchEnd() {
        lastTouchAt = Date.now();
    }

    function onMouseDown() {
        if (Date.now() - lastTouchAt > 1000) lastPointerType = 'mouse';
    }

    // ---- start ---------------------------------------------------------------------------------------------------

    function init() {
        if (started || !modesOn()) return;
        started = true;
        var el = root();
        var initial = attr(el, 'data-mode');
        stored = isMode(initial) ? initial : 'regular';

        document.addEventListener('click', onClick);
        document.addEventListener('keydown', onKeydown);
        document.addEventListener('pointerdown', onPointerDown, true);
        if (typeof window.PointerEvent !== 'function') {
            document.addEventListener('touchstart', onTouchStart, true);
            document.addEventListener('touchend', onTouchEnd, true);
            document.addEventListener('touchcancel', onTouchEnd, true);
            document.addEventListener('mousedown', onMouseDown, true);
        }

        // A pointer attached or removed (tablet mode, mouse plugged in) changes what is offered, never the stored value.
        if (typeof window.matchMedia === 'function') {
            var mq = window.matchMedia('(any-pointer: fine)');
            if (typeof mq.addEventListener === 'function') mq.addEventListener('change', apply);
            else if (typeof mq.addListener === 'function') mq.addListener(apply);
        }

        apply();
    }

    window.CalendarModes = {
        current: function () { return stored; },
        effective: effective,
        set: set,
        onChange: onChange,
        registerActivation: registerActivation,
        routeFor: routeFor,
        activate: activate,
        config: config,
        isAvailable: isAvailable
    };

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
