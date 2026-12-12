/**
 * Calendar annotations — protocol core (FND-05 event receiver; UI-03a: edit guard, save queue, live patcher).
 * Loaded only while FF_CALENDAR_ANNOTATIONS is on (Pages/Shared/_CalendarModeAssets.cshtml), before calendar-modes.js.
 *
 * Two layers in one file:
 *   1. A DOM-free core (createEditGuard, createSaveQueue, createPatcher, createRuntime and the pure rules). It takes every
 *      dependency (transport, timers, DOM adapter) as an argument, is exported for Node through the guard at the end
 *      (`node --test tests/js/`), and is what the unit tests exercise.
 *   2. The browser wiring (bottom): real fetch / DOM adapters, and the globals
 *        window.CalendarEditGuard  = { register, unregister, shouldDeferRefresh, flushDeferred, saveAll, navigate, ... }
 *        window.CalendarAnnotations = { onAnnotationChanged, onBulkChanged, enqueueSave, setHooks, anchorKey, ... }
 *
 * Contract for the editor (UI-03b) and the notes panel (UI-04) — see task-UI-03a-report.md "Contract for UI-03b":
 *   CalendarEditGuard.register(input) with
 *     input = { isDirty(): boolean, isComposing?(): boolean, saveIfDirty?(): Promise<boolean>,
 *               anchor?: Anchor | (() => Anchor | null), onRemoteChange?(anchor, state) }
 *   CalendarAnnotations.enqueueSave(anchor, text, { baseVersion }) -> Promise<SaveResult>   (never rejects)
 *   CalendarAnnotations.setHooks({ onSaveFailed(anchor, failure), onSaved(anchor, result) })
 *   Anchor = { scope, kind: 'header'|'person'|'slot'|'duty', date: 'yyyy-MM-dd', target }
 *
 * JS never builds annotation markup: the patcher only swaps the server-rendered fragment of GET CellFragment.
 */
(function () {
    'use strict';

    // =================================================================================================================
    // 1. DOM-free core
    // =================================================================================================================

    function noop() { }

    function safeCall(fn, args, log) {
        if (typeof fn !== 'function') return undefined;
        try {
            return fn.apply(null, args || []);
        } catch (e) {
            if (typeof log === 'function') log('callback failed', e);
            return undefined;
        }
    }

    /** The identity of an anchor inside this tab: scope + kind + date + target. */
    function anchorKey(anchor) {
        if (!anchor) return '';
        return String(anchor.scope) + '|' + String(anchor.kind) + '|' + String(anchor.date) + '|' + String(anchor.target);
    }

    function resolveAnchor(input) {
        if (!input) return null;
        var anchor = input.anchor;
        if (typeof anchor === 'function') {
            try { anchor = anchor.call(input); } catch (e) { anchor = null; }
        }
        return anchor || null;
    }

    // ---- CalendarEditGuard ------------------------------------------------------------------------------------------

    /**
     * Registry of open inputs (Free Text editor, note editor, Quick Entry input) and the deferral state machine.
     *   deps.refresh()        the default in-place refresh to replay (triggerCalendarRefresh)
     *   deps.reload()         a full page reload
     *   deps.navigateTo(url)  location.assign
     *   deps.queue            the save queue ({ whenIdle, isBusy, failures }) — optional, settable with setQueue
     *   deps.setTimeout / clearTimeout / pollMs   the watch that replays a deferred refresh when an input turns clean
     *                                             without closing (so deferral can never starve a refresh)
     *   deps.replayDelayMs    how long after an input closes the deferred work is replayed. Never in the same tick:
     *                         Quick Entry closes its input BEFORE it sends the commit POST, and a replayed reload
     *                         must not cut that request off.
     */
    function createEditGuard(deps) {
        deps = deps || {};
        var log = typeof deps.log === 'function' ? deps.log : noop;
        var setTimer = deps.setTimeout || (typeof setTimeout === 'function' ? setTimeout : null);
        var clearTimer = deps.clearTimeout || (typeof clearTimeout === 'function' ? clearTimeout : null);
        var pollMs = deps.pollMs > 0 ? deps.pollMs : 500;
        var replayDelayMs = deps.replayDelayMs >= 0 ? deps.replayDelayMs : 300;
        var queue = deps.queue || null;

        var inputs = [];
        var listeners = [];
        var deferredRunners = [];      // each replayed once
        var deferredReload = false;
        var watch = null;

        function truthy(input, method) {
            if (!input || typeof input[method] !== 'function') return false;
            try {
                return !!input[method]();
            } catch (e) {
                // A broken registrant must not freeze the calendar: it counts as clean.
                log(method + ' threw; the input is treated as clean', e);
                return false;
            }
        }

        function blocks(input) {
            return truthy(input, 'isDirty') || truthy(input, 'isComposing');
        }

        function shouldDeferRefresh() {
            for (var i = 0; i < inputs.length; i++) {
                if (blocks(inputs[i])) return true;
            }
            return false;
        }

        function hasDeferred() {
            return deferredReload || deferredRunners.length > 0;
        }

        function stopWatch() {
            if (watch !== null && clearTimer) clearTimer(watch);
            watch = null;
        }

        function startWatch(delay) {
            if (watch !== null || !setTimer) return;
            watch = setTimer(function () {
                watch = null;
                flushDeferred();
            }, delay === undefined ? pollMs : delay);
        }

        function notifyChange() {
            for (var i = 0; i < listeners.length; i++) safeCall(listeners[i], [api], log);
        }

        function register(input) {
            if (!input) return input;
            if (inputs.indexOf(input) === -1) {
                inputs.push(input);
                notifyChange();
            }
            return input;
        }

        function unregister(input) {
            var index = inputs.indexOf(input);
            if (index === -1) return;
            inputs.splice(index, 1);
            notifyChange();
            if (!hasDeferred()) return;
            // Replay soon, not now (see replayDelayMs). Without timers the replay cannot be postponed: do it at once.
            stopWatch();
            if (setTimer) startWatch(replayDelayMs); else flushDeferred();
        }

        /** Replays what was deferred — once — unless an input is still dirty or composing. Returns true if it replayed. */
        function flushDeferred() {
            if (!hasDeferred()) { stopWatch(); return false; }
            if (shouldDeferRefresh()) { startWatch(); return false; }
            stopWatch();
            var reload = deferredReload;
            var runners = deferredRunners;
            deferredReload = false;
            deferredRunners = [];
            if (reload) {
                // A reload makes every pending in-place refresh moot.
                safeCall(deps.reload, [], log);
                return true;
            }
            for (var i = 0; i < runners.length; i++) safeCall(runners[i], [], log);
            return true;
        }

        function defaultRefresh() {
            safeCall(deps.refresh, [], log);
        }

        /**
         * Ask for a refresh that must not run while the user is typing. Runs it now when nothing blocks (returns false);
         * otherwise remembers it — once per runner — and returns true.
         */
        function deferRefresh(runner) {
            var run = typeof runner === 'function' ? runner : defaultRefresh;
            if (!shouldDeferRefresh()) {
                safeCall(run, [], log);
                return false;
            }
            if (deferredRunners.indexOf(run) === -1) deferredRunners.push(run);
            startWatch();
            return true;
        }

        /** A full page reload that waits for the user to finish typing. Returns true when it reloaded now. */
        function reload() {
            if (!shouldDeferRefresh()) {
                safeCall(deps.reload, [], log);
                return true;
            }
            deferredReload = true;
            startWatch();
            return false;
        }

        /** Saves every dirty registered input and waits for the whole save queue. Resolves false if anything failed. */
        function saveAll() {
            var snapshot = inputs.slice();
            var saves = [];
            for (var i = 0; i < snapshot.length; i++) {
                if (typeof snapshot[i].saveIfDirty !== 'function') continue;
                saves.push(saveOne(snapshot[i]));
            }
            return Promise.all(saves).then(function (results) {
                var ok = results.every(function (r) { return r; });
                if (!queue || typeof queue.whenIdle !== 'function') return ok;
                return Promise.resolve(queue.whenIdle()).then(
                    function (idle) { return ok && idle !== false; },
                    function () { return false; });
            });
        }

        function saveOne(input) {
            try {
                return Promise.resolve(input.saveIfDirty()).then(
                    function (r) { return r !== false; },
                    function (e) { log('saveIfDirty rejected', e); return false; });
            } catch (e) {
                log('saveIfDirty threw', e);
                return Promise.resolve(false);
            }
        }

        /** Every navigation goes through here: save first; navigate only when everything saved. */
        function navigate(target) {
            return saveAll().then(function (ok) {
                if (!ok) return false;
                if (typeof target === 'function') {
                    target();
                } else if (target !== null && target !== undefined && typeof deps.navigateTo === 'function') {
                    deps.navigateTo(String(target));
                }
                return true;
            });
        }

        /** True while leaving the page would lose something this guard could have saved (the unload warning). */
        function hasUnsavedWork() {
            for (var i = 0; i < inputs.length; i++) {
                if (typeof inputs[i].saveIfDirty === 'function' && blocks(inputs[i])) return true;
            }
            if (queue) {
                if (typeof queue.isBusy === 'function' && queue.isBusy()) return true;
                if (typeof queue.failures === 'function' && queue.failures().length > 0) return true;
            }
            return false;
        }

        function inputsFor(key) {
            return inputs.filter(function (input) {
                var anchor = resolveAnchor(input);
                return !!anchor && anchorKey(anchor) === key;
            });
        }

        var api = {
            register: register,
            unregister: unregister,
            shouldDeferRefresh: shouldDeferRefresh,
            flushDeferred: flushDeferred,
            saveAll: saveAll,
            navigate: navigate,
            // beyond the six of the plan: what _doCalendarRefresh, calendar-realtime.js and the patcher need
            deferRefresh: deferRefresh,
            reload: reload,
            hasDeferred: hasDeferred,
            hasUnsavedWork: hasUnsavedWork,
            inputs: function () { return inputs.slice(); },
            inputsFor: inputsFor,
            onChange: function (fn) { if (typeof fn === 'function') listeners.push(fn); },
            setQueue: function (q) { queue = q || null; }
        };
        return api;
    }

    // ---- Save queue ---------------------------------------------------------------------------------------------------

    function failureReason(status) {
        if (status === 409) return 'conflict';
        if (status === 400) return 'invalid';
        if (status === 401) return 'unauthorized';
        if (status === 403) return 'forbidden';
        if (status === 404) return 'notFound';
        return 'server';
    }

    function nonNegativeInt(value) {
        var n = typeof value === 'number' ? value : parseInt(value, 10);
        return isFinite(n) && n > 0 ? Math.floor(n) : 0;
    }

    /**
     * Per-anchor save queue for POST FreeText.
     *   deps.post(anchor, text, baseVersion) -> Promise<{ status, body }>   (rejects on a network error)
     *   deps.onSaved(anchor, result), deps.onSaveFailed(anchor, failure), deps.onEventsReleased(events[])
     *
     * Rules:
     *   - one save in flight per anchor; saves of different anchors never wait for each other;
     *   - the base sent is max(the editor's base, the version this tab last saved for the anchor): a save queued behind
     *     another on the same anchor chains from the previous response, and a reopened editor with a stale base never
     *     conflicts with the tab's own earlier save. Only the tab's OWN saves raise it — a version learned from someone
     *     else's event never does, so a foreign change in between is still a real 409;
     *   - a failure (409 / 4xx / 5xx / network / an answer that is not the endpoint's) ends that anchor's chain: the saves
     *     queued behind it are dropped ('superseded') and the anchor is handed back ONCE with the newest text typed;
     *   - Free Text events for an anchor with a save in flight or queued are held and judged when the save resolves:
     *     version <= last saved by this tab = own echo (dropped), otherwise released to the patcher. Events are never
     *     filtered by user: the same user's other tab has a higher version and passes.
     */
    function createSaveQueue(deps) {
        deps = deps || {};
        var log = typeof deps.log === 'function' ? deps.log : noop;
        var hooks = {
            onSaved: deps.onSaved,
            onSaveFailed: deps.onSaveFailed,
            onEventsReleased: deps.onEventsReleased
        };
        var states = {};           // anchorKey -> { anchor, inFlight, pending[], lastSaved, held[], failed }
        var idleWaiters = [];

        function stateOf(anchor, create) {
            var key = typeof anchor === 'string' ? anchor : anchorKey(anchor);
            var state = states[key];
            if (!state && create) {
                state = states[key] = { key: key, anchor: anchor, inFlight: null, pending: [], lastSaved: 0, held: [], failed: null };
            }
            return state || null;
        }

        function busyState(state) {
            return !!state && (state.inFlight !== null || state.pending.length > 0);
        }

        function isBusy(anchor) {
            if (anchor !== undefined && anchor !== null) return busyState(stateOf(anchor, false));
            for (var key in states) {
                if (Object.prototype.hasOwnProperty.call(states, key) && busyState(states[key])) return true;
            }
            return false;
        }

        function failures() {
            var list = [];
            for (var key in states) {
                if (Object.prototype.hasOwnProperty.call(states, key) && states[key].failed) list.push(states[key].failed);
            }
            return list;
        }

        function settleIdle() {
            if (idleWaiters.length === 0 || isBusy()) return;
            var waiters = idleWaiters;
            idleWaiters = [];
            var clean = failures().length === 0;
            for (var i = 0; i < waiters.length; i++) waiters[i](clean);
        }

        /** Resolves when nothing is in flight or queued: true when no failed save is waiting for the user. */
        function whenIdle() {
            return new Promise(function (resolve) {
                idleWaiters.push(resolve);
                settleIdle();
            });
        }

        function enqueueSave(anchor, text, options) {
            var state = stateOf(anchor, true);
            state.anchor = anchor;
            state.failed = null;       // saving again is the retry of a handed-back anchor
            return new Promise(function (resolve) {
                state.pending.push({
                    anchor: anchor,
                    text: text === null || text === undefined ? '' : String(text),
                    baseVersion: nonNegativeInt(options && options.baseVersion),
                    resolve: resolve
                });
                pump(state);
            });
        }

        function pump(state) {
            if (state.inFlight !== null || state.pending.length === 0) return;
            var job = state.pending.shift();
            state.inFlight = job;
            job.sentBase = Math.max(job.baseVersion, state.lastSaved);
            var sent;
            try {
                sent = Promise.resolve(deps.post(job.anchor, job.text, job.sentBase));
            } catch (e) {
                sent = Promise.reject(e);
            }
            sent.then(
                function (response) { complete(state, job, response, null); },
                function (error) { complete(state, job, null, error); });
        }

        function complete(state, job, response, error) {
            state.inFlight = null;
            var status = response && typeof response.status === 'number' ? response.status : 0;
            var body = response ? response.body : null;
            var saved = status === 200 && !!body && typeof body === 'object'
                && (typeof body.version === 'number' || body.noChange === true);

            if (saved) {
                var result = { ok: true, noChange: body.noChange === true, baseVersion: job.sentBase };
                if (typeof body.version === 'number') {
                    state.lastSaved = Math.max(state.lastSaved, body.version);
                    result.version = body.version;
                    result.savedAt = body.savedAt;
                } else {
                    result.version = job.sentBase;
                }
                releaseHeld(state);
                job.resolve(result);
                safeCall(hooks.onSaved, [job.anchor, result], log);
                pump(state);
                settleIdle();
                return;
            }

            var failure = {
                ok: false,
                reason: response ? (status === 200 ? 'server' : failureReason(status)) : 'network',
                status: status,
                anchor: job.anchor,
                text: job.text,
                baseVersion: job.sentBase
            };
            if (body && typeof body === 'object') {
                if (body.server) failure.server = body.server;
                if (body.error) failure.error = body.error;
                if (body.message) failure.message = body.message;
            }
            if (error) failure.cause = error;

            // The chain ends here: what was queued behind carries newer text for the same anchor, so the newest one is
            // what goes back to the user — once.
            var dropped = state.pending;
            state.pending = [];
            var handBack = failure;
            if (dropped.length > 0) {
                handBack = {};
                for (var name in failure) {
                    if (Object.prototype.hasOwnProperty.call(failure, name)) handBack[name] = failure[name];
                }
                handBack.text = dropped[dropped.length - 1].text;
            }
            state.failed = handBack;
            releaseHeld(state);
            job.resolve(failure);
            for (var i = 0; i < dropped.length; i++) {
                dropped[i].resolve({
                    ok: false, reason: 'superseded', status: 0, anchor: dropped[i].anchor, text: dropped[i].text,
                    baseVersion: dropped[i].baseVersion, causedBy: failure
                });
            }
            safeCall(hooks.onSaveFailed, [job.anchor, handBack], log);
            settleIdle();
        }

        function releaseHeld(state) {
            if (state.held.length === 0) return;
            var held = state.held;
            state.held = [];
            var released = [];
            for (var i = 0; i < held.length; i++) {
                if (held[i].version <= state.lastSaved) continue;     // own echo
                released.push(held[i]);
            }
            if (released.length > 0) safeCall(hooks.onEventsReleased, [released], log);
        }

        /**
         * A realtime event for an anchor: evt = { key, kind, version, ... }.
         * 'held'  — a save of this anchor is in flight or queued; the event is judged when it resolves;
         * 'echo'  — a version this tab saved itself: ignore;
         * 'pass'  — someone else's change (or a note event): handle it now.
         */
        function offerEvent(evt) {
            if (!evt || evt.kind !== 'freeText') return 'pass';
            var state = stateOf(evt.key, false);
            if (!state) return 'pass';
            if (busyState(state)) {
                state.held.push(evt);
                return 'held';
            }
            return evt.version <= state.lastSaved ? 'echo' : 'pass';
        }

        function lastSavedVersion(anchor) {
            var state = stateOf(anchor, false);
            return state ? state.lastSaved : 0;
        }

        function clearFailure(anchor) {
            var state = stateOf(anchor, false);
            if (!state || !state.failed) return false;
            state.failed = null;
            settleIdle();
            return true;
        }

        return {
            enqueueSave: enqueueSave,
            isBusy: isBusy,
            whenIdle: whenIdle,
            failures: failures,
            clearFailure: clearFailure,
            offerEvent: offerEvent,
            lastSavedVersion: lastSavedVersion,
            setHooks: function (next) {
                next = next || {};
                if ('onSaved' in next) hooks.onSaved = next.onSaved;
                if ('onSaveFailed' in next) hooks.onSaveFailed = next.onSaveFailed;
                if ('onEventsReleased' in next) hooks.onEventsReleased = next.onEventsReleased;
            }
        };
    }

    // ---- Pure rules of the patcher --------------------------------------------------------------------------------------

    // SignalR's JSON protocol sends camelCase; nothing pins that, so both spellings are read.
    function pick(obj, name) {
        if (obj[name] !== undefined) return obj[name];
        return obj[name.charAt(0).toUpperCase() + name.slice(1)];
    }

    function tabIdOf(value) {
        if (value === null || value === undefined || value === '') return null;
        var n = typeof value === 'number' ? value : parseInt(value, 10);
        return isFinite(n) ? n : null;
    }

    function dateOf(value) {
        return typeof value === 'string' ? value.slice(0, 10) : '';
    }

    /** AnnotationChanged payload -> { scopeKey, calendarKey, tabId, anchorKind, date, targetId, kind, version, changeType }. */
    function normalizeEvent(raw) {
        if (!raw || typeof raw !== 'object') return null;
        return {
            scopeKey: String(pick(raw, 'scopeKey') || ''),
            calendarKey: String(pick(raw, 'calendarKey') || ''),
            tabId: tabIdOf(pick(raw, 'tabId')),
            anchorKind: String(pick(raw, 'anchorKind') || ''),
            date: dateOf(pick(raw, 'date')),
            targetId: nonNegativeInt(pick(raw, 'targetId')),
            kind: String(pick(raw, 'kind') || ''),
            version: nonNegativeInt(pick(raw, 'version')),
            changeType: String(pick(raw, 'changeType') || '')
        };
    }

    /**
     * 05 §10 client level filter. view = { scopeKey, calendarKey, tabId } of the displayed grid.
     * On a tab: calendar-level events (no tab) and that tab's events. On All: calendar-level events and every tab's
     * events (they feed the inherited lines). Another calendar sharing the hub group is not relevant.
     * ownLevel: the event is about the level this page edits (its version is comparable with data-annot-v).
     */
    function levelFilter(rawEvent, view) {
        var evt = normalizeEvent(rawEvent);
        var none = { relevant: false, ownLevel: false };
        if (!evt || !view || !view.calendarKey || !view.scopeKey) return none;
        if (evt.calendarKey !== view.calendarKey) return none;
        var viewTab = tabIdOf(view.tabId);
        if (viewTab !== null && evt.tabId !== null && evt.tabId !== viewTab) return none;
        return { relevant: true, ownLevel: evt.scopeKey === view.scopeKey };
    }

    /** A fragment replaces what a cell shows only when it is not older than the cell's data-annot-v. */
    function shouldApplyFragment(fragmentVersion, domVersion) {
        if (typeof fragmentVersion !== 'number' || !isFinite(fragmentVersion)) return false;
        var shown = typeof domVersion === 'number' && isFinite(domVersion) ? domVersion : 0;
        return fragmentVersion >= shown;
    }

    // yyyy-MM-dd strings compare as dates. An unknown range never filters.
    function dateInRange(date, from, to) {
        if (!date) return false;
        if (!from || !to) return true;
        return date >= from && date <= to;
    }

    /**
     * The write window of the shared floating pencil: the grid root's data-annotation-write-from / -to (inclusive
     * yyyy-MM-dd), written only where that pencil is rendered. A view without them has no window to clamp to.
     */
    function inWriteWindow(date, view) {
        if (!date) return false;
        if (!view) return true;
        return dateInRange(date, view.writeFrom, view.writeTo);
    }

    function rangesOverlap(aFrom, aTo, bFrom, bTo) {
        if (!aFrom || !aTo || !bFrom || !bTo) return true;
        return aFrom <= bTo && bFrom <= aTo;
    }

    /** here / fresh = { build, annotations } read from <meta name="sm-build"> and <meta name="sm-annotations">. */
    function buildChanged(here, fresh) {
        if (!here || !here.build) return false;        // this page never knew its build: nothing to compare
        fresh = fresh || {};
        return (fresh.build || '') !== here.build || (fresh.annotations || '') !== (here.annotations || '');
    }

    var DATE_PATTERN = /^\d{4}-\d{2}-\d{2}$/;
    var ROW_ID_PATTERN = /^(shift|user)-(\d+)$/;

    /**
     * Where the pre-rendered chip indicators of a CellFragment `indicators` entry live (JS only toggles `hidden`):
     * a shift slot's indicator sits on that shift type's chips in the By Person rows of the date; a person-day's on
     * that person's chips in the By Shift rows. Null for anything else.
     */
    function indicatorSelector(indicator, date) {
        if (!indicator || !DATE_PATTERN.test(String(date))) return null;
        var match = ROW_ID_PATTERN.exec(String(indicator.rowId || ''));
        if (!match) return null;
        var cell = ' td[data-date="' + date + '"] ';
        return match[1] === 'shift'
            ? 'tr[data-row-id^="user-"]' + cell + '[data-shift-type-id="' + match[2] + '"] .cal-ctx-ind'
            : 'tr[data-row-id^="shift-"]' + cell + '[data-user-id="' + match[2] + '"] .cal-ctx-ind';
    }

    // ---- Patcher ------------------------------------------------------------------------------------------------------

    /**
     * Turns realtime events into in-place patches.
     *   deps.getView()                 -> { scopeKey, calendarKey, tabId, startDate, endDate, compact } | null
     *   deps.fetchFragment(anchor, view) -> Promise<{ version, html, indicators } | null>   (null = not available)
     *   deps.dom.cells(anchor)         -> every cell showing the anchor (mirrored rows), each { version: number|null }
     *   deps.dom.applyTo(cell, fragment), deps.dom.applyIndicators(anchor, indicators)
     *   deps.queue (offerEvent), deps.guard (inputsFor), deps.refreshGrid()
     *
     * Ordering: one fragment fetch per anchor at a time with one trailing fetch for whatever arrived meanwhile; a
     * fragment older than a cell's data-annot-v (or than what this page already applied to a cell that draws no
     * container) is dropped; a fragment fetched before a full grid swap is discarded and fetched again.
     */
    function createPatcher(deps) {
        deps = deps || {};
        var log = typeof deps.log === 'function' ? deps.log : noop;
        var dom = deps.dom || {};
        var fetches = {};          // anchorKey -> { anchor, running, again, promise }
        var known = {};            // anchorKey -> { anchor, version, seq }: what events and own saves told this page
        var applied = {};          // anchorKey -> highest fragment version applied
        var listeners = [];
        var seq = 0;
        var epoch = 0;             // grows with every full grid swap
        var refreshStartSeq = null;
        var lastGridSeq = 0;

        function view() {
            return safeCall(deps.getView, [], log) || null;
        }

        function touch(key, anchor, version) {
            var entry = known[key] || (known[key] = { anchor: anchor, version: 0, seq: 0 });
            entry.anchor = anchor;
            entry.seq = ++seq;
            if (version > entry.version) entry.version = version;
        }

        function notifyInputs(key, anchor, evt, ownLevel) {
            var guard = deps.guard;
            if (!guard || typeof guard.inputsFor !== 'function') return;
            var open = guard.inputsFor(key);
            for (var i = 0; i < open.length; i++) {
                var input = open[i];
                if (typeof input.onRemoteChange !== 'function') continue;
                var dirty = false;
                try { dirty = typeof input.isDirty === 'function' && !!input.isDirty(); } catch (e) { dirty = false; }
                // Only someone else's Free Text on the level being edited can collide with what the user is typing.
                var collides = dirty && ownLevel && evt.kind === 'freeText';
                safeCall(function () {
                    input.onRemoteChange(anchor, {
                        state: collides ? 'changedElsewhere' : 'refresh',
                        kind: evt.kind, version: evt.version, changeType: evt.changeType, ownLevel: ownLevel, dirty: dirty
                    });
                }, [], log);
            }
        }

        function process(evt, released) {
            var current = view();
            var level = levelFilter(evt, current);
            if (!level.relevant) return 'ignored';
            if (!evt.anchorKind || !dateInRange(evt.date, current.startDate, current.endDate)) return 'ignored';

            // Whatever level changed, the cell to redraw is the VIEWED level's (its fragment renders both levels).
            var anchor = { scope: current.scopeKey, kind: evt.anchorKind, date: evt.date, target: evt.targetId };
            var key = anchorKey(anchor);
            var versioned = level.ownLevel && evt.kind === 'freeText';

            if (versioned && !released && deps.queue && typeof deps.queue.offerEvent === 'function') {
                var verdict = deps.queue.offerEvent({ key: key, kind: 'freeText', version: evt.version, event: evt });
                if (verdict === 'held' || verdict === 'echo') return verdict;
            }

            touch(key, anchor, versioned ? evt.version : 0);
            for (var i = 0; i < listeners.length; i++) safeCall(listeners[i], [evt, anchor, level], log);
            notifyInputs(key, anchor, evt, level.ownLevel);
            refreshAnchor(anchor);
            return 'patched';
        }

        function onAnnotationChanged(raw) {
            var evt = normalizeEvent(raw);
            return evt ? process(evt, false) : 'ignored';
        }

        /** An event the queue held while a save of its anchor was in flight, now known not to be this tab's echo. */
        function deliverReleased(heldEvent) {
            return heldEvent && heldEvent.event ? process(heldEvent.event, true) : 'ignored';
        }

        function onBulkChanged(raw) {
            if (!raw || typeof raw !== 'object') return false;
            var current = view();
            if (!current || !current.calendarKey) return false;
            if (String(pick(raw, 'calendarKey') || '') !== current.calendarKey) return false;
            if (!rangesOverlap(dateOf(pick(raw, 'from')), dateOf(pick(raw, 'to')), current.startDate, current.endDate)) return false;
            safeCall(deps.refreshGrid, [], log);
            return true;
        }

        function apply(anchor, fragment) {
            var key = anchorKey(anchor);
            var floor = applied[key] || 0;
            if (fragment.version < floor) return;          // older than what this page already drew for the anchor
            var cells = safeCall(dom.cells, [anchor], log) || [];
            for (var i = 0; i < cells.length; i++) {
                var shown = typeof cells[i].version === 'number' ? cells[i].version : floor;
                if (shouldApplyFragment(fragment.version, shown)) safeCall(dom.applyTo, [cells[i], fragment, anchor], log);
            }
            applied[key] = fragment.version;
            safeCall(dom.applyIndicators, [anchor, fragment.indicators || []], log);
        }

        function run(state) {
            state.again = false;
            var startedIn = epoch;
            var current = view();
            if (!current || state.anchor.scope !== current.scopeKey) return Promise.resolve(false);
            var fetched;
            try {
                fetched = Promise.resolve(deps.fetchFragment(state.anchor, current));
            } catch (e) {
                fetched = Promise.reject(e);
            }
            return fetched.then(function (fragment) {
                if (startedIn !== epoch) {
                    state.again = true;                     // fetched before a grid swap: not trustworthy any more
                } else if (fragment && typeof fragment.version === 'number') {
                    apply(state.anchor, fragment);
                }
            }, function (e) {
                log('fragment fetch failed', e);
            }).then(function () {
                return state.again ? run(state) : true;
            });
        }

        /** Fetch the anchor's fragment and patch every cell showing it. One fetch at a time per anchor. */
        function refreshAnchor(anchor) {
            var key = anchorKey(anchor);
            var state = fetches[key] || (fetches[key] = { anchor: anchor, running: false, again: false, promise: null });
            state.anchor = anchor;
            if (state.running) {
                state.again = true;
                return state.promise;
            }
            state.running = true;
            state.promise = run(state).then(
                function (result) { state.running = false; return result; },
                function (e) { state.running = false; log('patch failed', e); return false; });
            return state.promise;
        }

        /** The tab's own save answered: the cell shows the new text (the echo that follows is ignored by the queue). */
        function noteOwnSave(anchor, version) {
            var current = view();
            if (!current || !anchor || anchor.scope !== current.scopeKey) return;
            touch(anchorKey(anchor), anchor, nonNegativeInt(version));
            refreshAnchor(anchor);
        }

        /** _doCalendarRefresh is about to fetch the page: changes from now on may be missing from what it swaps in. */
        function noteRefreshStart() {
            refreshStartSeq = seq;
        }

        /**
         * The whole grid was replaced. Fragment fetches still in flight are void; anchors that changed while the page
         * was being fetched, and anchors whose data-annot-v went backwards, are fetched again.
         */
        function afterGridRefreshed() {
            epoch++;
            var since = refreshStartSeq === null ? lastGridSeq : refreshStartSeq;
            refreshStartSeq = null;
            lastGridSeq = seq;
            var current = view();
            if (!current) return;
            var again = [];
            for (var key in known) {
                if (!Object.prototype.hasOwnProperty.call(known, key)) continue;
                var entry = known[key];
                if (entry.anchor.scope !== current.scopeKey) continue;
                if (entry.seq > since || wentBackwards(entry)) again.push(entry.anchor);
            }
            for (var k in fetches) {
                if (Object.prototype.hasOwnProperty.call(fetches, k) && fetches[k].running) fetches[k].again = true;
            }
            for (var i = 0; i < again.length; i++) refreshAnchor(again[i]);
        }

        function wentBackwards(entry) {
            if (entry.version <= 0) return false;
            var cells = safeCall(dom.cells, [entry.anchor], log) || [];
            for (var i = 0; i < cells.length; i++) {
                if (typeof cells[i].version === 'number' && cells[i].version < entry.version) return true;
            }
            return false;
        }

        return {
            onAnnotationChanged: onAnnotationChanged,
            onBulkChanged: onBulkChanged,
            deliverReleased: deliverReleased,
            refreshAnchor: refreshAnchor,
            noteOwnSave: noteOwnSave,
            noteRefreshStart: noteRefreshStart,
            afterGridRefreshed: afterGridRefreshed,
            onEvent: function (fn) { if (typeof fn === 'function') listeners.push(fn); }
        };
    }

    // ---- Runtime: guard + queue + patcher wired together --------------------------------------------------------------

    /**
     * deps: post, fetchFragment, dom, getView, refreshGrid, refresh, reload, navigateTo, setTimeout, clearTimeout, log.
     * Returns { guard, queue, patcher, setHooks({ onSaveFailed, onSaved }) }.
     */
    function createRuntime(deps) {
        deps = deps || {};
        var log = typeof deps.log === 'function' ? deps.log : noop;
        var hooks = { onSaveFailed: null, onSaved: null };

        var queue = createSaveQueue({ post: deps.post, log: log });
        var guard = createEditGuard({
            refresh: deps.refresh, reload: deps.reload, navigateTo: deps.navigateTo, queue: queue,
            setTimeout: deps.setTimeout, clearTimeout: deps.clearTimeout, pollMs: deps.pollMs, log: log
        });
        var patcher = createPatcher({
            queue: queue, guard: guard, getView: deps.getView, fetchFragment: deps.fetchFragment, dom: deps.dom,
            refreshGrid: deps.refreshGrid, log: log
        });

        queue.setHooks({
            onSaved: function (anchor, result) {
                if (!result.noChange) patcher.noteOwnSave(anchor, result.version);
                safeCall(hooks.onSaved, [anchor, result], log);
            },
            onSaveFailed: function (anchor, failure) {
                safeCall(hooks.onSaveFailed, [anchor, failure], log);
            },
            onEventsReleased: function (events) {
                for (var i = 0; i < events.length; i++) patcher.deliverReleased(events[i]);
            }
        });

        return {
            guard: guard,
            queue: queue,
            patcher: patcher,
            setHooks: function (next) {
                next = next || {};
                if ('onSaveFailed' in next) hooks.onSaveFailed = next.onSaveFailed;
                if ('onSaved' in next) hooks.onSaved = next.onSaved;
            }
        };
    }

    var core = {
        anchorKey: anchorKey,
        createEditGuard: createEditGuard,
        createSaveQueue: createSaveQueue,
        createPatcher: createPatcher,
        createRuntime: createRuntime,
        normalizeEvent: normalizeEvent,
        levelFilter: levelFilter,
        shouldApplyFragment: shouldApplyFragment,
        dateInRange: dateInRange,
        inWriteWindow: inWriteWindow,
        rangesOverlap: rangesOverlap,
        buildChanged: buildChanged,
        indicatorSelector: indicatorSelector
    };

    // ---- Node guard (unit tests); the browser part below never runs there -------------------------------------------
    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') {
        return;
    }

    // =================================================================================================================
    // 2. Browser wiring (only with the switch on: <html data-calendar-modes="on">)
    // =================================================================================================================

    var api = window.CalendarAnnotations || {};
    window.CalendarAnnotations = api;

    function broadcast(name, detail) {
        try {
            document.dispatchEvent(new CustomEvent(name, { detail: detail }));
        } catch (e) {
            warn(name + ' dispatch failed', e);
        }
    }

    function warn(message, err) {
        if (window.Logger && typeof window.Logger.warn === 'function') {
            window.Logger.warn('CalendarAnnotations', message, err);
        }
    }

    var switchOn = document.documentElement.getAttribute('data-calendar-modes') === 'on';
    if (!switchOn || window.CalendarEditGuard) {
        // Not expected (the script is linked only while the switch is on, once): keep FND-05's re-broadcast and stop.
        if (typeof api.onAnnotationChanged !== 'function') {
            api.onAnnotationChanged = function (evt) { broadcast('calendar:annotation-changed', evt); };
        }
        if (typeof api.onBulkChanged !== 'function') {
            api.onBulkChanged = function (evt) { broadcast('calendar:annotations-bulk-changed', evt); };
        }
        return;
    }

    var API_BASE = '/Api/Calendar/Annotations/';

    // ---- the displayed grid ------------------------------------------------------------------------------------------

    // Looked up on every use: an in-place refresh REPLACES the grid root.
    function gridRoot() {
        return document.querySelector('.excel-calendar[data-annotations-enabled]');
    }

    function getView() {
        var root = gridRoot();
        if (!root) return null;
        var scope = root.getAttribute('data-annotation-scope');
        if (!scope) return null;
        return {
            scopeKey: scope,
            calendarKey: root.getAttribute('data-annotation-calendar') || '',
            tabId: root.getAttribute('data-annotation-tab'),
            startDate: root.getAttribute('data-start-date') || '',
            endDate: root.getAttribute('data-end-date') || '',
            writeFrom: root.getAttribute('data-annotation-write-from') || '',
            writeTo: root.getAttribute('data-annotation-write-to') || '',
            compact: root.classList.contains('excel-calendar--compact')
        };
    }

    function attrValue(value) {
        return String(value).replace(/["\\]/g, '\\$&');
    }

    // The annotation layer of a cell is a DIRECT child (.cal-annot--inherited inside it is a different class).
    function containerOf(cell) {
        for (var child = cell.firstElementChild; child; child = child.nextElementSibling) {
            if (child.classList.contains('cal-annot')) return child;
        }
        return null;
    }

    function versionOf(container) {
        if (!container) return null;
        var v = parseInt(container.getAttribute('data-annot-v'), 10);
        return isFinite(v) ? v : null;
    }

    function cellHandle(cell, header) {
        return { element: cell, header: header, version: versionOf(containerOf(cell)) };
    }

    /** Every cell that shows the anchor: the date header, or the day cell of each row carrying the anchor (mirrored rows). */
    function cellsOf(anchor) {
        var root = gridRoot();
        var cells = [];
        if (!root || !DATE_PATTERN.test(String(anchor.date))) return cells;
        var i;
        if (anchor.kind === 'header') {
            var headers = root.querySelectorAll('th.excel-calendar__header-day[data-date="' + anchor.date + '"]');
            for (i = 0; i < headers.length; i++) cells.push(cellHandle(headers[i], true));
            return cells;
        }
        var rows = root.querySelectorAll('tr[data-anchor-kind="' + attrValue(anchor.kind) + '"][data-anchor-target="' + attrValue(anchor.target) + '"]');
        for (i = 0; i < rows.length; i++) {
            for (var td = rows[i].firstElementChild; td; td = td.nextElementSibling) {
                if (td.getAttribute('data-date') === anchor.date) cells.push(cellHandle(td, false));
            }
        }
        return cells;
    }

    // The server-rendered fragment (one .cal-annot container). Parsed, never assembled: JS builds no annotation markup.
    function parseFragment(html) {
        if (!html) return null;
        var parsed = new DOMParser().parseFromString(String(html), 'text/html');
        var node = parsed.body ? parsed.body.firstElementChild : null;
        if (!node || !node.classList.contains('cal-annot')) return null;
        return document.importNode(node, true);
    }

    // A full render draws no container for a day cell with nothing to show (the shared floating pencil serves an empty
    // writable cell); a standalone fragment of such a cell holds at most the pencil. The date header keeps its container
    // whenever the fragment has any control.
    function hasSomethingToDraw(container, header) {
        if (header) return container.children.length > 0;
        for (var child = container.firstElementChild; child; child = child.nextElementSibling) {
            if (!child.classList.contains('cal-annot__edit')) return true;
        }
        return false;
    }

    var FOCUSABLE_CONTROLS = ['cal-annot__edit', 'cal-annot__expand', 'cal-notes-marker'];

    function focusedControl(container) {
        var active = document.activeElement;
        if (!container || !active || !container.contains(active)) return null;
        for (var i = 0; i < FOCUSABLE_CONTROLS.length; i++) {
            if (active.classList.contains(FOCUSABLE_CONTROLS[i])) return FOCUSABLE_CONTROLS[i];
        }
        return '';
    }

    function applyTo(handle, fragment) {
        var cell = handle.element;
        if (!cell || !cell.isConnected) return;
        var existing = containerOf(cell);
        var fresh = parseFragment(fragment.html);
        var focused = focusedControl(existing);

        if (!fresh || !hasSomethingToDraw(fresh, handle.header)) {
            if (existing) existing.remove();
        } else {
            if (!handle.header) {
                // In the grid the anchor identity lives on the <tr>; the per-cell container carries only its version.
                fresh.removeAttribute('data-anchor-kind');
                fresh.removeAttribute('data-anchor-target');
                fresh.removeAttribute('data-anchor-writable');
                if (!(fragment.version > 0)) fresh.removeAttribute('data-annot-v');
            }
            if (existing) {
                existing.replaceWith(fresh);
            } else {
                var before = cell.querySelector(handle.header ? '.excel-calendar__day-date' : '.excel-calendar__cell-content');
                if (before && before.parentNode === cell) before.after(fresh); else cell.appendChild(fresh);
            }
        }
        handle.version = fragment.version;

        // Keyboard focus that sat on a control of the replaced layer goes to the same control of the new one.
        if (focused !== null) {
            var next = containerOf(cell);
            var target = next && focused ? next.querySelector('.' + focused) : null;
            if (!target && cell.hasAttribute('tabindex')) target = cell;
            if (target && typeof target.focus === 'function') target.focus({ preventScroll: true });
        }
    }

    function applyIndicators(anchor, indicators) {
        var root = gridRoot();
        if (root) {
            for (var i = 0; i < indicators.length; i++) {
                var selector = indicatorSelector(indicators[i], anchor.date);
                if (!selector) continue;
                var buttons = root.querySelectorAll(selector);
                for (var j = 0; j < buttons.length; j++) {
                    if (indicators[i].hasAnnotations) buttons[j].removeAttribute('hidden');
                    else buttons[j].setAttribute('hidden', '');
                }
            }
        }
        // Lets the preview script re-measure the clamp, and later modules (notes panel) follow the patch.
        broadcast('calendar:annotation-patched', { anchor: anchor });
    }

    // ---- transport ---------------------------------------------------------------------------------------------------

    function readJson(response) {
        var type = (response.headers && response.headers.get('content-type')) || '';
        if (type.indexOf('json') === -1) return { status: response.status, body: null };
        return response.json().then(
            function (body) { return { status: response.status, body: body }; },
            function () { return { status: response.status, body: null }; });
    }

    function postFreeText(anchor, text, baseVersion) {
        return fetch(API_BASE + 'FreeText', {
            method: 'POST',
            credentials: 'same-origin',
            cache: 'no-store',
            keepalive: true,       // a save in flight survives a navigation the guard allowed
            headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
            body: JSON.stringify({
                scope: anchor.scope, kind: anchor.kind, date: anchor.date, target: Number(anchor.target),
                text: text, baseVersion: baseVersion
            })
        }).then(readJson);
    }

    function fetchFragment(anchor, view) {
        var query = new URLSearchParams();
        query.set('scope', anchor.scope);
        query.set('kind', anchor.kind);
        query.set('date', anchor.date);
        query.set('target', String(anchor.target));
        if (view && view.compact && anchor.kind !== 'header') query.set('compact', '1');
        return fetch(API_BASE + 'CellFragment?' + query.toString(), {
            credentials: 'same-origin',
            cache: 'no-store',
            headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(readJson).then(function (answer) {
            return answer.status === 200 && answer.body && typeof answer.body.version === 'number' ? answer.body : null;
        });
    }

    // ---- runtime -----------------------------------------------------------------------------------------------------

    // The in-place grid refresh of calendar-inline-edit.js (a classic script: its top-level functions are globals),
    // resolved at call time. It consults the guard itself, before and after its fetch.
    function refreshGrid() {
        if (typeof window.triggerCalendarRefresh === 'function') window.triggerCalendarRefresh();
    }

    var runtime = createRuntime({
        post: postFreeText,
        fetchFragment: fetchFragment,
        dom: { cells: cellsOf, applyTo: applyTo, applyIndicators: applyIndicators },
        getView: getView,
        refreshGrid: refreshGrid,
        refresh: refreshGrid,
        reload: function () { window.location.reload(); },
        navigateTo: function (url) { window.location.assign(url); },
        setTimeout: function (fn, ms) { return window.setTimeout(fn, ms); },
        clearTimeout: function (id) { window.clearTimeout(id); },
        log: warn
    });
    var guard = runtime.guard;

    // ---- build / switch check (05 §9: <meta name="sm-build">, <meta name="sm-annotations">) ----------------------------

    function metaContent(doc, name) {
        var meta = doc && typeof doc.querySelector === 'function' ? doc.querySelector('meta[name="' + name + '"]') : null;
        return meta ? meta.getAttribute('content') : null;
    }

    function pageBuild(doc) {
        return { build: metaContent(doc, 'sm-build'), annotations: metaContent(doc, 'sm-annotations') };
    }

    var reloadPrompted = false;

    /** Called by _doCalendarRefresh with the page it fetched: another build or switch state -> one reload prompt. */
    function checkFreshDocument(doc) {
        try {
            if (reloadPrompted || !doc || !buildChanged(pageBuild(document), pageBuild(doc))) return false;
            reloadPrompted = true;
            showReloadPrompt();
            return true;
        } catch (e) {
            warn('build check failed', e);
            return false;
        }
    }

    function showReloadPrompt() {
        var L = window.AppLocalizer || {};
        var modal = window.FeedbackModal;
        if (!modal || typeof modal.confirm !== 'function') return;
        modal.confirm('info', {
            title: L.Annotation_ReloadPrompt_Title || 'The calendar was updated',
            message: L.Annotation_ReloadPrompt_Message || 'This page is from an earlier version. Reload it to keep working with the calendar.',
            okLabel: L.Annotation_ReloadPrompt_Reload || 'Reload now',
            cancelLabel: L.Annotation_ReloadPrompt_Later || 'Later'
        }).then(function (reloadNow) {
            // Through the guard: anything unsaved is saved first, and a failed save keeps the page (and the text).
            if (reloadNow) guard.navigate(function () { window.location.reload(); });
        });
    }

    // ---- unload warning ----------------------------------------------------------------------------------------------

    // Registered only while an input that can save is open (a permanent beforeunload listener costs the back-forward
    // cache in some browsers). Quick Entry registers without saveIfDirty and never asks, exactly as today.
    var unloadWarning = false;

    function onBeforeUnload(e) {
        if (!guard.hasUnsavedWork()) return undefined;
        e.preventDefault();
        e.returnValue = '';
        return '';
    }

    guard.onChange(function () {
        var needed = guard.inputs().some(function (input) { return typeof input.saveIfDirty === 'function'; });
        if (needed === unloadWarning) return;
        unloadWarning = needed;
        if (needed) window.addEventListener('beforeunload', onBeforeUnload);
        else window.removeEventListener('beforeunload', onBeforeUnload);
    });

    document.addEventListener('calendar:grid-refreshed', function () {
        runtime.patcher.afterGridRefreshed();
    });

    // ---- anchor helper for the editor and the notes panel --------------------------------------------------------------

    /**
     * The anchor an element belongs to, read from the DOM contract of UI-02: a day cell takes kind / target / writable
     * from its <tr>, the date header from its own .cal-annot--header. Null when the element is not on an anchor.
     * { scope, kind, date, target, writable, inWriteWindow, version (version = data-annot-v or null), cell }
     * writable = the row's (or header's) data-anchor-writable; inWriteWindow = the date is inside the grid root's write
     * window (true when the grid carries none). The shared floating pencil may open only when both are true.
     */
    function anchorOf(element) {
        var view = getView();
        if (!view || !element || typeof element.closest !== 'function') return null;
        var header = element.closest('th.excel-calendar__header-day[data-date]');
        if (header) {
            var band = containerOf(header);
            if (!band) return null;
            return {
                scope: view.scopeKey, kind: 'header', date: header.getAttribute('data-date'),
                target: nonNegativeInt(band.getAttribute('data-anchor-target')),
                writable: band.getAttribute('data-anchor-writable') === 'true',
                inWriteWindow: inWriteWindow(header.getAttribute('data-date'), view), version: versionOf(band), cell: header
            };
        }
        var cell = element.closest('td[data-date]');
        var row = cell ? cell.closest('tr[data-anchor-kind]') : null;
        if (!row) return null;
        return {
            scope: view.scopeKey, kind: row.getAttribute('data-anchor-kind'), date: cell.getAttribute('data-date'),
            target: nonNegativeInt(row.getAttribute('data-anchor-target')),
            writable: row.getAttribute('data-anchor-writable') === 'true',
            inWriteWindow: inWriteWindow(cell.getAttribute('data-date'), view), version: versionOf(containerOf(cell)), cell: cell
        };
    }

    // ---- globals -----------------------------------------------------------------------------------------------------

    // What calendar-inline-edit.js calls around its page fetch.
    guard.refreshStarting = function () { runtime.patcher.noteRefreshStart(); };
    guard.checkFreshDocument = checkFreshDocument;
    window.CalendarEditGuard = guard;

    // calendar-realtime.js dispatches the content-free events here (looked up at event time).
    api.onAnnotationChanged = function (evt) {
        broadcast('calendar:annotation-changed', evt);
        return runtime.patcher.onAnnotationChanged(evt);
    };
    api.onBulkChanged = function (evt) {
        broadcast('calendar:annotations-bulk-changed', evt);
        return runtime.patcher.onBulkChanged(evt);
    };
    api.enqueueSave = function (anchor, text, options) { return runtime.queue.enqueueSave(anchor, text, options); };
    api.setHooks = runtime.setHooks;
    api.isSaving = function (anchor) { return runtime.queue.isBusy(anchor); };
    api.lastSavedVersion = function (anchor) { return runtime.queue.lastSavedVersion(anchor); };
    api.failures = function () { return runtime.queue.failures(); };
    api.clearFailure = function (anchor) { return runtime.queue.clearFailure(anchor); };
    api.refreshAnchor = function (anchor) { return runtime.patcher.refreshAnchor(anchor); };
    api.onEvent = function (fn) { runtime.patcher.onEvent(fn); };
    api.anchorKey = anchorKey;
    api.anchorOf = anchorOf;
    api.view = getView;
})();
