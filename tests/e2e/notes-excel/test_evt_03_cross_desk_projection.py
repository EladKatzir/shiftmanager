"""EVT-03 phase B (D5, D28, AC 11, DEF-TEAMX, NT-58): approved time off and chores on authorized cross-desk views.

Switch ``FF_CALENDAR_ANNOTATIONS`` ON: the Team page of ANOTHER desk (and the Overview of the viewer's desk) shows the approved leave and
the chores of its row people whatever desk stamped them; the Shifts By Person page already did (it reads every request of the molecule's
people).  Switch OFF: today's tenant-filtered loads.  So this test must be RED on a build before EVT-03 (``run_isolated.ps1 -Build a423979``)
and GREEN on the head; it runs on the ISOLATED instance and its database only.

The viewer's tenant (the desk the query filter follows) is the HOME desk of the persona, there is no desk switch in this test:
``kabar_hir`` = desk 2 (he-IL, RTL), ``moladmin_oren`` and ``emp_tz_alhut`` = desk 1, ``areaadmin`` = desk 1.

Fixtures (all rows carry the run label ``QA-evt03-<run id>`` in ``Reason`` / ``Title``; written with ``db.fixture_write`` straight into the
isolated DB, dates relative to the first clean window ``db.clean_window``; ``d+n`` = ``n`` days after its first Sunday).  Stamp = the
``CompanyId`` of the row.  Desk 3 ("Camps") is a THIRD desk of the molecule, so a row stamped on it is hidden from both viewers' tenants
(1 and 2) when the switch is off:

  Dana  (``alhut1_tzafona``, desk 1)  vac d+1..d+2 desk 1 (approved Vacation); dayat d+3 desk 1 (approved Day at, label); after d+4 desk 1
                                      (approved After, renders as the palm); other d+5 desk 3 (approved Vacation: the person-day another
                                      desk stamped); fan1 + fan3 d+6 (the two fan-out copies of ONE leave: same LeaveGroupId, desks 1 and 3);
                                      chore1 d+1 desk 1, chore5 d+5 desk 3 (untyped chores, the Title is the chip text)
  Avi   (``alhut2_tzafona``, desk 1)  never visible: Pending Day at d+1, PendingSecondApproval Day at d+2, Declined Day at d+3 (desk 1),
                                      Canceled Vacation d+4 (desk 1), Pending Vacation d+5 (desk 3), a canceled chore on d+2 (desk 1) and
                                      d+3 (desk 3)
  Hit   (``emp_hit_alhut``, desk 6 "Hitazmut", molecule 2)  approved Vacation d+1..d+2, approved Day at d+3, Pending Day at d+4, chore d+1

Cases (every case is its own section list: a failing or crashing section is RECORDED and the run continues, so a RED run lists everything that is
wrong; a harness safety refusal, ``common.ConfigError``, aborts the run).  The problem messages carry the case id.

  B1  AC 11 + D5, switch ON.     ``kabar_hir`` (desk 2) opens Team(desk 1 x Alhut): Dana's palms on d+1, d+2, d+4, d+5, d+6 (exactly one badge each),
                                 the Day-at badge on d+3 (``Day {label}`` / Hebrew ``יום {label}`` from the .resx, he-IL RTL), the chore chips on d+1 and
                                 d+5; Avi nothing.  ``moladmin_oren`` (desk 1) on Overview, Team(desk 1), Shifts By Person and Chores: the same set on the
                                 first three (identical per-day signatures: consistency), the leave badges on Chores.
  B2  Switch OFF = today.        ``kabar_hir`` Team(desk 1) shows NOTHING of Dana's (DEF-TEAMX as it is today); ``moladmin_oren`` Overview / Team(desk 1)
                                 show the desk-1 rows only (d+5 and d+6's second copy and chore5 are hidden: the VISIBLE Overview change of EVT-03 is
                                 recorded as ``overviewVisibleChange``); Shifts By Person shows every row on and off.  Switch ON again restores B1.
  B3  Fan-out copies once.       The two copies of d+6 render exactly one palm per cell on Overview, Team and (kabar_hir's) cross-desk Team.
  B4  AC 11 other molecule.      ``areaadmin`` on Team(desk 6 "Hitazmut" x Alhut) and on Shifts By Person of molecule 2: Hit's approved Vacation, Day at and
                                 chore; the Pending Day at is absent.  (Switch OFF: Team shows nothing of Hit, today's gap; By Person shows him.)
  B5  NT-58 unauthorized.        ``emp_tz_alhut`` and ``nogrants`` request Team for desk 2 and for desk 6: 403 and the access-denied page, whose HTML
                                 holds no run label, no row name, no badge or grid markup; the DB counts do not move.  ``emp_tz_alhut`` on his own desk
                                 sees the rows his desk may see.  Switch ON and OFF.
  B6  Regression.                Digests of ``TimeOffRequests``, ``Chores``, ``ShiftAssignments`` and ``ShiftInstances`` are identical before the first and after
                                 the last view (the pages are read-only).

The switch is flipped through the Owner page (``set_switch.set_flag``), so each flip is the real thing; the initial state is put back at the end.
Every fixture row is removed again with a labelled ``db.fixture_write`` (the HOME rows a leave might have materialized first); the run fails when
one is left.  Evidence (``test_evt_03_cross_desk_projection_evidence.json``, ``..._views.json``, the row screenshots): no password, token or key is
on any page it captures.

Opt-in (``DEFAULT = False``): ``run_e2e.py --only "evt_03*"``.
"""
import datetime
import os
import uuid
import xml.etree.ElementTree as ET

import common
import db
import scn
import set_switch
import ui
from probe_kit import Section, check

TAGS = ("evt-03", "team", "overview", "projection")
DEFAULT = False

FLAG = "FF_CALENDAR_ANNOTATIONS"

# TimeOffRequest.Type / .Status as stored (Models/Support/Enums.cs)
VACATION, AFTER, DAYAT = 0, 1, 2
PENDING, APPROVED, DECLINED, CANCELED, PENDING_SECOND = 0, 1, 2, 3, 4

DAYS = list(range(0, 7))          # the visible week: Sunday d+0 .. Saturday d+6

GRID_JS = r"""([users, dates]) => {
  const out = {};
  for (const u of users) {
    const rows = document.querySelectorAll('tr[data-row-id="user-' + u + '"]');
    const cells = {};
    for (const d of dates) {
      cells[d] = Array.from(document.querySelectorAll('.excel-calendar__cell[data-row-id="user-' + u + '"][data-date="' + d + '"]')).map(c => {
        const da = c.querySelector('.excel-calendar__badge--dayat');
        return { vacation: c.querySelectorAll('.excel-calendar__badge--vacation').length,
                 dayAt: da ? da.textContent.replace(/\s+/g, ' ').trim() : null,
                 chips: Array.from(c.querySelectorAll('.excel-calendar__assignment')).map(a => a.textContent.replace(/\s+/g, ' ').trim()) };
      });
    }
    out[u] = { rows: rows.length, cells: cells };
  }
  return { lang: document.documentElement.lang, dir: document.documentElement.dir, path: location.pathname,
           grid: !!document.querySelector('.excel-calendar'), cellCount: document.querySelectorAll('.excel-calendar__cell').length, users: out };
}"""


# ------------------------------------------------------------------------------------------------------------------ small helpers
def resx(key, culture):
    """The value of ``key`` in the checkout's English or Hebrew .resx (a checkout without the key: ConfigError, the run aborts)."""
    name = "SharedResources.resx" if culture.startswith("en") else "SharedResources.he-IL.resx"
    path = os.path.join(common.WORKTREE_DIR, "Resources", name)
    for d in ET.parse(path).getroot().findall("data"):
        if d.get("name") == key:
            return " ".join((d.findtext("value") or "").split())
    raise common.ConfigError(f"{name} holds no '{key}' - run the harness from a checkout that has it")


def dayat_text(label, lang):
    """What the Day-at badge shows: the page's ``DayAt_CalendarBadge`` format filled with the label (``Day {0}`` / ``יום {0}``)."""
    fmt = resx("DayAt_CalendarBadge", "he-IL" if (lang or "").startswith("he") else "en-US")
    return fmt.replace("{0}", label)


def leave(days, desk, kind=VACATION, status=APPROVED, label=None, group=None):
    return {"what": "leave", "days": days, "desk": desk, "type": kind, "status": status, "label": label, "group": group,
            "active": status == APPROVED}


def chore(day, desk, molecule, canceled=False):
    return {"what": "chore", "days": (day, day), "desk": desk, "molecule": molecule, "canceled": canceled, "active": not canceled}


def covers(spec, day):
    return spec["days"][0] <= day <= spec["days"][1]


class Subject:
    """One person with their fixtures: ``specs`` = key -> spec, ``ids`` = key -> the DB id the insert returned, ``titles`` = key -> chore Title."""

    def __init__(self, name, user_id, specs):
        self.name, self.user_id, self.specs = name, user_id, specs
        self.ids, self.titles, self.labels = {}, {}, {}

    def active_keys(self):
        return [k for k, s in self.specs.items() if s["active"]]

    def keys_on_desk(self, desk):
        return [k for k in self.active_keys() if self.specs[k]["desk"] == desk]

    def never_visible_texts(self):
        """Strings that must appear on NO calendar page: the labels of non-approved Day-at rows and the titles of canceled chores."""
        out = []
        for k, s in self.specs.items():
            if s["active"]:
                continue
            if s["what"] == "leave" and s.get("label"):
                out.append(self.labels[k])
            if s["what"] == "chore":
                out.append(self.titles[k])
        return out

    def expected(self, visible, day, lang):
        """What the cell of ``day`` must show given the visible fixture keys: ``(palm 0/1, day-at text | None, chore titles that must be there)``."""
        palm, day_at, chores = 0, None, []
        for k in visible:
            s = self.specs[k]
            if not covers(s, day):
                continue
            if s["what"] == "leave":
                if s["type"] == DAYAT:
                    day_at = dayat_text(self.labels[k], lang)
                else:
                    palm = 1
            else:
                chores.append(self.titles[k])
        return palm, day_at, chores


# ------------------------------------------------------------------------------------------------------------------ the run
class Run:
    def __init__(self, ctx):
        self.ctx = ctx
        self.ids = scn.Ids()
        self.w = db.clean_window(weeks=2)
        self.start = self.w.d(0)
        self.label = db.qa_label("evt03")
        self.dates = [self.w.d(n) for n in DAYS]
        self.desk1 = self.ids.desk
        self.desk2 = self.ids.desk2
        self.desk3 = db.scalar("SELECT Id FROM Companies WHERE Name = 'Camps' AND MoleculeId = ?", (self.ids.mol,))
        self.desk6 = db.scalar("SELECT Id FROM Companies WHERE Name = 'Hitazmut' AND MoleculeId = ?", (self.ids.mol2,))
        for name in ("desk3", "desk6"):
            if getattr(self, name) is None:
                raise RuntimeError(f"the snapshot lacks the {name} the fixtures need")
        self.group = str(uuid.uuid4()).upper()                  # LeaveGroupId as EF stores a Guid in SQLite
        self.creator = db.user_id("moladmin_oren")
        self.problems = {c: [] for c in ("B1", "B2", "B3", "B4", "B5", "B6", "setup")}
        self.evidence = {"build": ctx.cfg.build_sha, "window": self.w.record(), "label": self.label,
                         "desks": {"desk1": self.desk1, "desk2": self.desk2, "desk3": self.desk3, "desk6": self.desk6},
                         "switchLog": [], "views": {}, "shots": [], "observations": []}
        self.pages = {}
        self.views = {}
        self.created_leave, self.created_chore = [], []
        self.tenant = {p: db.scalar("SELECT CompanyId FROM Users WHERE Id = ?", (db.user_id(p),))
                       for p in ("kabar_hir", "moladmin_oren", "emp_tz_alhut", "areaadmin", "nogrants")}
        self.evidence["tenants"] = dict(self.tenant)

        d1, d3, d6 = self.desk1, self.desk3, self.desk6
        m1, m2 = self.ids.mol, self.ids.mol2
        self.dana = Subject("dana", self.ids.subject, {
            "vac": leave((1, 2), d1), "dayat": leave((3, 3), d1, DAYAT, label="dayat"), "after": leave((4, 4), d1, AFTER),
            "other": leave((5, 5), d3), "fan1": leave((6, 6), d1, group=self.group), "fan3": leave((6, 6), d3, group=self.group),
            "chore1": chore(1, d1, m1), "chore5": chore(5, d3, m1)})
        self.avi = Subject("avi", self.ids.subject2, {
            "pending": leave((1, 1), d1, DAYAT, PENDING, "pending"), "second": leave((2, 2), d1, DAYAT, PENDING_SECOND, "second"),
            "declined": leave((3, 3), d1, DAYAT, DECLINED, "declined"), "canceled": leave((4, 4), d1, VACATION, CANCELED),
            "pending3": leave((5, 5), d3, VACATION, PENDING),
            "choreX1": chore(2, d1, m1, canceled=True), "choreX3": chore(3, d3, m1, canceled=True)})
        self.hit = Subject("hit", self.ids.other_molecule_user, {
            "hvac": leave((1, 2), d6), "hdayat": leave((3, 3), d6, DAYAT, label="hdayat"), "hpending": leave((4, 4), d6, DAYAT, PENDING, "hpending"),
            "hchore": chore(1, d6, m2)})
        self.subjects = [self.dana, self.avi, self.hit]
        self.user_ids = [s.user_id for s in self.subjects]
        self.names = {s.name: db.scalar("SELECT DisplayName FROM Users WHERE Id = ?", (s.user_id,)) for s in self.subjects}

    # ---- fixtures -----------------------------------------------------------------------------------------
    @staticmethod
    def _now():
        return datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S.%f")

    def insert_fixtures(self):
        for subj in self.subjects:
            for key, s in subj.specs.items():
                first, last = (self.w.d(s["days"][0]), self.w.d(s["days"][1]))
                if s["what"] == "leave":
                    label = f"{self.label}-{key}" if s["label"] else None
                    subj.labels[key] = label
                    _, rid = db.fixture_write(
                        "INSERT INTO TimeOffRequests (CompanyId, UserId, StartDate, EndDate, Type, Reason, Label, Status, Private, CreatedAt, LeaveGroupId) "
                        "VALUES (?, ?, ?, ?, ?, ?, ?, ?, 0, ?, ?)",
                        (s["desk"], subj.user_id, first, last, s["type"], f"{self.label}-{subj.name}-{key}", label, s["status"], self._now(), s["group"]),
                        label=self.label)
                    subj.ids[key] = rid
                    self.created_leave.append(rid)
                else:
                    title = f"{self.label}-{key}"
                    subj.titles[key] = title
                    _, rid = db.fixture_write(
                        "INSERT INTO Chores (CompanyId, MoleculeId, UserId, Date, Title, WeightMinutes, CreatedBy, CreatedAt, CanceledAt, CanceledBy) "
                        "VALUES (?, ?, ?, ?, ?, 480, ?, ?, ?, ?)",
                        (s["desk"], s["molecule"], subj.user_id, first, title, self.creator, self._now(),
                         self._now() if s["canceled"] else None, self.creator if s["canceled"] else None), label=self.label)
                    subj.ids[key] = rid
                    self.created_chore.append(rid)
        self.evidence["fixtures"] = {s.name: {"ids": s.ids, "user": s.user_id} for s in self.subjects}

    def remove_fixtures(self):
        """Labelled deletes (the HOME rows a leave might have materialized first); returns what is left."""
        for rid in self.created_leave:
            db.fixture_write("DELETE FROM ShiftAssignments WHERE SourceTimeOffRequestId = ?", (rid,), label=self.label)
            db.fixture_write("DELETE FROM TimeOffRequests WHERE Id = ?", (rid,), label=self.label)
        for rid in self.created_chore:
            db.fixture_write("DELETE FROM Chores WHERE Id = ?", (rid,), label=self.label)
        return {"timeOff": db.count("TimeOffRequests", "Reason LIKE ?", (f"{self.label}%",)),
                "chores": db.count("Chores", "Title LIKE ?", (f"{self.label}%",)),
                "homeRows": sum(db.count("ShiftAssignments", "SourceTimeOffRequestId = ?", (rid,)) for rid in self.created_leave)}

    # ---- switch -------------------------------------------------------------------------------------------
    @staticmethod
    def switch_row():
        rows = db.q("SELECT IsEnabled FROM FeatureFlags WHERE Name = ? AND CompanyId IS NULL AND UserId IS NULL", (FLAG,))
        return None if not rows else bool(rows[0]["IsEnabled"])

    def set_switch(self, on):
        res = set_switch.set_flag(self.ctx.browser, FLAG, on)
        row = self.switch_row()
        self.evidence["switchLog"].append({"want": on, "changed": res["changed"], "dbIsEnabled": row})
        if row != on:
            raise AssertionError(f"SM_DB says {FLAG} IsEnabled={row} after the Owner page saved {on}")
        self.switch_on = on

    # ---- pages --------------------------------------------------------------------------------------------
    def page(self, persona):
        if persona not in self.pages:
            _, self.pages[persona] = self.ctx.login(persona)
        return self.pages[persona]

    def url(self, view):
        s, i = self.start, self.ids
        return {"team1": f"/Calendar/Team?Start={s}&SelectedCompanyId={self.desk1}&SelectedJobTypeId={i.jt}",
                "team6": f"/Calendar/Team?Start={s}&SelectedCompanyId={self.desk6}&SelectedJobTypeId={i.jt}",
                "overview": f"/Calendar/Overview?Start={s}",
                "byperson1": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i.mol}&JobTypeId={i.jt}&Tab=0",
                "byperson2": f"/Calendar/Shifts?Start={s}&Mode=user&MoleculeId={i.mol2}&JobTypeId={i.jt}&Tab=0",
                "chores1": f"/Calendar/Chores?Start={s}&MoleculeId={i.mol}"}[view]

    def read(self, persona, view, tag, shot=None, focus=None):
        """Open ``view`` as ``persona`` and read the cells of every fixture person; ``tag`` names the reading in the evidence.
        ``shot`` (a file stem) also saves a viewport screenshot with the row of ``focus`` (a Subject) scrolled into view."""
        page = self.page(persona)
        ui.goto(page, self.url(view))
        page.wait_for_selector(".excel-calendar__cell", state="attached")
        grid = page.evaluate(GRID_JS, [self.user_ids, self.dates])
        html = page.content()
        grid["htmlHas"] = {t: (t in html) for s in self.subjects for t in s.never_visible_texts()}
        grid["persona"], grid["view"], grid["switch"] = persona, view, self.switch_on
        if shot and focus is not None:
            state = ui.reveal_row(page, f"user-{focus.user_id}")
            row = page.locator(f'tr[data-row-id="user-{focus.user_id}"]').first
            if state == "visible":
                row.scroll_into_view_if_needed()
            path = os.path.join(common.evid_dir(), f"evt03_{shot}.png")
            page.screenshot(path=path)
            self.evidence["shots"].append(os.path.basename(path))
        self.views[tag] = grid
        self.evidence["views"][tag] = {"persona": persona, "view": view, "switch": self.switch_on, "lang": grid["lang"], "dir": grid["dir"],
                                       "cellCount": grid["cellCount"],
                                       "people": {s.name: {"rows": grid["users"][str(s.user_id)]["rows"] if str(s.user_id) in grid["users"] else None}
                                                  for s in self.subjects}}
        return grid

    # ---- expectations -------------------------------------------------------------------------------------
    def visible_keys(self, subj, view, tenant):
        """Which of the subject's ACTIVE fixture rows a view must show.  By Person and Chores read the molecule's people whatever the switch; Team and
        Overview follow the switch: ON = every row of the shown people, OFF = only the rows stamped on the viewer's tenant (today)."""
        if view.startswith("byperson") or view.startswith("chores"):
            return subj.active_keys()
        if self.switch_on:
            return subj.active_keys()
        return subj.keys_on_desk(tenant)

    def expect(self, cp, who, grid, subj, visible, chores=True):
        """Compare the cells of ``subj`` in ``grid`` with what the visible fixture keys give.  Problems go to ``cp`` prefixed by ``who``."""
        data = grid["users"].get(str(subj.user_id))
        if not data or not data["rows"]:
            cp.append(f"{who}: no row for {subj.name} (user {subj.user_id}) on the page - the check would be vacuous")
            return
        titles_all = [t for t in subj.titles.values()]
        for n in DAYS:
            date = self.w.d(n)
            cells = data["cells"].get(date) or []
            if not cells:
                cp.append(f"{who}: no cell for {subj.name} on d+{n} ({date})")
                continue
            palm, day_at, chores_there = subj.expected(visible, n, grid["lang"])
            for c in cells:
                if c["vacation"] != palm:
                    cp.append(f"{who}: {subj.name} d+{n}: {c['vacation']} palm badge(s), expected {palm} (visible rows: {sorted(visible)})")
                if c["dayAt"] != day_at:
                    cp.append(f"{who}: {subj.name} d+{n}: Day-at badge {c['dayAt']!r}, expected {day_at!r}")
                if chores:
                    for t in titles_all:
                        has = any(t in chip for chip in c["chips"])
                        want = t in chores_there
                        if has != want:
                            cp.append(f"{who}: {subj.name} d+{n}: chore chip {t.replace(self.label + '-', '')!r} {'shown' if has else 'missing'}, expected {'shown' if want else 'absent'}")
        if not grid.get("leaksChecked"):                       # once per reading, whoever asks first
            grid["leaksChecked"] = True
            for text, there in grid["htmlHas"].items():
                if there:
                    cp.append(f"{who}: the page carries {text.replace(self.label + '-', '')!r}, a label of a request that is not approved / a canceled chore")

    def signature(self, grid, subj):
        """Per day: (palm count, the Day-at LABEL without the page's language wrapper, the chore keys shown) - comparable between an en-US and a he-IL page."""
        fmt = resx("DayAt_CalendarBadge", "he-IL" if grid["lang"].startswith("he") else "en-US")
        head, tail = fmt.split("{0}")
        out = {}
        for n in DAYS:
            cells = (grid["users"].get(str(subj.user_id)) or {"cells": {}})["cells"].get(self.w.d(n)) or []
            c = cells[0] if cells else None
            if c is None:
                out[n] = None
                continue
            label = c["dayAt"]
            if label is not None:
                label = label[len(head):] if label.startswith(head) else label
                label = label[:len(label) - len(tail)] if tail and label.endswith(tail) else label
            out[n] = (c["vacation"], label, sorted(k for k, t in subj.titles.items() if any(t in chip for chip in c["chips"])))
        return out

    # ---- B5 helper ----------------------------------------------------------------------------------------
    def refused(self, cp, who, persona, desk):
        """``persona`` requests Team of ``desk``: 403 / the access-denied page, and nothing of the data in the HTML."""
        page = self.page(persona)
        before = self.counts()
        resp = page.goto(ui.base() + f"/Calendar/Team?Start={self.start}&SelectedCompanyId={desk}&SelectedJobTypeId={self.ids.jt}", wait_until="domcontentloaded")
        page.wait_for_load_state("networkidle")
        html = page.content()
        status, path = resp.status, ui.path_of(page.url)
        check(cp, status == 403 and path.lower().startswith("/accessdenied"), f"{who}: status {status} on {path}, expected 403 and the /AccessDenied page")
        leaks = [t for t in [self.label] + list(self.names.values()) + ["excel-calendar__cell", "excel-calendar__badge", 'data-row-id="user-'] if t and t in html]
        check(cp, not leaks, f"{who}: the refused response carries {leaks}")
        after = self.counts()
        check(cp, before == after, f"{who}: row counts moved {before} -> {after}")
        self.evidence["observations"].append({"refusal": who, "status": status, "path": path, "title": page.title(), "htmlLength": len(html)})

    @staticmethod
    def counts():
        return {t: db.count(t) for t in ("TimeOffRequests", "Chores", "ShiftAssignments")}

    @staticmethod
    def digests():
        return db.table_digests(["TimeOffRequests", "Chores", "ShiftAssignments", "ShiftInstances"])

    # ---- the cases ----------------------------------------------------------------------------------------
    def b1(self):
        cp = self.problems["B1"]
        with Section(cp, "B1/team-cross-desk"):
            g = self.read("kabar_hir", "team1", "on/kabar_hir/team1", shot="B1_team_desk1_kabar_hir_switch_on", focus=self.dana)
            check(cp, g["dir"] == "rtl" and g["lang"].startswith("he"), f"B1 kabar_hir Team(desk 1): lang={g['lang']!r} dir={g['dir']!r}, expected the he-IL RTL page")
            self.expect(cp, "B1 kabar_hir on Team(desk 1)", g, self.dana, self.visible_keys(self.dana, "team1", self.tenant["kabar_hir"]))
            self.expect(cp, "B1 kabar_hir on Team(desk 1)", g, self.avi, [])
        for view, shot in (("overview", "B1_overview_oren_switch_on"), ("team1", None), ("byperson1", "B1_byperson_oren"), ("chores1", None)):
            with Section(cp, f"B1/{view}"):
                g = self.read("moladmin_oren", view, f"on/oren/{view}", shot=shot, focus=self.dana)
                self.expect(cp, f"B1 moladmin_oren on {view}", g, self.dana, self.visible_keys(self.dana, view, self.tenant["moladmin_oren"]),
                            chores=(view != "chores1"))
                self.expect(cp, f"B1 moladmin_oren on {view}", g, self.avi, [], chores=(view != "chores1"))
                if view == "chores1":                           # the Chores page loads its own chips: recorded, not asserted
                    cells = {n: [c["chips"] for c in g["users"][str(self.dana.user_id)]["cells"].get(self.w.d(n)) or []] for n in (1, 5)}
                    self.evidence["observations"].append({"choresPageDanaChips": cells})
        with Section(cp, "B1/consistency"):
            sigs = {v: self.signature(self.views[f"on/oren/{v}"], self.dana) for v in ("overview", "team1", "byperson1")}
            check(cp, sigs["overview"] == sigs["team1"] == sigs["byperson1"],
                  f"B1 consistency: Dana's per-day signatures differ between Overview / Team / By Person: {sigs}")
            check(cp, self.signature(self.views["on/kabar_hir/team1"], self.dana) == sigs["team1"],
                  "B1 consistency: the cross-desk Team (kabar_hir) shows another set than the own-desk Team (moladmin_oren)")

    def b3(self):
        cp = self.problems["B3"]
        with Section(cp, "B3/fan-out"):
            copies = db.q("SELECT CompanyId, LeaveGroupId, Status, StartDate, EndDate FROM TimeOffRequests WHERE Id IN (?, ?) ORDER BY Id",
                          (self.dana.ids["fan1"], self.dana.ids["fan3"]))
            check(cp, len(copies) == 2 and len({c["LeaveGroupId"] for c in copies}) == 1 and len({c["CompanyId"] for c in copies}) == 2,
                  f"B3 fixture: expected two copies of one leave on two desks, got {copies}")
            self.evidence["observations"].append({"fanOutCopies": copies})
            for tag in ("on/kabar_hir/team1", "on/oren/overview", "on/oren/team1"):
                g = self.views.get(tag)
                check(cp, g is not None, f"B3 {tag}: the view was not read")
                if g is None:
                    continue
                cells = (g["users"].get(str(self.dana.user_id)) or {"cells": {}})["cells"].get(self.w.d(6)) or []
                counts = [c["vacation"] for c in cells]
                check(cp, counts and all(n == 1 for n in counts), f"B3 {tag}: palm badges on d+6 = {counts}, expected exactly one per cell")
                self.evidence["observations"].append({"fanOutPalmCount": {tag: counts}})

    def b4(self):
        cp = self.problems["B4"]
        with Section(cp, "B4/team-other-molecule"):
            g = self.read("areaadmin", "team6", "on/areaadmin/team6", shot="B4_team_hitazmut_areaadmin_switch_on", focus=self.hit)
            self.expect(cp, "B4 areaadmin on Team(desk 6)", g, self.hit, self.visible_keys(self.hit, "team6", self.tenant["areaadmin"]))
        with Section(cp, "B4/byperson-molecule-2"):
            g = self.read("areaadmin", "byperson2", "on/areaadmin/byperson2", shot="B4_byperson_molecule2_areaadmin", focus=self.hit)
            self.expect(cp, "B4 areaadmin on Shifts By Person (molecule 2)", g, self.hit, self.visible_keys(self.hit, "byperson2", self.tenant["areaadmin"]))

    def b5(self, state):
        cp = self.problems["B5"]
        for persona in ("emp_tz_alhut", "nogrants"):
            for desk, name in ((self.desk2, "desk 2"), (self.desk6, "desk 6")):
                with Section(cp, f"B5/{state}/{persona}/{name}"):
                    self.refused(cp, f"B5 {state} {persona} on Team({name})", persona, desk)
        with Section(cp, f"B5/{state}/own-desk"):
            g = self.read("emp_tz_alhut", "team1", f"{state}/emp_tz_alhut/team1")
            self.expect(cp, f"B5 {state} emp_tz_alhut on his own desk's Team", g, self.dana,
                        self.visible_keys(self.dana, "team1", self.tenant["emp_tz_alhut"]))
            self.expect(cp, f"B5 {state} emp_tz_alhut on his own desk's Team", g, self.avi, [])

    def b2_off(self):
        cp = self.problems["B2"]
        with Section(cp, "B2/team-cross-desk-off"):
            g = self.read("kabar_hir", "team1", "off/kabar_hir/team1", shot="B2_team_desk1_kabar_hir_switch_off", focus=self.dana)
            self.expect(cp, "B2 (off) kabar_hir on Team(desk 1)", g, self.dana, self.visible_keys(self.dana, "team1", self.tenant["kabar_hir"]))
            self.expect(cp, "B2 (off) kabar_hir on Team(desk 1)", g, self.avi, [])
            check(cp, not self.visible_keys(self.dana, "team1", self.tenant["kabar_hir"]), "B2 harness: kabar_hir's tenant stamps a Dana fixture - the OFF expectation is not 'nothing'")
        for view, shot in (("overview", "B2_overview_oren_switch_off"), ("team1", None), ("byperson1", None)):
            with Section(cp, f"B2/{view}-off"):
                g = self.read("moladmin_oren", view, f"off/oren/{view}", shot=shot, focus=self.dana)
                self.expect(cp, f"B2 (off) moladmin_oren on {view}", g, self.dana, self.visible_keys(self.dana, view, self.tenant["moladmin_oren"]))
                self.expect(cp, f"B2 (off) moladmin_oren on {view}", g, self.avi, [])
        with Section(cp, "B2/team6-off"):
            g = self.read("areaadmin", "team6", "off/areaadmin/team6", shot="B2_team_hitazmut_areaadmin_switch_off", focus=self.hit)
            self.expect(cp, "B2 (off) areaadmin on Team(desk 6)", g, self.hit, self.visible_keys(self.hit, "team6", self.tenant["areaadmin"]))
        with Section(cp, "B2/byperson2-off"):
            g = self.read("areaadmin", "byperson2", "off/areaadmin/byperson2")
            self.expect(cp, "B2 (off) areaadmin on By Person (molecule 2)", g, self.hit, self.visible_keys(self.hit, "byperson2", self.tenant["areaadmin"]))
        with Section(cp, "B2/overview-visible-change"):
            def d5(tag):
                cells = (self.views[tag]["users"].get(str(self.dana.user_id)) or {"cells": {}})["cells"].get(self.w.d(5)) or []
                return {"palm": [c["vacation"] for c in cells], "chips": [c["chips"] for c in cells]}
            change = {"switchOff": d5("off/oren/overview"), "switchOn": d5("on/oren/overview")}
            self.evidence["overviewVisibleChange"] = {
                "what": "moladmin_oren, Overview of desk 1, Dana d+5 (a Vacation and a chore stamped on desk 3, a roster person's rows another desk entered)",
                "day": self.w.d(5), **change}
            off = change["switchOff"]                       # the ON side is asserted by B1 (Overview, Dana d+5 = one palm and the chore chip)
            check(cp, off["palm"] and all(n == 0 for n in off["palm"]),
                  f"B2 overview visible change: Dana d+5 palm count with the switch off = {off['palm']}, expected 0 (today's tenant-filtered Overview)")

    def b2_restore(self):
        cp = self.problems["B2"]
        with Section(cp, "B2/switch-on-again"):
            g = self.read("kabar_hir", "team1", "on2/kabar_hir/team1")
            self.expect(cp, "B2 (switch on again) kabar_hir on Team(desk 1)", g, self.dana, self.visible_keys(self.dana, "team1", self.tenant["kabar_hir"]))
            self.expect(cp, "B2 (switch on again) kabar_hir on Team(desk 1)", g, self.avi, [])

    def b6(self, before, after):
        cp = self.problems["B6"]
        diff = db.diff_digests(before, after)
        check(cp, not diff, f"B6: the read-only pages changed rows: {diff}")
        self.evidence["digestDiff"] = diff
        self.evidence["rowCounts"] = {t: len(rows) for t, rows in after.items()}


def run(ctx):
    r = Run(ctx)
    evidence = r.evidence
    r.initial_switch = r.switch_row()
    r.switch_on = bool(r.initial_switch)
    evidence["initialSwitch"] = r.initial_switch
    leftovers = None
    try:
        with Section(r.problems["setup"], "setup/fixtures"):
            r.insert_fixtures()
        if not r.created_leave:
            raise AssertionError("no fixture was written")
        before = r.digests()
        r.set_switch(True)

        r.b1()
        r.b3()
        r.b4()
        r.b5("on")

        r.set_switch(False)
        r.b2_off()
        r.b5("off")

        r.set_switch(True)
        r.b2_restore()

        r.b6(before, r.digests())
    finally:
        try:
            if r.switch_row() != r.initial_switch and r.initial_switch is not None:
                r.set_switch(bool(r.initial_switch))
        except Exception as ex:  # noqa: BLE001 - recorded: the run must still clean its fixtures
            evidence["observations"].append({"switchRestoreFailed": f"{type(ex).__name__}: {(str(ex).splitlines() or [''])[0][:200]}"})
            ctx.notes.append(f"the switch was not put back to {r.initial_switch}: {type(ex).__name__}")
        leftovers = r.remove_fixtures()
        evidence["cleanup"] = leftovers
        evidence["finalSwitch"] = r.switch_row()

    cases = {}
    for case, probs in r.problems.items():
        cases[case] = {"result": "PASS" if not probs else "FAIL", "problems": probs}
    evidence["cases"] = cases
    problems = [p for probs in r.problems.values() for p in probs]
    if any(v for v in leftovers.values()):
        problems.append(f"cleanup left fixtures behind: {leftovers}")
    if r.switch_row() != r.initial_switch:
        problems.append(f"the switch is {r.switch_row()}, it was {r.initial_switch} when the run started")
    evidence["problems"] = problems
    ctx.save("evidence", evidence)
    ctx.save("views", r.views)
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    assert not problems, f"{len(problems)} problem(s) on build {sha} (cases: " + ", ".join(f"{c}={v['result']}" for c, v in cases.items()) + "):\n  - " + "\n  - ".join(problems[:60])
    return {"build": sha, "cases": {c: v["result"] for c, v in cases.items()}, "cleanup": leftovers}
