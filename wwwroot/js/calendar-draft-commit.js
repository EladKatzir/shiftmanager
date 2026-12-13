/**
 * UI-06 (PDR-05, 05 §8): annotations inside the caller's own Draft session — staging and the commit.
 *
 *   window.CalendarDraftStaging = { isActive(), postFreeText, fetchCell, fetchFragment, notesHook }
 *       While the page is in the caller's active draft (AnnotationConfig.DraftSessionId, read through
 *       CalendarModes.config()), calendar-annotations.js sends its three transports through this object:
 *         - a Free Text save is a STAGED change (POST Draft/FreeText) and never a live write. Before the first staging of
 *           an anchor the live version is read: when it is newer than the version the editor's text was written on,
 *           nothing is staged and the save comes back as the conflict the live endpoint would answer (the server records
 *           the live version at first staging by itself, so without this a text typed over an older version would be
 *           staged as if it had seen the newer one, and the commit would not ask);
 *         - GET Cell / GET CellFragment carry the draftSessionId, so the editor opens on the staged value and a live
 *           patch redraws the staged value with its "draft" / "changed live" marker instead of the live text.
 *       notesHook is given to CalendarCellNotes.setDraftHook: note writes go to Draft/Note, Draft/NoteEdit and
 *       Draft/NoteDelete, and the panel lists the staged changes (cellView).
 *       Nothing typed in a draft is ever written live: when the session is no longer active the save FAILS (the text
 *       stays in its editor) and the server's message is shown once. Only reads fall back to the live cell.
 *
 *   window.CalendarDraftCommit.commit({ commitUrl, payload, exitUrl, button }) -> Promise<result>
 *       flush (CalendarEditGuard.saveAll) -> GET Draft/CommitPreview -> the clash dialog when there are clashes ->
 *       POST commitUrl with annotationResolutions -> on 409 ANNOTATION_CLASHES the dialog again with the returned list ->
 *       the result summary (the page's own partial report plus the annotation lines).
 *       One commit at a time: a second call while one runs is the same commit. The server stays the authority: it
 *       re-authorizes, re-checks versions and applies everything in one transaction, or nothing.
 *
 * The cores are exported for Node (tests/js/draft-commit.test.js); the browser part runs only while the switch is on.
 */
(function () {
    'use strict';

    var API = '/Api/Calendar/Annotations/';
    var INACTIVE = 'DRAFT_INACTIVE';

    function isObject(value) { return !!value && typeof value === 'object'; }

    function positiveInt(value) {
        var n = typeof value === 'number' ? value : parseInt(value, 10);
        return isFinite(n) && n > 0 && Math.floor(n) === n ? n : null;
    }

    function anchorQuery(anchor) {
        return 'scope=' + encodeURIComponent(anchor.scope) + '&kind=' + encodeURIComponent(anchor.kind)
            + '&date=' + encodeURIComponent(anchor.date) + '&target=' + encodeURIComponent(String(anchor.target));
    }

    function isInactive(answer) {
        return !!answer && answer.status === 409 && isObject(answer.body) && answer.body.error === INACTIVE;
    }

    // ---- what the drafter sees: the live cell with the staged changes on top --------------------------------------------

    /**
     * GET Cell?draftSessionId answer -> the cell as the drafter sees it. Never mutates `body`.
     *   freeText: the staged text (an empty text is a staged clear) with the LIVE version — the version stays the live
     *             one because that is what a fragment and an event are ordered by; `liveChanged` when the live version is
     *             no longer the one the value was staged on.
     *   notes:    a staged add is listed as a note of the drafter without actions (staged: 'add'); a staged edit shows its
     *             text (staged: 'edit'); a staged deletion is marked and can no longer be edited (staged: 'delete').
     *             Restore is not a draft operation: it is never offered here.
     */
    function overlayCell(body) {
        if (!isObject(body) || !isObject(body.staged)) return body;
        var staged = body.staged;
        var shown = {};
        Object.keys(body).forEach(function (key) { shown[key] = body[key]; });

        var live = isObject(body.freeText) ? body.freeText : null;
        var liveVersion = live && typeof live.version === 'number' ? live.version : 0;
        if (isObject(staged.freeText)) {
            var freeText = {};
            if (live) Object.keys(live).forEach(function (key) { freeText[key] = live[key]; });
            freeText.text = typeof staged.freeText.text === 'string' ? staged.freeText.text : '';
            freeText.version = liveVersion;
            freeText.staged = true;
            freeText.changeId = staged.freeText.changeId;
            freeText.liveChanged = staged.freeText.baseVersion !== liveVersion;
            shown.freeText = freeText;
        }

        var changes = Array.isArray(staged.notes) ? staged.notes.filter(isObject) : [];
        var notes = (Array.isArray(body.notes) ? body.notes : []).filter(isObject).map(function (note) {
            var copy = {};
            Object.keys(note).forEach(function (key) { copy[key] = note[key]; });
            copy.canRestore = false;
            return copy;
        });
        var added = [];
        changes.forEach(function (change) {
            if (change.op === 'noteAdd') {
                added.push({
                    id: 'staged-' + change.changeId, changeId: change.changeId, text: typeof change.text === 'string' ? change.text : '',
                    version: 0, mine: true, deleted: false, canEdit: false, canDelete: false, canRestore: false, staged: 'add'
                });
                return;
            }
            var note = null;
            for (var i = 0; i < notes.length; i++) { if (notes[i].id === change.noteId) { note = notes[i]; break; } }
            if (!note || note.deleted === true) return;          // gone live meanwhile: the commit's clash step says so
            if (change.op === 'noteDelete') {
                note.staged = 'delete';
                note.canEdit = false;
                note.canDelete = false;
            } else if (change.op === 'noteEdit' && note.staged !== 'delete') {
                note.staged = 'edit';
                if (typeof change.text === 'string') note.text = change.text;
            }
        });
        shown.notes = notes.concat(added);
        return shown;
    }

    // ---- staging ---------------------------------------------------------------------------------------------------------

    /**
     * deps: { sessionId() -> number|null, request(method, url, body?, signal?) -> Promise<{ status, body }>,
     *         notify(message), afterNoteStaged(anchor|null), inactiveMessage() -> string,
     *         notesAnchor() -> the anchor the notes panel is open on, or null }
     */
    function createStaging(deps) {
        deps = deps || {};
        var told = false;          // the "draft is no longer active" message was shown
        var readsLive = false;     // a read was refused DRAFT_INACTIVE: reads go to the live cell from now on

        function session() {
            try { return positiveInt(typeof deps.sessionId === 'function' ? deps.sessionId() : null); } catch (e) { return null; }
        }

        function isActive() { return session() !== null; }

        function tellInactive(answer) {
            if (told) return;
            told = true;
            var message = isObject(answer.body) && typeof answer.body.message === 'string' && answer.body.message !== '' ? answer.body.message : null;
            if (message === null && typeof deps.inactiveMessage === 'function') { try { message = deps.inactiveMessage(); } catch (e) { message = null; } }
            if (message && typeof deps.notify === 'function') { try { deps.notify(message); } catch (e) { /* the save still fails visibly in its editor */ } }
        }

        function cellUrl(anchor, drafted) {
            return API + 'Cell?' + anchorQuery(anchor) + (drafted ? '&draftSessionId=' + session() : '');
        }

        function fragmentUrl(anchor, view, drafted) {
            return API + 'CellFragment?' + anchorQuery(anchor)
                + (view && view.compact && anchor.kind !== 'header' ? '&compact=1' : '')
                + (drafted ? '&draftSessionId=' + session() : '');
        }

        /** A read with the session id; a session that ended is read live (and said once). */
        function read(urlOf, signal) {
            if (readsLive) return deps.request('GET', urlOf(false), undefined, signal);
            return deps.request('GET', urlOf(true), undefined, signal).then(function (answer) {
                if (!isInactive(answer)) return answer;
                readsLive = true;
                tellInactive(answer);
                return deps.request('GET', urlOf(false), undefined, signal);
            });
        }

        function fetchCell(anchor, signal) {
            return read(function (drafted) { return cellUrl(anchor, drafted); }, signal).then(function (answer) {
                return answer && answer.status === 200 ? { status: 200, body: overlayCell(answer.body) } : answer;
            });
        }

        function fetchFragment(anchor, view, signal) {
            return read(function (drafted) { return fragmentUrl(anchor, view, drafted); }, signal);
        }

        /** A stage POST. Never a live endpoint, whatever the session's state. */
        function stage(route, body, signal) {
            body.draftSessionId = session();
            return deps.request('POST', API + 'Draft/' + route, body, signal).then(function (answer) {
                if (isInactive(answer)) tellInactive(answer);
                return answer;
            });
        }

        /**
         * The queue's `post` in a draft. Success is shaped as the live answer the queue expects ({ version }): the live
         * version does not move, so the base the editor holds stays what it was.
         */
        function postFreeText(anchor, text, baseVersion, signal) {
            // Asked with the session id always: a session that ended must fail the save, not read the live cell.
            return deps.request('GET', cellUrl(anchor, true), undefined, signal).then(function (cell) {
                if (isInactive(cell)) { tellInactive(cell); return cell; }
                if (!cell || cell.status !== 200 || !isObject(cell.body)) return cell;
                var live = isObject(cell.body.freeText) ? cell.body.freeText : null;
                var liveVersion = live && typeof live.version === 'number' ? live.version : 0;
                var already = isObject(cell.body.staged) && isObject(cell.body.staged.freeText);
                if (!already && typeof baseVersion === 'number' && liveVersion > baseVersion) {
                    // The text was typed over an older live version: the same conflict the live endpoint answers.
                    return {
                        status: 409,
                        body: { server: live || { text: '', version: liveVersion, updatedByName: null, updatedAt: null } }
                    };
                }
                return stage('FreeText', {
                    scope: anchor.scope, kind: anchor.kind, date: anchor.date, target: Number(anchor.target), text: text
                }, signal).then(function (answer) {
                    if (answer && answer.status === 200 && isObject(answer.body) && answer.body.staged === true) {
                        return { status: 200, body: { version: baseVersion, staged: true, changeId: answer.body.changeId } };
                    }
                    if (answer && answer.status === 200) return { status: 500, body: null };      // not a staging answer
                    return answer;
                });
            });
        }

        /**
         * Before the first staged edit of a note: the live note is read (through the open cell), and an edit typed over
         * an OLDER version comes back as the conflict the live endpoint answers ({ server: note }) - nothing is staged.
         * The server records the note's live version when it stages, exactly as for Free Text. Resolves null to go on.
         */
        function refuseStaleNoteEdit(payload) {
            var anchor = null;
            try { anchor = typeof deps.notesAnchor === 'function' ? deps.notesAnchor() : null; } catch (e) { anchor = null; }
            if (!anchor || typeof payload.baseVersion !== 'number') return Promise.resolve(null);
            return deps.request('GET', cellUrl(anchor, true)).then(function (cell) {
                if (isInactive(cell)) { tellInactive(cell); return cell; }
                if (!cell || cell.status !== 200 || !isObject(cell.body)) return cell;      // not staged blind
                var notes = Array.isArray(cell.body.notes) ? cell.body.notes.filter(isObject) : [];
                var changes = isObject(cell.body.staged) && Array.isArray(cell.body.staged.notes) ? cell.body.staged.notes.filter(isObject) : [];
                for (var c = 0; c < changes.length; c++) {
                    if (changes[c].op === 'noteEdit' && changes[c].noteId === payload.noteId) return null;   // its base is pinned
                }
                for (var i = 0; i < notes.length; i++) {
                    if (notes[i].id !== payload.noteId) continue;
                    if (notes[i].deleted !== true && typeof notes[i].version === 'number' && notes[i].version > payload.baseVersion) {
                        return { status: 409, body: { server: notes[i] } };
                    }
                    break;
                }
                return null;       // unchanged - or gone / deleted, which the staging endpoint answers itself (404)
            });
        }

        function writeNote(op, payload) {
            payload = payload || {};
            var route, body, anchor = null;
            if (op === 'create') {
                route = 'Note';
                anchor = { scope: payload.scope, kind: payload.kind, date: payload.date, target: payload.target };
                body = { scope: payload.scope, kind: payload.kind, date: payload.date, target: payload.target, text: payload.text };
            } else if (op === 'edit') {
                route = 'NoteEdit';
                body = { noteId: payload.noteId, text: payload.text };
            } else if (op === 'delete') {
                route = 'NoteDelete';
                body = { noteId: payload.noteId };
            } else {
                // Restore (and anything else) is not a draft operation; it is never sent live from a draft either.
                return Promise.resolve({ status: 409, body: { error: 'DRAFT_UNSUPPORTED' } });
            }
            var checked = op === 'edit' ? refuseStaleNoteEdit(payload) : Promise.resolve(null);
            return checked.then(function (refusal) {
                if (refusal) return refusal;
                return stage(route, body).then(function (answer) {
                    if (answer && answer.status === 200 && typeof deps.afterNoteStaged === 'function') {
                        try { deps.afterNoteStaged(anchor); } catch (e) { /* the grid marker follows at the next refresh */ }
                    }
                    return answer;
                });
            });
        }

        return {
            isActive: isActive,
            postFreeText: postFreeText,
            fetchCell: fetchCell,
            fetchFragment: fetchFragment,
            notesHook: {
                isActive: isActive,
                write: writeNote,
                cellParams: function () { return readsLive ? {} : { draftSessionId: session() }; },
                cellView: overlayCell
            }
        };
    }

    // ---- the commit ------------------------------------------------------------------------------------------------------

    function liveVersionOf(clash) {
        return clash && isObject(clash.live) && typeof clash.live.version === 'number' ? clash.live.version : null;
    }

    /** The dialog's answer is sent only when it answers exactly the clashes shown, each with an answer it may have. */
    function validResolutions(clashes, answer) {
        if (!Array.isArray(answer) || answer.length !== clashes.length) return false;
        for (var i = 0; i < clashes.length; i++) {
            var clash = clashes[i], given = null;
            for (var j = 0; j < answer.length; j++) { if (isObject(answer[j]) && answer[j].changeId === clash.changeId) { given = answer[j]; break; } }
            if (!given) return false;
            if (given.choice === 'keepLive') continue;
            if (given.choice !== 'useDraft' || clash.keepLiveOnly === true) return false;
            var version = liveVersionOf(clash);
            if (version === null || given.liveVersion !== version) return false;
        }
        return true;
    }

    function messageOf(body) {
        if (!isObject(body)) return null;
        if (typeof body.message === 'string' && body.message !== '') return body.message;
        // The handlers answer either a code (ANNOTATION_CLASHES) or a sentence in the user's language.
        return typeof body.error === 'string' && body.error !== '' && !/^[A-Z0-9_]+$/.test(body.error) ? body.error : null;
    }

    /**
     * deps: { saveAll() -> Promise<boolean>, sessionId() -> number|null,
     *         request(method, url, body?) -> Promise<{ status, body }>, choose(clashes, context) -> Promise<resolutions|null> }
     * commit({ commitUrl, payload }) resolves (never rejects) with
     *   { committed: true, data }                                   the handler's success body
     *   { committed: false, reason: 'unsaved' }                     text could not be saved/staged: nothing was asked
     *   { committed: false, reason: 'cancelled' }                   the dialog was cancelled: nothing was committed
     *   { committed: false, reason: 'failed', status, message }     the server refused; nothing was applied
     *   { committed: false, reason: 'unknown', status: 0, message } no answer: the commit may or may not have happened
     */
    function createCommitFlow(deps) {
        deps = deps || {};
        var running = null;

        async function previewClashes(sessionId) {
            if (sessionId === null) return [];
            try {
                var answer = await deps.request('GET', API + 'Draft/CommitPreview?draftSessionId=' + sessionId);
                var clashes = answer && answer.status === 200 && isObject(answer.body) ? answer.body.clashes : null;
                return Array.isArray(clashes) ? clashes.filter(isObject) : [];
            } catch (e) {
                return [];         // the commit re-checks everything itself and answers 409 with the list
            }
        }

        async function run(options) {
            var flushed = false;
            try { flushed = (await deps.saveAll()) === true; } catch (e) { flushed = false; }
            if (!flushed) return { committed: false, reason: 'unsaved' };

            var payload = isObject(options.payload) ? options.payload : {};
            var sessionId = positiveInt(payload.draftSessionId);
            if (sessionId === null) { try { sessionId = positiveInt(deps.sessionId()); } catch (e) { sessionId = null; } }

            var clashes = await previewClashes(sessionId);
            var previous = null;
            var asked = 0;
            for (;;) {
                var resolutions = [];
                if (clashes.length > 0) {
                    var shown = clashes;
                    var answer = null;
                    try { answer = await deps.choose(shown, { again: asked > 0, previous: previous }); } catch (e) { answer = null; }
                    asked++;
                    if (!validResolutions(shown, answer)) return { committed: false, reason: 'cancelled' };
                    resolutions = answer;
                    previous = {};
                    for (var i = 0; i < shown.length; i++) {
                        for (var j = 0; j < answer.length; j++) {
                            if (answer[j].changeId === shown[i].changeId) {
                                previous[shown[i].changeId] = { choice: answer[j].choice, seenVersion: liveVersionOf(shown[i]) };
                            }
                        }
                    }
                }

                var body = {};
                Object.keys(payload).forEach(function (key) { body[key] = payload[key]; });
                body.annotationResolutions = resolutions;
                var response;
                try {
                    response = await deps.request('POST', options.commitUrl, body);
                } catch (e) {
                    return { committed: false, reason: 'unknown', status: 0, message: null };
                }
                var status = response && typeof response.status === 'number' ? response.status : 0;
                var data = response && isObject(response.body) ? response.body : null;
                if (status === 409 && data && data.error === 'ANNOTATION_CLASHES' && Array.isArray(data.clashes)
                    && data.clashes.filter(isObject).length > 0) {
                    clashes = data.clashes.filter(isObject);        // nothing was applied: ask again with what is live now
                    continue;
                }
                if (status === 200 && data && data.success === true) return { committed: true, data: data };
                if (status === 0 || status >= 500 || (status === 200 && !data)) {
                    return { committed: false, reason: 'unknown', status: status, message: messageOf(data) };
                }
                return { committed: false, reason: 'failed', status: status, message: messageOf(data) };
            }
        }

        function commit(options) {
            if (running) return running;
            var mine = run(options || {}).then(
                function (result) { if (running === mine) running = null; return result; },
                function () { if (running === mine) running = null; return { committed: false, reason: 'unknown', status: 0, message: null }; });
            running = mine;
            return mine;
        }

        return { commit: commit, isRunning: function () { return running !== null; } };
    }

    /**
     * The lines of a commit's partial report: the page's own three (skipped, no permission, issue — unchanged wording)
     * and the annotation ones. labels = { skipped, unauthorized, issue, annotationUnauthorized, annotationRejected,
     * notPublished ("{0} ...") }. An empty list = a clean commit.
     */
    function summaryLines(data, labels, describeAnchor) {
        data = isObject(data) ? data : {};
        labels = labels || {};
        var lines = [];
        function list(value) { return Array.isArray(value) ? value.filter(isObject) : []; }
        function coord(cell) { return cell.label || (cell.rowId + ' @ ' + cell.date); }
        function place(refused) {
            var text = '';
            try { text = typeof describeAnchor === 'function' ? describeAnchor(refused.anchor) : ''; } catch (e) { text = ''; }
            return text || (isObject(refused.anchor) ? String(refused.anchor.date || '') : '');
        }
        list(data.skipped).forEach(function (cell) { lines.push(labels.skipped + ' ' + coord(cell)); });
        list(data.unauthorized).forEach(function (cell) { lines.push(labels.unauthorized + ' ' + coord(cell)); });
        list(data.issues).forEach(function (issue) { lines.push(labels.issue + ' ' + coord(issue) + ' — ' + issue.message); });
        list(data.annotationsUnauthorized).forEach(function (refused) { lines.push(labels.annotationUnauthorized + ' ' + place(refused)); });
        list(data.annotationsRejected).forEach(function (refused) { lines.push(labels.annotationRejected + ' ' + place(refused)); });
        if (typeof data.annotationsNotPublished === 'number' && data.annotationsNotPublished > 0) {
            lines.push(String(labels.notPublished || '{0}').replace('{0}', String(data.annotationsNotPublished)));
        }
        return lines;
    }

    var core = {
        overlayCell: overlayCell,
        createStaging: createStaging,
        createCommitFlow: createCommitFlow,
        summaryLines: summaryLines,
        validResolutions: validResolutions
    };

    // ---- Node guard (unit tests); the browser part below never runs there -------------------------------------------
    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') {
        return;
    }
    if (document.documentElement.getAttribute('data-calendar-modes') !== 'on' || window.CalendarDraftCommit) {
        return;
    }

    // ---- browser wiring ----------------------------------------------------------------------------------------------

    function t(key, fallback) {
        var value = (window.AppLocalizer || {})[key];
        return typeof value === 'string' && value !== '' ? value : fallback;
    }

    function token() {
        var input = document.querySelector('input[name="__RequestVerificationToken"]');
        return input ? input.value : '';
    }

    function request(method, url, body, signal) {
        var headers = { 'X-Requested-With': 'XMLHttpRequest' };
        var init = { method: method, signal: signal || undefined, credentials: 'same-origin', cache: 'no-store', headers: headers };
        if (method === 'POST') {
            headers['Content-Type'] = 'application/json';
            headers.RequestVerificationToken = token();
            init.keepalive = true;         // a staged save in flight survives a navigation the guard allowed (as the live save does)
            init.body = JSON.stringify(body === undefined ? {} : body);
        }
        return fetch(url, init).then(function (response) {
            var type = (response.headers && response.headers.get('content-type')) || '';
            if (type.indexOf('json') === -1) return { status: response.status, body: null };
            return response.json().then(
                function (parsed) { return { status: response.status, body: parsed }; },
                function () { return { status: response.status, body: null }; });
        });
    }

    /** The caller's own active draft on this page, as the server rendered it (null off draft). Read at call time. */
    function sessionId() {
        var modes = window.CalendarModes;
        var config = modes && typeof modes.config === 'function' ? modes.config() : null;
        return config ? positiveInt(config.draftSessionId) : null;
    }

    var lastNotesAnchor = null;
    document.addEventListener('calendar:cell-notes-opened', function (event) {
        lastNotesAnchor = event && event.detail && event.detail.anchor ? event.detail.anchor : null;
    });

    var staging = createStaging({
        sessionId: sessionId,
        request: request,
        notify: function (message) {
            if (window.Toast && typeof window.Toast.error === 'function') window.Toast.error(message);
            else if (window.FeedbackModal && typeof window.FeedbackModal.show === 'function') window.FeedbackModal.show('error', message);
        },
        notesAnchor: function () { return lastNotesAnchor; },
        inactiveMessage: function () { return t('Calendar_Error_DraftInactive', 'This draft is no longer active. Refresh and try again.'); },
        afterNoteStaged: function (anchor) {
            // The cell's "draft" marker: the fragment is fetched with the session id (see calendar-annotations.js).
            var target = anchor || lastNotesAnchor;
            var annotations = window.CalendarAnnotations;
            if (target && annotations && typeof annotations.refreshAnchor === 'function') annotations.refreshAnchor(target);
        }
    });
    window.CalendarDraftStaging = staging;

    var flow = createCommitFlow({
        saveAll: function () {
            var guard = window.CalendarEditGuard;
            return guard && typeof guard.saveAll === 'function' ? Promise.resolve(guard.saveAll()) : Promise.resolve(true);
        },
        sessionId: sessionId,
        request: request,
        choose: function (clashes, context) {
            var dialog = window.CalendarClashDialog;
            // Without the dialog a clash cannot be answered: nothing is committed.
            return dialog && typeof dialog.choose === 'function' ? dialog.choose(clashes, context) : Promise.resolve(null);
        }
    });

    function show(type, message, options) {
        if (window.FeedbackModal && typeof window.FeedbackModal.show === 'function') window.FeedbackModal.show(type, message, options);
    }

    function describe(anchor) {
        var dialog = window.CalendarClashDialog;
        return dialog && typeof dialog.describeAnchor === 'function' ? dialog.describeAnchor(anchor) : '';
    }

    /**
     * The three pages' commit button (switch on). options = { commitUrl, payload: { draftSessionId }, exitUrl, button }.
     * A committed draft leaves its button disabled: the session is over, and a second commit would only be refused.
     */
    async function commit(options) {
        options = options || {};
        var button = options.button || null;
        if (button) button.disabled = true;
        var result = await flow.commit({ commitUrl: options.commitUrl, payload: options.payload });
        if (result.committed) {
            var lines = summaryLines(result.data, {
                skipped: t('Draft_CommitSkippedLabel', 'Changed underneath you:'),
                unauthorized: t('Draft_CommitUnauthorizedLabel', 'Not permitted:'),
                issue: t('Draft_CommitIssueLabel', 'Validation issue:'),
                annotationUnauthorized: t('DraftCommit_AnnotationUnauthorized', 'Note not published (no permission):'),
                annotationRejected: t('DraftCommit_AnnotationRejected', 'Note not published:'),
                notPublished: t('DraftCommit_NotPublished', '{0} draft notes were not published because notes are switched off.')
            }, describe);
            if (lines.length === 0) {
                if (options.exitUrl) window.location.href = options.exitUrl;
                return result;
            }
            show('warning', t('Draft_CommitPartialMessage', 'Your draft was committed. Some cells were skipped and are listed below \u2014 re-draft them if you still want the change.'), {
                detail: lines.join('\n'),
                action: options.exitUrl ? { label: t('Draft_ReturnToLive', 'Return to live board'), url: options.exitUrl } : undefined
            });
            return result;
        }
        if (result.reason === 'unsaved') {
            show('warning', t('DraftCommit_SaveFirst', 'Some text could not be saved. Save or discard it, then commit the draft again.'));
        } else if (result.reason === 'failed') {
            show('error', result.message || t('Error_FailedToUpdate', 'Failed to update'));
        } else if (result.reason === 'unknown') {
            show('error', t('DraftCommit_Unknown', 'The server did not answer. Reload the page to see whether the draft was committed.'));
        }
        if (button) button.disabled = false;
        return result;
    }

    window.CalendarDraftCommit = { commit: commit, isRunning: flow.isRunning };

    function connect() {
        if (!staging.isActive()) return;
        var notes = window.CalendarCellNotes;
        if (notes && typeof notes.setDraftHook === 'function') notes.setDraftHook(staging.notesHook);
        var editor = window.CalendarFreeTextEditor;
        if (editor && typeof editor.setDraftLabel === 'function') editor.setDraftLabel(true);
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', connect);
    else connect();
})();
