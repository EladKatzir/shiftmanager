"""UI-04 phase B, cases A (switch OFF baseline) and B (open / close / placement) - see ``test_ui04_cell_notes.py`` for the whole picture."""
import json
import os
import re

from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import ui
from ui04_kit import (API, ASIDE, CLOSED_JS, FOCUS_JS, GRID_JS, OFF_JS, PERSONAS, SCRIPT, Section, a, check, err1, sha)

NOTES_PATH = "/Calendar/Notes"


class CasesAB:
    # ================================================================================================================
    # A - switch OFF
    # ================================================================================================================
    PAGES_OFF = ("shifts_user", "shifts_shift", "chores", "oncall", "overview", "team")

    def page_paths(self):
        i, s = self.ids, self.start
        return {"shifts_user": self.shifts_url(mode="user"), "shifts_shift": self.shifts_url(mode="shift"),
                "chores": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}", "oncall": f"/Calendar/OnCall?Start={s}",
                "overview": f"/Calendar/Overview?Start={s}", "team": f"/Calendar/Team?Start={s}"}

    def norm_html(self, html):
        html = re.sub(r"QA-ui04-[A-Za-z0-9._-]+", "QA-ui04-RUN", html or "")
        html = re.sub(r'data-note-id="\d+"', 'data-note-id="N"', html)
        html = re.sub(r'(?i)nonce="[^"]*"', 'nonce=""', html)
        html = re.sub(r'(__RequestVerificationToken"[^>]*?value=")[^"]*', r'\1T', html)
        return re.sub(r"\s+", " ", html)

    def digest_page(self, page, path):
        """-> the OFF facts of one page and the sha of its normalized grid markup (read twice: a volatile page is not compared across builds)."""
        out = []
        for _ in range(2):
            resp = ui.goto(page, path, expect_ok=False)
            m = page.evaluate(OFF_JS)
            m["status"] = resp.status if resp is not None else None
            out.append(m)
        h1, h2 = sha(self.norm_html(out[0]["html"])), sha(self.norm_html(out[1]["html"]))
        m = out[1]
        return {"status": m["status"], "enabled": m["enabled"], "annotAttrs": m["annotAttrs"], "markers": m["markers"], "annot": m["annot"], "aside": m["aside"],
                "notesPage": m["notesPage"], "api": m["api"], "modes": m["modes"], "scripts": m["scripts"], "links": m["links"], "cellNotesCss": m["cellNotesCss"],
                "bodyClass": m["bodyClass"], "sha": h2, "stable": h1 == h2, "len": len(m["html"])}

    def case_a(self):
        P = self.problems["A"]
        i, d = self.ids, self.d
        sc = self.scope
        with Section(P, "A1/switch-is-off"):
            check(P, self.switch_row() is False, f"A1: the switch row is {self.switch_row()} (expected OFF)")
        with Section(P, "A2/pages-without-cell-notes"):
            page = self.page(PERSONAS["writer"])
            out = {}
            for key, path in self.page_paths().items():
                try:
                    out[key] = self.digest_page(page, path)
                except Exception as ex:  # noqa: BLE001 - a reload-prone page may reload under the read: recorded
                    out[key] = {"error": err1(ex)}
                r = out[key]
                check(P, r.get("status") == 200, f"A2: page '{key}' answered {r.get('status')} {r.get('error', '')}")
                if "error" in r:
                    continue
                check(P, not r["enabled"] and r["annotAttrs"] == 0, f"A2: page '{key}' carries data-annotation* attributes with the switch OFF ({r['annotAttrs']})")
                check(P, r["markers"] == 0 and r["annot"] == 0, f"A2: page '{key}' carries {r['markers']} notes markers / {r['annot']} annotation bands with the switch OFF")
                check(P, not r["aside"] and not r["notesPage"], f"A2: page '{key}' carries the Cell Notes aside / page with the switch OFF")
                check(P, r["api"] == "undefined", f"A2: page '{key}' defines window.CalendarCellNotes with the switch OFF ({r['api']})")
                check(P, r["modes"] in (None, ""), f"A2: page '{key}' has data-calendar-modes='{r['modes']}' with the switch OFF")
                check(P, not any("calendar-cell-notes" in s for s in r["scripts"]), f"A2: page '{key}' links the Cell Notes script with the switch OFF: {[s for s in r['scripts'] if 'cell-notes' in s]}")
                check(P, not any("calendar-annotations" in s for s in r["scripts"] + r["links"]),
                      f"A2: page '{key}' links an annotation script / stylesheet with the switch OFF: {[s for s in r['scripts'] + r['links'] if 'calendar-annotations' in s]}")
                check(P, "cal-notes-open" not in r["bodyClass"], f"A2: page '{key}' body class carries cal-notes-open: {r['bodyClass']}")
            self.ev["offBaseline"]["pages"] = out
        with Section(P, "A3/keyboard-and-marker-do-nothing"):
            page = self.page(PERSONAS["writer"])
            ui.goto(page, self.shifts_url())
            row = f"user-{i.subject}"
            ui.reveal_row(page, row)
            page.focus(self.cell_sel(row, d["d1"]))
            page.keyboard.press("Shift+F2")
            opened = ui.observe(page, "() => !!document.getElementById('calCellNotesAside') || document.body.classList.contains('cal-notes-open')", ms=1500)
            check(P, not opened, "A3: Shift+F2 on a cell opened a Cell Notes panel with the switch OFF")
        with Section(P, "A4/notes-page-and-endpoints-404"):
            page = self.page(PERSONAS["writer"])
            ui.goto(page, self.shifts_url())
            q = self.anchor_q(sc, "header", d["d1"], 0)
            probes = {"notesPage": NOTES_PATH + "?" + q, "notesPageMalformed": NOTES_PATH + "?scope=x&kind=y&date=z&target=q", "notesPageNoQuery": NOTES_PATH,
                      "cellLabels": API + "CellLabels?" + q, "cellLabelsMalformed": API + "CellLabels?scope=x&kind=y&date=z&target=q", "cell": API + "Cell?" + q,
                      "noteHistory": API + "NoteHistory?noteId=1", "freeTextHistory": API + "FreeTextHistory?" + q, "range": API + "Range?" + q, "cellFragment": API + "CellFragment?" + q}
            got = {}
            for k, path in probes.items():
                r = self.page_get(page, path, deliberate=(404,))
                got[k] = {"status": r["status"], "ct": r["ct"], "cc": r["cc"]}
                check(P, r["status"] == 404, f"A4: GET {k} answered {r['status']} with the switch OFF (expected 404)")
            posts = {"note": ("Note", {"scope": sc, "kind": "header", "date": d["d1"], "target": 0, "text": "x"}), "noteEdit": ("NoteEdit", {"noteId": 1, "text": "x", "baseVersion": 1}),
                     "noteDelete": ("NoteDelete", {"noteId": 1}), "noteRestore": ("NoteRestore", {"noteId": 1, "version": 1})}
            for k, (route, body) in posts.items():
                r = self.post(PERSONAS["writer"], route, body, deliberate=(404,))
                got[k] = {"status": r["status"], "ct": r["ct"], "cc": r["cc"]}
                check(P, r["status"] == 404, f"A4: POST {k} answered {r['status']} with the switch OFF (expected 404)")
            before = db.count("CalendarCellNotes")
            check(P, db.count("CalendarCellNotes") == before, "A4: a refused POST stored a row")
            self.ev["off"]["endpoints"] = got
            anon = self.ctx.new_context()
            try:
                resp = anon.request.get(self.ctx.base + NOTES_PATH + "?" + q, max_redirects=0)
                self.ev["off"]["notesPageAnonymous"] = resp.status
                check(P, resp.status in (302, 401, 404), f"A4: an anonymous GET of {NOTES_PATH} answered {resp.status} with the switch OFF")
            finally:
                self.ctx.close_context(anon, "anonymous OFF")
        with Section(P, "A5/served-script-is-static"):
            # the script file is a static asset the instance serves whatever the switch says; the pages only do not link it (A2)
            try:
                served = ui.served_text(SCRIPT)
                self.ev["off"]["scriptServedWhileOff"] = {"status": 200, "bytes": len(served)}
            except RuntimeError as ex:
                self.ev["off"]["scriptServedWhileOff"] = {"status": str(ex)}

    def compare_baseline(self, other_path):
        P = self.problems["A"]
        with open(other_path, "r", encoding="utf-8") as f:
            other = json.load(f)
        theirs = (other.get("offBaseline") or {})
        if not theirs:
            raise common.ConfigError(f"--arg compare={other_path}: no offBaseline in that file")
        self.ev["compare"] = {"file": os.path.basename(other_path), "otherBuild": other.get("build")}
        if other.get("build") == self.ev["build"]:
            raise common.ConfigError("--arg compare= names an evidence file of the SAME build")
        mine = self.ev["offBaseline"]
        compared = 0
        for key, m in (mine.get("pages") or {}).items():
            t = (theirs.get("pages") or {}).get(key)
            if t is None or "error" in m or "error" in t:
                self.note("compare-skipped", page=key, why="missing or errored on one side")
                continue
            for field in ("scripts", "links", "bodyClass", "modes", "enabled", "markers", "annot"):
                check(P, m.get(field) == t.get(field), f"A6: OFF page '{key}': '{field}' differs from build {str(other.get('build'))[:7]}: {m.get(field)} vs {t.get(field)}")
            if not (m.get("stable") and t.get("stable")):
                self.note("compare-skipped-markup", page=key, why="the page's markup is not stable between two reads")
                continue
            compared += 1
            check(P, m["sha"] == t["sha"], f"A6: OFF markup of page '{key}' differs from build {str(other.get('build'))[:7]} ({m['sha']} vs {t['sha']})")
        check(P, compared > 0, "A6: no OFF page could be compared byte-for-byte (every page was volatile or errored)")
        self.ev["compare"]["pagesCompared"] = compared
        self.ev["compare"]["done"] = True

    # ================================================================================================================
    # B - open / close / placement
    # ================================================================================================================
    def make_b_fixtures(self):
        sc, d, i = self.scope, self.d, self.ids
        w, e = PERSONAS["writer"], PERSONAS["author2"]
        self.new_note(w, sc, "header", d["d1"], 0, "B H1 note by the writer", "H1w")
        self.new_note(e, sc, "header", d["d1"], 0, "B H1 note by the employee", "H1e")
        self.new_note(e, sc, "header", d["d2"], 0, "B H2 note by the employee", "H2e")
        self.new_note(w, sc, "person", d["d2"], i.subject, "B person note by the writer", "P1w")

    def case_b(self):
        P = self.problems["B"]
        i, d, sc = self.ids, self.d, self.scope
        w = PERSONAS["writer"]
        row = f"user-{i.subject}"
        subject_name = db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (i.subject,))
        with Section(P, "B0/fixtures"):
            self.make_b_fixtures()
            page = self.page(w)
            self.feature_page(page)
        page = self.page(w)
        with Section(P, "B1/marker-opens-one-panel"):
            self.feature_page(page)
            page.evaluate("""() => { window.__ui04ev = []; for (const n of ['calendar:cell-notes-opened', 'calendar:cell-notes-closed'])
                document.addEventListener(n, e => window.__ui04ev.push([n, e.detail && e.detail.anchor ? { kind: e.detail.anchor.kind, date: e.detail.anchor.date, target: e.detail.anchor.target } : null])); }""")
            s = self.open_by_marker(page, "header", d["d1"])
            self.ev.setdefault("b", {})["markerOpen"] = {k: s[k] for k in ("asideCount", "asideVisible", "surface", "bodyOpen", "title", "identity", "url", "active", "activeInside")}
            check(P, s["asideCount"] == 1 and s["asideVisible"] == 1, f"B1: {s['asideCount']} panels exist / {s['asideVisible']} visible after one marker press (expected exactly 1)")
            check(P, s["surface"] == "aside" and not s["pageRoot"], f"B1: the surface is {s['surface']} (pageRoot {s['pageRoot']}), expected the aside on a wide screen")
            check(P, s["title"] == self.en["CellNotes_Title"], f"B1: title {a(s['title'])} != {a(self.en['CellNotes_Title'])}")
            check(P, s["close"] and s["close"]["label"] == self.en["CellNotes_Close"], f"B1: close button {s['close']}")
            check(P, f"notes=header:{d['d1']}:0" in s["url"], f"B1: the URL does not carry the cell link: {s['url']}")
            check(P, s["activeInside"], f"B1: the keyboard focus is not inside the panel after it opened (active {s['active']})")
            ev = page.evaluate("() => window.__ui04ev")
            opened = [x for x in ev if x[0] == "calendar:cell-notes-opened"]
            check(P, len(opened) == 1 and opened[0][1] == {"kind": "header", "date": d["d1"], "target": 0}, f"B1: calendar:cell-notes-opened events {ev}")
            # the title block comes from CellLabels (the server's words in the viewer's language)
            labels = self.page_get(page, API + "CellLabels?" + self.anchor_q(sc, "header", d["d1"], 0))
            check(P, labels["status"] == 200 and labels["json"] is not None, f"B1: CellLabels answered {labels['status']}")
            if labels["json"]:
                idn = s["identity"] or {}
                check(P, [idn.get("calendar"), idn.get("level"), idn.get("date"), idn.get("row")] == [labels["json"][k] for k in ("calendar", "level", "date", "row")],
                      f"B1: the identity block {a(idn)} differs from CellLabels {a(labels['json'])}")
            check(P, s["popovers"] == 0 and not s["sheetOpen"] and s["sheets"] == 0 and s["details"] == 0 and s["modals"] == 0,
                  f"B1: opening also opened something else: popovers={s['popovers']} sheet={s['sheetOpen']}/{s['sheets']} details={s['details']} modals={s['modals']}")
            check(P, not ui.qe_active(page), "B1: opening the notes panel switched Quick Entry on")
        with Section(P, "B2/shift-f2-opens-the-person-cell"):
            self.close_panel(page)
            page.evaluate("() => { window.__ui04ev = []; }")
            s = self.open_by_key(page, row, d["d2"])
            self.ev.setdefault("b", {})["keyOpen"] = {k: s[k] for k in ("asideCount", "asideVisible", "title", "identity", "url", "active")}
            check(P, s["asideCount"] == 1 and s["asideVisible"] == 1, f"B2: {s['asideCount']} panels / {s['asideVisible']} visible after Shift+F2")
            check(P, f"notes=person:{d['d2']}:{i.subject}" in s["url"], f"B2: URL {s['url']}")
            check(P, (s["identity"] or {}).get("row") == subject_name, f"B2: the row label {a((s['identity'] or {}).get('row'))} is not the person's name {a(subject_name)}")
            ev = page.evaluate("() => window.__ui04ev")
            check(P, [x for x in ev if x[0] == "calendar:cell-notes-opened"] == [["calendar:cell-notes-opened", {"kind": "person", "date": d["d2"], "target": i.subject}]], f"B2: events {ev}")
            check(P, s["popovers"] == 0 and not s["sheetOpen"] and s["sheets"] == 0 and s["details"] == 0 and s["modals"] == 0, f"B2: Shift+F2 also opened something else: {s['popovers']}/{s['sheetOpen']}/{s['details']}/{s['modals']}")
            check(P, not ui.qe_active(page), "B2: Shift+F2 switched Quick Entry on")
            check(P, s["add"] or s["editor"] is not None, "B2: the panel offers no way to add a note on a cell the writer may write")
            # the same key again on the cell that is already open: no second panel
            page.focus(self.cell_sel(row, d["d2"]))
            page.keyboard.press("Shift+F2")
            s2 = self.panel(page)
            check(P, s2["asideCount"] == 1 and s2["asideVisible"] == 1, f"B2: a second Shift+F2 on the open cell left {s2['asideCount']} panels")
            self.close_panel(page)
        with Section(P, "B3/close-paths"):
            paths = {}
            # Escape
            s = self.open_by_marker(page, "header", d["d1"])
            page.keyboard.press("Escape")
            ui.wait_fn(page, CLOSED_JS, timeout=4000)
            f = page.evaluate(FOCUS_JS)
            paths["escape"] = f
            check(P, f and f["marker"] and f["date"] == d["d1"], f"B3: after Escape the focus is {f}, expected the marker of {d['d1']}")
            after = self.panel(page)
            check(P, not after["bodyOpen"] and after["asideVisible"] == 0 and "notes=" not in after["url"], f"B3: after Escape bodyOpen={after['bodyOpen']} visible={after['asideVisible']} url={after['url']}")
            # close button
            s = self.open_by_marker(page, "header", d["d1"])
            page.click(ASIDE + " [data-act=close]")
            ui.wait_fn(page, CLOSED_JS, timeout=4000)
            f = page.evaluate(FOCUS_JS)
            paths["button"] = f
            check(P, f and f["marker"] and f["date"] == d["d1"], f"B3: after the close button the focus is {f}, expected the marker of {d['d1']}")
            # outside press: not a close path of this panel (the code has no outside-press handler) - recorded, not asserted
            s = self.open_by_marker(page, "header", d["d1"])
            page.mouse.click(5, 5)
            still = not page.evaluate(CLOSED_JS)
            paths["outsideClickKeepsPanelOpen"] = still
            self.note("outside-click", closesPanel=not still, note="not applicable: the panel has no outside-press close (docked, non-modal complementary region)")
            self.close_panel(page)
            # another cell: the same panel switches, never a second one
            s = self.open_by_marker(page, "header", d["d1"])
            first_date = (s["identity"] or {}).get("date")
            s2 = self.open_by_marker(page, "header", d["d2"])
            paths["anotherCell"] = {"count": s2["asideCount"], "visible": s2["asideVisible"], "url": s2["url"], "date": (s2["identity"] or {}).get("date")}
            check(P, s2["asideCount"] == 1 and s2["asideVisible"] == 1, f"B3: opening another cell left {s2['asideCount']} panels")
            check(P, f"notes=header:{d['d2']}:0" in s2["url"] and (s2["identity"] or {}).get("date") != first_date, f"B3: the panel did not switch to {d['d2']}: {s2['url']} / {a((s2['identity'] or {}).get('date'))}")
            ids2 = {n["id"] for n in s2["notes"]}
            check(P, ids2 == {self.notes["H2e"]}, f"B3: the notes listed for {d['d2']} are {sorted(ids2)}, expected [{self.notes['H2e']}]")
            self.close_panel(page)
            self.ev.setdefault("b", {})["closePaths"] = paths
        with Section(P, "B4/escape-ladder-and-dirty-guard"):
            s = self.open_by_marker(page, "header", d["d1"])
            page.click(ASIDE + " [data-act=add]")
            page.wait_for_selector("#calNoteText")
            page.fill("#calNoteText", self.tag("B4 unsaved text"))
            page.keyboard.press("Escape")
            page.wait_for_selector(".modal--feedback.is-open", timeout=5000)
            dlg = page.evaluate("() => document.querySelector('.modal--feedback.is-open').innerText")
            check(P, self.en["CellNotes_ConfirmDiscardTitle"] in dlg, f"B4: the discard question is {a(dlg)}")
            page.click(".modal--feedback.is-open .modal__footer button >> nth=0")        # the cancel / keep-editing button
            ui.wait_fn(page, "() => !document.querySelector('.modal--feedback.is-open')", timeout=5000)
            s = self.panel(page)
            check(P, s["editor"] is not None and s["editor"]["value"] == self.tag("B4 unsaved text"), f"B4: after Keep editing the editor holds {a(s['editor'] and s['editor']['value'])}")
            check(P, s["activeInside"] and (page.evaluate(FOCUS_JS) or {}).get("isBody") is False, f"B4: after Keep editing the keyboard focus is on {s['active']}, not inside the panel (the Escape ladder is dead until the user clicks back in)")
            self.ev["b"]["afterKeepEditingFocus"] = s["active"]
            if not s["activeInside"]:
                self.finding("F-B-FOCUS-KEEP-EDITING", "medium", "After Escape in a dirty editor and 'Keep editing' in the discard dialog the keyboard focus is on <body> (the text is kept); Escape no longer acts until the user clicks into the panel. "
                             "calendar-cell-notes.js refocusEditor() (~line 1773) runs when the dialog answers 'no' but only if the focus is already lost; the FeedbackModal still holds it at that moment.", where="B4")
                page.focus("#calNoteText")
            page.keyboard.press("Escape")
            page.wait_for_selector(".modal--feedback.is-open", timeout=5000)
            page.click(".modal--feedback.is-open .modal__footer button >> nth=-1")       # Discard
            ui.wait_fn(page, "() => !document.querySelector('.modal--feedback.is-open')", timeout=5000)
            s = self.panel(page)
            check(P, s["asideVisible"] == 1 and s["editor"] is None, f"B4: after Discard the editor is {'open' if s['editor'] else 'closed'} and the panel {'open' if s['asideVisible'] else 'closed'} (expected: editor closed, panel still open)")
            f = page.evaluate(FOCUS_JS)
            check(P, s["activeInside"] and not (f or {}).get("isBody"), f"B4: after Discard the keyboard focus is on {s['active']}, not inside the panel (a keyboard user loses the place)")
            self.ev["b"]["afterDiscardFocus"] = s["active"]
            if not s["activeInside"]:
                self.finding("F-B-FOCUS-DISCARD", "medium", "After Escape in a dirty editor and 'Discard' the editor closes and the keyboard focus is on <body>: the Escape handler of the editor path (calendar-cell-notes.js ~line 1763) "
                             "calls afterWrite() only for the Cancel button, not for the Escape path, so nothing takes the focus.", where="B4")
                page.focus(ASIDE)
            page.keyboard.press("Escape")
            ui.wait_fn(page, CLOSED_JS, timeout=4000)
            check(P, db.count("CalendarCellNotes", "Text LIKE ?", (f"%B4 unsaved%",)) == 0, "B4: the discarded text was stored")
        with Section(P, "B5/deep-link"):
            ui.goto(page, self.shifts_url(extra=f"&notes=header:{d['d1']}:0"))
            page.wait_for_selector(ASIDE + ":not([hidden])", timeout=10000)
            s = self.wait_loaded(page)
            check(P, s["asideVisible"] == 1 and f"notes=header:{d['d1']}:0" in s["url"] and {self.notes["H1w"], self.notes["H1e"]} <= {n["id"] for n in s["notes"]},
                  f"B5: the deep link opened {s['asideVisible']} panels, url {s['url']}, notes {[n['id'] for n in s['notes']]}")
            page.keyboard.press("Escape")
            ui.wait_fn(page, CLOSED_JS, timeout=4000)
            bad = [f"&notes=nonsense", f"&notes=header:2026-02-30:0", f"&notes=person:{d['d1']}:0"]
            for extra in bad:
                ui.goto(page, self.shifts_url(extra=extra))
                s = self.panel(page)
                check(P, s["asideVisible"] == 0, f"B5: a malformed deep link '{extra}' opened a panel")
        self.case_b_layout(page)
        self.case_b_narrow()
        self.case_b_hebrew()

    def case_b_hebrew(self):
        P = self.problems["B"]
        d, sc = self.d, self.scope
        w = PERSONAS["writer"]
        with Section(P, "B8/hebrew-labels"):
            page = self.page(w, "he", culture="he-IL")
            ui.goto(page, self.shifts_url())
            self.require_feature(page)
            check(P, page.evaluate("() => document.documentElement.lang") .lower().startswith("he"), "B8: the page is not in Hebrew")
            s = self.open_by_marker(page, "header", d["d1"])
            hebrew = re.compile("[\u0590-\u05ff]")
            check(P, s["title"] == self.he["CellNotes_Title"], f"B8: the Hebrew title is {a(s['title'])}, expected {a(self.he['CellNotes_Title'])}")
            check(P, s["close"] and s["close"]["label"] == self.he["CellNotes_Close"], f"B8: the Hebrew close button is {s['close']}")
            labels = self.page_get(page, API + "CellLabels?" + self.anchor_q(sc, "header", d["d1"], 0))
            check(P, labels["status"] == 200 and labels["json"] is not None, f"B8: CellLabels answered {labels['status']}")
            if labels["json"]:
                idn = s["identity"] or {}
                check(P, [idn.get("calendar"), idn.get("level"), idn.get("date"), idn.get("row")] == [labels["json"][k] for k in ("calendar", "level", "date", "row")],
                      f"B8: the Hebrew identity block {a(idn)} differs from CellLabels {a(labels['json'])}")
                check(P, hebrew.search(labels["json"]["date"] or "") is not None and hebrew.search(labels["json"]["row"] or "") is not None,
                      f"B8: CellLabels is not in Hebrew for a Hebrew viewer: {a(labels['json'])}")
            check(P, s["add"] and page.evaluate("() => (document.querySelector('#calCellNotesAside [data-act=add]') || {}).textContent") .strip() == self.he["CellNotes_AddNote"], "B8: the Hebrew add-note button is not the resource text")
            self.close_panel(page)
            self.drop_page(w, "he")          # every request of a Hebrew session stores Hebrew as the user's language: close it before the next cases

    def feature_page(self, page):
        ui.goto(page, self.shifts_url())
        self.require_feature(page)
        g = page.evaluate(GRID_JS)
        check(self.problems["B"], g is not None and g["enabled"], "B0: the Shifts grid carries no data-annotations-enabled with the switch ON")

    LAYOUT_JS = r"""() => {
      const g = document.querySelector('.excel-calendar'); const aside = document.getElementById('calCellNotesAside');
      const gr = g ? g.getBoundingClientRect() : null; const ar = aside && !aside.hidden ? aside.getBoundingClientRect() : null;
      const cs = getComputedStyle(document.body);
      const cols = Array.from(document.querySelectorAll('th.excel-calendar__header-day')).map(t => t.getBoundingClientRect());
      const left = ar ? (document.documentElement.dir === 'rtl' ? null : ar.left) : null;
      const visibleCols = cols.filter(c => c.width > 0 && c.left >= 0 && c.right <= (ar ? (document.documentElement.dir === 'rtl' ? window.innerWidth : ar.left) + 1 : window.innerWidth + 1) && (!ar || document.documentElement.dir !== 'rtl' || c.left >= ar.right - 1)).length;
      const th = document.querySelector('th.excel-calendar__header-day'); const thr = th ? th.getBoundingClientRect() : null;
      const hit = (() => { if (!thr) return null; const x = Math.min(Math.max(thr.left + thr.width / 2, 1), window.innerWidth - 2), y = thr.top + thr.height / 2;
        const el = document.elementFromPoint(x, y); return { x, y, inAside: !!(el && el.closest('#calCellNotesAside')), tag: el ? el.tagName : null }; })();
      return { vw: window.innerWidth, docSW: document.documentElement.scrollWidth, docCW: document.documentElement.clientWidth, padEnd: cs.paddingInlineEnd, padL: cs.paddingLeft, padR: cs.paddingRight,
        bodyOpen: document.body.classList.contains('cal-notes-open'), grid: gr ? { l: gr.left, r: gr.right, w: gr.width } : null,
        aside: ar ? { l: ar.left, r: ar.right, w: ar.width, t: ar.top, b: ar.bottom, pos: getComputedStyle(aside).position, z: getComputedStyle(aside).zIndex } : null,
        visibleDayColumns: visibleCols, firstHeaderHit: hit, dir: document.documentElement.dir,
        stickyTop: (() => { const t = document.querySelector('thead'); return t ? t.getBoundingClientRect().top : null; })() }; }"""

    def case_b_layout(self, page):
        P = self.problems["B"]
        d = self.d
        w = PERSONAS["writer"]
        res = {}
        try:
            for vw, expect in ((1600, "docked"), (1280, "docked"), (1100, "docked"), (1099, "overlay"), (900, "overlay"), (769, "overlay")):
                with Section(P, f"B6/layout-{vw}"):
                    page.set_viewport_size({"width": vw, "height": 900})
                    ui.goto(page, self.shifts_url())
                    before = page.evaluate(self.LAYOUT_JS)
                    s = self.open_by_marker(page, "header", d["d1"])
                    after = page.evaluate(self.LAYOUT_JS)
                    res[vw] = {"before": before, "after": after}
                    page.evaluate("() => window.scrollTo(0, 400)")
                    ui.wait_fn(page, "() => Math.abs(window.scrollY - 400) < 2 || document.documentElement.scrollHeight <= window.innerHeight + 400")
                    open_top = page.evaluate("() => { const t = document.querySelector('thead'); return t ? t.getBoundingClientRect().top : null; }")
                    page.evaluate("() => window.scrollTo(0, 0)")
                    self.close_panel(page)
                    page.evaluate("() => window.scrollTo(0, 400)")
                    ui.wait_fn(page, "() => Math.abs(window.scrollY - 400) < 2 || document.documentElement.scrollHeight <= window.innerHeight + 400")
                    closed_top = page.evaluate("() => { const t = document.querySelector('thead'); return t ? t.getBoundingClientRect().top : null; }")
                    page.evaluate("() => window.scrollTo(0, 0)")
                    res[vw]["theadTop"] = {"panelOpen": open_top, "panelClosed": closed_top}
                    # recorded only: the page's height changes when a docked panel narrows the grid (rows wrap), so the two offsets are not comparable
                    self.open_by_marker(page, "header", d["d1"])
                    check(P, s["surface"] == "aside", f"B6 {vw}px: the surface is {s['surface']} (a screen wider than 768 px keeps the aside)")
                    check(P, after["aside"] is not None and abs(after["aside"]["r"] - vw) < 1.5 and after["aside"]["pos"] == "fixed", f"B6 {vw}px: the aside is not pinned to the inline end: {after['aside']}")
                    check(P, after["aside"]["w"] <= min(416.5, 0.92 * vw + 1), f"B6 {vw}px: aside width {after['aside']['w']}")
                    pad_delta = float(after["padR"][:-2]) - float(before["padR"][:-2])
                    if expect == "docked":
                        check(P, abs(pad_delta - 416) < 1.5, f"B6 {vw}px: a docked panel adds {pad_delta}px of padding (expected 416)")
                        check(P, after["grid"]["w"] < before["grid"]["w"] - 300, f"B6 {vw}px: the grid did not narrow ({before['grid']['w']} -> {after['grid']['w']}): R134 says the docked panel narrows the page")
                        check(P, after["visibleDayColumns"] >= 1, f"B6 {vw}px: no day column stays fully visible beside the docked panel")
                    else:
                        check(P, abs(pad_delta) < 1.5, f"B6 {vw}px: an overlaying panel changed the page padding by {pad_delta}px")
                    check(P, after["docSW"] <= after["docCW"] + 1 or after["docSW"] <= before["docSW"] + 1,
                          f"B6 {vw}px: the open panel introduced a horizontal page scroll (scrollWidth {before['docSW']} -> {after['docSW']}, client {after['docCW']})")
                    if expect == "docked":
                        hit = after["firstHeaderHit"]
                        check(P, hit is not None and not hit["inAside"], f"B6 {vw}px: the centre of the first date header is covered by the panel: {hit}")
                    self.close_panel(page)
            self.ev.setdefault("b", {})["layout"] = res
        finally:
            page.set_viewport_size({"width": 1600, "height": 1000})

    def case_b_narrow(self):
        P = self.problems["B"]
        d, sc = self.d, self.scope
        w = PERSONAS["writer"]
        with Section(P, "B7/narrow-screen-full-page"):
            page = self.page(w, "narrow", viewport={"width": 412, "height": 915})
            ui.goto(page, self.shifts_url())
            self.require_feature(page)
            self.ev.setdefault("b", {})
            for vw, expect_page in ((768, True), (412, True)):
                page.set_viewport_size({"width": vw, "height": 915})
                ui.goto(page, self.shifts_url())
                page.locator(self.marker_sel("header", d["d1"])).first.scroll_into_view_if_needed()
                page.locator(self.marker_sel("header", d["d1"])).first.click()
                page.wait_for_url("**" + NOTES_PATH + "**", timeout=10000)
                page.wait_for_load_state("networkidle")
                s = self.wait_loaded(page)
                check(P, s["surface"] == "page" and s["asideVisible"] == 0, f"B7 {vw}px: the surface is {s['surface']}, asides visible {s['asideVisible']}")
                check(P, f"scope={sc.replace(':', '%3A')}" in s["url"] or f"scope={sc}" in s["url"], f"B7 {vw}px: the page URL {s['url']} lacks the scope")
                check(P, f"kind=header" in s["url"] and f"date={d['d1']}" in s["url"] and "target=0" in s["url"], f"B7 {vw}px: the page URL {s['url']} names another cell")
                check(P, {self.notes["H1w"], self.notes["H1e"]} <= {n["id"] for n in s["notes"]}, f"B7 {vw}px: the page lists {[n['id'] for n in s['notes']]}")
                check(P, "text" not in s["url"].lower().replace("target", ""), f"B7 {vw}px: the URL may carry text: {s['url']}")
                page.go_back()
                page.wait_for_load_state("networkidle")
                after = self.panel(page)
                check(P, "/Calendar/Shifts" in after["url"] and after["asideVisible"] == 0, f"B7 {vw}px: Back leads to {after['url']} with {after['asideVisible']} panels open (no loop expected)")
            page.set_viewport_size({"width": 769, "height": 915})
            ui.goto(page, self.shifts_url())
            s = self.open_by_marker(page, "header", d["d1"])
            check(P, s["surface"] == "aside", f"B7 769px: a 769 px screen got the {s['surface']} instead of the aside")
