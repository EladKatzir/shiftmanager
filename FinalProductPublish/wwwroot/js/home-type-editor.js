/**
 * /Admin/HomeTypes page behaviour: the one editor card for "new" and "edit", the people list of a rotation and the per-user override editor.
 * The rule preview and the week checkboxes live in home-type-calendar.js; this file only fills the inputs and fires the events it listens to.
 *
 * NOTE: All functions use const arrow expressions (not function declarations) to prevent
 * NUglify/WebOptimizer from hoisting them out of scope during minification.
 */
(function () {
    'use strict';

    const byId = (id) => document.getElementById(id);
    const fire = (el, type) => el.dispatchEvent(new Event(type, { bubbles: true }));
    const csv = (value) => (value || '').split(',').map((s) => s.trim()).filter((s) => s !== '');

    const editor = byId('home-type-editor');
    const form = byId('home-type-form');
    const anchorInput = form ? form.querySelector('[name=RuleAnchor]') : null;
    const defaultAnchor = anchorInput ? anchorInput.value : '';

    const setChecked = (name, values) => {
        const wanted = new Set(values.map(String));
        form.querySelectorAll('input[name=' + name + ']').forEach((box) => { box.checked = wanted.has(box.value); });
    };

    /** Shows the editor card in create mode (no data) or in edit mode (data of the clicked row). */
    const openEditor = (data) => {
        if (!editor || !form) return;
        const editing = !!data;
        const title = byId('home-type-editor-title');
        if (title) title.textContent = editing ? title.dataset.editTitle : title.dataset.createTitle;
        byId('home-type-edit-id').value = editing ? data.id : '0';
        form.elements.Name.value = editing ? data.name : '';
        form.elements.NameHe.value = editing ? data.nameHe : '';

        // The cycle first: changing it rebuilds the week checkboxes (home-type-calendar.js), which are then set below.
        const cycle = form.elements.RuleCycleWeeks;
        cycle.value = editing ? data.cycleWeeks : '4';
        fire(cycle, 'input');
        setChecked('RuleHomeDays', editing ? csv(data.homeDays) : []);
        setChecked('RuleWeekOffsets', editing ? csv(data.weekOffsets) : ['0']);
        if (anchorInput) {
            anchorInput.value = editing && data.anchor ? data.anchor : defaultAnchor;
            anchorInput.dataset.original = editing && data.anchor ? data.anchor : '';
            fire(anchorInput, 'change');
        }

        byId('home-type-create-btn').hidden = editing;
        byId('home-type-save-btn').hidden = !editing;
        editor.hidden = false;
        editor.scrollIntoView({ behavior: 'smooth', block: 'start' });
        form.elements.Name.focus({ preventScroll: true });
    };

    const closeEditor = () => { if (editor) editor.hidden = true; };

    // ---- per-user override editor (Task 27)
    const overrideEditor = byId('override-editor');

    const openOverrideEditor = async (userId, homeTypeId, displayName) => {
        const nameSpan = byId('override-user-name');
        if (nameSpan) nameSpan.textContent = displayName || '';
        const dates = byId('override-dates');
        try {
            const r = await fetch('/Admin/HomeTypes?handler=GetOverride&userId=' + encodeURIComponent(userId) + '&homeTypeId=' + encodeURIComponent(homeTypeId), { credentials: 'same-origin' });
            dates.value = r.ok ? ((await r.json()).dates || []).join(', ') : '';
        } catch (e) {
            dates.value = '';
        }
        overrideEditor.dataset.userId = userId;
        overrideEditor.dataset.homeTypeId = homeTypeId;
        overrideEditor.hidden = false;
        // .modal is visibility:hidden / opacity:0 until .is-open (components.css): clearing [hidden] alone left the editor invisible.
        overrideEditor.classList.add('is-open');
    };

    const closeOverrideEditor = () => { if (overrideEditor) { overrideEditor.classList.remove('is-open'); overrideEditor.hidden = true; } };

    // The message is written by the server on the modal (data-save-failed), in the page's language.
    const failedText = () => (overrideEditor && overrideEditor.dataset.saveFailed) || 'Could not save the override.';

    const showError = (message) => {
        if (window.FeedbackModal && typeof window.FeedbackModal.show === 'function') window.FeedbackModal.show('error', message);
        else if (window.Toast && typeof window.Toast.error === 'function') window.Toast.error(message);
    };

    const saveOverride = async () => {
        const datesRaw = byId('override-dates').value || '';
        const dates = datesRaw.split(',').map((s) => s.trim()).filter(Boolean);
        const tokenInput = document.querySelector('input[name=__RequestVerificationToken]');
        try {
            const r = await fetch('/Admin/HomeTypes?handler=SaveOverride', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': tokenInput ? tokenInput.value : '' },
                credentials: 'same-origin',
                body: JSON.stringify({
                    userId: parseInt(overrideEditor.dataset.userId, 10),
                    homeTypeId: parseInt(overrideEditor.dataset.homeTypeId, 10),
                    dates: dates
                })
            });
            if (!r.ok) {
                showError(failedText() + ' (HTTP ' + r.status + ')');
                return;
            }
            location.reload();
        } catch (e) {
            showError(failedText());
        }
    };

    document.addEventListener('click', (e) => {
        const target = e.target && e.target.closest ? e.target : null;
        if (!target) return;

        if (target.closest('#home-type-new-btn')) { openEditor(null); return; }
        if (target.closest('#home-type-cancel-btn')) { closeEditor(); return; }

        const edit = target.closest('[data-home-type-edit]');
        if (edit) {
            openEditor({
                id: edit.dataset.homeTypeId,
                name: edit.dataset.name || '',
                nameHe: edit.dataset.nameHe || '',
                cycleWeeks: edit.dataset.cycleWeeks || '4',
                homeDays: edit.dataset.homeDays,
                weekOffsets: edit.dataset.weekOffsets,
                anchor: edit.dataset.anchor || ''
            });
            return;
        }

        const users = target.closest('[data-home-type-users]');
        if (users) {
            const row = byId('user-section-' + users.dataset.homeTypeUsers);
            if (row) row.hidden = !row.hidden;
            return;
        }

        const override = target.closest('[data-home-type-override]');
        if (override) {
            openOverrideEditor(override.dataset.userId, override.dataset.homeTypeId, override.dataset.userName);
            return;
        }
        if (target.closest('#override-cancel-btn')) { closeOverrideEditor(); return; }
        if (target.closest('#override-save-btn')) { saveOverride(); }
    });
})();
