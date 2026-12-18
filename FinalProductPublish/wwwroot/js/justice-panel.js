// =====================================================================
// Justice Panel: slide-in drawer for the calendar pages.
//
// Vanilla JS (ES5, no framework). The drawer's CONTENT is rendered by the server:
//   - the trigger carries data-justice-fragment-url (the Analytics page's Fragment handler for this
//     calendar); the script fetches it as text/html and puts the answer into [data-justice-content];
//   - the trigger also carries data-justice-helper-url (the calendar page itself), the base of the
//     candidate helper: handler=JusticeEligibility ranks the people for a hole, handler=JusticePreview
//     shows what one assignment would do, and "Make it real" calls the calendar's own quick-add helpers.
//
// Everything is handled by ONE set of delegated listeners on the document (the fragment is replaced
// as a whole, and a grid cell outside the drawer opens the candidates too):
//   click:  trigger / close / retry / back / [data-justice-fragment-link] / grid hole / focus item /
//           candidate row / make it real
//   change: [data-justice-fragment-select]   submit: form[data-justice-fragment-form]
//   keydown: Escape
// =====================================================================

(function () {
    'use strict';

    /** @type {HTMLElement|null} */
    var drawer = null;
    /** @type {HTMLElement|null} */
    var trigger = null;
    /** The Analytics Fragment address of this calendar (the first load) and the calendar page's own address (the helper base). */
    var fragmentUrl = '';
    var helperUrl = '';
    /** @type {string|null} */
    var calendarKind = null;

    /**
     * The address the main view was last loaded from SUCCESSFULLY (a tab link, a form): Retry, reopening after a failure and
     * "Make it real" reload it. A failed load never replaces it, so a retry always returns to a view that worked.
     */
    var lastGoodUrl = '';
    /** Sequence numbers: an older answer never overwrites a newer one. */
    var loadSeq = 0;
    var holeSeq = 0;
    var isLoading = false;
    var hasContent = false;
    var loadFailed = false;
    /** True while the candidates view is shown or being fetched: a late fragment must not switch the view away from it. */
    var candidatesActive = false;
    var holeLoading = false;

    /**
     * Candidate fetch state, set by openHole. Drives previewImpact and makeItReal.
     * @type {{shiftInstanceId:number, shiftTypeId:number, date:string, kind:string, moleculeId:number|null, dutyTypeValue:number|null}|null}
     */
    var holeContext = null;
    /** The candidate row whose preview is open: at most one at a time. */
    var expandedRow = null;
    var previewSeq = 0;
    /** Chore-only form state, captured in the candidates view's chore form. */
    var choreTitle = '';
    var choreTypeId = null;
    /** The Where-to-focus item (inside the drawer) that opened the candidates, or null for a grid cell: Back returns the keyboard focus to it. */
    var holeOrigin = null;
    /**
     * What had the keyboard focus inside the drawer when the current load STARTED. It has to be taken before the loading swap hides the content:
     * a browser blurs a focused element whose container stops being rendered, so by the time the answer arrives the focus is on <body>.
     * Kept across loads (a second load starts when the focus is already gone) until the latest one ends.
     */
    var pendingFocus = null;
    /** The timer that hides a closed drawer when its slide-out has ended (open() cancels it). */
    var closeTimer = null;
    /** The slide-out of the drawer lasts 220 ms (justice-panel.css); the hide waits a little longer. */
    var SLIDE_OUT_MS = 240;

    function $(sel, root) {
        return (root || document).querySelector(sel);
    }
    function $all(sel, root) {
        return Array.prototype.slice.call((root || document).querySelectorAll(sel));
    }

    /**
     * Look up a localized string from the page's window.AppLocalizer dictionary
     * (populated by _LocalizationScript.cshtml). Falls back to the supplied default
     * when the page didn't include that script or the key is missing.
     */
    function loc(key, fallback) {
        if (window.AppLocalizer && typeof window.AppLocalizer[key] === 'string') {
            return window.AppLocalizer[key];
        }
        return fallback;
    }

    /**
     * The codes the helper handlers answer with (HTTP 200, JSON { error }): shown as a sentence in the person's language, never as the code.
     * Anything else (a code a newer server adds) is the general failure sentence.
     */
    function serverErrorSentence(code) {
        if (code === 'no_scope') return loc('Justice_Panel_Err_NoScope', 'You don’t have access to this part of the data.');
        if (code === 'no_instance') return loc('Justice_Panel_Err_NoInstance', 'This shift no longer exists. Refresh the calendar and try again.');
        if (code === 'no_molecule' || code === 'other_area') return loc('Justice_Panel_Err_OutOfArea', 'This is outside the area you can see.');
        return loc('Justice_Panel_PreviewLoadFailed', 'Couldn’t compute preview.');
    }

    function setHidden(el, hidden) {
        if (!el) return;
        if (hidden) el.setAttribute('hidden', '');
        else el.removeAttribute('hidden');
    }

    function isOpen() {
        return !!drawer && drawer.classList.contains('justice-drawer--open');
    }

    // -----------------------------------------------------------------
    // Keyboard focus: a view switch or a content replacement must not drop it onto <body> while the person is working in the drawer
    // -----------------------------------------------------------------

    function focusIsInDrawer() {
        return !!drawer && !!document.activeElement && drawer.contains(document.activeElement);
    }

    /** True when `el` sits inside a section of the drawer that is hidden (the loading, error, candidates or content view). */
    function insideHidden(el) {
        for (var n = el; n && n !== drawer; n = n.parentNode) {
            if (n.nodeType === 1 && n.hasAttribute('hidden')) return true;
        }
        return false;
    }

    /** The focus is gone: on the page body, or on something of the drawer that is hidden or removed. A focus the person put elsewhere is not "lost". */
    function focusLost() {
        var active = document.activeElement;
        return !active || active === document.body || (drawer.contains(active) && insideHidden(active));
    }

    function focusElement(el) {
        if (!el || typeof el.focus !== 'function') return;
        try { el.focus({ preventScroll: true }); } catch (err) { el.focus(); }
    }

    /** The fragment root takes the focus: tabindex -1 makes it focusable by script without adding a tab stop. */
    function focusFragmentRoot() {
        var root = fragmentRoot();
        if (!root) return;
        if (!root.hasAttribute('tabindex')) root.setAttribute('tabindex', '-1');
        focusElement(root);
    }

    /** What has the focus inside the drawer, kept in a form that outlives the element: its address or its id. Null when the focus is elsewhere. */
    function rememberFocus() {
        if (!focusIsInDrawer()) return null;
        var el = document.activeElement;
        return {
            href: typeof el.getAttribute === 'function' ? el.getAttribute('href') : null,
            id: typeof el.getAttribute === 'function' ? el.getAttribute('id') : null
        };
    }

    /** After the content was replaced: when the focus was lost, the element with the same address or id gets it, else the fragment root. */
    function restoreFocus(memo) {
        if (!memo || !focusLost()) return;
        var content = $('[data-justice-content]', drawer);
        var same = null;
        if (content && memo.href) {
            $all('[data-justice-fragment-link]', content).forEach(function (a) {
                if (!same && a.getAttribute('href') === memo.href) same = a;
            });
        }
        if (!same && content && memo.id) {
            var byId = document.getElementById(memo.id);
            if (byId && content.contains(byId)) same = byId;
        }
        if (same) focusElement(same);
        else focusFragmentRoot();
    }

    // -----------------------------------------------------------------
    // Open / close and the four views (loading, error, main, candidates)
    // -----------------------------------------------------------------

    /** `focusIn`: opened from the toolbar button, so the keyboard focus moves into the drawer (a grid cell that opens it keeps the focus in the grid). */
    function open(focusIn) {
        if (!drawer) return;
        if (closeTimer) { window.clearTimeout(closeTimer); closeTimer = null; }
        drawer.removeAttribute('hidden');
        drawer.removeAttribute('inert');
        drawer.classList.add('justice-drawer--open');
        drawer.setAttribute('aria-hidden', 'false');
        if (trigger) trigger.setAttribute('aria-expanded', 'true');
        if (focusIn) focusElement($('[data-justice-close]', drawer));

        if (!hasContent && !isLoading) {
            loadFragment(fragmentUrl);
        } else if (loadFailed && !isLoading) {
            // The last load (a tab, a form) failed: opening again goes back to the last view that worked, not to the error.
            loadFragment(lastGoodUrl || fragmentUrl);
        } else if (hasContent) {
            activateChoreHoles();
        }
    }

    function close(returnFocus) {
        if (!drawer) return;
        drawer.classList.remove('justice-drawer--open');
        drawer.setAttribute('aria-hidden', 'true');
        // A closed drawer must not stay in the tab order: inert at once, hidden for good when the slide-out has ended.
        drawer.setAttribute('inert', '');
        if (closeTimer) window.clearTimeout(closeTimer);
        closeTimer = window.setTimeout(function () {
            closeTimer = null;
            if (!isOpen()) drawer.setAttribute('hidden', '');
        }, SLIDE_OUT_MS);
        if (trigger) {
            trigger.setAttribute('aria-expanded', 'false');
            if (returnFocus && typeof trigger.focus === 'function') trigger.focus();
        }
        clearActiveHoleHighlight();
        // The chore-hole markers on the grid reflect the drawer's ranked list: they only make sense while it is open.
        resetChoreHoles();
        // A late candidate answer must not pop the view back open, and the next open should not surprise with stale candidates.
        holeSeq++;
        holeLoading = false;
        showMainView();
    }

    /** The content container announces itself as busy while a fragment is on its way (a screen reader is told, nothing new is shown). */
    function setBusy(busy) {
        var content = $('[data-justice-content]', drawer);
        if (content) content.setAttribute('aria-busy', busy ? 'true' : 'false');
    }

    function showLoading() {
        setBusy(true);
        setHidden($('[data-justice-loading]', drawer), false);
        setHidden($('[data-justice-error]', drawer), true);
        setHidden($('[data-justice-content]', drawer), true);
        setHidden($('[data-justice-candidates-view]', drawer), true);
    }
    function showError(msg) {
        setBusy(false);
        setHidden($('[data-justice-loading]', drawer), true);
        setHidden($('[data-justice-content]', drawer), true);
        setHidden($('[data-justice-candidates-view]', drawer), true);
        var errEl = $('[data-justice-error]', drawer);
        var msgEl = $('[data-justice-error-msg]', drawer);
        if (msgEl) msgEl.textContent = msg || loc('Justice_Panel_LoadFailed', 'Couldn’t load Justice data.');
        setHidden(errEl, false);
    }
    function showMainView() {
        candidatesActive = false;
        if (loadFailed) {
            showError(loc('Justice_Panel_LoadFailed', 'Couldn’t load Justice data.'));
            return;
        }
        if (isLoading && !hasContent) {
            showLoading();
            return;
        }
        setBusy(false);
        setHidden($('[data-justice-loading]', drawer), true);
        setHidden($('[data-justice-error]', drawer), true);
        setHidden($('[data-justice-content]', drawer), false);
        setHidden($('[data-justice-candidates-view]', drawer), true);
    }
    function showCandidatesView() {
        candidatesActive = true;
        setBusy(false);
        setHidden($('[data-justice-loading]', drawer), true);
        setHidden($('[data-justice-error]', drawer), true);
        setHidden($('[data-justice-content]', drawer), true);
        setHidden($('[data-justice-candidates-view]', drawer), false);
    }

    // -----------------------------------------------------------------
    // The fragment: server-rendered tabs, fetched as text/html
    // -----------------------------------------------------------------

    /** A same-site path: one leading slash and a letter ("/Admin/Analytics?..."), no control character or space anywhere. */
    function isSitePath(url) {
        return typeof url === 'string' && /^\/[A-Za-z]/.test(url) && !/[\u0000- \u007f]/.test(url);
    }

    /**
     * Fetch a fragment and put it into [data-justice-content]. Only a REAL fragment is inserted: a redirect (the sign-in page),
     * an error status or a body without the fragment root leaves the content as it was and shows the error state instead.
     */
    function loadFragment(url) {
        if (!drawer) return;
        // BEFORE anything is hidden: the focus is still where the person left it (see pendingFocus).
        var memo = rememberFocus();
        if (memo) pendingFocus = memo;
        if (!isSitePath(url)) {
            isLoading = false;
            loadFailed = true;
            if (!candidatesActive) showLoadError();
            pendingFocus = null;
            return;
        }
        var seq = ++loadSeq;
        isLoading = true;
        loadFailed = false;
        if (!candidatesActive) showLoading();

        window.fetch(url, {
            method: 'GET',
            credentials: 'same-origin',
            headers: { 'Accept': 'text/html' }
        }).then(function (resp) {
            if (!resp || !resp.ok || resp.redirected) throw new Error('HTTP ' + (resp ? resp.status : 0));
            return resp.text();
        }).then(function (text) {
            if (seq !== loadSeq) return;
            if (typeof text !== 'string' || text.indexOf('data-justice-fragment-root') < 0) {
                throw new Error('Not a Justice fragment');
            }
            var content = $('[data-justice-content]', drawer);
            if (!content) throw new Error('No fragment target');
            content.innerHTML = text;
            lastGoodUrl = url;
            hasContent = true;
            isLoading = false;
            loadFailed = false;
            if (isOpen()) activateChoreHoles();
            if (!candidatesActive && !holeLoading) {
                showMainView();
                restoreFocus(pendingFocus);
            }
            pendingFocus = null;
        }).catch(function (err) {
            if (seq !== loadSeq) return;
            isLoading = false;
            loadFailed = true;
            console.error('[Justice] fragment load failed', err);
            if (!candidatesActive && !holeLoading) showLoadError();
            pendingFocus = null;
        });
    }

    /** The error state for a failed load; a person who was working in the drawer lands on Retry instead of <body>. */
    function showLoadError() {
        showError(loc('Justice_Panel_LoadFailed', 'Couldn’t load Justice data.'));
        // Only a focus the swap took (it is on <body> or on something now hidden); a focus the person moved elsewhere during the load stays there.
        if (pendingFocus && focusLost()) focusElement($('[data-justice-retry]', drawer));
    }

    /** Reload the main view: Retry, and after "Make it real" succeeds, so the numbers reflect the new assignment. */
    function refreshPayload() {
        loadFragment(lastGoodUrl || fragmentUrl);
    }

    /** The value of a field: its property, else its attribute, else the empty string. */
    function fieldValue(field) {
        var value = field.value;
        if (value === undefined || value === null) value = field.getAttribute('value');
        return value === undefined || value === null ? '' : String(value);
    }

    /**
     * The "name=value" pairs of every named, enabled field of a form (hidden ones too; an empty value is sent as "name=").
     * `overrides` ({name: value}) replaces the value of a field of that name.
     */
    function serializeForm(form, overrides) {
        var pairs = [];
        $all('input[name], select[name]', form).forEach(function (field) {
            var name = field.getAttribute('name');
            if (!name || field.disabled) return;
            var type = String(field.type || field.getAttribute('type') || '').toLowerCase();
            if (type === 'submit' || type === 'button' || type === 'image' || type === 'reset' || type === 'file') return;
            if ((type === 'checkbox' || type === 'radio') && !field.checked) return;
            var value = fieldValue(field);
            if (overrides && Object.prototype.hasOwnProperty.call(overrides, name)) value = overrides[name];
            pairs.push(encodeURIComponent(name) + '=' + encodeURIComponent(String(value)));
        });
        return pairs.join('&');
    }

    /**
     * Load the form's answer into the drawer: the form's own action, then its fields (a GET form sends them in the query).
     * `from` is the control the submit came from: an Apply inside the custom compare dates sends cmp=custom, whatever the list says
     * (the dates were typed there, so the person means them), but only when both dates are filled.
     */
    function submitFragmentForm(form, from) {
        var action = form.getAttribute('action') || (lastGoodUrl || fragmentUrl).split('?')[0];
        if (!isSitePath(action)) return;
        var overrides = null;
        var custom = from ? closestOf(from, 'details.justice-compare__custom') : null;
        if (custom && form.contains(custom)) {
            var cmpFrom = $('input[name="cmpFrom"]', custom);
            var cmpTo = $('input[name="cmpTo"]', custom);
            if (cmpFrom && cmpTo && fieldValue(cmpFrom) && fieldValue(cmpTo)) overrides = { cmp: 'custom' };
        }
        var query = serializeForm(form, overrides);
        var url = action + (query ? (action.indexOf('?') >= 0 ? '&' : '?') + query : '');
        loadFragment(url);
    }

    // -----------------------------------------------------------------
    // The candidate helper: the calendar page's own handlers
    // -----------------------------------------------------------------

    /** The fragment root now in the drawer, or null before the first fragment has arrived. */
    function fragmentRoot() {
        return drawer ? $('[data-justice-fragment-root]', drawer) : null;
    }

    /**
     * helperUrl + handler + the extra query + the period of the fragment (from / to) and, on the Shifts calendar, its job type.
     * Without a fragment (a grid cell clicked before it arrived) the period and the job type are left out: the calendar's own days apply.
     */
    function buildHelperUrl(handler, extra) {
        if (!helperUrl) return null;
        var url = helperUrl + (helperUrl.indexOf('?') >= 0 ? '&' : '?') + 'handler=' + handler + extra;
        var root = fragmentRoot();
        if (root) {
            var from = root.getAttribute('data-fair-from');
            var to = root.getAttribute('data-fair-to');
            if (from && to) {
                url += '&from=' + encodeURIComponent(from) + '&to=' + encodeURIComponent(to);
            }
            var jt = root.getAttribute('data-fair-jt');
            if (calendarKind === 'shifts' && jt) {
                url += '&JobTypeId=' + encodeURIComponent(jt);
            }
        }
        return url;
    }

    function getJson(url) {
        return window.fetch(url, {
            method: 'GET',
            credentials: 'same-origin',
            headers: { 'Accept': 'application/json' }
        }).then(function (resp) {
            if (!resp || !resp.ok || resp.redirected) throw new Error('HTTP ' + (resp ? resp.status : 0));
            return resp.json();
        });
    }

    /**
     * After a candidate request that failed (an error answer, an unreachable helper, no helper address): a person who opened the list from an item of the drawer
     * (holeOrigin) is not left on <body>. The error block's Retry when that is what is showing, else the item, else the fragment root. A grid cell that opened the
     * list (no holeOrigin) leaves the focus on the calendar.
     */
    function focusAfterHoleFailure() {
        if (!holeOrigin || !focusLost()) return;
        var errEl = $('[data-justice-error]', drawer);
        if (errEl && !errEl.hasAttribute('hidden')) focusElement($('[data-justice-retry]', drawer));
        else if (drawer.contains(holeOrigin) && !insideHidden(holeOrigin)) focusElement(holeOrigin);
        else focusFragmentRoot();
    }

    /**
     * Open the candidates view for a hole. `hole` is {rowId, date} (a grid cell, or a chore / on-duty focus item: the raw data-row-id
     * with its prefix, such as "user-42" or "dutytype-0") or {shiftInstanceId, date} (a shift focus item).
     */
    function openHole(hole, origin) {
        if (!drawer) return;
        // Reset the chore-form state so a stale title from a previous hole can't slip through.
        choreTitle = '';
        choreTypeId = null;
        holeOrigin = origin && inDrawer(origin) ? origin : null;
        if (!isOpen()) open();

        // Highlight the originating cell so the user can correlate drawer and calendar.
        clearActiveHoleHighlight();
        if (hole.rowId) {
            var srcCell = document.querySelector('[data-row-id="' + cssEscape(String(hole.rowId)) + '"][data-date="' + cssEscape(String(hole.date)) + '"]');
            if (srcCell) srcCell.classList.add('js-hole-active');
        }

        // The Shifts handler binds rowId as the ShiftType id (an int) while the grid names its rows "shift-<id>": send the bare id.
        // The Chores and On-call handlers read their own "user-N" / "dutytype-N" ids, so those stay as they are.
        var rowParam = String(hole.rowId);
        var shiftRow = calendarKind === 'shifts' ? /^shift-(\d+)$/.exec(rowParam) : null;
        if (shiftRow) rowParam = shiftRow[1];
        var extra = hole.shiftInstanceId
            ? '&shiftInstanceId=' + encodeURIComponent(String(hole.shiftInstanceId)) + '&date=' + encodeURIComponent(String(hole.date))
            : '&rowId=' + encodeURIComponent(rowParam) + '&date=' + encodeURIComponent(String(hole.date));
        var url = buildHelperUrl('JusticeEligibility', extra);
        if (!url) {
            showError(loc('Justice_Panel_CandidatesLoadFailed', 'Couldn’t load candidates.'));
            focusAfterHoleFailure();
            return;
        }
        var seq = ++holeSeq;
        holeLoading = true;
        candidatesActive = true;
        showLoading();
        getJson(url).then(function (data) {
            if (seq !== holeSeq) return;
            holeLoading = false;
            if (data && data.error) {
                // No instance / no scope: fall back to the main view.
                showMainView();
                focusAfterHoleFailure();
                return;
            }
            holeContext = {
                shiftInstanceId: Number(data.shiftInstanceId || 0),
                shiftTypeId: Number(data.shiftTypeId || 0),
                date: data.date,
                kind: data.kind || 'shift',
                moleculeId: data.moleculeId != null ? Number(data.moleculeId) : null,
                dutyTypeValue: data.dutyTypeValue != null ? Number(data.dutyTypeValue) : null
            };
            renderCandidates(data);
            showCandidatesView();
            showChoreFormIfNeeded();
            // The item that was clicked is hidden now: the person who was working in the drawer continues in the candidates view.
            if (holeOrigin) focusElement($('[data-justice-candidates-back]', drawer));
        }).catch(function (err) {
            if (seq !== holeSeq) return;
            holeLoading = false;
            console.error('[Justice] eligibility fetch failed', err);
            showError(loc('Justice_Panel_CandidatesLoadFailed', 'Couldn’t load candidates.'));
            focusAfterHoleFailure();
        });
    }

    /**
     * The JusticePreview URL with the kind-specific parameters:
     *   shift:  userId, date, shiftInstanceId
     *   chore:  userId, date, choreTypeId (when one is picked)
     *   onduty: userId, date, dutyTypeValue
     */
    function buildPreviewUrl(userId, ctx) {
        if (!ctx) return null;
        var extra = '&userId=' + encodeURIComponent(String(userId)) + '&date=' + encodeURIComponent(String(ctx.date));
        if (ctx.kind === 'shift' && ctx.shiftInstanceId) {
            extra += '&shiftInstanceId=' + encodeURIComponent(String(ctx.shiftInstanceId));
        }
        if (ctx.kind === 'onduty' && ctx.dutyTypeValue != null) {
            extra += '&dutyTypeValue=' + encodeURIComponent(String(ctx.dutyTypeValue));
        }
        if (ctx.kind === 'chore' && choreTypeId) {
            extra += '&choreTypeId=' + encodeURIComponent(String(choreTypeId));
        }
        return buildHelperUrl('JusticePreview', extra);
    }

    // -----------------------------------------------------------------
    // The candidate list
    // -----------------------------------------------------------------

    function renderCandidates(data) {
        var view = $('[data-justice-candidates-view]', drawer);
        if (!view) return;

        var headerLabel = $('[data-justice-candidates-header-label]', view);
        if (headerLabel) {
            // Date label kept LTR so e.g. "2026-05-08" doesn't reverse in Hebrew.
            headerLabel.innerHTML = '<span dir="ltr">' + escape(data.date || '') + '</span>';
        }

        var list = $('[data-justice-candidates-list]', view);
        if (!list) return;
        expandedRow = null;

        var candidates = data.candidates || [];
        var blocked = data.hardBlocked || [];

        if (candidates.length === 0 && blocked.length === 0) {
            list.innerHTML = '<li class="justice-candidates__empty">' +
                escape(loc('Justice_Panel_NoCandidates', 'No eligible candidates.')) + '</li>';
            return;
        }

        var html = '';
        if (candidates.length > 0) {
            // The people are listed fewest-first against the average of their own group; the ones outside that group follow a divider.
            html += '<li class="justice-candidates__heading">' + escape(loc('Justice_Panel_FewestFirst', 'Fewest vs the average first')) + '</li>';
        }
        var dividerShown = false;
        candidates.forEach(function (c) {
            if (c.inPool === false && !dividerShown) {
                dividerShown = true;
                html += '<li class="justice-candidates__divider">' + escape(loc('Justice_Panel_OutsideAverage', 'Not counted in this average')) + '</li>';
            }
            html += candidateRowHtml(c, false);
        });
        if (blocked.length > 0) {
            html += '<li class="justice-candidates__divider">' +
                escape(loc('Justice_Panel_Blocked', 'Blocked')) + '</li>';
            html += blocked.map(function (c) { return candidateRowHtml(c, true); }).join('');
        }
        list.innerHTML = html;
    }

    /** The flag chip of a figure ("▲ +3.0" / "▼ −2.0"): the shared fair-chip look of the tables; nothing when there is no flag. */
    function flagChipHtml(flag, text) {
        if (flag !== 'over' && flag !== 'under') return '';
        return '<span class="fair-chip fair-chip--' + flag + '"><span aria-hidden="true">' + (flag === 'over' ? '▲' : '▼') +
            '</span> <span dir="ltr">' + escape(text) + '</span></span>';
    }

    function candidateRowHtml(c, isBlocked) {
        var avatarHtml = c.avatarUrl
            ? '<img class="justice-candidate__avatar" src="' + escape(c.avatarUrl) + '" alt="" />'
            : '<span class="justice-candidate__avatar justice-candidate__avatar--initials">' + escape(initialsOf(c.displayName)) + '</span>';

        var statusGlyph = isBlocked
            ? '<span class="justice-candidate__status justice-candidate__status--blocked" title="' + escape(c.hardBlockReason || '') + '">⊘</span>'
            : ((c.warnings && c.warnings.length > 0)
                ? '<span class="justice-candidate__status justice-candidate__status--warn" title="' + escape((c.warnings || []).join(', ')) + '">⚠</span>'
                : '<span class="justice-candidate__status justice-candidate__status--ok">✓</span>');

        // Visible reason chips: delegated to the shared EligibilityChip helper (DRY with the chore bottom sheet);
        // guarded so the drawer still renders if the helper failed to load.
        var eligChips = (window.EligibilityChip)
            ? window.EligibilityChip.renderChips({
                hardReasons: c.hardBlockReason ? [c.hardBlockReason] : [],
                warnings: c.warnings || []
            })
            : '';

        // The figures of a ranked person: the total, then the difference from the group's average (a chip when it is flagged).
        var figures = '';
        if (!isBlocked && c.totalLabel != null) {
            figures = '<span class="justice-candidate__total" dir="ltr">' + escape(c.totalLabel) + '</span>';
            var chip = flagChipHtml(c.flag, c.differenceLabel || '');
            figures += chip || (c.differenceLabel ? '<span class="justice-candidate__diff" dir="ltr">' + escape(c.differenceLabel) + '</span>' : '');
        }

        return '<li class="justice-candidate ' + (isBlocked ? 'justice-candidate--blocked' : '') + '" ' +
               'data-justice-candidate-user="' + escape(String(c.userId)) + '" ' +
               'data-justice-candidate-blocked="' + (isBlocked ? '1' : '0') + '">' +
            '<button type="button" class="justice-candidate__row" ' +
            (isBlocked ? 'disabled aria-disabled="true"' : '') + '>' +
                avatarHtml +
                '<span class="justice-candidate__main">' +
                    '<span class="justice-candidate__name">' + escape(c.displayName || '') + '</span>' +
                    '<span class="justice-candidate__meta">' +
                        figures +
                        statusGlyph +
                        eligChips +
                    '</span>' +
                '</span>' +
            '</button>' +
            '<div class="justice-candidate__preview" data-justice-preview hidden></div>' +
        '</li>';
    }

    // -----------------------------------------------------------------
    // What-if preview + Make it real
    // -----------------------------------------------------------------

    function previewImpact(userId, rowEl) {
        if (!holeContext) return;
        if (expandedRow && expandedRow !== rowEl) {
            // Collapse the previously-expanded preview before opening a new one.
            collapsePreview(expandedRow);
        }
        expandedRow = rowEl;

        var pane = $('[data-justice-preview]', rowEl);
        if (!pane) return;
        pane.removeAttribute('hidden');
        pane.innerHTML = '<div class="justice-preview__loading">…</div>';

        var url = buildPreviewUrl(userId, holeContext);
        if (!url) { pane.innerHTML = '<div class="justice-preview__error">' + escape(loc('Justice_Panel_PreviewLoadFailed', 'Couldn’t compute preview.')) + '</div>'; return; }

        var seq = ++previewSeq;
        getJson(url).then(function (data) {
            if (seq !== previewSeq) return;
            renderPreview(pane, userId, data);
        }).catch(function (err) {
            if (seq !== previewSeq) return;
            console.error('[Justice] preview fetch failed', err);
            pane.innerHTML = '<div class="justice-preview__error">' +
                escape(loc('Justice_Panel_PreviewLoadFailed', 'Couldn’t compute preview.')) + '</div>';
        });
    }

    function collapsePreview(rowEl) {
        var pane = $('[data-justice-preview]', rowEl);
        if (pane) pane.setAttribute('hidden', '');
        if (expandedRow === rowEl) expandedRow = null;
    }

    /**
     * The preview shows the server's own sentences (totalText, averageText), exactly as the tables print the figures, and the
     * candidate's chip after the assignment with its "after this" label.
     */
    function renderPreview(pane, userId, data) {
        if (!data || data.error) {
            pane.innerHTML = '<div class="justice-preview__error">' + escape(serverErrorSentence(data && data.error)) + '</div>';
            return;
        }

        // Chore CTA is disabled until the title input has a non-empty value.
        // Shifts/onduty have no such gate (they don't need a user-supplied title).
        var choreBlocked = holeContext && holeContext.kind === 'chore' && !choreTitle.trim();
        var disabledAttrs = choreBlocked ? ' disabled aria-disabled="true"' : '';

        var chip = flagChipHtml(data.flagAfter, data.chipAfter || '');

        pane.innerHTML =
            '<div class="justice-preview">' +
                '<div class="justice-preview__row">' +
                    '<span class="justice-preview__value" dir="auto">' + escape(data.totalText || '') + '</span>' +
                '</div>' +
                '<div class="justice-preview__row">' +
                    '<span class="justice-preview__value" dir="auto">' + escape(data.averageText || '') + '</span>' +
                '</div>' +
                (chip
                    ? '<div class="justice-preview__row">' + chip +
                      ' <span class="justice-preview__label">' + escape(loc('Justice_Panel_AfterThis', 'after this')) + '</span></div>'
                    : '') +
                '<div class="justice-preview__cta">' +
                    '<button type="button" class="btn btn-primary"' + disabledAttrs +
                    ' data-justice-make-real data-justice-user="' + escape(String(userId)) + '">' +
                        '<span aria-hidden="true">➜</span> ' + escape(loc('Justice_Panel_MakeItReal', 'Make it real')) +
                    '</button>' +
                '</div>' +
            '</div>';
    }

    /**
     * Branch by calendarKind. All three kinds delegate to the existing global quick-add
     * helpers (calendar-inline-edit.js) so notifications, override flow, and audit logs match
     * the rest of the calendar UI exactly: Justice never becomes a parallel write path.
     *
     * Double-submit protection: disable all "Make it real" buttons for the same user before
     * dispatching. The quick-add helpers catch their own errors and never reject: a success refreshes the grid in
     * place (no page reload), and a failed or cancelled assignment (an error toast, a declined override or
     * capacity confirm) resolves as well. Every outcome therefore lands in afterAssignment, which reloads the
     * payload and drops back to the main view; the .catch re-enable is a safety net for a helper that does reject.
     */
    function makeItReal(userId) {
        if (!holeContext) return;
        // BEFORE the buttons are disabled: a browser blurs a focused control that becomes disabled, and the confirm dialog of an override takes the focus and
        // never gives it back, so by the time the helper answers the focus is on <body> and only this memo tells that the person was working in the drawer.
        var hadFocus = focusIsInDrawer();

        var allMakeBtns = $all('[data-justice-make-real][data-justice-user="' + escape(String(userId)) + '"]', drawer);
        allMakeBtns.forEach(function (btn) {
            btn.disabled = true;
            btn.setAttribute('aria-disabled', 'true');
        });
        function reEnableMakeBtns() {
            allMakeBtns.forEach(function (btn) {
                btn.disabled = false;
                btn.removeAttribute('aria-disabled');
            });
            // The button the person pressed gets the focus back when the disabling took it (nothing changed: they can press it again).
            if (hadFocus && allMakeBtns.length && focusLost()) focusElement(allMakeBtns[0]);
        }
        // Every outcome (assigned, failed, declined) lands here: the payload is reloaded and the main view returns. A person who had the focus in the drawer
        // gets it on the fragment root when the new fragment arrives (restoreFocus with a memo that names nothing), unless they moved it elsewhere meanwhile.
        function afterAssignment() {
            if (hadFocus && !pendingFocus) pendingFocus = { href: null, id: null };
            refreshPayload();
            showMainView();
        }

        if (calendarKind === 'shifts' && typeof window.quickAddShift === 'function') {
            // Pass the specific hole's shiftInstanceId so the assignment fills THIS instance, not an
            // arbitrary same-ShiftType+Date instance in another company of the molecule.
            window.quickAddShift(holeContext.shiftTypeId, holeContext.date, userId, undefined, undefined, holeContext.shiftInstanceId)
                .then(afterAssignment)
                .catch(function () { reEnableMakeBtns(); });
            return;
        }

        if (calendarKind === 'onduty' && typeof window.quickAddOnDuty === 'function') {
            if (holeContext.dutyTypeValue == null) {
                reEnableMakeBtns();
                showError(loc('Justice_Panel_MissingDutyType', 'Duty type unavailable — open this cell on the calendar.'));
                return;
            }
            // Pass holeContext.moleculeId so the override-token canonical at QuickAddOnDuty
            // matches what Justice's eligibility handler signed.
            window.quickAddOnDuty(holeContext.date, userId, holeContext.dutyTypeValue, holeContext.moleculeId)
                .then(afterAssignment)
                .catch(function () { reEnableMakeBtns(); });
            return;
        }

        if (calendarKind === 'chores' && typeof window.quickAddChore === 'function') {
            var title = choreTitle.trim();
            if (!title) {
                // Defense-in-depth: the button should be disabled when title is empty.
                reEnableMakeBtns();
                return;
            }
            window.quickAddChore(holeContext.date, userId, title, choreTypeId || null)
                .then(afterAssignment)
                .catch(function () { reEnableMakeBtns(); });
            return;
        }

        // Unknown calendar kind: re-enable so the user can retry.
        reEnableMakeBtns();
    }

    // -----------------------------------------------------------------
    // Chore form (type select + title input)
    // -----------------------------------------------------------------

    /** Show the chore form when the current hole is a chore; otherwise hide it. */
    function showChoreFormIfNeeded() {
        var form = $('[data-justice-chore-form]', drawer);
        if (!form) return;
        if (!holeContext || holeContext.kind !== 'chore') {
            setHidden(form, true);
            return;
        }

        // Populate the chore-type <select> by cloning options from the page's hidden quickentry select.
        // The quickentry select carries molecule-scoped chore types: the same set users see in the
        // bottom-sheet chore creation flow. Idempotent: only populate once per drawer lifetime.
        var typeSelect = $('[data-justice-chore-type-select]', form);
        if (typeSelect && typeSelect.options.length <= 1) {
            var srcSelect = document.getElementById('choreTypeSelect-quickentry');
            if (srcSelect) {
                Array.prototype.slice.call(srcSelect.options).forEach(function (opt) {
                    if (!opt.value) return;  // skip the empty placeholder option
                    var o = document.createElement('option');
                    o.value = opt.value;
                    o.textContent = opt.textContent;
                    typeSelect.appendChild(o);
                });
            }
        }

        // Wire change/input handlers idempotently: flag instances to avoid duplicate listeners.
        if (typeSelect && !typeSelect._justiceWired) {
            typeSelect._justiceWired = true;
            typeSelect.addEventListener('change', function () {
                choreTypeId = typeSelect.value ? parseInt(typeSelect.value, 10) : null;
                var ti = $('[data-justice-chore-title-input]', form);
                if (ti) {
                    var selectedText = typeSelect.options[typeSelect.selectedIndex]
                        ? typeSelect.options[typeSelect.selectedIndex].textContent.trim() : '';
                    // Auto-fill title from selected type: same pattern the bottom sheet uses.
                    ti.value = selectedText;
                    choreTitle = selectedText;
                    syncMakeRealButtonState();
                }
                // The chore's weight depends on its type: an open preview is computed again with the type that was just picked.
                if (expandedRow) {
                    var pickedUser = parseInt(expandedRow.getAttribute('data-justice-candidate-user'), 10);
                    if (!isNaN(pickedUser)) previewImpact(pickedUser, expandedRow);
                }
            });
        }

        var titleInput = $('[data-justice-chore-title-input]', form);
        if (titleInput) {
            // Always reset the input value when the form is freshly shown.
            titleInput.value = '';
            if (!titleInput._justiceWired) {
                titleInput._justiceWired = true;
                titleInput.addEventListener('input', function () {
                    choreTitle = titleInput.value;
                    syncMakeRealButtonState();
                });
            }
        }

        // Reset the type select to "no type" each time we show the form for a new hole.
        if (typeSelect) typeSelect.selectedIndex = 0;

        setHidden(form, false);
    }

    /** Reflect choreTitle non-empty state on every Make-it-real button currently rendered. */
    function syncMakeRealButtonState() {
        if (!holeContext || holeContext.kind !== 'chore') return;
        var blocked = !choreTitle.trim();
        $all('[data-justice-make-real]', drawer).forEach(function (btn) {
            btn.disabled = blocked;
            if (blocked) btn.setAttribute('aria-disabled', 'true');
            else btn.removeAttribute('aria-disabled');
        });
    }

    // -----------------------------------------------------------------
    // The calendar grid's markers
    // -----------------------------------------------------------------

    /** Reset every chore-hole marker on the grid. */
    function resetChoreHoles() {
        $all('[data-justice-row-kind="chore"][data-justice-hole="1"]').forEach(function (el) {
            el.setAttribute('data-justice-hole', '0');
        });
    }

    /**
     * Promote the chore-eligible grid cells that match the "Where to focus" items now in the drawer to active holes, so the
     * calendar's chore markers stay consistent with the drawer's ranked suggestions (and not every empty cell is a hole).
     * Called after each fragment is inserted and when the drawer is opened again.
     */
    function activateChoreHoles() {
        resetChoreHoles();
        if (!drawer) return;
        $all('.justice-focus-list__item[data-justice-hole-kind="chore"]', drawer).forEach(function (item) {
            var rowId = item.getAttribute('data-justice-hole-rowid');
            var date = item.getAttribute('data-justice-hole-date');
            if (!rowId || !date) return;
            var cell = document.querySelector(
                '[data-row-id="' + cssEscape(rowId) + '"][data-date="' + cssEscape(date) + '"][data-justice-cell-eligible="1"]'
            );
            if (cell) cell.setAttribute('data-justice-hole', '1');
        });
    }

    function clearActiveHoleHighlight() {
        $all('.js-hole-active').forEach(function (el) { el.classList.remove('js-hole-active'); });
    }

    // -----------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------

    function initialsOf(name) {
        if (!name) return '?';
        var parts = String(name).trim().split(/\s+/).slice(0, 2);
        return parts.map(function (p) { return p.charAt(0).toUpperCase(); }).join('');
    }

    function escape(s) {
        return String(s == null ? '' : s)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    /**
     * CSS.escape polyfill subset: handles digits / dots / hyphens common in our row ids
     * and dates. Falls back to native CSS.escape when available.
     */
    function cssEscape(s) {
        if (typeof window.CSS !== 'undefined' && typeof window.CSS.escape === 'function') {
            return window.CSS.escape(s);
        }
        return String(s).replace(/([\\#.\[\]()*+?,'":!=<>|/])/g, '\\$1');
    }

    function closestOf(target, selector) {
        return target && typeof target.closest === 'function' ? target.closest(selector) : null;
    }

    function inDrawer(el) {
        return !!(drawer && el && drawer.contains(el));
    }

    // -----------------------------------------------------------------
    // Events (all delegated on the document)
    // -----------------------------------------------------------------

    function onClick(e) {
        var target = e.target;

        // The toolbar button toggles the drawer.
        var trig = closestOf(target, '[data-justice-trigger]');
        if (trig) {
            e.preventDefault();
            if (isOpen()) close(true);
            else open(true);
            return;
        }

        // Close and Retry.
        if (closestOf(target, '[data-justice-close]') && inDrawer(target)) {
            e.preventDefault();
            close(true);
            return;
        }
        if (closestOf(target, '[data-justice-retry]') && inDrawer(target)) {
            e.preventDefault();
            // The candidate list may be what failed: its flag would keep the fragment's answer from switching the view back.
            candidatesActive = false;
            holeSeq++;
            holeLoading = false;
            clearActiveHoleHighlight();
            refreshPayload();
            return;
        }

        // Back arrow inside the candidates view.
        var back = closestOf(target, '[data-justice-candidates-back]');
        if (back && inDrawer(back)) {
            e.preventDefault();
            leaveCandidates();
            return;
        }

        // A tab, basis, row-mode or drill link inside the fragment: the drawer loads it, the calendar does not navigate.
        var link = closestOf(target, '[data-justice-fragment-link]');
        if (link && inDrawer(link)) {
            var href = link.getAttribute('href');
            e.preventDefault();
            if (isSitePath(href)) loadFragment(href);
            return;
        }

        // A calendar cell marked as a hole (outside the drawer): open the candidates for it.
        var cell = closestOf(target, '[data-justice-hole="1"]');
        if (cell && !closestOf(target, '[data-justice-drawer]')) {
            var rowId = cell.getAttribute('data-row-id');
            var date = cell.getAttribute('data-date');
            if (rowId && date) {
                e.preventDefault();
                openHole({ rowId: rowId, date: date });
                return;
            }
        }

        // A "Where to focus" item (rendered by the server inside the fragment): shift items name the instance,
        // chore and on-duty items carry the row id with its "user-N" / "dutytype-N" prefix.
        var focusItem = closestOf(target, '.justice-focus-list__item');
        if (focusItem && inDrawer(focusItem)) {
            e.preventDefault();
            var focusDate = focusItem.getAttribute('data-justice-hole-date');
            var focusKind = focusItem.getAttribute('data-justice-hole-kind') || 'shift';
            if (!focusDate) return;
            if (focusKind === 'shift') {
                var shiftInstanceId = focusItem.getAttribute('data-justice-hole-shift-instance');
                if (shiftInstanceId) openHole({ shiftInstanceId: shiftInstanceId, date: focusDate }, focusItem);
            } else {
                var focusRowId = focusItem.getAttribute('data-justice-hole-rowid');
                if (focusRowId) openHole({ rowId: focusRowId, date: focusDate }, focusItem);
            }
            return;
        }

        // Candidate row click: preview the impact.
        var candRow = closestOf(target, '.justice-candidate__row');
        if (candRow && inDrawer(candRow)) {
            if (candRow.disabled || candRow.getAttribute('aria-disabled') === 'true') return;
            e.preventDefault();
            var liEl = closestOf(candRow, '.justice-candidate');
            if (!liEl) return;
            if (expandedRow === liEl) {
                // Toggle off if already expanded.
                collapsePreview(liEl);
                return;
            }
            var userId = parseInt(liEl.getAttribute('data-justice-candidate-user'), 10);
            if (!isNaN(userId)) previewImpact(userId, liEl);
            return;
        }

        // Make-it-real button: enforce the disabled state to prevent double-submit and honour the chore-title guard.
        var makeBtn = closestOf(target, '[data-justice-make-real]');
        if (makeBtn) {
            e.preventDefault();
            if (makeBtn.disabled || makeBtn.getAttribute('aria-disabled') === 'true') return;
            var makeUser = parseInt(makeBtn.getAttribute('data-justice-user'), 10);
            if (!isNaN(makeUser)) makeItReal(makeUser);
        }
    }

    /** A control of the fragment with data-justice-fragment-select (the compare list, the desk-mode list): its form is sent as it stands. */
    function onChange(e) {
        var select = closestOf(e.target, '[data-justice-fragment-select]');
        if (!select || !inDrawer(select)) return;
        var form = closestOf(select, 'form');
        if (!form) return;
        if (select.value === 'custom') {
            // "Custom" has no answer until the dates are given: the full page waits for Apply too (justice.js). Show the dates, ask for nothing.
            var custom = $('details.justice-compare__custom', form);
            if (custom) {
                custom.setAttribute('open', '');
                var firstDate = $('input[type="date"]', custom);
                if (firstDate && typeof firstDate.focus === 'function') firstDate.focus();
            }
            return;
        }
        submitFragmentForm(form);
    }

    /** Apply on the custom period, Enter in a date: the form does not navigate the calendar away, the drawer loads its answer. */
    function onSubmit(e) {
        var form = closestOf(e.target, 'form[data-justice-fragment-form]');
        if (!form || !inDrawer(form)) return;
        e.preventDefault();
        // event.submitter is the Apply button (also for Enter in a date); a browser without it is read from the focused control.
        submitFragmentForm(form, e.submitter || document.activeElement);
    }

    /**
     * Back and Esc in the candidates view: the main view again. A late candidate answer is dropped, the cell highlight goes, and the focus
     * (when it was in the drawer) returns to the item that was opened, or to the fragment root when there is none.
     */
    function leaveCandidates() {
        var hadFocus = focusIsInDrawer();
        holeSeq++;
        holeLoading = false;
        showMainView();
        clearActiveHoleHighlight();
        if (!hadFocus) return;
        if (holeOrigin && drawer.contains(holeOrigin) && !insideHidden(holeOrigin)) focusElement(holeOrigin);
        else focusFragmentRoot();
    }

    function onKeydown(e) {
        // An Esc that something else already handled (a date picker, a dialog) is theirs: it does not also close the drawer.
        if (e.key !== 'Escape' || !drawer || e.defaultPrevented || !isOpen()) return;
        var candidatesEl = $('[data-justice-candidates-view]', drawer);
        if (candidatesEl && !candidatesEl.hasAttribute('hidden')) {
            leaveCandidates();
            return;
        }
        // The focus goes back to the trigger when it was inside the drawer, or when a loading swap just took it from there (it is on <body> and a load
        // or a candidate request that the person started from the drawer is still running); a focus the person put elsewhere stays.
        close(focusIsInDrawer() || ((!!pendingFocus || (holeLoading && !!holeOrigin)) && focusLost()));
    }

    function init() {
        trigger = document.querySelector('[data-justice-trigger]');
        drawer = document.querySelector('[data-justice-drawer]');
        if (!trigger || !drawer) return;

        // Portal the drawer to <body>. The partial renders it inside .cal-toolbar, which is
        // position:sticky with z-index:var(--z-sticky) (1020), a stacking context. A position:fixed
        // descendant has its z-index resolved WITHIN that context, so the drawer's z-index:1100 was
        // capped at the toolbar's 1020 slot and the sticky calendar header (1022, in the sibling
        // .excel-calendar context) painted over it. Re-parenting to <body> puts the drawer in the
        // root stacking context where its 1100 dominates as intended. Same pattern as the tooltip
        // portal in site.js. Idempotent across the calendar's in-place grid refreshes.
        if (drawer.parentElement !== document.body) {
            document.body.appendChild(drawer);
        }

        fragmentUrl = trigger.getAttribute('data-justice-fragment-url') || '';
        helperUrl = trigger.getAttribute('data-justice-helper-url') || '';
        calendarKind = trigger.getAttribute('data-justice-kind');

        document.addEventListener('click', onClick);
        document.addEventListener('change', onChange);
        document.addEventListener('submit', onSubmit);
        document.addEventListener('keydown', onKeydown);
        // The calendar redraws its grid in place: the chore-hole markers are put on the new cells again.
        document.addEventListener('calendar:grid-refreshed', function () {
            if (hasContent && isOpen()) activateChoreHoles();
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
