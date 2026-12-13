/**
 * "Notify relevant people" (LEG-04; D38, AC 19).
 *
 * Nothing is ever sent by saving a note or a Free Text. The Cell Notes panel shows one explicit button (only when the
 * server says `permissions.canNotify`, and never for a date header); pressing it
 *   1. asks  GET  /Api/Calendar/Annotations/NotifyPreview?scope=&kind=&date=&target=[&noteId=]  who would be notified,
 *   2. shows that list (and the people of the cell who cannot see it and are therefore told nothing) in a FeedbackModal
 *      confirmation - Cancel sends nothing,
 *   3. on confirmation posts the preview's token to  POST /Api/Calendar/Annotations/Notify  ({ token }).
 * The server decides everything again on the send (rights, recipients, the text's version). When it answers 409 (the list
 * or the text changed since the preview) the new list is shown once more for a fresh confirmation; it is never sent
 * unseen.
 *
 * The notification never carries the note's text, and this file never reads it: it sends the cell's coordinates only.
 * Every name from the server becomes plain text of the dialog message (FeedbackModal escapes it); no markup is built here.
 * No native alert / confirm: FeedbackModal and Toast only; without FeedbackModal nothing is sent.
 *
 * One request at a time: a second press while a preview or a send is in flight does nothing (and the server sends one
 * notification per recipient per event anyway).
 *
 * Public API (browser, switch on): window.CalendarAnnotationNotify = { open(anchor, opts) -> Promise<outcome> }
 *   anchor = { scope, kind, date, target } (the wire spelling of the annotation endpoints), opts = { noteId? }
 *   outcome = 'sent' | 'partial' | 'cancelled' | 'nobody' | 'busy' | 'failed'
 * Node (tests/js/annotation-notify.test.js) gets the DOM-free pieces through module.exports.
 */
(function () {
    'use strict';

    var API = '/Api/Calendar/Annotations/';
    var MAX_PREVIEWS = 2;   // the first one, and one more after a 409

    function labels() {
        var L;
        try { L = (typeof window !== 'undefined' && window.AppLocalizer) || {}; } catch (e) { L = {}; }
        return {
            action: L.CalendarNotify_Action || 'Notify relevant people',
            willNotify: L.CalendarNotify_WillNotify || 'These people will be notified:',
            cannotSee: L.CalendarNotify_CannotSee || 'These people cannot see this cell and will not be notified:',
            nobody: L.CalendarNotify_Nobody || 'There is nobody to notify for this cell.',
            channels: L.CalendarNotify_Channels || 'They get a notification in the app, and an email according to their own settings. The text of the note is not included.',
            send: L.CalendarNotify_Send || 'Send notification',
            sent: L.CalendarNotify_Sent || 'Notification sent to {0} people.',
            alreadySent: L.CalendarNotify_AlreadySent || 'Everyone on the list was already notified about this text.',
            failed: L.CalendarNotify_Failed || 'The notification could not be sent.',
            partial: L.CalendarNotify_Partial || 'Notification sent to {0} people. {1} could not be notified. Try again to reach them.',
            close: L.Close || 'Close',
            cancel: L.Cancel || 'Cancel'
        };
    }

    function isAnchor(anchor) {
        return !!anchor && typeof anchor.scope === 'string' && anchor.scope !== ''
            && (anchor.kind === 'person' || anchor.kind === 'slot' || anchor.kind === 'duty')
            && typeof anchor.date === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(anchor.date)
            && typeof anchor.target === 'number' && isFinite(anchor.target) && anchor.target >= 0 && Math.floor(anchor.target) === anchor.target;
    }

    /** Notifying is offered for a person's day, a shift slot and a duty slot - never for a date header. */
    function isOffered(anchor) {
        return isAnchor(anchor);
    }

    function previewUrl(anchor, noteId) {
        var url = API + 'NotifyPreview?scope=' + encodeURIComponent(anchor.scope) + '&kind=' + encodeURIComponent(anchor.kind)
            + '&date=' + encodeURIComponent(anchor.date) + '&target=' + encodeURIComponent(String(anchor.target));
        if (typeof noteId === 'number' && noteId > 0 && Math.floor(noteId) === noteId) url += '&noteId=' + noteId;
        return url;
    }

    function names(list) {
        if (!Array.isArray(list)) return [];
        var out = [];
        for (var i = 0; i < list.length; i++) {
            var p = list[i];
            if (p && typeof p.name === 'string' && p.name !== '') out.push(p.name.replace(/[\r\n\u2028\u2029]+/g, ' '));
        }
        return out;
    }

    function bullets(list) {
        return list.map(function (name) { return '\u2022 ' + name; }).join('\n');
    }

    /** The text of the preview dialog: who is notified, who cannot see the cell, how they are told. Plain text. */
    function previewMessage(preview, t) {
        var who = names(preview && preview.recipients);
        var hidden = names(preview && preview.cannotSee);
        // Nobody to notify: an information dialog, which prints its message as ONE paragraph - so no line breaks.
        if (who.length === 0) return hidden.length > 0 ? t.nobody + ' ' + t.cannotSee + ' ' + hidden.join(', ') : t.nobody;
        // The confirmation: one person per line (the line breaks are kept by the scoped rule of
        // calendar-annotations.css while LIST_CLASS is on the body).
        var parts = [t.willNotify + '\n' + bullets(who)];
        if (hidden.length > 0) parts.push(t.cannotSee + '\n' + bullets(hidden));
        parts.push(t.channels);
        return parts.join('\n\n');
    }

    function resultMessage(result, t) {
        var sent = result && typeof result.sent === 'number' ? result.sent : 0;
        return sent > 0 ? t.sent.replace('{0}', String(sent)) : t.alreadySent;
    }

    function canSend(preview) {
        return !!preview && typeof preview.token === 'string' && preview.token !== '' && names(preview.recipients).length > 0;
    }

    /**
     * deps: { request(method, url, body) -> Promise<{ status, body }>, confirm(title, message, okLabel, cancelLabel) -> Promise<boolean>,
     *         info(title, message, closeLabel) -> Promise, toast(kind, message), labels() }
     */
    function createNotifier(deps) {
        var busy = false;

        function fail(response, t) {
            var message = response && response.body && typeof response.body.message === 'string' && response.body.message !== ''
                ? response.body.message : t.failed;
            deps.toast(response && response.status === 409 ? 'warning' : 'error', message);
            return 'failed';
        }

        async function run(anchor, noteId) {
            var t = deps.labels();
            for (var attempt = 0; attempt < MAX_PREVIEWS; attempt++) {
                var previewed = await deps.request('GET', previewUrl(anchor, noteId), null);
                if (!previewed || previewed.status !== 200 || !previewed.body) return fail(previewed, t);
                var preview = previewed.body;
                var message = previewMessage(preview, t);
                if (!canSend(preview)) {
                    await deps.info(t.action, message, t.close);
                    return 'nobody';
                }
                // Cancel (or a closed dialog) sends nothing.
                if (!(await deps.confirm(t.action, message, t.send, t.cancel))) return 'cancelled';

                var posted = await deps.request('POST', API + 'Notify', { token: preview.token });
                if (posted && posted.status === 200) {
                    // Some (or all) of the confirmed people were not reached: say so, never "sent" for them.
                    var missed = posted.body && typeof posted.body.failed === 'number' ? posted.body.failed : 0;
                    var reached = posted.body && typeof posted.body.sent === 'number' ? posted.body.sent : 0;
                    if (missed > 0 && reached === 0) { deps.toast('error', t.failed); return 'failed'; }
                    if (missed > 0) {
                        deps.toast('warning', t.partial.replace('{0}', String(reached)).replace('{1}', String(missed)));
                        return 'partial';
                    }
                    deps.toast('success', resultMessage(posted.body, t));
                    return 'sent';
                }
                // 409: the list or the text changed since the preview. Say so and show the new list (once more).
                if (!posted || posted.status !== 409 || attempt === MAX_PREVIEWS - 1) return fail(posted, t);
                fail(posted, t);
            }
            return 'failed';
        }

        return {
            open: async function (anchor, opts) {
                if (busy) return 'busy';
                if (!isOffered(anchor)) return 'failed';
                busy = true;
                try {
                    return await run({ scope: anchor.scope, kind: anchor.kind, date: anchor.date, target: anchor.target }, opts && opts.noteId);
                } catch (e) {
                    deps.toast('error', deps.labels().failed);
                    return 'failed';
                } finally {
                    busy = false;
                }
            },
            isBusy: function () { return busy; }
        };
    }

    var core = {
        labels: labels,
        isOffered: isOffered,
        previewUrl: previewUrl,
        previewMessage: previewMessage,
        resultMessage: resultMessage,
        canSend: canSend,
        createNotifier: createNotifier
    };

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = core;
    }
    if (typeof window === 'undefined' || typeof document === 'undefined') return;

    // ---- the browser ---------------------------------------------------------------------------------------------

    function request(method, url, body) {
        var init = {
            method: method,
            credentials: 'same-origin',
            headers: { 'X-Requested-With': 'XMLHttpRequest', 'Accept': 'application/json' }
        };
        if (body) {
            init.headers['Content-Type'] = 'application/json';
            init.body = JSON.stringify(body);
        }
        return fetch(url, init).then(function (response) {
            return response.text().then(function (text) {
                var parsed = null;
                try { parsed = text ? JSON.parse(text) : null; } catch (e) { parsed = null; }
                return { status: response.status, body: parsed };
            });
        });
    }

    /** FeedbackModal only. Without it nothing is confirmed, so nothing is sent. */
    function confirmDialog(title, message, okLabel, cancelLabel) {
        var modal = window.FeedbackModal;
        if (!modal || typeof modal.confirm !== 'function') return Promise.resolve(false);
        // The shared dialog prints its message as one paragraph; while this class is on the body, calendar-annotations.css
        // keeps the list's line breaks (and only for this dialog: the class comes off however it is answered).
        document.body.classList.add('cal-notify-dialog-open');
        return Promise.resolve()
            .then(function () { return modal.confirm('info', { title: title, message: message, okLabel: okLabel, cancelLabel: cancelLabel }); })
            .then(function (ok) { return ok === true; })
            .finally(function () { document.body.classList.remove('cal-notify-dialog-open'); });
    }

    function infoDialog(title, message) {
        var modal = window.FeedbackModal;
        if (modal && typeof modal.show === 'function') modal.show('info', message);
        else toast('info', message);
        return Promise.resolve();
    }

    function toast(kind, message) {
        if (window.Toast && typeof window.Toast[kind] === 'function') window.Toast[kind](message);
        else if (typeof window.showToast === 'function') window.showToast(message, kind);
    }

    var notifier = createNotifier({ request: request, confirm: confirmDialog, info: infoDialog, toast: toast, labels: labels });

    window.CalendarAnnotationNotify = {
        open: function (anchor, opts) { return notifier.open(anchor, opts); },
        isOffered: isOffered
    };
})();
