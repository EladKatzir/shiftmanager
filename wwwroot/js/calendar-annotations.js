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
 *        window.CalendarAnnotations = { onAnnotationChanged, onBulkChanged, readCell, setHooks, anchorKey, ... }
 *
 * Contract for the editor (UI-03b) and the notes panel (UI-04) — see task-UI-03a-report.md "Contract for UI-03b":
 *   ONE Free Text writer per anchor in a tab: register() returns null for a second one, and readCell() answers 'busy'
 *   while another one holds the anchor.
 *   CalendarEditGuard.register(input) with
 *     input = { isDirty(): boolean, isComposing?(): boolean, saveIfDirty?(): Promise<boolean>,
 *               anchor?: Anchor | (() => Anchor | null), onRemoteChange?(anchor, state) }
 *   CalendarAnnotations.readCell(anchor) -> Promise<{ ok, text, version, canWrite, unsaved, ... }>   the ONE way to open
 *                                           an editor: it waits for this tab's own saves of the anchor, then reads text
 *                                           and version together from GET Cell (never from the cell's preview);
 *                                           `unsaved` is the handed-back text of a failed save, never hidden by the read
 *   cell.opening.save(text) -> Promise<SaveResult>   the ONE way to save Free Text from an editor (never rejects). The
 *                                           opening carries its own base and text and takes its own results, so an
 *                                           editor that moved on to another cell can never receive the version of the
 *                                           cell it left. The browser global has no bare enqueueSave.
 *   CalendarAnnotations.setHooks({ onSaveFailed(anchor, failure), onSaved(anchor, result) })   two arguments each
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

        /**
         * An input that saves Free Text: anything with saveIfDirty, unless it declares kind: 'note' (the notes editor).
         * Fails closed: any other `kind` (an input built by spreading its anchor has kind: 'slot') still counts.
         */
        function isWriter(input) {
            return !!input && typeof input.saveIfDirty === 'function' && input.kind !== 'note';
        }

        /** The registered Free Text writers of an anchor key (at most one, by the rule below). */
        function writersFor(key) {
            return inputsFor(key).filter(isWriter);
        }

        /**
         * Registers an open input. Returns the input, or NULL when it is refused: an anchor has at most ONE Free Text
         * writer in a tab. Two writers on one anchor would each hold a base read before the other's save, and the
         * queue's lift of a base to the tab's last saved version would let the second save overwrite the first with no
         * 409. The caller must handle null (close the other editor first — its last save is enqueued and readCell waits
         * for it — or do not open). An anchor rendered in several cells is still one anchor: one editor serves it.
         */
        function register(input) {
            if (!input) return input;
            if (inputs.indexOf(input) !== -1) return input;
            if (isWriter(input)) {
                var anchor = resolveAnchor(input);
                if (anchor && writersFor(anchorKey(anchor)).length > 0) {
                    log('register refused: the anchor already has a Free Text writer', anchorKey(anchor));
                    return null;
                }
            }
            inputs.push(input);
            notifyChange();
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
            writersFor: writersFor,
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

    // ---- Timeouts --------------------------------------------------------------------------------------------------------

    // A request with no answer must not hold an anchor (and with it saveAll / navigate) forever. Values:
    //   POST FreeText 20 s — a single-row write that answers in well under a second on the LAN this runs on; 20 s is far
    //     beyond any slow answer, and still below the 30 s after which SignalR itself declares the connection dead, so the
    //     user gets the text handed back before the page says "disconnected".
    //   GET Cell / GET CellFragment 10 s — reads with a 100 ms budget (05 §14); nothing is lost by giving up early, and a
    //     fragment is retried (2 s, then 5 s) and then left to the next event.
    var POST_TIMEOUT_MS = 20000;
    var READ_TIMEOUT_MS = 10000;
    var FRAGMENT_RETRY_DELAYS_MS = [2000, 5000];

    function timersOf(deps) {
        if (!deps || typeof deps.setTimeout !== 'function') return null;       // no timers injected: no timeouts
        return { set: deps.setTimeout, clear: typeof deps.clearTimeout === 'function' ? deps.clearTimeout : noop };
    }

    /**
     * start(signal) -> Promise, raced against a timer. On time-out the request is aborted through createAbort()
     * ({ signal, abort() } — an AbortController in the browser) and the promise rejects with { timeout: true }, whether
     * or not the transport ever settles. start is called synchronously.
     */
    function withTimeout(start, ms, timers, createAbort) {
        var control = null;
        if (timers && ms > 0 && typeof createAbort === 'function') {
            try { control = createAbort() || null; } catch (e) { control = null; }
        }
        var started;
        try {
            started = Promise.resolve(start(control ? control.signal : undefined));
        } catch (e) {
            started = Promise.reject(e);
        }
        if (!timers || !(ms > 0)) return started;
        return new Promise(function (resolve, reject) {
            var done = false;
            var id = timers.set(function () {
                if (done) return;
                done = true;
                if (control && typeof control.abort === 'function') {
                    try { control.abort(); } catch (e) { /* nothing to do: the answer is ignored anyway */ }
                }
                reject({ name: 'TimeoutError', timeout: true, message: 'no answer within ' + ms + ' ms' });
            }, ms);
            started.then(
                function (value) { if (done) return; done = true; timers.clear(id); resolve(value); },
                function (error) { if (done) return; done = true; timers.clear(id); reject(error); });
        });
    }

    /**
     * readCell(anchor) over GET Cell: the stored Free Text of the viewed level, text and version TOGETHER.
     *   deps.fetchCell(anchor, signal) -> Promise<{ status, body }>
     * Resolves (never rejects) with
     *   { ok: true, text, version, updatedByName, updatedAt, canWrite }   version 0 + '' = never written;
     *                                                                     version N + '' = cleared (N is the base to send)
     *   { ok: false, reason: 'notFound'|'forbidden'|'unauthorized'|'invalid'|'server'|'network'|'timeout'|'unavailable', status }
     */
    function createCellReader(deps) {
        deps = deps || {};
        var timers = timersOf(deps);
        var timeoutMs = deps.timeoutMs > 0 ? deps.timeoutMs : READ_TIMEOUT_MS;
        return function readCell(anchor) {
            if (typeof deps.fetchCell !== 'function') return Promise.resolve({ ok: false, reason: 'unavailable', status: 0 });
            return withTimeout(function (signal) { return deps.fetchCell(anchor, signal); }, timeoutMs, timers, deps.createAbort)
                .then(function (response) {
                    var status = response && typeof response.status === 'number' ? response.status : 0;
                    var body = response ? response.body : null;
                    if (status !== 200) return { ok: false, reason: failureReason(status), status: status };
                    if (!body || typeof body !== 'object' || !('freeText' in body)) return { ok: false, reason: 'server', status: 200 };
                    var canWrite = !!(body.permissions && body.permissions.canWriteFreeText);
                    var stored = body.freeText;
                    if (stored === null) {
                        return { ok: true, text: '', version: 0, updatedByName: null, updatedAt: null, canWrite: canWrite };
                    }
                    if (typeof stored !== 'object' || typeof stored.version !== 'number' || !isFinite(stored.version)) {
                        return { ok: false, reason: 'server', status: 200 };
                    }
                    return {
                        ok: true,
                        text: typeof stored.text === 'string' ? stored.text : '',
                        version: stored.version,
                        updatedByName: stored.updatedByName === undefined ? null : stored.updatedByName,
                        updatedAt: stored.updatedAt === undefined ? null : stored.updatedAt,
                        canWrite: canWrite
                    };
                }, function (error) {
                    return { ok: false, reason: error && error.timeout ? 'timeout' : 'network', status: 0 };
                });
        };
    }

    /**
     * What the server stores for a text — a mirror of AnnotationTextNormalizer.Normalize
     * (Services/Annotations/AnnotationTextNormalizer.cs; its test table is
     * CalendarAnnotationServiceTests.Normalize_TrimsUnifiesLineEndsAndDropsC0ControlsExceptLfAndTab, repeated in
     * tests/js/reopen-and-normalise.test.js): CRLF and CR -> LF; C0 controls (U+0000-U+001F) removed except LF and TAB;
     * then .NET's Trim(), i.e. char.IsWhiteSpace — NOT JavaScript's trim(), which also strips U+FEFF and keeps U+0085.
     * Used ONLY to compare a stored text with a text this tab sent ("did my save land?"). What is sent is never
     * normalised here: the server is the one normaliser. If the C# rule changes, change this and its table.
     */
    var DOTNET_TRIM = /^[\t\n\u000B\f\r \u0085\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]+|[\t\n\u000B\f\r \u0085\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]+$/g;

    function normalizeText(text) {
        if (text === null || text === undefined) return '';
        return String(text)
            .replace(/\r\n?/g, '\n')
            .replace(/[\u0000-\u0008\u000B-\u001F]/g, '')
            .replace(DOTNET_TRIM, '');
    }

    /** A base version the caller KNOWS: a non-negative integer number. null / undefined / NaN / a string are "unknown". */
    function isKnownBase(value) {
        return typeof value === 'number' && isFinite(value) && value >= 0 && Math.floor(value) === value;
    }

    function nonNegativeInt(value) {
        var n = typeof value === 'number' ? value : parseInt(value, 10);
        return isFinite(n) && n > 0 ? Math.floor(n) : 0;
    }

    /**
     * Per-anchor save queue for POST FreeText.
     *   deps.post(anchor, text, baseVersion, signal) -> Promise<{ status, body }>   (rejects on a network error)
     *   deps.onSaved(anchor, result), deps.onSaveFailed(anchor, failure), deps.onEventsReleased(events[])
     *   deps.readCell(anchor) -> Promise<{ ok, text, version }>   (optional; re-reads the base after an unknown outcome)
     *   deps.setTimeout / clearTimeout / createAbort / postTimeoutMs   (optional; without timers there is no time-out)
     *
     * Rules:
     *   - a save needs a KNOWN base ({ baseVersion: non-negative integer }); without one it is refused ('baseUnknown')
     *     and nothing is sent — 0 would conflict on a cleared cell, and a base read without its text could overwrite;
     *   - a POST with no answer within the time-out, a network error, or a 5xx answer (the endpoint writes its audit
     *     row AFTER the commit, and a proxy can answer 502/504 for a request the app finished) is a failure whose
     *     OUTCOME IS UNKNOWN (the server may have committed): the anchor is handed back with the local text and
     *     `outcomeUnknown: true`, and the next save of that anchor first re-reads the cell. If the stored text is what
     *     the server would have stored for the text this tab sent (normalizeText), the save did land and its version
     *     becomes the tab's last saved version (no conflict with oneself, and its late echo is an echo); otherwise the
     *     save goes out on the editor's own base and a foreign change is a real 409. When the re-read fails nothing is
     *     sent and the anchor is handed back again;
     *
     * Why lifting a base to the tab's last saved version cannot pair a newer version with older text:
     *   lastSaved rises only from this tab's own POST answer and from a re-read whose stored text is the text this tab
     *   sent — never from an event, a fragment or a hand-over read. So base < lastSaved means "this editor's base was
     *   read before this tab's own save of the anchor". That is legitimate in exactly one case: ONE editor that stayed
     *   open and typed on (its text descends from what it saved). The lift is safe only together with these rules, which
     *   the runtime enforces where it can:
     *     - one Free Text writer per anchor: the guard refuses to register a second one (register -> null) and readCell
     *       answers 'busy' while another writer holds the anchor — two open editors would each hold a base from before
     *       the other's save, and the lift would let one overwrite the other;
     *     - an editor opens only through readCell, which waits until the anchor has nothing in flight or queued and
     *       reads again if a save ran meanwhile, so a reopened editor starts on the stored text and its version;
     *     - a hand-back keeps the base its text was written on (failure.baseVersion / readCell().unsaved.baseVersion);
     *     - a timed-out save raises lastSaved only when the stored text IS the text sent.
     *     - an editor saves through the OPENING readCell gave it (createRuntime): the opening holds the base and takes
     *       its own results, and a save through an opening that a later readCell of the anchor superseded is refused.
     *   NOT enforced, and still able to defeat it: code that calls this queue's enqueueSave directly with a base of its
     *   own (the browser global does not offer it), or that saves an anchor without ever registering its editor.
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
        var states = {};           // anchorKey -> { anchor, inFlight, pending[], lastSaved, held[], failed, uncertain }
        var idleWaiters = [];
        var anchorWaiters = [];    // { key, resolve }: readCell waiting for one anchor's saves
        var changeListeners = [];
        var timers = timersOf(deps);
        var postTimeoutMs = deps.postTimeoutMs > 0 ? deps.postTimeoutMs : POST_TIMEOUT_MS;
        var canReadCell = typeof deps.readCell === 'function';

        // Busy / failure state changed (the unload warning listens).
        function notifyChange() {
            for (var i = 0; i < changeListeners.length; i++) safeCall(changeListeners[i], [], log);
        }

        function stateOf(anchor, create) {
            var key = typeof anchor === 'string' ? anchor : anchorKey(anchor);
            var state = states[key];
            if (!state && create) {
                state = states[key] = {
                    key: key, anchor: anchor, inFlight: null, pending: [], lastSaved: 0, held: [], failed: null,
                    uncertain: null,       // { text, base } of a sent save whose outcome is unknown
                    resolving: null,       // the re-read of the cell that settles `uncertain`, while it runs
                    activity: 0            // grows with every save enqueued and every save settled (readCell compares)
                };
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
            if (anchorWaiters.length > 0) {
                var waiting = anchorWaiters;
                anchorWaiters = [];
                for (var w = 0; w < waiting.length; w++) {
                    if (busyState(states[waiting[w].key])) anchorWaiters.push(waiting[w]);
                    else waiting[w].resolve();
                }
            }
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

        /** Resolves when nothing of this anchor is in flight or queued (at once when it is idle). Bounded by the time-outs. */
        function whenAnchorIdle(anchor) {
            var key = anchorKey(anchor);
            if (!busyState(states[key])) return Promise.resolve();
            return new Promise(function (resolve) { anchorWaiters.push({ key: key, resolve: resolve }); });
        }

        /** Changes whenever a save of the anchor is enqueued or settles: a read that straddles a change is stale. */
        function activityOf(anchor) {
            var state = stateOf(anchor, false);
            return state ? state.activity : 0;
        }

        /** The handed-back failure of the anchor that still waits for the user, or null. */
        function failureOf(anchor) {
            var state = stateOf(anchor, false);
            return state && state.failed ? state.failed : null;
        }

        // The one judgement of "did the save with the unknown outcome land?", for the queue's own re-read and for readCell.
        function judgeUncertain(state, asked, cell) {
            if (!asked || state.uncertain !== asked || !(cell.version > asked.base)) return;   // not stored (yet): stay uncertain
            // Something was stored after the base that was sent. If it is what the server stores for the text this tab
            // sent, the save landed.
            if (cell.text === normalizeText(asked.text)) state.lastSaved = Math.max(state.lastSaved, cell.version);
            state.uncertain = null;
        }

        /**
         * A hand-back whose text is exactly what the server stores is moot — whoever stored it. Without this a failure
         * on identical text would never clear: saveAll / navigate false and the unload warning armed for ever.
         * Tells the idle waiters and the unload warning (its listener must come off: back-forward cache).
         */
        function dropMootFailure(state, cell) {
            if (!state.failed || normalizeText(state.failed.text) !== cell.text) return false;
            state.failed = null;
            settleIdle();
            notifyChange();
            return true;
        }

        /** readCell read the cell while the anchor was idle: settle an unknown outcome and a moot hand-back by what it saw. */
        function noteRead(anchor, cell) {
            var state = stateOf(anchor, false);
            if (!state || !cell || !cell.ok || busyState(state)) return;
            if (state.uncertain) judgeUncertain(state, state.uncertain, cell);
            dropMootFailure(state, cell);
        }

        /**
         * A text that was NOT sent and must not be lost quietly (a save through an opening that was superseded): it
         * stands as the anchor's failure like any hand-back — onSaveFailed, saveAll false, unload warning, `unsaved` of
         * the next readCell — until the next save of the anchor or clearFailure drops it (the editor must keep the text
         * itself). The hook runs from a microtask, never inside the save() that was refused: a handler that saves or
         * closes would otherwise re-enter it.
         */
        function handBack(anchor, text, baseVersion, reason) {
            var state = stateOf(anchor, true);
            var failure = { ok: false, reason: reason, status: 0, anchor: anchor, text: text, baseVersion: baseVersion };
            state.failed = failure;
            log('save refused: ' + reason, state.key);
            Promise.resolve().then(function () { safeCall(hooks.onSaveFailed, [anchor, failure], log); });
            settleIdle();
            notifyChange();
            return failure;
        }

        function enqueueSave(anchor, text, options) {
            var localText = text === null || text === undefined ? '' : String(text);
            var base = options ? options.baseVersion : undefined;
            if (!isKnownBase(base)) {
                // Nothing is attempted and nothing is pending: the caller still holds the text. It must read the cell
                // (readCell) and decide with the user, not guess a base.
                return Promise.resolve({ ok: false, reason: 'baseUnknown', status: 0, anchor: anchor, text: localText, baseVersion: null });
            }
            var state = stateOf(anchor, true);
            state.anchor = anchor;
            state.failed = null;       // saving again is the retry of a handed-back anchor
            state.activity++;
            return new Promise(function (resolve) {
                state.pending.push({ anchor: anchor, text: localText, baseVersion: base, resolve: resolve });
                pump(state);
                notifyChange();
            });
        }

        /**
         * Settles `uncertain` by reading the cell. Resolves null when the base is known again (or still honestly the old
         * one), or the failed read ({ ok: false, reason, status }) when the cell could not be read. One read at a time.
         */
        function resolveUncertain(state) {
            if (state.resolving) return state.resolving;
            var asked = state.uncertain;
            var read;
            try {
                read = Promise.resolve(deps.readCell(state.anchor));
            } catch (e) {
                read = Promise.resolve(null);
            }
            state.resolving = read.then(function (cell) { return cell; }, function () { return null; }).then(function (cell) {
                state.resolving = null;
                if (!cell || !cell.ok) return cell || { ok: false, reason: 'network', status: 0 };
                judgeUncertain(state, asked, cell);
                // Also on the event path (nobody calls readCell there). Not while a job of the anchor is being sent: its
                // enqueue already cleared the failure.
                if (!busyState(state)) dropMootFailure(state, cell);
                return null;
            });
            return state.resolving;
        }

        function pump(state) {
            if (state.inFlight !== null || state.pending.length === 0) return;
            var job = state.pending.shift();
            state.inFlight = job;
            if (state.uncertain && canReadCell) {
                resolveUncertain(state).then(function (unread) {
                    if (unread) {
                        fail(state, job, {
                            reason: unread.reason === 'timeout' ? 'timeout' : (unread.reason || 'network'),
                            status: unread.status || 0, outcomeUnknown: true
                        }, null);
                    } else {
                        send(state, job);
                    }
                });
                return;
            }
            send(state, job);
        }

        function send(state, job) {
            job.sentBase = Math.max(job.baseVersion, state.lastSaved);
            withTimeout(function (signal) { return deps.post(job.anchor, job.text, job.sentBase, signal); },
                postTimeoutMs, timers, deps.createAbort).then(
                function (response) { complete(state, job, response, null); },
                function (error) { complete(state, job, null, error); });
        }

        function complete(state, job, response, error) {
            var status = response && typeof response.status === 'number' ? response.status : 0;
            var body = response ? response.body : null;
            var saved = status === 200 && !!body && typeof body === 'object'
                && (typeof body.version === 'number' || body.noChange === true);

            if (saved) {
                state.inFlight = null;
                state.activity++;
                state.uncertain = null;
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
                notifyChange();
                return;
            }

            if (status === 409 && body && body.server && typeof body.server.version === 'number'
                && state.pending.length === 0 && normalizeText(job.text) === body.server.text) {
                // A conflict on text that IS what the server stores (someone stored the same words, or this tab's own
                // late commit): nothing of the user's is unsaved. Not this tab's save, so lastSaved does not move — the
                // caller continues from result.version, the version it now holds the text of.
                state.inFlight = null;
                state.activity++;
                state.uncertain = null;
                var same = { ok: true, noChange: true, baseVersion: job.sentBase, version: body.server.version };
                releaseHeld(state);
                job.resolve(same);
                safeCall(hooks.onSaved, [job.anchor, same], log);
                pump(state);
                settleIdle();
                notifyChange();
                return;
            }
            if (response && status < 500) {
                state.uncertain = null;            // the server answered and stored nothing: nothing is unknown
                fail(state, job, { reason: status === 200 ? 'server' : failureReason(status), status: status }, body);
                return;
            }
            if (response) {
                // 5xx: the failure may have come AFTER the commit (the audit row is written after it; a proxy's 502/504).
                if (canReadCell) state.uncertain = { text: job.text, base: job.sentBase };
                fail(state, job, { reason: 'server', status: status, outcomeUnknown: true }, body);
                return;
            }
            // No answer (time-out) or a network error: the request may or may not have been committed.
            if (canReadCell) state.uncertain = { text: job.text, base: job.sentBase };
            fail(state, job, { reason: error && error.timeout ? 'timeout' : 'network', status: 0, outcomeUnknown: true, cause: error }, null);
        }

        function fail(state, job, fields, body) {
            state.inFlight = null;
            state.activity++;
            var failure = {
                ok: false,
                reason: fields.reason,
                status: fields.status,
                anchor: job.anchor,
                text: job.text,
                baseVersion: typeof job.sentBase === 'number' ? job.sentBase : job.baseVersion
            };
            if (fields.outcomeUnknown) failure.outcomeUnknown = true;
            if (body && typeof body === 'object') {
                if (body.server) failure.server = body.server;
                if (body.error) failure.error = body.error;
                if (body.message) failure.message = body.message;
            }
            if (fields.cause) failure.cause = fields.cause;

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
            notifyChange();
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
            if (state.uncertain && canReadCell && evt.version > state.lastSaved) {
                // It may be the late echo of this tab's own save whose answer never came: ask the cell before judging.
                state.held.push(evt);
                resolveUncertain(state).then(function () {
                    if (!busyState(state)) releaseHeld(state);       // a save started meanwhile releases them itself
                });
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
            notifyChange();
            return true;
        }

        return {
            enqueueSave: enqueueSave,
            handBack: handBack,
            isBusy: isBusy,
            whenIdle: whenIdle,
            failures: failures,
            clearFailure: clearFailure,
            offerEvent: offerEvent,
            lastSavedVersion: lastSavedVersion,
            whenAnchorIdle: whenAnchorIdle,
            activityOf: activityOf,
            failureOf: failureOf,
            noteRead: noteRead,
            onChange: function (fn) { if (typeof fn === 'function') changeListeners.push(fn); },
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

    /** A fragment that draws nothing: no html, or whitespace only. */
    function isEmptyHtml(html) {
        return html === null || html === undefined || String(html).replace(/\s+/g, '') === '';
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
     *   deps.fetchFragment(anchor, view, signal) -> Promise<{ version, html, indicators } | null>   (null = not available)
     *   deps.readCell(anchor)          -> Promise<{ ok, text, version }>   (what a clean open editor is handed)
     *   deps.setTimeout / clearTimeout / createAbort / fragmentTimeoutMs   (optional; without timers: no time-out, no retry)
     *   deps.dom.cells(anchor)         -> every cell showing the anchor (mirrored rows), each { version: number|null }
     *   deps.dom.applyTo(cell, fragment), deps.dom.applyIndicators(anchor, indicators)
     *   deps.dom.clear(cell, fragment)   remove the cell's annotation container (optional; without it applyTo gets the
     *                                    empty fragment). A cell handle may say { hasContainer: boolean }.
     *
     * A fragment with EMPTY html and a version (the server follows the grid's gate: a slot with no text, no notes and no
     * inherited level draws nothing, cleared or never written) is a normal answer: the container is removed from every
     * cell that has one, a cell without one is left alone, nothing else in the cell is touched, the version is kept for
     * ordering, the indicators are applied, and it is never retried.
     *   deps.queue (offerEvent), deps.guard (inputsFor), deps.refreshGrid()
     *
     * Ordering: one fragment fetch per anchor at a time with one trailing fetch for whatever arrived meanwhile; a
     * fragment older than a cell's data-annot-v (or than what this page already applied to a cell that draws no
     * container) is dropped; a fragment fetched before a full grid swap is discarded and fetched again. A fetch that
     * fails or does not answer in time is retried twice (2 s, 5 s) and then given up: the anchor stays retryable, the
     * next event or grid refresh fetches again.
     *
     * An OPEN input on the changed anchor is told through input.onRemoteChange(anchor, state) — and is never given a
     * version without the text that belongs to it:
     *   someone else's Free Text on the edited level, input dirty   -> { state: 'changedElsewhere' }  nothing to adopt:
     *       the editor keeps the base it opened with, so its next save is a real 409 carrying the server text;
     *   the same, input clean -> the cell is read (readCell) and the input gets { state: 'refresh', version, text } read
     *       TOGETHER; if the read fails, or the input turned dirty meanwhile, it gets 'changedElsewhere' instead;
     *   a note event or another level's event -> { state: 'refresh' } without version or text (nothing of the editor's
     *       own text changed).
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
        var timers = timersOf(deps);
        var fragmentTimeoutMs = deps.fragmentTimeoutMs > 0 ? deps.fragmentTimeoutMs : READ_TIMEOUT_MS;
        var handed = typeof WeakMap === 'function' ? new WeakMap() : null;   // input -> { key, version } last handed over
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
                // Only someone else's Free Text on the level being edited touches the text the editor holds.
                if (!(ownLevel && evt.kind === 'freeText')) {
                    tellInput(input, anchor, evt, ownLevel, 'refresh', null);
                } else if (dirtyOf(input)) {
                    tellInput(input, anchor, evt, true, 'changedElsewhere', null);
                } else {
                    handOver(input, key, anchor, evt);
                }
            }
        }

        function dirtyOf(input) {
            try { return typeof input.isDirty === 'function' && !!input.isDirty(); } catch (e) { return false; }
        }

        function tellInput(input, anchor, evt, ownLevel, state, cell) {
            var payload = { state: state, kind: evt.kind, changeType: evt.changeType, ownLevel: ownLevel, dirty: dirtyOf(input) };
            if (cell) {
                payload.version = cell.version;     // only ever together
                payload.text = cell.text;
            }
            safeCall(function () { input.onRemoteChange(anchor, payload); }, [], log);
        }

        // A clean open editor: read text + version together and hand both over — or nothing.
        function handOver(input, key, anchor, evt) {
            var read;
            try {
                read = typeof deps.readCell === 'function' ? Promise.resolve(deps.readCell(anchor)) : Promise.resolve(null);
            } catch (e) {
                read = Promise.resolve(null);
            }
            read.then(function (cell) { return cell; }, function () { return null; }).then(function (cell) {
                var guard = deps.guard;
                if (!guard || guard.inputsFor(key).indexOf(input) === -1) return;       // closed, or moved to another anchor
                if (!cell || !cell.ok || dirtyOf(input)) {
                    tellInput(input, anchor, evt, true, 'changedElsewhere', null);
                    return;
                }
                // Two changes back to back can be answered out of order: an answer that is not newer than the pair this
                // input already holds is dropped, so the editor is never moved back to an older pair.
                var last = handed ? handed.get(input) : null;
                if (last && last.key === key && cell.version <= last.version) return;
                if (handed) handed.set(input, { key: key, version: cell.version });
                tellInput(input, anchor, evt, true, 'refresh', cell);
            });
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
            var empty = isEmptyHtml(fragment.html);
            for (var i = 0; i < cells.length; i++) {
                var cell = cells[i];
                var shown = typeof cell.version === 'number' ? cell.version : floor;
                if (!shouldApplyFragment(fragment.version, shown)) continue;
                if (!empty || typeof dom.clear !== 'function') {
                    safeCall(dom.applyTo, [cell, fragment, anchor], log);
                } else if (cell.hasContainer === true || (cell.hasContainer !== false && typeof cell.version === 'number')) {
                    safeCall(dom.clear, [cell, fragment, anchor], log);     // nothing to draw: the container goes
                }
            }
            applied[key] = fragment.version;
            safeCall(dom.applyIndicators, [anchor, fragment.indicators || []], log);
        }

        function run(state) {
            state.again = false;
            var startedIn = epoch;
            var current = view();
            if (!current || state.anchor.scope !== current.scopeKey) return Promise.resolve(false);
            var fetched = withTimeout(function (signal) { return deps.fetchFragment(state.anchor, current, signal); },
                fragmentTimeoutMs, timers, deps.createAbort);
            return fetched.then(function (fragment) {
                state.failures = 0;
                if (startedIn !== epoch) {
                    state.again = true;                     // fetched before a grid swap: not trustworthy any more
                } else if (fragment && typeof fragment.version === 'number') {
                    apply(state.anchor, fragment);
                }
                return true;
            }, function (e) {
                log('fragment fetch failed', e);
                if (state.again) return true;               // a newer event asks for a fetch anyway
                var failures = state.failures || 0;
                if (!timers || failures >= FRAGMENT_RETRY_DELAYS_MS.length) {
                    state.failures = 0;
                    return false;                           // given up; the next event or grid refresh fetches again
                }
                state.failures = failures + 1;
                return new Promise(function (resolve) {
                    timers.set(function () { state.again = true; resolve(true); }, FRAGMENT_RETRY_DELAYS_MS[failures]);
                });
            }).then(function (ok) {
                return state.again ? run(state) : ok;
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
     * deps: post, fetchFragment, fetchCell, dom, getView, refreshGrid, refresh, reload, navigateTo, setTimeout,
     *       clearTimeout, createAbort, log.
     * Returns { guard, queue, patcher, readCell, setHooks({ onSaveFailed(anchor, failure), onSaved(anchor, result) }) }.
     */
    function createRuntime(deps) {
        deps = deps || {};
        var log = typeof deps.log === 'function' ? deps.log : noop;
        var hooks = { onSaveFailed: null, onSaved: null };

        var canRead = typeof deps.fetchCell === 'function';
        // The bare GET Cell. The queue (re-read after an unknown outcome) and the patcher (hand-over to a clean editor)
        // use it as it is; an EDITOR opens through readCell below.
        var readStored = createCellReader({
            fetchCell: deps.fetchCell, setTimeout: deps.setTimeout, clearTimeout: deps.clearTimeout,
            createAbort: deps.createAbort, timeoutMs: deps.readTimeoutMs
        });
        var queue = createSaveQueue({
            post: deps.post, readCell: canRead ? readStored : null, setTimeout: deps.setTimeout, clearTimeout: deps.clearTimeout,
            createAbort: deps.createAbort, postTimeoutMs: deps.postTimeoutMs, log: log
        });
        var guard = createEditGuard({
            refresh: deps.refresh, reload: deps.reload, navigateTo: deps.navigateTo, queue: queue,
            setTimeout: deps.setTimeout, clearTimeout: deps.clearTimeout, pollMs: deps.pollMs, log: log
        });
        var patcher = createPatcher({
            queue: queue, guard: guard, getView: deps.getView, fetchFragment: deps.fetchFragment, dom: deps.dom,
            readCell: canRead ? readStored : null, setTimeout: deps.setTimeout, clearTimeout: deps.clearTimeout,
            createAbort: deps.createAbort, fragmentTimeoutMs: deps.fragmentTimeoutMs,
            refreshGrid: deps.refreshGrid, log: log
        });

        function withUnsaved(anchor, cell) {
            var failure = queue.failureOf(anchor);
            cell.unsaved = failure ? {
                text: failure.text, reason: failure.reason, baseVersion: failure.baseVersion,
                outcomeUnknown: failure.outcomeUnknown === true, server: failure.server || null
            } : null;
            return cell;
        }

        /**
         * The one way to open an editor on an anchor.
         *   1. Waits until this tab has nothing in flight or queued for the anchor: a GET Cell answered before the
         *      tab's own commit would open the editor on the text from before that save, and the queue's lift of the
         *      base to the tab's last saved version would then let an edit of that old text overwrite the save.
         *   2. Reads GET Cell (text + version together). If a save of the anchor was enqueued or settled while the read
         *      was out, the answer is thrown away and it starts again — three times at most, then { ok: false,
         *      reason: 'busy' }.
         *   3. Adds `unsaved`: the text of a failed save of this anchor that still waits for the user
         *      ({ text, reason, baseVersion, outcomeUnknown, server } — or null). The read never hides it; it is also
         *      there when the read itself failed or was refused. A hand-back whose text is exactly what the read shows
         *      to be stored is dropped (nothing of it is unsaved).
         *   4. Binds the answer to an OPENING (cell.opening, see bindOpening) whenever there is something to edit: the
         *      editor saves through it and holds no version of its own. The opening before it on this anchor is
         *      superseded.
         *   0. Before all that, and again after the read: ONE Free Text writer per anchor. While another registered
         *      input that saves Free Text sits on the anchor the answer is { ok: false, reason: 'busy' } and no GET is
         *      sent — no editable pair is handed out twice. options.input names the caller's own input, so an editor
         *      that already holds the anchor can read it again — only while clean ({ input, text }) or on the user's
         *      discard ({ input, discard: true }); otherwise { ok: false, reason: 'dirty' }, nothing read.
         */
        var openings = {};         // anchorKey -> the current opening of the anchor (the last one readCell handed out)
        var openingSeq = 0;

        /**
         * Binds what readCell read to an OPENING: the one object an editor saves through.
         *   opening.version / opening.text   the base of the next save and the text the editor last knew as stored
         *                                    (null when the cell could not be read). Reopened on an `unsaved` text, the
         *                                    base is the one that text was written on.
         *   opening.save(text, { overwrite }?) -> Promise<SaveResult>   sends on the opening's own base and takes its own
         *                                    result (version + text advance together). The caller never holds a version,
         *                                    so a result cannot land in an editor that has moved to another cell.
         *                                    overwrite: <server.version of the conflict the user was SHOWN and chose to
         *                                    overwrite> moves the base to that version — only to one this opening was
         *                                    itself shown (its conflicts), never to anything newer; any other value
         *                                    changes nothing and the save stays a conflict.
         *   opening.adopt(state, shows) -> boolean   moves the opening to state = { version, text } (an onRemoteChange
         *                                    'refresh', or the `server` of a conflict). Only for an editor that is
         *                                    CLEAN — shows = { text: what the textarea shows now }, equal to
         *                                    opening.text or to state.text — or whose user chose to drop the text
         *                                    (shows = { discard: true }). A dirty editor's base moves only through its
         *                                    own save results or an overwrite of a conflict it was shown: adopting
         *                                    would put a newer version under text that never saw it.
         *   opening.isCurrent()              false once a later readCell of the SAME anchor handed out another opening.
         * A save through an opening that is no longer current is not sent: its base and text predate the newer editor,
         * and the queue's lift would let it overwrite. It comes back as 'staleOpening' and stands as a hand-back.
         */
        function bindOpening(anchor, cell) {
            if (!cell.ok && !cell.unsaved) return cell;
            var key = anchorKey(anchor);
            var unsaved = cell.unsaved;
            // The newest server version whose TEXT the user has been shown through this opening: the cell itself when
            // it opens clean; for an `unsaved` text only the server text of its conflict (the editor shows that one).
            var shown = !unsaved ? cell.version
                : (unsaved.server && typeof unsaved.server.version === 'number' ? unsaved.server.version : null);
            var opening = {
                anchor: anchor,
                key: key,
                token: ++openingSeq,
                version: unsaved ? unsaved.baseVersion : cell.version,
                text: cell.ok ? cell.text : null,
                isCurrent: function () { return openings[key] === opening; },
                save: function (text, options) {
                    var sent = text === null || text === undefined ? '' : String(text);
                    if (openings[key] !== opening) {
                        return Promise.resolve(queue.handBack(anchor, sent, opening.version, 'staleOpening'));
                    }
                    var over = options ? options.overwrite : undefined;
                    if (typeof over === 'number' && typeof shown === 'number' && over <= shown && over > opening.version) {
                        opening.version = over;
                    }
                    return queue.enqueueSave(anchor, sent, { baseVersion: opening.version }).then(function (result) {
                        if (result.ok) {
                            if (typeof result.version === 'number' && result.version >= opening.version) {
                                opening.version = result.version;
                                opening.text = sent;
                            }
                        } else if (result.server && typeof result.server.version === 'number') {
                            shown = shown === null ? result.server.version : Math.max(shown, result.server.version);
                        }
                        return result;
                    });
                },
                adopt: function (state, shows) {
                    if (openings[key] !== opening || !state) return false;
                    if (typeof state.version !== 'number' || typeof state.text !== 'string') return false;
                    if (state.version < opening.version) return false;
                    if (!shows || !(shows.discard === true
                        || (typeof shows.text === 'string' && (shows.text === opening.text || shows.text === state.text)))) {
                        return false;
                    }
                    opening.version = state.version;
                    opening.text = state.text;
                    shown = shown === null ? state.version : Math.max(shown, state.version);
                    return true;
                }
            };
            openings[key] = opening;
            cell.opening = opening;
            return cell;
        }

        function heldByAnother(anchor, self) {
            var writers = guard.writersFor(anchorKey(anchor));
            for (var i = 0; i < writers.length; i++) {
                if (writers[i] !== self) return true;
            }
            return false;
        }

        function readCell(anchor, options) {
            var self = options && options.input ? options.input : null;
            var attempts = 0;
            function refused() {
                return withUnsaved(anchor, { ok: false, reason: 'busy', status: 0 });
            }
            // The registered editor reading its own anchor again would trade its opening for one on a newer base: only
            // when it is clean (options.text is what it shows, equal to its opening's text) or its user discards.
            var held = self && guard.inputs().indexOf(self) !== -1 ? openings[anchorKey(anchor)] : null;
            if (held && !(options.discard === true || (typeof options.text === 'string' && options.text === held.text))) {
                return Promise.resolve(withUnsaved(anchor, { ok: false, reason: 'dirty', status: 0 }));
            }
            function attempt() {
                attempts++;
                if (heldByAnother(anchor, self)) return Promise.resolve(refused());
                return queue.whenAnchorIdle(anchor).then(function () {
                    if (heldByAnother(anchor, self)) return refused();
                    var before = queue.activityOf(anchor);
                    return readStored(anchor).then(function (cell) {
                        if (heldByAnother(anchor, self)) return refused();
                        if (queue.isBusy(anchor) || queue.activityOf(anchor) !== before) {
                            if (attempts < 3) return attempt();
                            return withUnsaved(anchor, { ok: false, reason: 'busy', status: 0 });
                        }
                        queue.noteRead(anchor, cell);
                        return bindOpening(anchor, withUnsaved(anchor, cell));
                    });
                });
            }
            return attempt();
        }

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
            readCell: readCell,
            setHooks: function (next) {
                next = next || {};
                if ('onSaveFailed' in next) hooks.onSaveFailed = next.onSaveFailed;
                if ('onSaved' in next) hooks.onSaved = next.onSaved;
            }
        };
    }

    // ---- Unload warning ---------------------------------------------------------------------------------------------------

    /**
     * Arms the page's `beforeunload` warning (deps.add / deps.remove) only while leaving could lose text: an input that
     * can save is open, a save is in flight or queued (the editor may already have closed), or a failed save is waiting
     * for the user. A permanent listener would cost the back-forward cache; a Quick Entry input never arms it.
     */
    function createUnloadWarning(deps) {
        deps = deps || {};
        var guard = deps.guard, queue = deps.queue;
        var armed = false;

        function needed() {
            if (guard && typeof guard.inputs === 'function'
                && guard.inputs().some(function (input) { return typeof input.saveIfDirty === 'function'; })) return true;
            if (queue) {
                if (typeof queue.isBusy === 'function' && queue.isBusy()) return true;
                if (typeof queue.failures === 'function' && queue.failures().length > 0) return true;
            }
            return false;
        }

        function sync() {
            var now = needed();
            if (now === armed) return;
            armed = now;
            safeCall(now ? deps.add : deps.remove, [], deps.log);
        }

        if (guard && typeof guard.onChange === 'function') guard.onChange(sync);
        if (queue && typeof queue.onChange === 'function') queue.onChange(sync);
        sync();
        return { sync: sync, armed: function () { return armed; } };
    }

    var core = {
        anchorKey: anchorKey,
        createCellReader: createCellReader,
        createUnloadWarning: createUnloadWarning,
        withTimeout: withTimeout,
        normalizeText: normalizeText,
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
        var container = containerOf(cell);
        return { element: cell, header: header, version: versionOf(container), hasContainer: !!container };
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

    // A fragment with empty html (nothing to draw for the anchor): only the annotation container goes; the cell's content,
    // chips and attributes stay. Focus that sat on one of its controls goes to the cell.
    function clearCell(handle, fragment) {
        var cell = handle.element;
        if (!cell || !cell.isConnected) return;
        var existing = containerOf(cell);
        var focused = focusedControl(existing);
        if (existing) existing.remove();
        handle.version = null;
        handle.hasContainer = false;
        if (focused !== null && cell.hasAttribute('tabindex') && typeof cell.focus === 'function') cell.focus({ preventScroll: true });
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

    // Every transport takes the AbortSignal of the core's time-out (undefined when there is none).
    function createAbort() {
        return typeof AbortController === 'function' ? new AbortController() : null;
    }

    function anchorQuery(anchor) {
        var query = new URLSearchParams();
        query.set('scope', anchor.scope);
        query.set('kind', anchor.kind);
        query.set('date', anchor.date);
        query.set('target', String(anchor.target));
        return query;
    }

    // UI-06: on a page in the caller's own Draft session (the server renders its id; CalendarModes reads it) the three
    // transports below go through calendar-draft-commit.js: a save is STAGED, and the reads carry the session id so the
    // staged value is what is shown. Looked up at call time. If that script is missing on a draft page, a save is
    // refused rather than written live: nothing typed in a draft goes straight to the calendar.
    function pageDraftId() {
        var modes = window.CalendarModes;
        var config = modes && typeof modes.config === 'function' ? modes.config() : null;
        return config && config.draftSessionId ? config.draftSessionId : null;
    }

    function draftStaging() {
        var staging = window.CalendarDraftStaging;
        return staging && typeof staging.isActive === 'function' && staging.isActive() ? staging : null;
    }

    function postFreeText(anchor, text, baseVersion, signal) {
        var staging = draftStaging();
        if (staging) return staging.postFreeText(anchor, text, baseVersion, signal);
        if (pageDraftId() !== null) return Promise.resolve({ status: 409, body: { error: 'DRAFT_STAGING_UNAVAILABLE' } });
        return fetch(API_BASE + 'FreeText', {
            method: 'POST',
            signal: signal,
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

    // GET Cell: the stored text and version of the viewed level (the core's readCell shapes the answer).
    function fetchCell(anchor, signal) {
        var staging = draftStaging();
        if (staging) return staging.fetchCell(anchor, signal);
        return fetch(API_BASE + 'Cell?' + anchorQuery(anchor).toString(), {
            signal: signal,
            credentials: 'same-origin',
            cache: 'no-store',
            headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(readJson);
    }

    function fetchFragment(anchor, view, signal) {
        var query = anchorQuery(anchor);
        if (view && view.compact && anchor.kind !== 'header') query.set('compact', '1');
        var staging = draftStaging();
        var fetched = staging ? staging.fetchFragment(anchor, view, signal) : fetch(API_BASE + 'CellFragment?' + query.toString(), {
            signal: signal,
            credentials: 'same-origin',
            cache: 'no-store',
            headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(readJson);
        return fetched.then(function (answer) {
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
        fetchCell: fetchCell,
        createAbort: createAbort,
        dom: { cells: cellsOf, applyTo: applyTo, clear: clearCell, applyIndicators: applyIndicators },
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

    // Registered only while leaving could lose text — an input that can save is open, a save is in flight or queued, or
    // a failed save waits for the user (createUnloadWarning; a permanent beforeunload listener costs the back-forward
    // cache in some browsers). Quick Entry registers without saveIfDirty and never asks, exactly as today.

    function onBeforeUnload(e) {
        if (!guard.hasUnsavedWork()) return undefined;
        e.preventDefault();
        e.returnValue = '';
        return '';
    }

    createUnloadWarning({
        guard: guard, queue: runtime.queue, log: warn,
        add: function () { window.addEventListener('beforeunload', onBeforeUnload); },
        remove: function () { window.removeEventListener('beforeunload', onBeforeUnload); }
    });

    document.addEventListener('calendar:grid-refreshed', function () {
        runtime.patcher.afterGridRefreshed();
    });

    // ---- anchor helper for the editor and the notes panel --------------------------------------------------------------

    /**
     * The anchor an element belongs to, read from the DOM contract of UI-02: a day cell takes kind / target / writable
     * from its <tr>, the date header from its own .cal-annot--header. Null when the element is not on an anchor.
     * { scope, kind, date, target, writable, inWriteWindow, version (version = data-annot-v or null), cell }
     * version === null means UNKNOWN, not 0: a day cell with nothing to draw has no container, whether it was never
     * written (stored version 0) or cleared (stored version N). An editor opens with readCell(anchor), never with
     * `version || 0`.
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
    api.readCell = function (anchor, options) { return runtime.readCell(anchor, options); };
    // No bare save here: an editor saves through the opening readCell gave it (cell.opening.save).
    api.setHooks = runtime.setHooks;
    api.isSaving = function (anchor) { return runtime.queue.isBusy(anchor); };
    api.lastSavedVersion = function (anchor) { return runtime.queue.lastSavedVersion(anchor); };
    api.failures = function () { return runtime.queue.failures(); };
    api.clearFailure = function (anchor) { return runtime.queue.clearFailure(anchor); };
    api.refreshAnchor = function (anchor) { return runtime.patcher.refreshAnchor(anchor); };
    api.onEvent = function (fn) { runtime.patcher.onEvent(fn); };
    api.anchorKey = anchorKey;
    api.normalizeText = normalizeText;      // the server's rule (see DOTNET_TRIM): the editor compares texts with it
    api.anchorOf = anchorOf;
    api.view = getView;
})();
