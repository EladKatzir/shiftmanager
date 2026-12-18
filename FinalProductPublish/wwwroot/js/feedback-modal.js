// wwwroot/js/feedback-modal.js
// Post-action acknowledgment modal for TempData success/error/warning/info messages.
// Uses a separate DOM element from confirm-modal.js to avoid state conflicts.
//
// API:
//   FeedbackModal.show(type, message)
//   FeedbackModal.show(type, message, { detail, errorId, retry })
//
// Options:
//   detail   string   Collapsible secondary text (e.g. validation breakdown, dev-only stack).
//   errorId  string   Correlation/request ID. Rendered monospace with a copy-to-clipboard button.
//   retry    function Optional retry callback. If provided, a "Retry" secondary button appears.

(function () {
  'use strict';

  var MODAL_ID = 'js-feedback-modal';

  // Localized strings by language. Mirrors the Feedback_* keys in SharedResources.resx /
  // SharedResources.he-IL.resx so Razor pages can render the same labels server-side.
  var STRINGS = {
    en: {
      ok: 'OK',
      success: 'Success',
      error: 'Error',
      warning: 'Warning',
      info: 'Info',
      showDetails: 'Show details',
      hideDetails: 'Hide details',
      errorId: 'Error ID',
      copy: 'Copy',
      copied: 'Copied',
      retry: 'Retry'
    },
    he: {
      ok: 'אישור',
      success: 'הצלחה',
      error: 'שגיאה',
      warning: 'אזהרה',
      info: 'מידע',
      showDetails: 'הצג פרטים',
      hideDetails: 'הסתר פרטים',
      errorId: 'מזהה שגיאה',
      copy: 'העתק',
      copied: 'הועתק',
      retry: 'נסה שוב'
    }
  };

  // Severity icons (same SVGs as toast-notifications.js, but larger)
  var ICONS = {
    success: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M22 11.08V12a10 10 0 1 1-5.93-9.14"></path><polyline points="22 4 12 14.01 9 11.01"></polyline></svg>',
    info: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="10"></circle><line x1="12" y1="16" x2="12" y2="12"></line><line x1="12" y1="8" x2="12.01" y2="8"></line></svg>',
    warning: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M10.29 3.86L1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z"></path><line x1="12" y1="9" x2="12" y2="13"></line><line x1="12" y1="17" x2="12.01" y2="17"></line></svg>',
    error: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="10"></circle><line x1="15" y1="9" x2="9" y2="15"></line><line x1="9" y1="9" x2="15" y2="15"></line></svg>'
  };

  function getStrings() {
    var lang = document.documentElement.lang || 'en';
    return lang.startsWith('he') ? STRINGS.he : STRINGS.en;
  }

  function escapeHtml(str) {
    if (typeof str !== 'string') return '';
    var div = document.createElement('div');
    div.textContent = str;
    return div.innerHTML;
  }

  // ----------------------------------------------------------------------
  // Opening over another modal.
  //
  // A feedback dialog is raised by something the user just did, often from inside a page's own modal. Two
  // things must hold there, and neither may depend on the page doing anything:
  //
  // 1. Stacking. A page modal is at --z-modal and its backdrop at --z-modal-backdrop. A dialog at the same
  //    layer loses to that modal on DOM order, and its own backdrop (one layer lower) sits UNDER the page
  //    modal, so a click outside the dialog lands on the page modal's backdrop instead. Both elements are
  //    therefore raised above --z-modal (the token, so it follows the design scale; the fallback is its
  //    current value). Inline style, because the stylesheets that define .modal / .modal-backdrop are
  //    shared and must not change.
  // 2. Page scroll lock. Every dialog locks body scrolling while open. Closing must hand back what the body
  //    had before, not '': the page modal underneath may already hold the lock, and unlocking under it lets
  //    the page scroll behind a modal that is still open. The first dialog to open records the value and the
  //    last one to close restores it; owners are tracked per dialog element, so re-opening an open dialog
  //    or closing twice cannot unbalance it.
  // ----------------------------------------------------------------------
  var Z_BACKDROP = 'calc(var(--z-modal, 1050) + 1)';
  var Z_DIALOG = 'calc(var(--z-modal, 1050) + 2)';

  function raiseAboveModals(modal, backdrop) {
    backdrop.style.zIndex = Z_BACKDROP;
    modal.style.zIndex = Z_DIALOG;
  }

  var scrollLockOwners = [];
  var bodyOverflowBeforeLock = '';

  function lockPageScroll(owner) {
    if (scrollLockOwners.indexOf(owner) !== -1) return;
    if (scrollLockOwners.length === 0) bodyOverflowBeforeLock = document.body.style.overflow;
    scrollLockOwners.push(owner);
    document.body.style.overflow = 'hidden';
    // The root carries a mark while a dialog is open: justice-panel.css lowers the Justice drawer (z-index 1100) below the dialog's backdrop under it.
    document.documentElement.classList.add('feedback-modal-open');
  }

  function unlockPageScroll(owner) {
    var i = scrollLockOwners.indexOf(owner);
    if (i === -1) return;
    scrollLockOwners.splice(i, 1);
    if (scrollLockOwners.length === 0) {
      document.body.style.overflow = bodyOverflowBeforeLock;
      document.documentElement.classList.remove('feedback-modal-open');
    }
  }

  // Clipboard write with a same-document <textarea> + execCommand fallback for browsers
  // without a secure context (air-gapped IIS sites may serve over HTTP).
  function copyToClipboard(text, sourceBtn, strings) {
    var notify = function (success) {
      if (!success || !sourceBtn) return;
      var orig = sourceBtn.textContent;
      sourceBtn.textContent = strings.copied;
      sourceBtn.disabled = true;
      setTimeout(function () {
        sourceBtn.textContent = orig;
        sourceBtn.disabled = false;
      }, 1500);
    };

    if (navigator.clipboard && window.isSecureContext) {
      navigator.clipboard.writeText(text).then(
        function () { notify(true); },
        function () { notify(false); }
      );
      return;
    }

    var ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    ta.style.left = '-9999px';
    document.body.appendChild(ta);
    ta.select();
    var ok = false;
    try { ok = document.execCommand('copy'); } catch (e) { ok = false; }
    document.body.removeChild(ta);
    notify(ok);
  }

  function getOrCreateModal() {
    var modal = document.getElementById(MODAL_ID);
    if (modal) return modal;

    modal = document.createElement('div');
    modal.id = MODAL_ID;
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-labelledby', MODAL_ID + '-title');
    modal.setAttribute('aria-describedby', MODAL_ID + '-body');
    modal.className = 'modal modal--sm modal--feedback';
    modal.setAttribute('tabindex', '-1');

    modal.innerHTML =
      '<div class="modal__header">' +
        '<h2 class="modal__title" id="' + MODAL_ID + '-title"></h2>' +
      '</div>' +
      '<div class="modal__body" id="' + MODAL_ID + '-body"></div>' +
      '<div class="modal__footer"></div>';

    var backdrop = document.createElement('div');
    backdrop.className = 'modal-backdrop';
    backdrop.id = MODAL_ID + '-backdrop';

    raiseAboveModals(modal, backdrop);
    document.body.appendChild(backdrop);
    document.body.appendChild(modal);
    return modal;
  }

  /**
   * Show the feedback modal.
   * @param {string} type - 'success' | 'error' | 'warning' | 'info'
   * @param {string} message - The feedback message (already localized from server)
   * @param {{detail?: string, errorId?: string, retry?: function}} [options]
   */
  function show(type, message, options) {
    options = options || {};
    var validTypes = { success: 1, error: 1, warning: 1, info: 1 };
    if (!validTypes[type]) type = 'info';

    var strings = getStrings();
    var modal = getOrCreateModal();
    var backdrop = document.getElementById(MODAL_ID + '-backdrop');

    modal.querySelector('#' + MODAL_ID + '-title').textContent = strings[type] || strings.info;

    // Body: icon + message + optional errorId block + optional collapsible detail panel.
    var icon = ICONS[type] || ICONS.info;
    var bodyHtml = '<div class="feedback-icon">' + icon + '</div>' +
                   '<div class="feedback-message">' + escapeHtml(message) + '</div>';

    if (options.errorId) {
      bodyHtml +=
        '<div class="feedback-error-id">' +
          '<span class="feedback-error-id__label">' + escapeHtml(strings.errorId) + ':</span> ' +
          '<code class="feedback-error-id__value">' + escapeHtml(options.errorId) + '</code> ' +
          '<button type="button" class="feedback-error-id__copy btn btn-sm" data-action="copy-error-id">' +
            escapeHtml(strings.copy) +
          '</button>' +
        '</div>';
    }

    if (options.detail) {
      bodyHtml +=
        '<details class="feedback-detail">' +
          '<summary class="feedback-detail__summary">' + escapeHtml(strings.showDetails) + '</summary>' +
          '<pre class="feedback-detail__content">' + escapeHtml(options.detail) + '</pre>' +
        '</details>';
    }

    var bodyEl = modal.querySelector('#' + MODAL_ID + '-body');
    bodyEl.innerHTML = bodyHtml;

    // Footer: optional retry, then OK, then (rightmost) an optional "go fix it" action link.
    // options.action = { label, url } — navigates to the exact place to fix the failure.
    var footerEl = modal.querySelector('.modal__footer');
    var footerHtml = '';
    if (typeof options.retry === 'function') {
      footerHtml += '<button type="button" class="btn btn-secondary" data-action="retry">' +
                      escapeHtml(strings.retry) +
                    '</button>';
    }
    var hasFix = options.action && options.action.url;
    footerHtml += '<button type="button" class="btn ' + (hasFix ? 'btn-secondary' : 'btn-primary') + '" data-action="ok">' +
                    escapeHtml(strings.ok) +
                  '</button>';
    if (hasFix) {
      footerHtml += '<a class="btn btn-primary" data-action="fix" href="' + escapeHtml(options.action.url) + '">' +
                      escapeHtml(options.action.label || strings.ok) +
                    '</a>';
    }
    footerEl.innerHTML = footerHtml;

    var okBtn = footerEl.querySelector('[data-action="ok"]');
    var retryBtn = footerEl.querySelector('[data-action="retry"]');
    var copyBtn = bodyEl.querySelector('[data-action="copy-error-id"]');
    var detailsEl = bodyEl.querySelector('.feedback-detail');

    modal.className = 'modal modal--sm modal--feedback modal--feedback-' + type;

    modal.classList.add('is-open');
    backdrop.classList.add('is-open');
    lockPageScroll(modal);

    okBtn.focus();

    function close() {
      modal.classList.remove('is-open');
      backdrop.classList.remove('is-open');
      unlockPageScroll(modal);
      cleanup();
    }

    function getFocusables() {
      return modal.querySelectorAll(
        'button:not([disabled]), summary, [href], [tabindex]:not([tabindex="-1"])'
      );
    }

    function handleKey(e) {
      // Consumed: a document-level Escape handler (the Justice drawer's) skips a key that is already defaultPrevented, so Esc closes the dialog only.
      if (e.key === 'Escape') { e.preventDefault(); close(); return; }
      // Enter triggers OK only when OK has focus — avoids accidental dismissal
      // while interacting with retry, copy, or the details summary.
      if (e.key === 'Enter' && document.activeElement === okBtn) {
        close();
        return;
      }
      if (e.key === 'Tab') {
        var focusables = getFocusables();
        if (focusables.length === 0) return;
        e.preventDefault();
        var idx = Array.prototype.indexOf.call(focusables, document.activeElement);
        var nextIdx;
        if (e.shiftKey) {
          nextIdx = idx <= 0 ? focusables.length - 1 : idx - 1;
        } else {
          nextIdx = (idx + 1) % focusables.length;
        }
        focusables[nextIdx].focus();
      }
    }

    function handleBackdropClick(e) {
      if (e.target === backdrop) { close(); }
    }

    function handleCopyClick() {
      copyToClipboard(options.errorId, copyBtn, strings);
    }

    function handleRetryClick() {
      close();
      try { options.retry(); } catch (err) { /* swallow — caller decides what to do on failure */ }
    }

    function handleDetailsToggle() {
      var summary = detailsEl.querySelector('summary');
      if (summary) {
        summary.textContent = detailsEl.open ? strings.hideDetails : strings.showDetails;
      }
    }

    function cleanup() {
      okBtn.removeEventListener('click', close);
      modal.removeEventListener('keydown', handleKey);
      backdrop.removeEventListener('click', handleBackdropClick);
      if (copyBtn) copyBtn.removeEventListener('click', handleCopyClick);
      if (retryBtn) retryBtn.removeEventListener('click', handleRetryClick);
      if (detailsEl) detailsEl.removeEventListener('toggle', handleDetailsToggle);
    }

    okBtn.addEventListener('click', close);
    modal.addEventListener('keydown', handleKey);
    backdrop.addEventListener('click', handleBackdropClick);
    if (copyBtn) copyBtn.addEventListener('click', handleCopyClick);
    if (retryBtn) retryBtn.addEventListener('click', handleRetryClick);
    if (detailsEl) detailsEl.addEventListener('toggle', handleDetailsToggle);
  }

  // ----------------------------------------------------------------------
  // Confirm modal — Promise<boolean> for busy/conflict warnings.
  // Replaces native window.confirm() in shift/chore/on-duty assignment flows.
  // ----------------------------------------------------------------------

  var CONFIRM_MODAL_ID = 'js-feedback-confirm';

  function loc(key, fallback) {
    var v = window.AppLocalizer && window.AppLocalizer[key];
    return (typeof v === 'string' && v.length > 0) ? v : (fallback || key);
  }

  // Map a warning key to its resource type, used as a fallback when the server
  // payload doesn't include a structured Detail block.
  function keyToResourceType(key) {
    switch (key) {
      case 'OVERLAP':
      case 'SHIFT_EXISTS_CONFLICT':
        return 'shift';
      case 'CHORE_CONFLICT':
        return 'chore';
      case 'ONDUTY_CONFLICT':
        return 'onduty';
      case 'HOME_CONFLICT':
        return 'home';
      case 'VACATION_CONFLICT':
        return 'vacation';
      default:
        return null;
    }
  }

  function formatBusyRow(detail) {
    // detail = BusyConflictDetail {
    //   key, category, resourceType, resourceName, date, startTime, endTime
    // }
    if (!detail) return '';

    // Resolve the resource label (e.g., "the chore "paint wall"", "Hakam on-duty")
    var resourceLabel = detail.resourceName || '';
    var rt = (detail.resourceType || '').toLowerCase();
    if (rt === 'shift' && detail.resourceName) {
      resourceLabel = loc('Conflict_Resource_Shift', 'the shift {0}').replace('{0}', detail.resourceName);
    } else if (rt === 'chore' && detail.resourceName) {
      resourceLabel = loc('Conflict_Resource_Chore', 'the chore "{0}"').replace('{0}', detail.resourceName);
    } else if (rt === 'onduty') {
      resourceLabel = loc('Conflict_Resource_OnDuty', '{0} on-duty').replace('{0}', detail.resourceName || '');
    } else if (rt === 'home') {
      resourceLabel = loc('Conflict_Resource_Home', 'home day');
    } else if (rt === 'vacation') {
      resourceLabel = loc('Conflict_Resource_Vacation', 'approved vacation');
    }

    var dateStr = detail.date || '';
    var timeWindow = (detail.startTime && detail.endTime)
      ? (detail.startTime + '–' + detail.endTime)
      : '';

    var template = timeWindow
      ? loc('Conflict_BusyAtAssignment_WithTime', 'User is busy at {0} on {1}, {2}')
      : loc('Conflict_BusyAtAssignment_AllDay', 'User is busy at {0} on {1}');

    return template
      .replace('{0}', resourceLabel)
      .replace('{1}', dateStr)
      .replace('{2}', timeWindow);
  }

  function getOrCreateConfirmModal() {
    var modal = document.getElementById(CONFIRM_MODAL_ID);
    if (modal) return modal;

    modal = document.createElement('div');
    modal.id = CONFIRM_MODAL_ID;
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-labelledby', CONFIRM_MODAL_ID + '-title');
    modal.setAttribute('aria-describedby', CONFIRM_MODAL_ID + '-body');
    modal.className = 'modal modal--sm modal--feedback modal--feedback-warning';
    modal.setAttribute('tabindex', '-1');

    modal.innerHTML =
      '<div class="modal__header">' +
        '<h2 class="modal__title" id="' + CONFIRM_MODAL_ID + '-title"></h2>' +
      '</div>' +
      '<div class="modal__body" id="' + CONFIRM_MODAL_ID + '-body"></div>' +
      '<div class="modal__footer"></div>';

    var backdrop = document.createElement('div');
    backdrop.className = 'modal-backdrop';
    backdrop.id = CONFIRM_MODAL_ID + '-backdrop';

    raiseAboveModals(modal, backdrop);
    document.body.appendChild(backdrop);
    document.body.appendChild(modal);
    return modal;
  }

  /**
   * Show a confirm dialog scoped to busy/conflict warnings.
   * Returns Promise<boolean> — true=proceed, false=cancel.
   *
   * @param {'warning'|'info'} severity
   * @param {{
   *   title?: string,
   *   warnings?: Array<{key, category, resourceType, resourceName, date, startTime, endTime}>,
   *   message?: string,            // fallback when warnings is absent (legacy plain-string callers)
   *   okLabel?: string,
   *   cancelLabel?: string,
   *   destructiveOk?: boolean
   * }} options
   * @returns {Promise<boolean>}
   */
  function confirm(severity, options) {
    options = options || {};
    if (severity !== 'warning' && severity !== 'info') severity = 'warning';

    return new Promise(function (resolve) {
      var modal = getOrCreateConfirmModal();
      var backdrop = document.getElementById(CONFIRM_MODAL_ID + '-backdrop');

      modal.className = 'modal modal--sm modal--feedback modal--feedback-' + severity;

      var title = options.title || loc('Conflict_Title_Warnings', 'Assignment has warnings');
      modal.querySelector('#' + CONFIRM_MODAL_ID + '-title').textContent = title;

      var bodyEl = modal.querySelector('#' + CONFIRM_MODAL_ID + '-body');
      var icon = ICONS[severity] || ICONS.warning;
      var bodyHtml = '<div class="feedback-icon">' + icon + '</div>';

      var warnings = Array.isArray(options.warnings) ? options.warnings : [];

      if (warnings.length > 0) {
        bodyHtml += '<ul class="feedback-conflict-list">';
        warnings.forEach(function (w) {
          var detail = w.detail || null;
          // Map either the detail.resourceType, or fall back to inferring from key
          var rt = (detail && detail.resourceType)
            || keyToResourceType(w.key)
            || 'shift';
          var cls = 'busy-badge--' + escapeHtml(String(rt).toLowerCase());
          var sentence = detail
            ? formatBusyRow(detail)
            : (w.message || w.Message || '');
          bodyHtml += '<li class="feedback-conflict-row">' +
            '<span class="busy-badge ' + cls + '" aria-hidden="true"></span>' +
            '<span class="feedback-conflict-row__text">' + escapeHtml(sentence) + '</span>' +
          '</li>';
        });
        bodyHtml += '</ul>';
      } else if (options.message) {
        // Legacy plain-string code path — preserved during migration.
        bodyHtml += '<div class="feedback-message">' + escapeHtml(options.message) + '</div>';
      }

      bodyEl.innerHTML = bodyHtml;

      var footerEl = modal.querySelector('.modal__footer');
      var okClass = options.destructiveOk ? 'btn btn-danger' : 'btn btn-primary';
      footerEl.innerHTML =
        '<button type="button" class="btn btn-secondary" data-action="cancel">' +
          escapeHtml(options.cancelLabel || loc('Conflict_Cancel', 'Cancel')) +
        '</button>' +
        '<button type="button" class="' + okClass + '" data-action="ok">' +
          escapeHtml(options.okLabel || loc('Conflict_ProceedButton', 'Proceed anyway')) +
        '</button>';

      var okBtn = footerEl.querySelector('[data-action="ok"]');
      var cancelBtn = footerEl.querySelector('[data-action="cancel"]');

      modal.classList.add('is-open');
      backdrop.classList.add('is-open');
      lockPageScroll(modal);

      // Focus Cancel by default — safer than auto-focusing Proceed.
      cancelBtn.focus();

      function close(result) {
        modal.classList.remove('is-open');
        backdrop.classList.remove('is-open');
        unlockPageScroll(modal);
        cleanup();
        resolve(result);
      }

      function getFocusables() {
        return modal.querySelectorAll('button:not([disabled]), [href], [tabindex]:not([tabindex="-1"])');
      }

      function handleKey(e) {
        if (e.key === 'Escape') { e.preventDefault(); close(false); return; }
        if (e.key === 'Enter' && document.activeElement === okBtn) { close(true); return; }
        if (e.key === 'Tab') {
          var focusables = getFocusables();
          if (focusables.length === 0) return;
          e.preventDefault();
          var idx = Array.prototype.indexOf.call(focusables, document.activeElement);
          var nextIdx = e.shiftKey
            ? (idx <= 0 ? focusables.length - 1 : idx - 1)
            : ((idx + 1) % focusables.length);
          focusables[nextIdx].focus();
        }
      }

      function handleBackdrop(e) {
        if (e.target === backdrop) { close(false); }
      }

      function handleOk() { close(true); }
      function handleCancel() { close(false); }

      function cleanup() {
        okBtn.removeEventListener('click', handleOk);
        cancelBtn.removeEventListener('click', handleCancel);
        modal.removeEventListener('keydown', handleKey);
        backdrop.removeEventListener('click', handleBackdrop);
      }

      okBtn.addEventListener('click', handleOk);
      cancelBtn.addEventListener('click', handleCancel);
      modal.addEventListener('keydown', handleKey);
      backdrop.addEventListener('click', handleBackdrop);
    });
  }

  window.FeedbackModal = { show: show, confirm: confirm };
})();
