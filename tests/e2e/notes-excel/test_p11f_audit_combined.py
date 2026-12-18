"""Plan 11 + home-type sync + Justice, COMBINED build only: the browser checks that no single feature branch can show (``test_p11f_audit_combined.py``).

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 5 --only "test_p11f_audit_combined*"``.  Lanes 2-5 only, never lane 1, never the live :5000 database.
``--arg sections=a,b`` runs only the named sections (default: all; ``viewers`` needs the rows of ``announcements`` and ``hometypes`` of the SAME run).
Builds on ``test_p11b_audit`` (its ``Run``, audit-row readers and viewer probes); every audit row is read back from the lane DB with read-only SELECTs.

Sections (a failing or crashing section is RECORDED as a problem and the run continues):
  announcements  the merge's fix: ``/Admin/Announcements`` toggle active / inactive answers a redirect and shows the success flash message on the page
                 (it used to store LocalizedString objects in TempData: an error page AFTER the change and its audit row were saved).  Both directions, English
                 and Hebrew, through the page's own buttons; the redirect (POST 302 -> GET 200), the blocking FeedbackModal text (the resx string of the
                 culture), the status badge, the DB flag, exactly ONE ``AnnouncementActiveChanged`` row per toggle.
  hometypes      the hometype branch and plan 11 B1 / B2 / B3 meet on the real ``/Admin/HomeTypes`` page: create a home type, assign a person, change its rule and
                 save, "update the calendars now" (the banner's Resync), Generate (beyond the sync horizon, and overwrite), deactivate / activate, unassign,
                 delete.  Each action writes exactly ONE named hand-written row (HomeTypeCreated, HomeTypeUsersAssigned, HomeTypeUpdated,
                 HomeTypeGenerated with Details ``Mode=Resync`` for Resync, HomeTypeGenerated with ``Mode=<RegenerationMode>`` for Generate,
                 HomeTypeActiveChanged x2, HomeTypeUserUnassigned, HomeTypeDeleted) and NO ``Auto:ShiftAssignment:*`` / ``Auto:ShiftInstance:*`` row although
                 the sync really removed / created the person's HOME rows (the DB's HOME-row ids before / after prove the work happened: a vacuous "no
                 rows" is a failure).  Auto rows of ``AppUser`` and ``HomeType`` itself are legitimate and recorded.
  viewers        ``/Admin/AuditLog`` and ``/Owner/Hub/AuditSearch`` render those rows (their localized action label, the description, the plain-text
                 ``Mode=...`` details in the <pre> block, the Field / Before / After table of the Auto rows) in light, dark and Hebrew RTL, measure the contrast,
                 and "Hide automatic" (page, pagination, CSV) leaves exactly the hand-written rows of the run.

Fixture writes (``db.fixture_write``, labelled ``QA-p11f-...``, removed again) are used ONLY where the product has no UI path:
  * ``UPDATE HomeTypes SET LastGeneratedAt = NULL`` - the product clears its "update the calendars now" banner on every sync (edit, assign, toggle), so no UI
    action leaves the banner on; a rotation whose people were assigned "before the sync existed" is exactly that state, and the banner's real button is then
    clicked.
  * the cleanup of the rows the app itself created (HOME assignments / instances / shift types, home types, announcements) by id floor / label.
The AUDIT rows this run causes are left in place on purpose (they are the evidence; the lane DB is a throw-away copy).

Evidence: the ``evidence`` JSON (every audit row seen per step, the redirect chain and flash of each toggle, the viewer states), screenshots of the viewers in
each theme, ``fixture_writes.jsonl``.
"""
import datetime
import os
import re
import xml.etree.ElementTree as ET

import common
import db
import ui
import test_p11b_audit as p
from probe_kit import Section, check, has_hebrew, preferred_language, restore_preferred_language, set_culture

TAGS = ("p11", "p11f", "audit", "combined", "hometype", "announcements")
DEFAULT = False

HERE = os.path.dirname(os.path.abspath(__file__))
RESX_DIR = os.path.normpath(os.path.join(HERE, "..", "..", "..", "Resources"))

_RESX = {}


def resx(culture):
    """The resx of the checkout that runs the harness (``en`` / ``he``) as ``{key: value}`` - the expected UI strings are read, never retyped."""
    if culture not in _RESX:
        name = "SharedResources.resx" if culture == "en" else "SharedResources.he-IL.resx"
        root = ET.parse(os.path.join(RESX_DIR, name)).getroot()
        _RESX[culture] = {d.get("name"): (d.findtext("value") or "") for d in root.iter("data")}
    return _RESX[culture]


def label_of(culture, action):
    """The words the viewers show for ``action`` (``AuditLabels.ActionLabel``: the resx ``AuditAction_<action>``, else the raw action)."""
    return resx(culture).get("AuditAction_" + action) or action


FLASH_JS = r"""() => {
  const b = document.body, m = document.getElementById('js-feedback-modal'), msg = m && m.querySelector('.feedback-message');
  return {
    path: location.pathname + location.search, title: document.title, lang: document.documentElement.getAttribute('lang'), dir: document.documentElement.getAttribute('dir'),
    toast: {success: b.dataset.toastSuccess || '', error: b.dataset.toastError || '', warning: b.dataset.toastWarning || '', info: b.dataset.toastInfo || ''},
    modal: m ? {open: m.classList.contains('is-open'), cls: m.className, text: msg ? msg.textContent.trim() : null} : null,
    devError: /An unhandled exception occurred|InvalidOperationException|System\.Text\.Json/.test(document.body.innerText || ''),
  };
}"""

MODAL_OPEN_JS = "() => { const m = document.getElementById('js-feedback-modal'); return !!m && m.classList.contains('is-open'); }"
MODAL_CLOSED_JS = "() => { const m = document.getElementById('js-feedback-modal'); return !m || !m.classList.contains('is-open'); }"
CONFIRM_OPEN_SEL = "#js-confirm-modal.is-open"

ROWS_JS = r"""() => Array.from(document.querySelectorAll('table.audit-table > tbody > tr:not(.details-row)')).map(tr => {
  const tds = tr.querySelectorAll(':scope > td'); const norm = (e) => ((e && e.textContent) || '').replace(/\s+/g, ' ').trim();
  const t = tr.querySelector('.audit-details-toggle');
  // the description is the cell before the last one (the IP address) on BOTH viewers (the owner search has one more column, the entity id); the "Additional details" toggle is not part of it
  const cell = tds[tds.length - 2].cloneNode(true); cell.querySelectorAll('.audit-details-toggle').forEach(b => b.remove());
  return {action: norm(tr.querySelector('.action-badge')), entity: norm(tr.querySelector('.entity-type')), desc: norm(cell), toggle: t ? t.getAttribute('aria-controls') : null};
})"""

# the action label sits on a gradient (background-image), which the solid-colour CONTRAST_JS of test_p11b_audit cannot see: every stop of the gradient is measured against the text
BADGE_CONTRAST_JS = r"""(sel) => {
  const parse = (c) => { const m = c.match(/rgba?\(([^)]+)\)/); if (!m) return null; const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number);
    return {r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1}; };
  const over = (t, b) => { const a = t.a + b.a * (1 - t.a); if (a === 0) return {r: 0, g: 0, b: 0, a: 0};
    return {r: (t.r * t.a + b.r * b.a * (1 - t.a)) / a, g: (t.g * t.a + b.g * b.a * (1 - t.a)) / a, b: (t.b * t.a + b.b * b.a * (1 - t.a)) / a, a}; };
  const solid = (el) => { const layers = []; for (let e = el; e; e = e.parentElement) { const c = parse(getComputedStyle(e).backgroundColor);
      if (c && c.a > 0) { layers.push(c); if (c.a >= 1) break; } }
    let base = {r: 255, g: 255, b: 255, a: 1}; for (let i = layers.length - 1; i >= 0; i--) base = over(layers[i], base); return base; };
  const lum = (c) => { const f = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); }; return 0.2126 * f(c.r) + 0.7152 * f(c.g) + 0.0722 * f(c.b); };
  const out = [];
  for (const el of Array.from(document.querySelectorAll(sel))) {
    if (!el.offsetParent) continue;
    const text = (el.textContent || '').trim(); if (!text) continue;
    const cs = getComputedStyle(el); const fg = parse(cs.color);
    const stops = (cs.backgroundImage.match(/rgba?\([^)]*\)/g) || []).map(parse).filter(Boolean);
    const under = solid(el.parentElement);
    const backs = stops.length ? stops.map(s => over(s, under)) : [solid(el)];
    const ratios = backs.map(b => { const f = over(fg, b); const l1 = lum(f), l2 = lum(b); return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05); });
    out.push({text: text.slice(0, 40), ratio: Math.min(...ratios), color: cs.color, gradient: stops.length > 0, bg: backs.map(b => `rgb(${Math.round(b.r)}, ${Math.round(b.g)}, ${Math.round(b.b)})`).join(' -> ')});
  }
  return out;
}"""

PRE_TEXTS_JS = r"""() => Array.from(document.querySelectorAll('pre.details-pre')).filter(e => e.offsetParent).map(e => e.textContent.trim())"""
NEXT_PAGE_JS = r"""(n) => !!Array.from(document.querySelectorAll('.pagination-buttons a')).find(a => (a.getAttribute('href') || '').includes('PageNumber=' + n))"""


def norm(text):
    return re.sub(r"\s+", " ", text or "").strip()


# ---- the page's own flash message and redirect ------------------------------------------------------------------------------------------------
def settle_flash(page, timeout=20000):
    """Wait for the blocking FeedbackModal the layout opens from TempData, read the page, dismiss the modal.  -> the FLASH_JS dict (``modal`` None if none opened)."""
    try:
        page.wait_for_function(MODAL_OPEN_JS, timeout=timeout)
    except Exception:  # noqa: BLE001 - a missing flash is a finding of the caller, not a crash
        return page.evaluate(FLASH_JS)
    state = page.evaluate(FLASH_JS)
    page.locator('#js-feedback-modal [data-action="ok"]').click()
    page.wait_for_function(MODAL_CLOSED_JS, timeout=timeout)
    return state


def click_and_follow(page, click, confirm=False):
    """Run ``click()`` (a real click on a submit button) and follow the form post -> redirect -> page.  ``confirm`` accepts the app's confirm modal first.
    -> the responses seen (url, status, method, location) in order."""
    seen = []

    def on_response(r):
        try:
            seen.append({"url": r.url, "status": r.status, "method": r.request.method, "location": r.headers.get("location"), "type": r.request.resource_type})
        except Exception:  # noqa: BLE001 - a response that went away is not evidence
            pass

    page.on("response", on_response)
    try:
        with page.expect_navigation(wait_until="load", timeout=60000):
            click()
            if confirm:
                page.wait_for_selector(CONFIRM_OPEN_SEL, timeout=10000)
                page.locator('#js-confirm-modal [data-action="confirm"]').click()
        page.wait_for_load_state("networkidle")
    finally:
        page.remove_listener("response", on_response)
    return seen


def doc_chain(seen, path_part):
    """The POST / redirect / GET documents of ``seen`` that concern ``path_part`` (the page's path), without sub-resources."""
    return [x for x in seen if x["type"] == "document" and path_part.lower() in x["url"].lower()]


def home_ids(user):
    """The ids of the user's HOME-family assignments (HOME, HOME_AM, HOME_PM): the before / after sets prove the sync really removed / created rows."""
    return {r["Id"] for r in db.q(
        "SELECT sa.Id FROM ShiftAssignments sa JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId JOIN ShiftTypes st ON st.Id = si.ShiftTypeId "
        "WHERE sa.UserId = ? AND st.Key LIKE 'HOME%'", (user,))}


LEGIT_AUTO_ENTITIES = ("HomeType", "HomeTypeOverride", "AppUser", "User", "Users")


# ==============================================================================================================================
# (a) /Admin/Announcements: the toggle's flash message
# ==============================================================================================================================
def sec_announcements(run):
    page = run.pages[p.ACTOR]
    problems, L = run.problems, run.label
    ev = run.evidence.setdefault("announcements", {})
    fl = {"Announcements": p.max_id("Announcements")}
    run.cleanups.append(("announcements", lambda: p.purge(run, "Announcements", "Id > ?", (fl["Announcements"],))))
    title = f"{L}-ann"
    url = "/Admin/Announcements"

    set_culture(page.context, "en-US")
    ui.goto(page, url)
    page.fill("#title", title)
    page.fill("#announcementContent", f"{L} ANNOUNCE-BODY")
    floor = p.audit_floor()
    click_and_follow(page, lambda: page.locator("form[action*='handler=Create'] button[type=submit]").click())
    flash = settle_flash(page)
    ann = db.scalar("SELECT Id FROM Announcements WHERE Title = ?", (title,))
    check(problems, bool(ann), "announcements: the QA announcement was not created through the page")
    ev["create"] = {"flash": flash.get("modal"), "rows": [p.compact(x) for x in p.rows_after(floor)]}
    if not ann:
        return
    check(problems, bool(flash.get("modal")) and flash["modal"]["text"] == resx("en")["Success_AnnouncementCreated"],
          f"announcements create: the success flash should read {resx('en')['Success_AnnouncementCreated']!r}: {flash.get('modal')!r}")

    active = db.scalar("SELECT IsActive FROM Announcements WHERE Id = ?", (ann,))
    check(problems, active == 1, f"announcements: a new announcement is active: {active!r}")
    for culture, mode in (("en-US", "en"), ("he-IL", "he")):
        set_culture(page.context, culture)
        ui.goto(page, url)
        for want_active in (False, True):                      # both directions: deactivate, then activate again
            tag = f"{mode}-{'deactivate' if not want_active else 'activate'}"
            row = page.locator("tr", has_text=title).first
            btn = row.locator("form[action*='handler=ToggleActive'] button[type=submit]")
            check(problems, btn.count() == 1, f"announcements {tag}: the row of the QA announcement should have ONE toggle button: {btn.count()}")
            floor = p.audit_floor()
            seen = click_and_follow(page, lambda: btn.click())
            flash = settle_flash(page)
            rows = p.rows_after(floor)
            p.note_rows(run.evidence, f"announcements/{tag}", rows)
            chain = doc_chain(seen, "/Admin/Announcements")
            post = [x for x in chain if x["method"] == "POST"]
            gets = [x for x in chain if x["method"] == "GET" and x["status"] == 200]
            res = ev.setdefault(tag, {})
            res.update({"chain": [(x["method"], x["status"], x["location"]) for x in chain], "flash": flash.get("modal"), "toast": flash.get("toast"), "path": flash.get("path"),
                        "lang": flash.get("lang"), "dir": flash.get("dir")})
            # the response is a REDIRECT (not an error page): POST 302 to the page itself, then a 200 GET of it
            check(problems, len(post) == 1 and post[0]["status"] == 302 and (post[0]["location"] or "").split("?")[0].rstrip("/").lower().endswith("/admin/announcements"),
                  f"announcements {tag}: the toggle POST should answer a 302 redirect to /Admin/Announcements: {res['chain']!r}")
            check(problems, bool(gets) and not [x for x in seen if x["status"] >= 500], f"announcements {tag}: the page after the redirect should answer 200 and nothing may answer 5xx: {[(x['method'], x['status'], x['url'][-60:]) for x in seen if x['type'] == 'document' or x['status'] >= 500]!r}")
            check(problems, (flash.get("path") or "").split("?")[0].lower() == "/admin/announcements" and not flash.get("devError"),
                  f"announcements {tag}: the browser should end on /Admin/Announcements, not an error page: {flash.get('path')!r} devError={flash.get('devError')!r}")
            expect = resx(mode)["Success_AnnouncementActivated" if want_active else "Success_AnnouncementDeactivated"]
            modal = flash.get("modal") or {}
            check(problems, modal.get("text") == expect, f"announcements {tag}: the success flash should read {expect!r}: {modal.get('text')!r}")
            check(problems, "modal--feedback-success" in (modal.get("cls") or ""), f"announcements {tag}: the flash is a SUCCESS modal: {modal.get('cls')!r}")
            check(problems, flash["toast"]["success"] == expect and not flash["toast"]["error"], f"announcements {tag}: body data-toast-success should be the message and no error toast: {flash['toast']!r}")
            if mode == "he":
                check(problems, flash.get("dir") == "rtl" and has_hebrew(modal.get("text")), f"announcements {tag}: the Hebrew page is RTL and the message Hebrew: dir={flash.get('dir')!r} {modal.get('text')!r}")
            # the change and its rows: exactly one named row per toggle, saying which way it went; the DB agrees; the badge on the page agrees
            now = db.scalar("SELECT IsActive FROM Announcements WHERE Id = ?", (ann,))
            check(problems, now == int(want_active), f"announcements {tag}: IsActive should be {int(want_active)}: {now!r}")
            named = p.hand(rows, "AnnouncementActiveChanged")
            check(problems, len(named) == 1 and not [x for x in p.hand(rows) if x["Action"] not in ("AnnouncementActiveChanged", "LoginSucceeded")],
                  f"announcements {tag}: exactly ONE AnnouncementActiveChanged row and no other hand-written row: {[p.compact(x) for x in rows]!r}")
            if named:
                verb = "Activated" if want_active else "Deactivated"
                check(problems, (named[0]["Description"] or "").startswith(f"{verb} announcement ") and title in named[0]["Description"] and "ANNOUNCE-BODY" not in (named[0]["Details"] or "") + named[0]["Description"],
                      f"announcements {tag}: the row should read '{verb} announcement <title>' and never the text: {p.compact(named[0])}")
            check(problems, len([x for x in p.autos(rows) if x["Action"] == "Auto:Announcement:Modified"]) == 1,
                  f"announcements {tag}: ONE Auto:Announcement:Modified row for the IsActive flip: {[x['Action'] for x in p.autos(rows)]!r}")
            badge = page.locator("tr", has_text=title).first.locator(".status-badge").evaluate_all("els => els.map(e => e.className + '|' + e.textContent.trim())")
            res["badges"] = badge
            check(problems, any(("status-active" if want_active else "status-inactive") in b for b in badge), f"announcements {tag}: the row's status badge should read {'active' if want_active else 'inactive'}: {badge!r}")
            ui.shot(page, f"p11f_announcements_{tag}")
    set_culture(page.context, "en-US")

    # the delete (a real click + the confirm modal) leaves its named row; the text of the announcement is in no audit row
    ui.goto(page, url)
    floor = p.audit_floor()
    row = page.locator("tr", has_text=title).first
    click_and_follow(page, lambda: row.locator("form[action*='handler=Delete'] button[type=submit]").click(), confirm=True)
    flash = settle_flash(page)
    rows = p.rows_after(floor)
    p.note_rows(run.evidence, "announcements/delete", rows)
    check(problems, len(p.hand(rows, "AnnouncementDeleted")) == 1, f"announcements delete: exactly ONE AnnouncementDeleted row: {[p.compact(x) for x in rows]!r}")
    check(problems, not db.scalar("SELECT COUNT(*) FROM Announcements WHERE Id = ?", (ann,)), "announcements delete: the announcement should be gone")
    check(problems, all("ANNOUNCE-BODY" not in ((x["Details"] or "") + (x["Description"] or "")) for x in p.rows_after(run.floors["AuditLogs"])), "announcements: the announcement text appears in no audit row of the run")
    ev["delete"] = {"flash": flash.get("modal")}


# ==============================================================================================================================
# (b) /Admin/HomeTypes: the whole lifecycle through the real page
# ==============================================================================================================================
def sec_hometypes(run):
    ids, w, problems, L = run.ids, run.w, run.problems, run.label
    page = run.pages[p.ACTOR]
    person = ids.subject2
    ev = run.evidence.setdefault("hometypes", {})
    fl = {t: p.max_id(t) for t in ("HomeTypes", "ShiftInstances", "ShiftAssignments", "ShiftTypes")}
    user_before = dict(db.q("SELECT HomeTypeId, HomeGeneratedThrough FROM Users WHERE Id = ?", (person,))[0])
    run.cleanups.append(("hometype fixtures", lambda: _clean_hometypes(run, fl, person, user_before)))
    home_types_before = db.scalar("SELECT COUNT(*) FROM ShiftTypes WHERE MoleculeId = ? AND Key LIKE 'HOME%'", (ids.mol,))
    check(problems, not db.scalar("SELECT COUNT(*) FROM Users WHERE Id = ? AND HomeTypeId IS NOT NULL", (person,)), f"hometypes: the person {person} should start without a home type: {user_before!r}")
    name, url = f"{L}-ht", f"/Admin/HomeTypes?MoleculeId={ids.mol}"
    state = {"ht": None, "desk": None}
    set_culture(page.context, "en-US")

    def step(label, do, action, *, subject=None, details=None, desc_has=None, created=None, removed=None, confirm=False, flash_ok=True):
        """One real UI action -> its ONE named hand-written row (``action`` None = no hand-written row at all), no Auto shift row, the sync's work in the DB."""
        floor = p.audit_floor()
        before = home_ids(person)
        seen = click_and_follow(page, do, confirm=confirm)
        flash = settle_flash(page)
        after = home_ids(person)
        rows = p.rows_after(floor)
        p.note_rows(run.evidence, f"hometypes/{label}", rows)
        made, gone = sorted(after - before), sorted(before - after)
        mine = [x for x in p.hand(rows) if x["Action"] != "LoginSucceeded"]
        named = [x for x in mine if x["Action"] == action] if action else []
        res = ev.setdefault(label, {})
        res.update({"homeRowsCreated": len(made), "homeRowsRemoved": len(gone), "flash": (flash.get("modal") or {}).get("text"), "autoActions": sorted(x["Action"] for x in p.autos(rows)),
                    "handRows": [x["Action"] for x in mine], "homeShiftTypesOfMolecule": db.scalar("SELECT COUNT(*) FROM ShiftTypes WHERE MoleculeId = ? AND Key LIKE 'HOME%'", (ids.mol,)), "chain": [(x["method"], x["status"]) for x in doc_chain(seen, "/Admin/HomeTypes")]})
        if action:
            check(problems, len(named) == 1, f"hometypes {label}: exactly ONE {action} row expected, found {len(named)}: {[p.compact(x) for x in rows]!r}")
        check(problems, len(mine) == (1 if action else 0) and all(x["Action"] == action for x in mine),
              f"hometypes {label}: exactly {'ONE hand-written row (' + action + ')' if action else 'NO hand-written row'}; got {[x['Action'] for x in mine]!r}")
        if named:
            x = named[0]
            check(problems, x["EntityType"] == "HomeType", f"hometypes {label}: EntityType should be HomeType: {p.compact(x)}")
            if state["ht"]:
                check(problems, x["EntityId"] == state["ht"], f"hometypes {label}: EntityId should be the home type {state['ht']}: {p.compact(x)}")
            if state["desk"] is not None:
                check(problems, x["CompanyId"] == state["desk"], f"hometypes {label}: the row should be filed under the home type's desk {state['desk']}: {p.compact(x)}")
            check(problems, name in (x["Description"] or "") or name + "2" in (x["Description"] or ""), f"hometypes {label}: the Description should name the home type {name!r}: {x['Description']!r}")
            if desc_has:
                check(problems, desc_has in (x["Description"] or ""), f"hometypes {label}: the Description should contain {desc_has!r}: {x['Description']!r}")
            if subject is not None:
                check(problems, x["SubjectUserId"] == subject, f"hometypes {label}: SubjectUserId should be {subject}: {p.compact(x)}")
            if details is not None:
                check(problems, (x["Details"] or "") == details, f"hometypes {label}: Details should be exactly {details!r}: {x['Details']!r}")
            res["row"] = p.compact(x)
        # NO Auto:ShiftAssignment:* / Auto:ShiftInstance:* row for the sync / generation paths, however many HOME rows were removed or created
        leaked = [x for x in p.autos(rows) if x["Action"].split(":")[1] in ("ShiftAssignment", "ShiftInstance")]
        check(problems, not leaked, f"hometypes {label}: the sync / generation must write NO Auto:ShiftAssignment / Auto:ShiftInstance row ({len(made)} HOME rows created, {len(gone)} removed): {[p.compact(x) for x in leaked[:3]]!r}")
        # what else is automatic: HomeType / AppUser rows are legitimate; a HOME shift type created for the first time keeps its automatic row
        others = [x for x in p.autos(rows) if x["Action"].split(":")[1] not in ("ShiftAssignment", "ShiftInstance")]
        stray = [x for x in others if x["Action"].split(":")[1] not in LEGIT_AUTO_ENTITIES and not (x["Action"] == "Auto:ShiftType:Added" and home_types_before < 3)]
        check(problems, not stray, f"hometypes {label}: an unexpected Auto row (only HomeType / AppUser, or the first HOME shift types, are expected): {[p.compact(x) for x in stray[:3]]!r}")
        # the premise of the "no rows" proof: the work really happened
        for what, got, want in (("created", made, created), ("removed", gone, removed)):
            if want == ">0":
                check(problems, len(got) > 0, f"hometypes {label}: the action should have {what} HOME rows of the person (else 'no Auto rows' proves nothing): {len(got)}")
            elif want == "0":
                check(problems, len(got) == 0, f"hometypes {label}: no HOME row should have been {what}: {len(got)}")
        if flash_ok:
            check(problems, bool(flash.get("modal")) and flash["modal"]["text"] and "modal--feedback-success" in flash["modal"]["cls"] and not flash["toast"]["error"] and not flash.get("devError"),
                  f"hometypes {label}: the action should end on the page with a success flash: {flash!r}")
        scan = [x for x in p.autos(rows)]
        p.scan_forbidden(problems, scan, f"hometypes {label}")
        return rows, flash

    def on_page():
        ui.goto(page, url)
        return page

    def row_of(ht_name):
        return page.locator("tr", has=page.locator("strong", has_text=ht_name)).first

    # ---- create: the editor card, the real "New" button, a Tue + Wed weekly rotation anchored on the clean week
    on_page()
    if page.locator("#home-type-new-btn").count():
        page.click("#home-type-new-btn")
    page.fill("#home-type-name", name)
    page.fill("#home-type-name-he", name + "-he")
    page.fill("input[name=RuleCycleWeeks]", "1")                      # fires the input event: the week boxes are rebuilt (one week)
    page.wait_for_function("() => document.querySelectorAll('#week-offset-checkboxes input[name=RuleWeekOffsets]').length === 1")
    page.check("#week-offset-checkboxes input[name=RuleWeekOffsets][value='0']")
    for day in ("0", "1", "4", "5", "6"):
        page.uncheck(f"input[name=RuleHomeDays][value='{day}']")
    for day in ("2", "3"):
        page.check(f"input[name=RuleHomeDays][value='{day}']")
    page.fill("input[name=RuleAnchor]", w.d(0))
    step("create", lambda: page.click("#home-type-create-btn"), "HomeTypeCreated", created="0", removed="0")
    ht = db.scalar("SELECT Id FROM HomeTypes WHERE Name = ?", (name,))
    check(problems, bool(ht), "hometypes: the QA home type was not created through the page")
    if not ht:
        return
    state["ht"] = ht
    state["desk"] = db.scalar("SELECT CompanyId FROM HomeTypes WHERE Id = ?", (ht,))
    rule0 = db.scalar("SELECT DerivedRule FROM HomeTypes WHERE Id = ?", (ht,))
    check(problems, '"HomeDays":[2,3]' in (rule0 or "").replace(" ", ""), f"hometypes create: the stored rule should be Tuesday + Wednesday: {rule0!r}")

    # ---- assign the person: the people section of the row, the select and "Add"
    on_page()
    page.click(f"[data-home-type-users='{ht}']")
    section = page.locator(f"#user-section-{ht}")
    section.locator("select[name=AssignUserIds]").select_option(value=str(person))
    _, flash = step("assign", lambda: section.locator("form[action*='handler=AssignUsers'] button[type=submit]").click(), "HomeTypeUsersAssigned", subject=person,
                    created=">0", removed="0")
    ev["assign"]["homeRowsOfPerson"] = len(home_ids(person))
    check(problems, db.scalar("SELECT HomeTypeId FROM Users WHERE Id = ?", (person,)) == ht, "hometypes assign: the person should hold the home type now")
    homes = p.home_rows(person, w.d(0), w.d(13))
    check(problems, {x[0] for x in homes} >= {w.d(2), w.d(3), w.d(9), w.d(10)}, f"hometypes assign: the rotation's Tuesdays and Wednesdays should be HOME rows: {homes!r}")

    # ---- change the rule (add Thursday) and save: the Edit button fills the editor card, the Save button posts it
    on_page()
    page.click(f"[data-home-type-edit][data-home-type-id='{ht}']")
    page.wait_for_function("() => !document.getElementById('home-type-save-btn').hidden")
    page.check("input[name=RuleHomeDays][value='4']")
    rows, _ = step("edit-rule", lambda: page.click("#home-type-save-btn"), "HomeTypeUpdated", desc_has="changed: Rule", created=">0", removed=">0")
    rule1 = db.scalar("SELECT DerivedRule FROM HomeTypes WHERE Id = ?", (ht,))
    check(problems, '"HomeDays":[2,3,4]' in (rule1 or "").replace(" ", ""), f"hometypes edit: the stored rule should be Tuesday + Wednesday + Thursday now: {rule1!r}")
    check(problems, any(x[0] == w.d(4) and x[1] == "HOME" for x in p.home_rows(person, w.d(4), w.d(4))), f"hometypes edit: Thursday {w.d(4)} should be a HOME row after the save")
    check(problems, [x for x in p.autos(rows) if x["Action"] == "Auto:HomeType:Modified" and "DerivedRule" in (x["Details"] or "")],
          f"hometypes edit: the home type's own Auto row (DerivedRule changed) is legitimate and should be there: {[x['Action'] for x in p.autos(rows)]!r}")

    # ---- the banner's "update the calendars now" (Resync).  FIXTURE (no UI path leaves the banner on): the rotation looks never generated
    db.fixture_write("UPDATE HomeTypes SET LastGeneratedAt = NULL WHERE Id = ?", (ht,), label=run.label)
    on_page()
    banner = page.locator(".regen-banner", has_text=name)
    check(problems, banner.count() == 1, f"hometypes resync: the out-of-date banner of the home type should show (premise): {banner.count()}")
    ui.shot(page, "p11f_hometypes_regen_banner")
    step("resync", lambda: banner.locator("button[type=submit]").click(), "HomeTypeGenerated", details="Mode=Resync", desc_has="Updated the calendars of home type", created=">0", removed=">0")
    check(problems, page.locator(".regen-banner", has_text=name).count() == 0, "hometypes resync: the banner should be gone after the sync")

    # ---- Generate, keep mode, BEYOND the sync horizon (the four months the sync already filled would create nothing): one row, Mode=KeepManualChanges
    far0 = datetime.date.today() + datetime.timedelta(days=5 * 31)
    far_from, far_to = far0.isoformat(), (far0 + datetime.timedelta(days=13)).isoformat()

    def generate(frm, to, mode):
        on_page()
        page.locator("details.home-types-advanced > summary").click()
        page.select_option("#generate-ht-id", value=str(ht))
        page.fill("details.home-types-advanced input[name=GenerateStartDate]", frm)
        page.fill("details.home-types-advanced input[name=GenerateEndDate]", to)
        page.select_option("details.home-types-advanced select[name=GenerateMode]", value=mode)
        return lambda: page.locator("details.home-types-advanced form button[type=submit]").click()

    step("generate-keep-far", generate(far_from, far_to, "keep"), "HomeTypeGenerated", details="Mode=KeepManualChanges", desc_has="Generated", created=">0", removed="0", confirm=True)
    # a keep-mode run that creates nothing (the near, already-synced range) writes NO row - the page's documented rule
    step("generate-keep-nothing-new", generate(w.d(0), w.d(13), "keep"), None, created="0", removed="0", confirm=True)
    # overwrite mode over the near range: it removes and re-creates the HOME rows (suppress-only) and writes ONE row, Mode=OverwriteAll
    step("generate-overwrite", generate(w.d(0), w.d(13), "overwrite"), "HomeTypeGenerated", details="Mode=OverwriteAll", desc_has="Generated", created=">0", removed=">0", confirm=True)

    # ---- deactivate / activate (the row's real buttons)
    on_page()
    step("deactivate", lambda: row_of(name).locator("form[action*='handler=ToggleActive'] button[type=submit]").click(), "HomeTypeActiveChanged", desc_has="Deactivated home type",
         created="0", removed=">0")
    check(problems, db.scalar("SELECT IsActive FROM HomeTypes WHERE Id = ?", (ht,)) == 0, "hometypes deactivate: the home type should be inactive")
    step("activate", lambda: row_of(name).locator("form[action*='handler=ToggleActive'] button[type=submit]").click(), "HomeTypeActiveChanged", desc_has="Activated home type",
         created=">0")
    check(problems, db.scalar("SELECT IsActive FROM HomeTypes WHERE Id = ?", (ht,)) == 1, "hometypes activate: the home type should be active again")

    # ---- unassign (the person's Remove button + the confirm modal), then delete (the row's Delete button + the confirm modal)
    on_page()
    page.click(f"[data-home-type-users='{ht}']")
    section = page.locator(f"#user-section-{ht}")
    step("unassign", lambda: section.locator("form[action*='handler=UnassignUser'] button[type=submit]").click(), "HomeTypeUserUnassigned", subject=person, created="0", removed=">0", confirm=True)
    check(problems, not db.scalar("SELECT HomeTypeId FROM Users WHERE Id = ?", (person,)), "hometypes unassign: the person should hold no home type any more")
    check(problems, not [x for x in p.home_rows(person, w.d(0), w.d(13)) if x[2] is None], "hometypes unassign: the rotation's HOME rows of the person should be gone")
    on_page()
    step("delete", lambda: row_of(name).locator("form[action*='handler=Delete'] button[type=submit]").click(), "HomeTypeDeleted", created="0", removed="0", confirm=True)
    check(problems, not db.scalar("SELECT COUNT(*) FROM HomeTypes WHERE Id = ?", (ht,)), "hometypes delete: the home type should be gone")
    ev["summary"] = {"homeShiftTypesBefore": home_types_before, "homeShiftTypesAfter": db.scalar("SELECT COUNT(*) FROM ShiftTypes WHERE MoleculeId = ? AND Key LIKE 'HOME%'", (ids.mol,))}


def _clean_hometypes(run, fl, person, user_before):
    db.fixture_write("DELETE FROM ShiftAssignments WHERE Id > ?", (fl["ShiftAssignments"],), label=run.label)
    db.fixture_write("UPDATE Users SET HomeTypeId = ? WHERE Id = ?", (user_before["HomeTypeId"], person), label=run.label)
    if "HomeGeneratedThrough" in db.columns("Users") and user_before["HomeTypeId"] is None:     # a person without a home type has no generated-through horizon
        db.fixture_write("UPDATE Users SET HomeGeneratedThrough = NULL WHERE Id = ?", (person,), label=run.label)
    p.purge(run, "HomeTypes", "Id > ?", (fl["HomeTypes"],))
    db.fixture_write("DELETE FROM ShiftInstances WHERE Id > ? AND NOT EXISTS (SELECT 1 FROM ShiftAssignments sa WHERE sa.ShiftInstanceId = ShiftInstances.Id)", (fl["ShiftInstances"],), label=run.label)
    db.fixture_write("DELETE FROM ShiftTypes WHERE Id > ? AND Key LIKE 'HOME%' AND NOT EXISTS (SELECT 1 FROM ShiftInstances si WHERE si.ShiftTypeId = ShiftTypes.Id)", (fl["ShiftTypes"],), label=run.label)


# ==============================================================================================================================
# (c) the audit viewers render those rows
# ==============================================================================================================================
def collect_rows(pg, url):
    """Every row of the list at ``url`` over all its pages (details opened on each page) -> (rows, pre texts, change-table count, last page's state)."""
    rows, pres, tables, n = [], [], 0, 1
    while True:
        ui.goto(pg, url + (("&" if "?" in url else "?") + f"PageNumber={n}" if n > 1 else ""))
        pg.evaluate(p.OPEN_ALL_JS)
        pg.wait_for_timeout(200)
        rows += pg.evaluate(ROWS_JS)
        pres += pg.evaluate(PRE_TEXTS_JS)
        st = pg.evaluate(p.VIEW_STATE_JS)
        tables += st["changeTables"]
        if not pg.evaluate(NEXT_PAGE_JS, n + 1):
            return rows, pres, tables, st
        n += 1


def multiset(items):
    out = {}
    for i in items:
        out[i] = out.get(i, 0) + 1
    return out


def sec_viewers(run):
    problems, L = run.problems, run.label
    page, owner = run.pages[p.ACTOR], run.pages[p.OWNER]
    ev = run.evidence.setdefault("viewers", {})
    floor = run.floors["AuditLogs"]
    mine = [x for x in p.rows_after(floor, "Description LIKE ?", (f"%{L}%",))]
    hand_rows = [x for x in mine if not x["Action"].startswith("Auto:")]
    auto_rows = [x for x in mine if x["Action"].startswith("Auto:")]
    acts = multiset(x["Action"] for x in hand_rows)
    want = {"HomeTypeCreated": 1, "HomeTypeUsersAssigned": 1, "HomeTypeUpdated": 1, "HomeTypeGenerated": 3, "HomeTypeActiveChanged": 2, "HomeTypeUserUnassigned": 1, "HomeTypeDeleted": 1,
            "AnnouncementCreated": 1, "AnnouncementActiveChanged": 4, "AnnouncementDeleted": 1}
    check(problems, all(acts.get(a) == n for a, n in want.items()),
          f"viewers: the sections 'announcements' and 'hometypes' of THIS run must have written these hand-written rows (the premise): wanted {want!r}, found {acts!r}")
    check(problems, any(x["Action"].startswith("Auto:HomeType:") for x in auto_rows) and any(x["Action"].startswith("Auto:Announcement:") for x in auto_rows),
          f"viewers: the run's Auto rows of HomeType and Announcement should exist (the premise): {sorted({x['Action'] for x in auto_rows})!r}")
    ev["premise"] = {"handRows": len(hand_rows), "autoRows": len(auto_rows), "handActions": acts, "autoActions": multiset(x["Action"] for x in auto_rows)}
    details_of = {x["Action"]: x["Details"] for x in hand_rows if x["Details"]}
    ev["detailsOfHandRows"] = sorted({d for d in details_of.values()})

    cases = (("admin", page, "/Admin/AuditLog"), ("owner", owner, "/Owner/Hub/AuditSearch"))
    for kind, pg, path in cases:
        for mode in ("light", "dark", "he"):
            culture = "he-IL" if mode == "he" else "en-US"
            theme = "dark" if mode == "dark" else "light"
            lang = "he" if mode == "he" else "en"
            set_culture(pg.context, culture)
            pg.evaluate(f"() => localStorage.setItem('theme', '{theme}')")
            tag = f"{kind}-{mode}"
            res = ev.setdefault(tag, {})
            # --- every row of the run (label search): the hand-written ones with their localized action label and their description
            rows_all, pres, tables, st = collect_rows(pg, f"{path}?SearchTerm={L}")
            res["rows"] = len(rows_all)
            check(problems, st["theme"] == theme and st["dir"] == ("rtl" if mode == "he" else "ltr"), f"viewers {tag}: theme {theme} / dir: {st['theme']!r} {st['dir']!r}")
            seen_hand = multiset((r["action"], r["desc"]) for r in rows_all)
            expect_hand = multiset((label_of(lang, x["Action"]), norm(x["Description"])) for x in hand_rows)
            missing = {k: n - seen_hand.get(k, 0) for k, n in expect_hand.items() if seen_hand.get(k, 0) < n}
            check(problems, not missing, f"viewers {tag}: every hand-written row of the run should be listed once with its label and description; missing {sum(missing.values())}: {[(k, n) for k, n in missing.items()]!r}; shown actions: {sorted({r['action'] for r in rows_all})!r}")
            res["handRowsShown"] = sum(1 for r in rows_all if r["action"] in {label_of(lang, a) for a in want})
            labels = {a: label_of(lang, a) for a in want}
            check(problems, all(l and (mode != "he" or has_hebrew(l)) for l in labels.values()), f"viewers {tag}: every action should have a label (Hebrew letters in Hebrew): {labels!r}")
            for needle in ("Mode=Resync", "Mode=KeepManualChanges", "Mode=OverwriteAll"):
                check(problems, any(needle == t for t in pres), f"viewers {tag}: the plain-text details {needle!r} should show in a <pre> block: {pres[:8]!r}")
            check(problems, tables >= 1, f"viewers {tag}: the Auto:HomeType / Auto:Announcement rows should show Field / Before / After tables: {tables}")
            check(problems, st["thTransform"] and all(t != "uppercase" for t in st["thTransform"]), f"viewers {tag}: the nested table header must NOT be upper-cased: {st['thTransform']!r}")
            for sel, what in ((".action-badge", "action labels"), ("pre.details-pre", "plain-text details"), ("table.audit-change-table td", "table cells"), ("table.audit-change-table thead th", "table headers")):
                got = pg.evaluate(BADGE_CONTRAST_JS if sel == ".action-badge" else p.CONTRAST_JS, sel)
                bad = [g for g in got if g["ratio"] is not None and g["ratio"] < 4.5]
                res.setdefault("contrast", {})[what] = {"n": len(got), "min": round(min([g["ratio"] for g in got if g["ratio"] is not None] or [0]), 2)}
                check(problems, bool(got), f"viewers {tag}: nothing to measure for {what} on the last page")
                note = " (PRODUCT, pre-existing: the .action-badge gradient/white-text styling is older than the merged features and hits EVERY action label of both viewers)" if sel == ".action-badge" else ""
                check(problems, not bad, f"viewers {tag}: contrast of {what} below 4.5 for {len(bad)} of {len(got)}{note}: {bad[:2]!r}")
            pg.locator(".action-badge").first.scroll_into_view_if_needed()
            ui.shot(pg, f"p11f_viewer_{tag}_rows")
            loc = pg.locator("table.audit-change-table:visible").first
            if loc.count():
                loc.scroll_into_view_if_needed()
                loc.screenshot(path=os.path.join(common.evid_dir(), f"p11f_viewer_{tag}_table.png"))
            loc = pg.locator("pre.details-pre:visible").first
            if loc.count():
                loc.scroll_into_view_if_needed()
                loc.screenshot(path=os.path.join(common.evid_dir(), f"p11f_viewer_{tag}_plaintext.png"))

            # --- Hide automatic: exactly the hand-written rows of the run are left, in the list, in its pagination and in the CSV
            rows_hide, _, _, st2 = collect_rows(pg, f"{path}?SearchTerm={L}&HideAutomatic=true")
            check(problems, st2["hideChecked"], f"viewers {tag}: the Hide automatic box should be checked")
            seen_h = multiset(r["action"] for r in rows_hide)
            want_h = multiset(label_of(lang, x["Action"]) for x in hand_rows)
            check(problems, seen_h == want_h, f"viewers {tag}: with Hide automatic exactly the {len(hand_rows)} hand-written rows should be left (no Auto row, none of them lost): shown {seen_h!r}, wanted {want_h!r}")
            res["hideAutomatic"] = {"shown": len(rows_hide), "wanted": len(hand_rows), "autoRowsHidden": len(auto_rows)}
            if mode == "light":
                links = pg.evaluate("() => Array.from(document.querySelectorAll('.pagination-buttons a')).map(a => a.getAttribute('href'))")
                check(problems, all("HideAutomatic=True" in (h or "") or "HideAutomatic=true" in (h or "") for h in links), f"viewers {tag}: every pagination link keeps Hide automatic: {links[:3]!r}")
                csv_link = pg.evaluate("() => (Array.from(document.querySelectorAll('a')).find(a => (a.getAttribute('href') || '').includes('handler=ExportCsv')) || {}).href || null")
                check(problems, bool(csv_link) and "HideAutomatic" in csv_link, f"viewers {tag}: the CSV link carries Hide automatic: {csv_link!r}")
                if csv_link:
                    got = pg.evaluate(p.CSV_JS, csv_link)
                    c_acts = multiset(p.csv_col(p.csv_rows(got["text"]), "Action"))
                    check(problems, got["status"] == 200 and c_acts == acts, f"viewers {tag}: the CSV with Hide automatic holds exactly the hand-written rows: {c_acts!r} vs {acts!r} (HTTP {got['status']})")
                    full = pg.evaluate(p.CSV_JS, re.sub(r"HideAutomatic=[Tt]rue", "HideAutomatic=false", csv_link))
                    f_acts = multiset(p.csv_col(p.csv_rows(full["text"]), "Action"))
                    check(problems, f_acts.get("Auto:HomeType:Added") and f_acts.get("Auto:Announcement:Modified") and {k: v for k, v in f_acts.items() if not k.startswith("Auto:")} == acts,
                          f"viewers {tag}: the CSV without the filter holds the Auto rows as well and the same hand-written rows: {f_acts!r}")
                    res["csv"] = {"hidden": c_acts, "full": f_acts}
    for kind, pg, path in cases:
        pg.evaluate("() => localStorage.removeItem('theme')")
        set_culture(pg.context, "en-US")


SECTIONS = (("announcements", sec_announcements), ("hometypes", sec_hometypes), ("viewers", sec_viewers))


# ==============================================================================================================================
def run(ctx):
    r = p.Run(ctx)
    r.label = db.qa_label("p11f")
    r.evidence["label"] = r.label
    r.login(p.ACTOR)
    r.login(p.OWNER)
    flag = db.scalar("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (p.FLAG,))
    check(r.problems, bool(flag), f"setup: the global switch {p.FLAG} should be ON (the Auto rows are the premise): {flag!r}")
    leftover_triggers = db.scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'qa_%'")
    check(r.problems, not leftover_triggers, f"setup: no QA trigger should be left in the lane DB: {leftover_triggers}")
    try:
        for name, fn in SECTIONS:
            if r.want(name):
                with Section(r.problems, name):
                    fn(r)
                r.run_cleanups()
    finally:
        r.run_cleanups()
        leftovers = r.leftovers
        for persona, (uid, pref) in r.pref_before.items():
            try:
                if pref and preferred_language(uid) != pref:
                    got = restore_preferred_language(r.pages[persona], uid, pref)
                    if got != pref:
                        leftovers[f"PreferredLanguage of {persona}"] = f"stored {got!r}, wanted {pref!r}"
            except Exception as ex:  # noqa: BLE001 - recorded, never swallowed
                leftovers[f"PreferredLanguage of {persona}"] = f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:160]}"
        r.evidence["cleanup"] = leftovers
        r.evidence["leftoverTriggers"] = db.scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'qa_%'")
    if r.page_errors:
        r.problems.append(f"{len(r.page_errors)} uncaught JavaScript error(s): {r.page_errors[:3]!r}")
    if any(r.evidence["cleanup"].values()):
        r.problems.append(f"cleanup problems: {r.evidence['cleanup']!r}")
    r.evidence["notes"], r.evidence["problems"] = r.notes, r.problems
    ctx.save("evidence", r.evidence)
    ctx.notes.extend(r.notes)
    assert not r.problems, f"{len(r.problems)} problem(s):\n  - " + "\n  - ".join(r.problems)
    return {"sections": [n for n, _ in SECTIONS if r.want(n)], "problems": 0}
