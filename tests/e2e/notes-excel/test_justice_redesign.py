"""Justice redesign (plan 10, batch B5, section 7.7 "e2e"): the Analytics page with its three tabs, the calendar drawer and the golden numbers.

Opt-in (``DEFAULT = False``): ``run_e2e.py --lane 3 --only "test_justice_redesign*"``.  Lanes 2-5 only, never lane 1, never the live :5000 database.

It needs the GOLDEN lane data of ``fixtures/make_justice_golden.py`` (read its docstring for the run order: CopyOnly, one start to migrate, the fixture,
a start with ``-KeepDb``, then ``pt_kit.py set-logins golden-viewer@qa-gen.example golden-viewer-b@qa-gen.example``).  The fixture dates everything from
"today", so the test refuses a manifest of another day (``common.ConfigError``: regenerate the lane).  Golden numbers are the plan's section 7.4
text; they are NEVER edited to fit: when one does not appear, the code or the fixture is wrong.

Sections (a failing or crashing section is RECORDED as a problem and the run continues, so one run lists everything that is wrong):
  numbers/<en|he>      G3 (Desks, By size and Equal share), the People table, G3b (molecule B), G5 (Chores: molecules, desks, people, then the
                       compare columns) and G6 (the Hakam pool + the not-counted rows) read exactly the section 7.4 text, in both languages
  chrome/<en|he>       the page language and direction, the three tab links, a bar that grows from the inline start (right in he-IL), the period
                       arrows mirrored in he-IL, the "all desks" link
  interact             sort by keyboard, Desks mode (open a desk, back), basis (By size to Equal share changes the fair-share columns, never the Total, and
                       is absent on a person table), compare (Previous period: the Then column equals the Previous arrow, clear), the capped notes, the CSV
  drawer/<calendar>    the drawer of each calendar: the right tab, the period and the job type carried, "Open full view" keeps basis / rows / compare
                       (drawer/<calendar>/custom-compare: choosing Custom in the compare list fetches nothing and opens its dates; Apply sends cmp=custom)
  drawer/narrow        380 px compact layout and 375 px full screen without horizontal scroll (also with the 120-character name)
  drawer/serialize     changing the job-type select and then the compare select fetches the fragment with every field (real browser)
  drawer/hole          a grid hole cell clicked BEFORE any fragment arrived loads the candidates for the calendar's own dates
  drawer/chore-focus   the Chores focus items light up their grid cells; closing the drawer clears them
  page375              ``scrollWidth <= innerWidth`` on every tab at 375 px
  themes               light and dark screenshots of tags, bars, greyed and locked rows (saved in the evidence folder); a WCAG probe (CSS opacity multiplied
                       down the tree, skipped background-image elements counted) over the four pages, the toolbar button, the drawer and its candidates view, BOTH themes
  viewer-b             a viewer whose ViewJusticeTable reaches an area the on-call calendar does not show: locked rows without names, 403 on a drill
  oncall-pool          tick / untick on the Users page moves a person into / out of the not-counted rows
Every state the run changes is put back (the pool row, the preferred language); the run fails when something is left.  Evidence:
``<test>_evidence.json`` plus the screenshots.
"""
import csv
import datetime
import io
import json
import os
import re

from playwright.sync_api import TimeoutError as PlaywrightTimeout

import common
import db
import ui
from probe_kit import Section, check, has_hebrew, preferred_language, restore_preferred_language, set_culture

TAGS = ("justice", "persona")
DEFAULT = False

VIEWER = "golden-viewer@qa-gen.example"
VIEWER_B = "golden-viewer-b@qa-gen.example"
CULTURES = {"en": "en-US", "he": "he-IL"}
WINDOW_PARAMS = "period=custom&from={from_}&to={to}"

# ---------------------------------------------------------------------------------------------------------------- page snapshots (real browser)
TABLES_JS = r"""() => {
  const clean = (el) => { const c = el.cloneNode(true);
    c.querySelectorAll('.visually-hidden,.fair-chip,.fair-bar,.fair-expand,.fair-lock,.fair-muted-glyph,.fair-muted-label,.fair-tag').forEach(x => x.remove());
    return c.textContent.replace(/\s+/g, ' ').trim(); };
  return Array.from(document.querySelectorAll('[data-fair-table]')).map(sec => ({
    id: sec.dataset.fairTable,
    summary: Array.from(sec.querySelectorAll('.fair-summary')).map(e => e.textContent.replace(/\s+/g, ' ').trim()),
    captions: Array.from(sec.querySelectorAll('.fair-compare-caption,.fair-notcounted-caption')).map(e => e.textContent.replace(/\s+/g, ' ').trim()),
    rows: Array.from(sec.querySelectorAll('[data-fair-row]')).filter(r => r.closest('table')).map(r => {
      const tr = r.tagName === 'TR' ? r : r.querySelector('tr'); const th = tr.querySelector('th.fair-name');
      const o = { row: r.dataset.fairRow, muted: tr.classList.contains('fair-muted-item') || !!tr.closest('.fair-notcounted'),
                  greyed: tr.classList.contains('fair-row--muted'), locked: tr.classList.contains('fair-row--locked'), hiddenRow: !!tr.hidden,
                  name: th ? clean((th.querySelector('.fair-name__text,bdi')) || th) : '', nameFull: th ? th.textContent.replace(/\s+/g, ' ').trim() : '',
                  lockGlyph: !!tr.querySelector('.fair-lock'), cells: {}, chip: {}, tone: {} };
      tr.querySelectorAll('td[data-fair-col]').forEach(c => { const k = c.dataset.fairCol; const num = c.querySelector('.fair-num'); o.cells[k] = num ? num.textContent.replace(/\s+/g, ' ').trim() : clean(c);
        const ch = c.querySelector('.fair-chip'); if (ch) o.chip[k] = ch.classList.contains('fair-chip--over') ? 'over' : 'under';
        const m = c.className.match(/fair-cell--(over|under)/); if (m) o.tone[k] = m[1]; });
      return o; }) })); }"""

CHROME_JS = r"""() => {
  const rect = (el) => { if (!el) return null; const r = el.getBoundingClientRect(); return { l: r.left, r: r.right, w: r.width }; };
  const bar = document.querySelector('.fair-bar'); const done = bar ? bar.querySelector('.fair-bar__done') : null;
  const prev = document.querySelector('a[data-step="prev"]'); const next = document.querySelector('a[data-step="next"]');
  return { lang: document.documentElement.lang, dir: document.documentElement.dir,
           tabs: Array.from(document.querySelectorAll('.justice-tabs__link')).map(a => ({ text: a.textContent.trim(), current: a.getAttribute('aria-current') })),
           bar: rect(bar), done: rect(done), prev: rect(prev), next: rect(next),
           scrollW: document.documentElement.scrollWidth, innerW: window.innerWidth,
           toasts: Array.from(document.querySelectorAll('.toast')).map(t => (t.innerText || '').trim().replace(/\s+/g, ' ')) }; }"""

DRAWER_JS = r"""() => { const d = document.querySelector('[data-justice-drawer]'); const root = d ? d.querySelector('[data-justice-fragment-root]') : null;
  const r = d ? d.getBoundingClientRect() : null;
  return { open: !!d && d.classList.contains('justice-drawer--open'), root: root ? Object.assign({}, root.dataset) : null,
           tables: root ? Array.from(d.querySelectorAll('[data-fair-table]')).map(s => ({ id: s.dataset.fairTable, rows: s.querySelectorAll('li[data-fair-row]').length })) : [],
           focus: Array.from(document.querySelectorAll('.justice-focus-list__item')).map(i => ({ kind: i.dataset.justiceHoleKind, date: i.dataset.justiceHoleDate,
                  rowid: i.dataset.justiceHoleRowid, instance: i.dataset.justiceHoleShiftInstance })),
           focusEmpty: !!document.querySelector('.justice-focus-list__empty'),
           scrollW: d ? d.scrollWidth : null, clientW: d ? d.clientWidth : null, docScrollW: document.documentElement.scrollWidth, innerW: window.innerWidth,
           rect: r ? { l: r.left, r: r.right, w: r.width, t: r.top, b: r.bottom } : null, innerH: window.innerHeight,
           full: Array.from(document.querySelectorAll('[data-justice-open-full]')).map(a => a.getAttribute('href')),
           toasts: Array.from(document.querySelectorAll('.toast')).map(t => (t.innerText || '').trim().replace(/\s+/g, ' ')) }; }"""

OPEN_DRAWER_JS = r"""() => { const t = document.querySelector('[data-justice-trigger]');
  return t ? { fragment: t.getAttribute('data-justice-fragment-url'), helper: t.getAttribute('data-justice-helper-url'), kind: t.getAttribute('data-justice-kind') } : null; }"""

CHORE_CELLS_JS = r"""() => ({ holes: Array.from(document.querySelectorAll('td[data-justice-row-kind="chore"][data-justice-hole="1"]')).map(c => c.dataset.rowId + '|' + c.dataset.date),
                              active: document.querySelectorAll('.js-hole-active').length })"""


def norm(text):
    """Comparable text: the Unicode minus as '-', no bidi marks, one space."""
    t = (text or "").replace("−", "-")
    for ch in "‎‏⁦⁧⁨⁩‪‫‬":
        t = t.replace(ch, "")
    return re.sub(r"\s+", " ", t).strip()


def first_int(text):
    m = re.match(r"\s*(-?\d+)", norm(text))
    return int(m.group(1)) if m else None


def load_manifest():
    path = os.path.join(common.DB_DIR, "golden_manifest.json")
    if not os.path.exists(path):
        raise common.ConfigError(f"{path} is missing: build the golden lane first (see the docstring of fixtures/make_justice_golden.py)")
    with open(path, encoding="utf-8") as f:
        m = json.load(f)
    today = datetime.date.today().isoformat()
    if m.get("today") != today:
        raise common.ConfigError(f"the golden manifest is dated {m.get('today')}, today is {today}: the golden numbers depend on today, regenerate the lane "
                                 f"(run_isolated.ps1 -CopyOnly, one start, make_justice_golden.py, run_isolated.ps1 -KeepDb)")
    return m


class Sessions:
    """One logged-in page per (persona, culture), each with a page-error and a dialog listener."""

    def __init__(self, ctx, page_errors, dialogs):
        self.ctx, self.page_errors, self.dialogs = ctx, page_errors, dialogs
        self.pages, self.lang_before, self.lang_login = {}, {}, {}

    def page(self, persona, flow):
        key = (persona, flow)
        if key not in self.pages:
            uid = db.user_id(persona)
            self.lang_before.setdefault(persona, preferred_language(uid))
            context = self.ctx.new_context()
            page = ui.login(context, persona)
            self.lang_login.setdefault(persona, preferred_language(uid))
            set_culture(context, CULTURES[flow])      # AFTER the login: the login rewrites the cookie from the stored preference
            tag = f"{persona}/{flow}"
            page.on("pageerror", lambda e, tag=tag: self.page_errors.append(f"{tag}: {e}"))
            page.on("dialog", lambda d, tag=tag: (self.dialogs.append(f"{tag}: {d.type}: {d.message}"), d.dismiss()))
            self.pages[key] = (context, page)
        return self.pages[key][1]

    def close_flow(self, flow):
        for (persona, f), (context, _) in list(self.pages.items()):
            if f == flow:
                self.ctx.close_context(context, f"close {persona}/{flow}")
                del self.pages[(persona, f)]


# ---------------------------------------------------------------------------------------------------------------- the golden numbers (plan 7.4)
def golden(m):
    """The expected tables.  ``{table id: {row id: {column: text, "chip": "over"|"under"|None, "greyed": bool}}}`` per scenario."""
    d, p = m["desks"], m["people"]
    zero = {"people": "0", "total": "0 = 0 + 0", "perperson": "—", "expected": "—", "diff": "—", "pct": "—"}
    zero_ch = {"people": "0", "total": "0.0 = 0.0 + 0.0", "count": "0", "perperson": "—", "expected": "—", "diff": "—", "pct": "—"}
    people = {}
    for who, (total, exp_chip, diff, pct) in {
            "S1": ("7 = 6 + 1", "over", "+3.0", "+75%"), "S3": ("7 = 6 + 1", "over", "+3.0", "+75%"), "S4": ("6 = 6 + 0", "over", "+2.0", "+50%"),
            "S5": ("6 = 5 + 1", "over", "+2.0", "+50%"), "S6": ("6 = 5 + 1", "over", "+2.0", "+50%"), "L1": ("5 = 4 + 1", None, "+1.0", "+25%"),
            "L10": ("4 = 3 + 1", None, "0.0", "0%"), "S7": ("3 = 2 + 1", None, "-1.0", "-25%"),
            "L19": ("0 = 0 + 0", "under", "-4.0", "-100%"), "S2": ("0 = 0 + 0", "under", "-4.0", "-100%"), "L20": ("0 = 0 + 0", "under", "-4.0", "-100%")}.items():
        people[f"p{p[who]}"] = {"total": total, "expected": "4.0", "diff": diff, "pct": pct, "chip": exp_chip}
    return {
        "desksA_bysize": {"shifts-desks": {
            f"d{d['L']}": {"people": "20", "total": "73 = 60 + 13", "perperson": "3.7", "expected": "80.0", "diff": "-7.0", "pct": "-9%", "b-morning": "50", "b-night": "23", "chip": None},
            f"d{d['S']}": {"people": "7", "total": "35 = 30 + 5", "perperson": "5.0", "expected": "28.0", "diff": "+7.0", "pct": "+25%", "b-morning": "20", "b-night": "15", "chip": "over"},
            f"d{d['Z']}": dict(zero, greyed=True, chip=None)}},
        "desksA_equal": {"shifts-desks": {
            f"d{d['L']}": {"people": "20", "total": "73 = 60 + 13", "expected": "54.0", "diff": "+19.0", "pct": "+35%", "chip": "over"},
            f"d{d['S']}": {"people": "7", "total": "35 = 30 + 5", "expected": "54.0", "diff": "-19.0", "pct": "-35%", "chip": "under"}}},
        "peopleA": {"shifts-people": people},
        "desksB_bysize": {"shifts-desks": {
            f"d{d['L2']}": {"people": "20", "total": "73 = 60 + 13", "perperson": "3.7", "expected": "86.0", "diff": "-13.0", "pct": "-15%", "chip": None},
            f"d{d['S2']}": {"people": "7", "total": "35 = 30 + 5", "perperson": "5.0", "expected": "30.1", "diff": "+4.9", "pct": "+16%", "chip": None},
            f"d{d['T']}": {"people": "3", "total": "21 = 18 + 3", "perperson": "7.0", "expected": "12.9", "diff": "+8.1", "pct": "+63%", "chip": None}}},
        "choresMolecules": {"chores-molecules": {
            f"m{m['moleculeA']}": {"people": "4", "total": "32.0 = 32.0 + 0.0", "count": "4", "perperson": "8.0", "expected": "32.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"m{m['moleculeB']}": dict(zero_ch, greyed=True, chip=None)}},
        "choresDesks": {"chores-desks": {
            f"d{d['Z']}": {"people": "4", "total": "32.0 = 32.0 + 0.0", "count": "4", "perperson": "8.0", "expected": "32.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"d{d['L']}": dict(zero_ch, greyed=True, chip=None), f"d{d['S']}": dict(zero_ch, greyed=True, chip=None)}},
        "choresPeople": {"chores-people": {
            f"p{p['Z-A']}": {"total": "16.0 = 16.0 + 0.0", "count": "2", "expected": "8.0", "diff": "+8.0", "pct": "+100%", "chip": "over"},
            f"p{p['Z-B']}": {"total": "8.0 = 8.0 + 0.0", "count": "1", "expected": "8.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"p{p['Z-C']}": {"total": "8.0 = 8.0 + 0.0", "count": "1", "expected": "8.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"p{p['Z-D']}": {"total": "0.0 = 0.0 + 0.0", "count": "0", "expected": "8.0", "diff": "-8.0", "pct": "-100%", "chip": "under"},
            f"p{p['Z-E']}": {"total": "8.0 = 8.0 + 0.0", "count": "1", "expected": "—", "diff": "—", "pct": "—", "chip": None, "muted": True}}},
        "choresPeopleCompare": {"chores-people": {
            f"p{p['Z-A']}": {"then": "8.0", "change": "+8.0"}, f"p{p['Z-B']}": {"then": "0.0", "change": "+8.0"}, f"p{p['Z-C']}": {"then": "0.0", "change": "+8.0"},
            f"p{p['Z-D']}": {"then": "0.0", "change": "0.0"}, f"p{p['Z-E']}": {"then": "0.0", "change": "+8.0"}}},
        "hakam": {"oncall-0": {
            f"p{p['L10']}": {"total": "2 = 1 + 1", "expected": "1.0", "diff": "+1.0", "pct": "+100%", "chip": None},
            f"p{p['L12']}": {"total": "1 = 1 + 0", "expected": "1.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"p{p['L2']}": {"total": "1 = 1 + 0", "expected": "1.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"p{p['L3']}": {"total": "1 = 0 + 1", "expected": "1.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"p{p['L5']}": {"total": "1 = 1 + 0", "expected": "1.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"p{p['L9']}": {"total": "1 = 1 + 0", "expected": "1.0", "diff": "0.0", "pct": "0%", "chip": None},
            f"p{p['L8']}": {"total": "0 = 0 + 0", "expected": "1.0", "diff": "-1.0", "pct": "-100%", "chip": None},
            f"p{p['L11']}": {"total": "1 = 0 + 1", "expected": "—", "diff": "—", "pct": "—", "chip": None, "muted": True},
            f"p{p['L4']}": {"total": "1 = 1 + 0", "expected": "—", "diff": "—", "pct": "—", "chip": None, "muted": True}}},
    }


def compare_tables(problems, flow, label, tables, want):
    """Every expected row of every expected table reads exactly the golden text; returns the number of cells compared."""
    by_id = {t["id"]: t for t in tables}
    cells = 0
    for table_id, rows in want.items():
        t = by_id.get(table_id)
        if not check(problems, t is not None, f"{flow}/{label}: table {table_id!r} is missing (found {sorted(by_id)})"):
            continue
        got = {r["row"]: r for r in t["rows"]}
        for row_id, exp in rows.items():
            r = got.get(row_id)
            if not check(problems, r is not None, f"{flow}/{label}/{table_id}: row {row_id} is missing (found {sorted(got)[:40]})"):
                continue
            for col, text in exp.items():
                if col in ("chip", "greyed", "muted"):
                    continue
                cells += 1
                have = norm(r["cells"].get(col, "<no cell>"))
                check(problems, have == text, f"{flow}/{label}/{table_id}/{row_id} ({r['name']}): column {col} reads {have!r}, golden {text!r}")
            if "chip" in exp:
                have = r["chip"].get("total")
                check(problems, have == exp["chip"], f"{flow}/{label}/{table_id}/{row_id} ({r['name']}): the tag is {have!r}, golden {exp['chip']!r}")
            if exp.get("greyed"):
                check(problems, r["greyed"] or "⊘" in r["nameFull"], f"{flow}/{label}/{table_id}/{row_id}: the row is not greyed ({r['nameFull']!r})")
            if exp.get("muted"):
                check(problems, r["muted"], f"{flow}/{label}/{table_id}/{row_id}: the row is not in the not-counted block")
    return cells


def tables(page):
    return page.evaluate(TABLES_JS)


def total_sum(table):
    return sum(first_int(r["cells"].get("total", "")) or 0 for r in table["rows"] if not r["muted"])


def cur(page):
    """The page's address without the origin: path, query and nothing else."""
    rest = page.url.split("://", 1)[-1]
    return rest[rest.find("/"):] if "/" in rest else "/"


def url_has(page, *needles):
    u = cur(page)
    return all(n in u for n in needles)


def after_navigation(page, action):
    """Run ``action`` (a change that makes the page navigate by script) and wait until the new document has settled."""
    with page.expect_navigation(wait_until="networkidle", timeout=30000):
        action()


def go(page, path, expect_ok=True):
    return ui.goto(page, path, expect_ok=expect_ok)


# ---------------------------------------------------------------------------------------------------------------- sections
def numbers(sess, m, flow, problems, ev):
    page = sess.page(VIEWER, flow)
    g = golden(m)
    w = WINDOW_PARAMS.format(from_=m["window"]["from"], to=m["window"]["to"])
    jt, mol_a, mol_b, area = m["jobType"], m["moleculeA"], m["moleculeB"], m["area"]
    rtl = flow == "he"
    out = ev.setdefault(f"numbers_{flow}", {})
    scenarios = [
        ("desksA_bysize", f"/Admin/Analytics?tab=shifts&mol={mol_a}&jt={jt}&rows=desks&{w}"),
        ("desksA_equal", f"/Admin/Analytics?tab=shifts&mol={mol_a}&jt={jt}&rows=desks&basis=equalshare&{w}"),
        ("peopleA", f"/Admin/Analytics?tab=shifts&mol={mol_a}&jt={jt}&{w}"),
        ("desksB_bysize", f"/Admin/Analytics?tab=shifts&mol={mol_b}&jt={jt}&rows=desks&{w}"),
        ("choresMolecules", f"/Admin/Analytics?tab=chores&area={area}&{w}"),
        ("choresDesks", f"/Admin/Analytics?tab=chores&area={area}&cjt={jt}&cmol={mol_a}&{w}"),
        ("choresPeople", f"/Admin/Analytics?tab=chores&area={area}&cjt={jt}&cmol={mol_a}&cdesk={m['desks']['Z']}&{w}"),
        ("choresPeopleCompare", f"/Admin/Analytics?tab=chores&area={area}&cjt={jt}&cmol={mol_a}&cdesk={m['desks']['Z']}&cmp=prev&{w}"),
        ("hakam", f"/Admin/Analytics?tab=oncall&area={area}&{w}"),
    ]
    total_cells = 0
    for key, url in scenarios:
        with Section(problems, f"numbers/{flow}/{key}"):
            go(page, url)
            ts = tables(page)
            out[key] = {t["id"]: {"summary": t["summary"], "captions": t["captions"], "rows": len(t["rows"])} for t in ts}
            total_cells += compare_tables(problems, flow, key, ts, g[key])
            st = page.evaluate(CHROME_JS)
            check(problems, st["lang"].lower().startswith(flow) and st["dir"] == ("rtl" if rtl else "ltr"), f"{flow}/{key}: the page is {st['lang']}/{st['dir']}")
            check(problems, not st["toasts"], f"{flow}/{key}: toast(s) on the page: {st['toasts']}")
            by_id = {t["id"]: t for t in ts}
            if key == "peopleA":
                t = by_id["shifts-people"]
                main = [r for r in t["rows"] if not r["muted"]]
                check(problems, len(main) == 27, f"{flow}/{key}: {len(main)} counted people, golden 27")
                check(problems, any("(4.0)" in s or "4.0" in s for s in t["summary"]), f"{flow}/{key}: the average 4.0 is not in the summary {t['summary']}")
            if key == "desksA_bysize" and not rtl:
                check(problems, by_id["shifts-desks"]["summary"] == ["Above their fair share: S (+7)."], f"en/{key}: summary {by_id['shifts-desks']['summary']}")
            if key == "desksA_equal" and not rtl:
                check(problems, [norm(s) for s in by_id["shifts-desks"]["summary"]] == ["Above their fair share: L (+19).", "Below their fair share: S (-19)."],
                      f"en/{key}: summary {by_id['shifts-desks']['summary']}")
            if key == "desksB_bysize" and not rtl:
                check(problems, by_id["shifts-desks"]["summary"] == ["Every group is close to its fair share."], f"en/{key}: summary {by_id['shifts-desks']['summary']}")
            if key == "choresPeople" and not rtl:
                check(problems, [norm(s) for s in by_id["chores-people"]["summary"]] == ["Above the average (8.0h): A (+8h).", "Below the average (8.0h): D (-8h)."],
                      f"en/{key}: summary {by_id['chores-people']['summary']}")
            if key == "choresPeopleCompare" and not rtl:
                caps = " ".join(by_id["chores-people"]["captions"])
                check(problems, "Average then 2.0 → now 8.0" in caps, f"en/{key}: compare caption {caps!r}")
            if key == "hakam":
                if not rtl:
                    check(problems, by_id["oncall-0"]["summary"] == ["Everyone is close to the average (1.0)."], f"en/{key}: summary {by_id['oncall-0']['summary']}")
                for tid in ("oncall-1", "oncall-2"):
                    check(problems, not by_id[tid]["rows"] and by_id[tid]["summary"], f"{flow}/{key}: {tid} should be an empty pool with its text ({by_id[tid]})")
                    if rtl:
                        check(problems, any(has_hebrew(s) for s in by_id[tid]["summary"]), f"he/{key}: {tid} text is not Hebrew: {by_id[tid]['summary']}")
            if rtl:
                check(problems, any(has_hebrew(s) for t in ts for s in t["summary"]), f"he/{key}: no Hebrew summary on the page")
    out["cellsCompared"] = total_cells


def chrome(sess, m, flow, problems, ev):
    page = sess.page(VIEWER, flow)
    rtl = flow == "he"
    w = WINDOW_PARAMS.format(from_=m["window"]["from"], to=m["window"]["to"])
    out = ev.setdefault(f"chrome_{flow}", {})
    with Section(problems, f"chrome/{flow}/tabs"):
        go(page, f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&{w}")
        st = page.evaluate(CHROME_JS)
        out["state"] = st
        check(problems, len(st["tabs"]) == 3, f"{flow}/tabs: {len(st['tabs'])} tab links, expected 3 ({st['tabs']})")
        check(problems, [t["current"] for t in st["tabs"]] == ["page", None, None], f"{flow}/tabs: aria-current {st['tabs']}")
        if rtl:
            check(problems, all(has_hebrew(t["text"]) for t in st["tabs"]), f"he/tabs: tab texts are not Hebrew: {st['tabs']}")
        for i, tab_prefix in ((1, "chores-"), (2, "oncall-")):
            page.locator(".justice-tabs__link").nth(i).click()
            page.wait_for_load_state("networkidle")
            ids = [t["id"] for t in tables(page)]
            check(problems, ids and all(x.startswith(tab_prefix) for x in ids), f"{flow}/tabs: link {i} shows {ids}, expected {tab_prefix}*")
            check(problems, url_has(page, "tab=" + ("chores" if i == 1 else "oncall")), f"{flow}/tabs: link {i} went to {cur(page)}")
    with Section(problems, f"chrome/{flow}/bar-and-arrows"):
        go(page, f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&{w}")
        st = page.evaluate(CHROME_JS)
        bar, done = st["bar"], st["done"]
        out["bar"] = {"bar": bar, "done": done, "prev": st["prev"], "next": st["next"]}
        if check(problems, bar and done and done["w"] > 0, f"{flow}/bar: no filled bar ({bar}, {done})"):
            if rtl:
                check(problems, abs(done["r"] - bar["r"]) <= 1.5 and done["l"] > bar["l"] + 1,
                      f"he/bar: the bar does not grow from the right (done {done}, bar {bar})")
            else:
                check(problems, abs(done["l"] - bar["l"]) <= 1.5 and done["r"] < bar["r"] - 1,
                      f"en/bar: the bar does not grow from the left (done {done}, bar {bar})")
        if check(problems, st["prev"] and st["next"], f"{flow}/arrows: no period arrows"):
            check(problems, (st["prev"]["l"] > st["next"]["l"]) == rtl,
                  f"{flow}/arrows: Previous is {'left' if st['prev']['l'] < st['next']['l'] else 'right'} of Next")
        glyphs = page.evaluate("() => Array.from(document.querySelectorAll('.justice-period__step > span')).map(s => ({ t: s.textContent, tr: getComputedStyle(s).transform }))")
        out["arrowGlyphs"] = glyphs
        if rtl:
            check(problems, glyphs and all(g_["tr"] not in ("none", "") for g_ in glyphs), f"he/arrows: the chevrons are not mirrored: {glyphs}")
        ui.shot(page, f"justice_{flow}_people")
    with Section(problems, f"chrome/{flow}/all-desks"):
        go(page, f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&rows=desks&desk={m['desks']['S']}&{w}")
        link = page.evaluate("() => { const a = document.querySelector('a[data-justice-all-desks]'); return a ? { text: a.textContent.replace(/\\s+/g, ' ').trim(), "
                             "href: a.getAttribute('href'), tr: getComputedStyle(a.querySelector('span')).transform } : null; }")
        out["allDesks"] = link
        if check(problems, link, f"{flow}/all-desks: no 'all desks' link on a desk page"):
            check(problems, "rows=desks" in link["href"] and "desk=" not in link["href"], f"{flow}/all-desks: href {link['href']}")
            check(problems, "←" in link["text"], f"{flow}/all-desks: the link text {link['text']!r} has no arrow")
            # the arrow is literal (plan 5.1) and is mirrored in he-IL so it points the reading direction, like the period arrows
            if rtl:
                check(problems, link["tr"] not in ("none", ""), f"he/all-desks: the 'all desks' arrow is not mirrored ({link['tr']!r})")
            else:
                check(problems, link["tr"] in ("none", ""), f"en/all-desks: the 'all desks' arrow must not be flipped ({link['tr']!r})")
        ui.shot(page, f"justice_{flow}_one_desk")
        # the desk page: 7 people and the caption
        ts = tables(page)
        out["deskPage"] = [{"id": t["id"], "rows": len(t["rows"])} for t in ts]
        check(problems, ts and len([r for r in ts[0]["rows"] if not r["muted"]]) == 7, f"{flow}/all-desks: desk S shows {[len(t['rows']) for t in ts]} rows, expected 7 people")
        caption = page.evaluate("() => (document.querySelector('.justice-desk-caption') || {}).textContent || ''")
        out["deskCaption"] = norm(caption)
        check(problems, caption.strip(), f"{flow}/all-desks: no desk caption")
        if not rtl:
            check(problems, "compared with the whole molecule" in norm(caption), f"en/all-desks: caption {norm(caption)!r}")
    with Section(problems, f"chrome/{flow}/compare-line"):
        go(page, f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&rows=desks&cmp=prev&{w}")
        ts = tables(page)
        row = next((r for t in ts for r in t["rows"] if r["row"] == f"d{m['desks']['S']}"), None)
        if check(problems, row, f"{flow}/compare-line: no S desk row"):
            out["compareS"] = {"then": row["cells"].get("then"), "change": row["cells"].get("change")}
            check(problems, norm(row["cells"].get("then")) == "28" and norm(row["cells"].get("change")) == "+7", f"{flow}/compare-line: S then/change {out['compareS']}")


def interact(sess, m, problems, ev):
    page = sess.page(VIEWER, "en")
    out = ev.setdefault("interact", {})
    w = WINDOW_PARAMS.format(from_=m["window"]["from"], to=m["window"]["to"])
    a, jt = m["moleculeA"], m["jobType"]
    people_url = f"/Admin/Analytics?tab=shifts&mol={a}&jt={jt}&{w}"

    with Section(problems, "interact/sort-keyboard"):
        go(page, people_url)
        btn = page.locator('button.fair-sort[data-sort-key="total"]').first
        btn.focus()
        page.keyboard.press("Enter")
        first_asc = page.evaluate("() => { const th = document.querySelector('th[data-fair-col=\"total\"]'); const r = document.querySelector('tbody.fair-item'); "
                                  "return { aria: th.getAttribute('aria-sort'), first: r.querySelector('.fair-num').textContent.trim() }; }")
        page.keyboard.press("Enter")
        first_desc = page.evaluate("() => { const th = document.querySelector('th[data-fair-col=\"total\"]'); const r = document.querySelector('tbody.fair-item'); "
                                   "return { aria: th.getAttribute('aria-sort'), first: r.querySelector('.fair-num').textContent.trim() }; }")
        out["sort"] = {"afterEnter": first_asc, "afterSecondEnter": first_desc}
        check(problems, first_asc["aria"] == "ascending" and norm(first_asc["first"]).startswith("0 ="), f"sort: after Enter {first_asc} (expected ascending, a 0 first)")
        check(problems, first_desc["aria"] == "descending" and norm(first_desc["first"]).startswith("7 ="), f"sort: after the second Enter {first_desc} (expected descending, a 7 first)")

    with Section(problems, "interact/desks-mode"):
        go(page, people_url)
        people_total = total_sum(next(t for t in tables(page) if t["id"] == "shifts-people"))
        page.locator("nav[data-justice-rows] a", has_text="Desks").click()
        page.wait_for_load_state("networkidle")
        check(problems, url_has(page, "rows=desks"), f"desks-mode: URL {cur(page)}")
        desk_table = next(t for t in tables(page) if t["id"] == "shifts-desks")
        desk_total = total_sum(desk_table)
        out["desksMode"] = {"peopleTotal": people_total, "deskTotal": desk_total}
        check(problems, desk_total == people_total, f"desks-mode: the desk totals add up to {desk_total}, the people to {people_total}")
        # open desk S: its name is the drill link
        row = page.locator(f'[data-fair-row="d{m["desks"]["S"]}"]').first
        link = row.locator("a").first
        link.click()
        page.wait_for_load_state("networkidle")
        check(problems, url_has(page, f"desk={m['desks']['S']}"), f"desks-mode: opening S went to {cur(page)}")
        ts = tables(page)
        check(problems, ts and len([r for r in ts[0]["rows"] if not r["muted"]]) == 7, f"desks-mode: desk S shows {[len(t['rows']) for t in ts]} rows, expected 7")
        caption = page.evaluate("() => (document.querySelector('.justice-desk-caption') || {}).textContent || ''")
        check(problems, "compared with the whole molecule" in norm(caption), f"desks-mode: caption {norm(caption)!r}")
        page.locator("a[data-justice-all-desks]").click()
        page.wait_for_load_state("networkidle")
        ids = [t["id"] for t in tables(page)]
        check(problems, ids == ["shifts-desks"] and "desk=" not in cur(page), f"desks-mode: 'All desks' went to {cur(page)} showing {ids}")

    with Section(problems, "interact/basis"):
        go(page, f"/Admin/Analytics?tab=shifts&mol={a}&jt={jt}&rows=desks&{w}")
        before = {r["row"]: r for r in next(t for t in tables(page) if t["id"] == "shifts-desks")["rows"]}
        page.locator("nav[data-justice-basis] a", has_text="Equal share").click()
        page.wait_for_load_state("networkidle")
        check(problems, url_has(page, "basis=equalshare"), f"basis: URL {cur(page)}")
        after = {r["row"]: r for r in next(t for t in tables(page) if t["id"] == "shifts-desks")["rows"]}
        s_row, l_row = f"d{m['desks']['S']}", f"d{m['desks']['L']}"
        out["basis"] = {"S": {"before": before[s_row]["cells"], "after": after[s_row]["cells"]}}
        for rid in (s_row, l_row):
            check(problems, norm(before[rid]["cells"]["total"]) == norm(after[rid]["cells"]["total"]), f"basis: the Total of {rid} changed {before[rid]['cells']['total']} -> {after[rid]['cells']['total']}")
            check(problems, norm(before[rid]["cells"]["expected"]) != norm(after[rid]["cells"]["expected"]), f"basis: the fair share of {rid} did not change")
        check(problems, before[s_row]["chip"].get("total") == "over" and after[s_row]["chip"].get("total") == "under", f"basis: S tag {before[s_row]['chip']} -> {after[s_row]['chip']}")
        page.locator("nav[data-justice-basis] a", has_text="By size").click()
        page.wait_for_load_state("networkidle")
        back = {r["row"]: r for r in next(t for t in tables(page) if t["id"] == "shifts-desks")["rows"]}
        check(problems, norm(back[s_row]["cells"]["expected"]) == "28.0", f"basis: back to By size S reads {back[s_row]['cells']['expected']}")
        go(page, people_url)
        absent = page.evaluate("() => ({ basisNav: !!document.querySelector('nav[data-justice-basis]'), note: !!document.querySelector('.justice-basis-note') })")
        out["basisOnPeople"] = absent
        check(problems, not absent["basisNav"], "basis: a person table offers the basis control")

    with Section(problems, "interact/compare"):
        go(page, people_url)
        after_navigation(page, lambda: page.locator("#justice-cmp").select_option("prev"))
        check(problems, url_has(page, "cmp=prev"), f"compare: URL {cur(page)}")
        cmp_rows = {r["row"]: r for r in next(t for t in tables(page) if t["id"] == "shifts-people")["rows"]}
        prev_href = page.locator('a[data-step="prev"]').get_attribute("href")
        go(page, re.sub(r"&cmp=prev", "", prev_href))
        prev_rows = {r["row"]: r for r in next(t for t in tables(page) if t["id"] == "shifts-people")["rows"]}
        bad = []
        for rid, r in cmp_rows.items():
            if rid in prev_rows and first_int(r["cells"].get("then", "")) != first_int(prev_rows[rid]["cells"].get("total", "")):
                bad.append((r["name"], r["cells"].get("then"), prev_rows[rid]["cells"].get("total")))
        out["compare"] = {"rows": len(cmp_rows), "prevRows": len(prev_rows), "mismatches": bad[:8]}
        check(problems, len(cmp_rows) >= 20 and not bad, f"compare: the Then column differs from the Previous arrow's totals in {len(bad)} of {len(cmp_rows)} row(s): {bad[:5]}")
        go(page, people_url + "&cmp=prev")
        page.locator("a[data-justice-compare-clear]").click()
        page.wait_for_load_state("networkidle")
        check(problems, "cmp=" not in cur(page), f"compare: the clear link left {cur(page)}")
        check(problems, not page.evaluate("() => !!document.querySelector('td[data-fair-col=\"then\"]')"), "compare: the Then column is still there after clear")

    with Section(problems, "interact/capped"):
        today = datetime.date.fromisoformat(m["today"])
        go(page, f"/Admin/Analytics?tab=shifts&mol={a}&jt={jt}&period=custom&from={(today - datetime.timedelta(days=119)).isoformat()}&to={today.isoformat()}")
        main = page.evaluate("() => Array.from(document.querySelectorAll('p[data-fair-capped=\"main\"]')).map(e => e.textContent.trim())")
        out["cappedMain"] = main
        check(problems, len(main) == 1 and "92" in main[0], f"capped: a 120-day custom period shows {main}")
        cmp_from = (datetime.date.fromisoformat(m["window"]["from"]) - datetime.timedelta(days=93)).isoformat()
        cmp_to = (datetime.date.fromisoformat(m["window"]["from"]) - datetime.timedelta(days=1)).isoformat()
        go(page, f"{people_url}&cmp=custom&cmpFrom={cmp_from}&cmpTo={cmp_to}")
        capped = page.evaluate("() => Array.from(document.querySelectorAll('p[data-fair-capped=\"compare\"]')).map(e => e.textContent.trim())")
        out["cappedCompare"] = capped
        check(problems, len(capped) == 1 and "92" in capped[0], f"capped: a 93-day compare period shows {capped}")

    with Section(problems, "interact/csv"):
        go(page, people_url)
        with page.expect_download(timeout=30000) as dl:
            page.locator("a[data-justice-csv]").first.click()
        path = dl.value.path()
        raw = open(path, "rb").read()
        text = raw.decode("utf-8-sig")
        rows = list(csv.reader(io.StringIO(text)))
        out["csv"] = {"bytes": len(raw), "rows": len(rows), "bom": raw[:3] == b"\xef\xbb\xbf", "first": rows[:6], "name": dl.value.suggested_filename}
        check(problems, raw[:3] == b"\xef\xbb\xbf", "csv: the file has no UTF-8 BOM")
        s1 = next((r for r in rows if r and r[0].strip() == "S1"), None)
        check(problems, s1 is not None and any(c.strip() == "7" for c in s1), f"csv: no S1 row with the total 7 (rows {len(rows)}; S1 row {s1})")
        check(problems, len(rows) >= 27 + 3, f"csv: only {len(rows)} rows")
        check(problems, any("fair" in " ".join(r).lower() or "average" in " ".join(r).lower() for r in rows[:12]), f"csv: no basis / average line in the header block {rows[:12]}")


def open_drawer(page, timeout=20000):
    page.locator("[data-justice-trigger]").first.click()
    page.wait_for_selector("[data-justice-content] [data-justice-fragment-root]", timeout=timeout)
    ui.wait_fn(page, "() => { const c = document.querySelector('[data-justice-content]'); return c && !c.hidden; }", timeout=timeout)


def drawer_state(page):
    return page.evaluate(DRAWER_JS)


def monday_of(day):
    return day - datetime.timedelta(days=day.weekday())


def drawers(sess, m, flow, problems, ev):
    page = sess.page(VIEWER, flow)
    rtl = flow == "he"
    out = ev.setdefault(f"drawer_{flow}", {})
    today = datetime.date.fromisoformat(m["today"])
    start = monday_of(today).isoformat()
    a, jt, area = m["moleculeA"], m["jobType"], m["area"]
    cases = [("shifts", f"/Calendar/Shifts?Mode=shift&MoleculeId={a}&JobTypeId={jt}&Start={start}&CapacityMode=true", "shifts"),
             ("chores", f"/Calendar/Chores?MoleculeId={a}&Start={start}", "chores"),
             ("oncall", f"/Calendar/OnCall?AreaId={area}&Start={start}", "oncall")]
    for name, url, tab in cases:
        with Section(problems, f"drawer/{flow}/{name}"):
            page.set_viewport_size({"width": 1400, "height": 900})
            go(page, url)
            trig = page.evaluate(OPEN_DRAWER_JS)
            check(problems, trig and f"tab={tab}" in trig["fragment"] and f"from={start}" in trig["fragment"], f"{flow}/{name}: trigger fragment URL {trig}")
            open_drawer(page)
            st = drawer_state(page)
            out[name] = {"root": st["root"], "tables": st["tables"], "focus": len(st["focus"]), "full": st["full"]}
            check(problems, st["root"] and st["root"].get("fairTab") == tab, f"{flow}/{name}: the drawer shows tab {st['root'] and st['root'].get('fairTab')}, expected {tab}")
            check(problems, st["root"] and st["root"].get("fairFrom") == start, f"{flow}/{name}: the drawer period starts {st['root'] and st['root'].get('fairFrom')}, expected {start}")
            if name == "shifts":
                check(problems, st["root"].get("fairJt") == str(jt), f"{flow}/{name}: the drawer job type is {st['root'].get('fairJt')}, expected {jt}")
            check(problems, st["docScrollW"] <= st["innerW"], f"{flow}/{name}: the page scrolls horizontally at 1400 px ({st['docScrollW']} > {st['innerW']})")
            check(problems, st["full"] and f"tab={tab}" in st["full"][0] and f"from={start}" in st["full"][0], f"{flow}/{name}: 'open full view' href {st['full']}")
            check(problems, not st["toasts"], f"{flow}/{name}: toast(s) {st['toasts']}")
            ui.shot(page, f"justice_{flow}_drawer_{name}")
            page.keyboard.press("Escape")

    with Section(problems, f"drawer/{flow}/compare-line"):
        page.set_viewport_size({"width": 1400, "height": 900})
        go(page, cases[0][1])
        open_drawer(page)
        page.locator("[data-justice-drawer] a.justice-period__kind").nth(3).click()
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] #justice-from')")
        page.fill("[data-justice-drawer] #justice-from", m["window"]["from"])
        page.fill("[data-justice-drawer] #justice-to", m["window"]["to"])
        page.locator("[data-justice-drawer] .justice-form__apply").first.click()
        ui.wait_fn(page, "(f) => { const r = document.querySelector('[data-justice-drawer] [data-justice-fragment-root]'); return r && r.dataset.fairFrom === f; }", m["window"]["from"])
        page.locator("[data-justice-drawer] nav[data-justice-rows] a").nth(1).click()
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] [data-fair-table=\"shifts-desks\"]')")
        page.locator("[data-justice-drawer] #justice-cmp").select_option("prev")
        ui.wait_fn(page, f"() => !!document.querySelector('[data-justice-drawer] li[data-fair-row=\"d{m['desks']['S']}\"] .fair-crow__l3')", timeout=20000)
        line = page.evaluate(f"() => document.querySelector('[data-justice-drawer] li[data-fair-row=\"d{m['desks']['S']}\"] .fair-crow__l3').textContent")
        out["compareLine"] = norm(line)
        expected = "קודם 28 ← עכשיו 35 (+7)" if rtl else "then 28 → now 35 (+7)"
        check(problems, expected in norm(line), f"{flow}/compare-line: the compact desk S line reads {norm(line)!r}, expected it to contain {expected!r}")
        ui.shot(page, f"justice_{flow}_drawer_compare")
        page.keyboard.press("Escape")

    # I3: "Custom" in the drawer's compare list opens its dates and asks for nothing; Apply inside them sends cmp=custom
    with Section(problems, f"drawer/{flow}/custom-compare"):
        page.set_viewport_size({"width": 1400, "height": 900})
        go(page, cases[0][1])
        open_drawer(page)
        seen = []
        on_request = lambda r: seen.append(r.url) if "handler=Fragment" in r.url else None
        page.on("request", on_request)
        try:
            page.locator("[data-justice-drawer] #justice-cmp").select_option("custom")
            page.wait_for_timeout(700)
            st = page.evaluate("() => { const d = document.querySelector('[data-justice-drawer] details.justice-compare__custom'); const a = document.activeElement;"
                               " return { open: !!d && d.open, focus: a ? a.getAttribute('name') : null }; }")
            out["customCompareChoose"] = {"requests": len(seen), "state": st}
            check(problems, len(seen) == 0, f"{flow}/custom-compare: choosing Custom fetched {seen}")
            check(problems, st["open"] and st["focus"] == "cmpFrom", f"{flow}/custom-compare: the dates are open={st['open']}, the focus is on {st['focus']!r}")
            cmp_from = (datetime.date.fromisoformat(start) - datetime.timedelta(days=21)).isoformat()
            cmp_to = (datetime.date.fromisoformat(start) - datetime.timedelta(days=15)).isoformat()
            page.fill("[data-justice-drawer] input[name='cmpFrom']", cmp_from)
            page.fill("[data-justice-drawer] input[name='cmpTo']", cmp_to)
            page.locator("[data-justice-drawer] details.justice-compare__custom .justice-form__apply").click()
            ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] .justice-compare-active')", timeout=20000)
            out["customCompareApply"] = seen[-1] if seen else None
            check(problems, seen and "cmp=custom" in seen[-1] and f"cmpFrom={cmp_from}" in seen[-1] and f"cmpTo={cmp_to}" in seen[-1],
                  f"{flow}/custom-compare: Apply asked for {seen[-1:] }")
            ui.shot(page, f"justice_{flow}_drawer_custom_compare")
        finally:
            page.remove_listener("request", on_request)
        page.keyboard.press("Escape")

    if flow != "en":
        return
    # "Open full view" keeps the state: desks + equal share + compare, from the Shifts drawer
    with Section(problems, "drawer/open-full-keeps-state"):
        page.set_viewport_size({"width": 1400, "height": 900})
        go(page, cases[0][1])
        open_drawer(page)
        page.locator("[data-justice-drawer] nav[data-justice-rows] a", has_text="Desks").click()
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] [data-fair-table=\"shifts-desks\"]')")
        page.locator("[data-justice-drawer] nav[data-justice-basis] a", has_text="Equal share").click()
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] nav[data-justice-basis] a[aria-current=\"true\"][href*=\"basis=equalshare\"]')")
        page.locator("[data-justice-drawer] #justice-cmp").select_option("prev")
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] td[data-fair-col=\"then\"], [data-justice-drawer] .fair-compare-caption, [data-justice-drawer] .fair-crow')")
        ui.wait_fn(page, "() => { const s = document.querySelector('[data-justice-drawer] #justice-cmp'); return s && s.value === 'prev'; }")
        href = page.evaluate("() => document.querySelector('[data-justice-open-full]').getAttribute('href')")
        out["openFullHref"] = href
        for needle in ("tab=shifts", "rows=desks", "basis=equalshare", "cmp=prev", f"mol={a}", f"jt={jt}", f"from={start}"):
            check(problems, needle in href, f"open-full: the link {href} does not carry {needle}")
        page.locator("[data-justice-open-full]").first.click()
        page.wait_for_load_state("networkidle")
        ids = [t["id"] for t in tables(page)]
        has_then = page.evaluate("() => !!document.querySelector('td[data-fair-col=\"then\"]')")
        eq_current = page.evaluate("() => !!document.querySelector('nav[data-justice-basis] a[aria-current=\"true\"][href*=\"basis=equalshare\"]')")
        out["openFullPage"] = {"url": cur(page), "tables": ids, "then": has_then, "equalCurrent": eq_current}
        check(problems, ids == ["shifts-desks"] and has_then and eq_current, f"open-full: the full page shows {ids}, then column {has_then}, equal share {eq_current}")

    with Section(problems, "drawer/narrow"):
        w = WINDOW_PARAMS.format(from_=m["window"]["from"], to=m["window"]["to"])
        for width in (380, 375):
            page.set_viewport_size({"width": width, "height": 800})
            go(page, cases[0][1])
            open_drawer(page)
            page.locator("[data-justice-drawer] a.justice-period__kind", has_text="Custom").click()
            ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] #justice-from')")
            page.fill("[data-justice-drawer] #justice-from", m["window"]["from"])
            page.fill("[data-justice-drawer] #justice-to", m["window"]["to"])
            page.locator("[data-justice-drawer] .justice-form__apply").first.click()
            ui.wait_fn(page, "(f) => { const r = document.querySelector('[data-justice-drawer] [data-justice-fragment-root]'); return r && r.dataset.fairFrom === f; }", m["window"]["from"])
            ui.wait_fn(page, "() => document.querySelectorAll('[data-justice-drawer] li[data-fair-row]').length > 20")
            st = drawer_state(page)
            long_name = page.evaluate("(id) => { const li = document.querySelector('[data-justice-drawer] li[data-fair-row=\"p' + id + '\"]'); "
                                      "return li ? { w: li.scrollWidth, c: li.clientWidth, text: li.textContent.replace(/\\s+/g, ' ').trim().length } : null; }", m["people"]["L20"])
            summary = page.evaluate("() => Array.from(document.querySelectorAll('[data-justice-drawer] .fair-summary')).map(e => [e.scrollWidth, e.clientWidth])")
            out[f"narrow{width}"] = {"drawer": [st["scrollW"], st["clientW"]], "doc": [st["docScrollW"], st["innerW"]], "rect": st["rect"], "longName": long_name, "summary": summary}
            check(problems, all(a_ <= b_ + 1 for a_, b_ in summary), f"drawer/{width}: a summary sentence overflows the drawer ({summary})")
            check(problems, st["scrollW"] <= st["clientW"] and st["docScrollW"] <= st["innerW"], f"drawer/{width}: horizontal scroll (drawer {st['scrollW']}>{st['clientW']}, page {st['docScrollW']}>{st['innerW']})")
            check(problems, long_name is not None and long_name["w"] <= long_name["c"] + 1, f"drawer/{width}: the 120-character name overflows its row ({long_name})")
            if width == 375:
                r = st["rect"]
                check(problems, r and r["l"] <= 1 and abs(r["r"] - st["innerW"]) <= 1 and r["w"] >= st["innerW"] - 1, f"drawer/375: not full screen ({r}, window {st['innerW']})")
            ui.shot(page, f"justice_en_drawer_{width}")
            page.keyboard.press("Escape")
        page.set_viewport_size({"width": 1400, "height": 900})

    with Section(problems, "drawer/serialize"):
        page.set_viewport_size({"width": 1400, "height": 900})
        go(page, cases[0][1])
        seen = []
        page.on("request", lambda r: seen.append(r.url) if "handler=Fragment" in r.url else None)
        open_drawer(page)
        before = len(seen)
        page.locator("[data-justice-drawer] #justice-jt").select_option(str(m["jobType2"]))
        ui.wait_fn(page, "(jt) => { const r = document.querySelector('[data-justice-drawer] [data-justice-fragment-root]'); return r && r.dataset.fairJt === jt; }", str(m["jobType2"]))
        after_jt = seen[before:]
        page.locator("[data-justice-drawer] #justice-cmp").select_option("prev")
        ui.wait_fn(page, "() => { const s = document.querySelector('[data-justice-drawer] #justice-cmp'); return s && s.value === 'prev'; }")
        after_cmp = seen[before + len(after_jt):]
        out["serialize"] = {"afterJobType": after_jt, "afterCompare": after_cmp}
        want = ("handler=Fragment", "host=shifts", "tab=shifts", f"mol={a}", f"period=week", f"from={start}")
        if check(problems, after_jt and after_cmp, f"serialize: requests after the job type / compare change: {after_jt} / {after_cmp}"):
            for needle in want + (f"jt={m['jobType2']}",):
                check(problems, needle in after_jt[-1], f"serialize: the job-type request {after_jt[-1]} lacks {needle}")
            for needle in want + (f"jt={m['jobType2']}", "cmp=prev"):
                check(problems, needle in after_cmp[-1], f"serialize: the compare request {after_cmp[-1]} lacks {needle}")
        st = drawer_state(page)
        check(problems, st["root"] and st["root"].get("fairJt") == str(m["jobType2"]), f"serialize: the new fragment root is {st['root']}")
        check(problems, st["focus"] or st["focusEmpty"], "serialize: the focus list is gone after the changes")
        # the Chores drawer's own form: fmol travels with the compare select
        go(page, cases[1][1])
        seen_c = []
        page.on("request", lambda r: seen_c.append(r.url) if "handler=Fragment" in r.url else None)
        open_drawer(page)
        before_c = len(seen_c)
        page.locator("[data-justice-drawer] #justice-cmp").select_option("prev")
        ui.wait_fn(page, "() => { const s = document.querySelector('[data-justice-drawer] #justice-cmp'); return s && s.value === 'prev'; }")
        out["serialize"]["choresCompare"] = seen_c[before_c:]
        if check(problems, seen_c[before_c:], "serialize: the Chores compare select fetched nothing"):
            for needle in ("handler=Fragment", "host=chores", "tab=chores", f"fmol={a}", "period=week", f"from={start}", "cmp=prev"):
                check(problems, needle in seen_c[-1], f"serialize: the Chores compare request {seen_c[-1]} lacks {needle}")

    with Section(problems, "drawer/hole"):
        go(page, cases[0][1])
        errors_before = len(sess.page_errors)
        holes = page.evaluate("() => Array.from(document.querySelectorAll('[data-justice-hole=\"1\"]')).map(c => c.dataset.rowId + '|' + c.dataset.date)")
        out["holeCells"] = holes
        if not check(problems, holes, f"hole: no hole cell on {cases[0][1]} (Capacity Mode)"):
            raise RuntimeError("no hole cell")
        check(problems, not page.evaluate("() => !!document.querySelector('[data-justice-fragment-root]')"), "hole: a fragment root exists before the click")
        with page.expect_response(lambda r: "handler=JusticeEligibility" in r.url, timeout=30000) as ri:
            page.locator('[data-justice-hole="1"]').first.click()
        resp = ri.value
        body = resp.json() if resp.status == 200 else {}
        ui.wait_fn(page, "() => { const v = document.querySelector('[data-justice-candidates-view]'); return v && !v.hidden; }", timeout=30000)
        view = page.evaluate("() => ({ cands: document.querySelectorAll('.justice-candidate').length, error: !document.querySelector('[data-justice-error]').hidden, "
                             "loading: !document.querySelector('[data-justice-loading]').hidden })")
        date = holes[0].split("|")[1]
        out["hole"] = {"status": resp.status, "url": resp.url[len(ui.base()):], "json": {k: body.get(k) for k in ("error", "kind", "date", "shiftTypeId")}, "view": view,
                       "candidates": len(body.get("candidates") or []), "hardBlocked": len(body.get("hardBlocked") or [])}
        check(problems, resp.status == 200 and not body.get("error"), f"hole: eligibility answered {resp.status} {body.get('error')}")
        check(problems, body.get("date") == date, f"hole: the candidates are for {body.get('date')}, the cell is {date}")
        check(problems, f"rowId={holes[0].split('|')[0].replace('shift-', '')}&" in resp.url, f"hole: the request {resp.url} does not carry the bare ShiftType id")
        check(problems, "from=" not in resp.url, f"hole: before any fragment the request must not carry from/to ({resp.url})")
        check(problems, not view["error"] and not view["loading"], f"hole: the drawer shows error={view['error']} loading={view['loading']}")
        check(problems, len(sess.page_errors) == errors_before, f"hole: page error(s) {sess.page_errors[errors_before:]}")
        ui.shot(page, "justice_en_hole_candidates")

    with Section(problems, "drawer/chore-focus"):
        page.set_viewport_size({"width": 1400, "height": 900})
        go(page, f"/Calendar/Chores?MoleculeId={a}&Start={today.isoformat()}")
        open_drawer(page)
        page.locator("[data-justice-drawer] a.justice-period__kind", has_text="Custom").click()
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] #justice-from')")
        page.fill("[data-justice-drawer] #justice-from", m["window"]["from"])
        page.fill("[data-justice-drawer] #justice-to", m["window"]["to"])
        page.locator("[data-justice-drawer] .justice-form__apply").first.click()
        ui.wait_fn(page, "(f) => { const r = document.querySelector('[data-justice-drawer] [data-justice-fragment-root]'); return r && r.dataset.fairFrom === f; }", m["window"]["from"])
        ui.wait_fn(page, "() => document.querySelectorAll('.justice-focus-list__item').length > 0", timeout=20000)
        st = drawer_state(page)
        cells = page.evaluate(CHORE_CELLS_JS)
        items = [f"{i['rowid']}|{i['date']}" for i in st["focus"] if i["kind"] == "chore"]
        out["choreFocus"] = {"items": items, "cells": cells["holes"]}
        check(problems, items, f"chore-focus: no chore focus item ({st['focus']})")
        check(problems, cells["holes"], "chore-focus: no grid cell lit up for the chore focus items")
        check(problems, all(c in items for c in cells["holes"]), f"chore-focus: grid hole cells {cells['holes']} are not all focus items {items}")
        page.locator("[data-justice-drawer] [data-justice-close]").first.click()
        ui.wait_fn(page, "() => !document.querySelector('[data-justice-drawer]').classList.contains('justice-drawer--open')")
        cleared = page.evaluate(CHORE_CELLS_JS)
        out["choreFocus"]["afterClose"] = cleared
        check(problems, not cleared["holes"], f"chore-focus: closing the drawer left {cleared['holes']} lit")


FOCUS_STATE_JS = r"""() => { const d = document.querySelector('[data-justice-drawer]'); const a = document.activeElement;
  return { tag: a ? a.tagName : null, inDrawer: !!(d && a && d.contains(a)), href: a && a.getAttribute ? a.getAttribute('href') : null,
           isClose: !!(a && a.hasAttribute && a.hasAttribute('data-justice-close')), isTrigger: !!(a && a.hasAttribute && a.hasAttribute('data-justice-trigger')) }; }"""

# elements of the drawer a keyboard (or screen reader) can reach: focusable, not disabled, not inert, rendered (no display:none / visibility:hidden up the tree)
REACHABLE_JS = r"""() => { const d = document.querySelector('[data-justice-drawer]'); if (!d) return -1;
  const sel = 'a[href], button, input, select, textarea, summary, [tabindex]:not([tabindex="-1"])';
  return Array.from(d.querySelectorAll(sel)).filter((el) => {
    if (el.disabled || el.closest('[inert]')) return false;
    for (let n = el; n; n = n.parentElement) { const cs = getComputedStyle(n); if (cs.display === 'none' || cs.visibility === 'hidden') return false; }
    return true; }).length; }"""

# what a pointer finds at the centre of a title / at a point inside the drawer while a FeedbackModal is open
MODAL_TOP_JS = r"""() => { const m = document.querySelector('.modal--feedback.is-open'); if (!m) return { missing: true };
  const t = m.querySelector('.modal__title') || m; const r = t.getBoundingClientRect();
  const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
  const d = document.querySelector('[data-justice-drawer]'); const dr = d.getBoundingClientRect();
  const under = document.elementFromPoint(dr.left + dr.width / 2, Math.min(dr.top + 60, window.innerHeight - 5));
  return { missing: false, inModal: !!(top && top.closest('.modal--feedback')), inDrawer: !!(top && top.closest('[data-justice-drawer]')),
           drawerZ: getComputedStyle(d).zIndex, modalZ: getComputedStyle(m).zIndex,
           underDrawer: under ? (under.closest('.modal--feedback') ? 'modal' : under.closest('.modal-backdrop') ? 'backdrop' : under.closest('[data-justice-drawer]') ? 'drawer' : under.tagName) : null }; }"""


def drawer_keyboard(sess, m, problems, ev):
    """Final fix wave (the client review of the whole branch): what only a REAL browser shows. Chromium blurs a focused element whose container stops being
    rendered (so the focus fell to <body> after every in-drawer navigation), a closed drawer stayed in the tab order, and a FeedbackModal opened UNDER the
    drawer (z-index 1052 against 1100)."""
    page = sess.page(VIEWER, "en")
    out = ev.setdefault("drawerKeyboard", {})
    today = datetime.date.fromisoformat(m["today"])
    start = monday_of(today).isoformat()
    url = f"/Calendar/Shifts?Mode=shift&MoleculeId={m['moleculeA']}&JobTypeId={m['jobType']}&Start={start}&CapacityMode=true"
    with Section(problems, "drawer/keyboard/open-focus"):
        page.set_viewport_size({"width": 1400, "height": 900})
        go(page, url)
        open_drawer(page)
        st = page.evaluate(FOCUS_STATE_JS)
        out["afterOpen"] = st
        check(problems, st["inDrawer"] and st["isClose"], f"keyboard/open-focus: after opening from the toolbar button the focus is {st} (expected the drawer's Close button)")
    with Section(problems, "drawer/keyboard/navigation-focus"):
        # a link of the drawer, focused and activated with the keyboard: the content is swapped for the loading skeleton and back
        link = page.locator("[data-justice-drawer] nav[data-justice-rows] a", has_text="Desks")
        href = link.get_attribute("href")
        link.focus()
        page.keyboard.press("Enter")
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] [data-fair-table=\"shifts-desks\"]')", timeout=20000)
        ui.wait_fn(page, "() => { const c = document.querySelector('[data-justice-content]'); return c && !c.hidden; }")
        st = page.evaluate(FOCUS_STATE_JS)
        out["afterRowsLink"] = st
        check(problems, st["inDrawer"] and st["tag"] != "BODY", f"keyboard/navigation-focus: after Enter on the Desks link the focus is {st} (expected an element of the drawer, not <body>)")
        check(problems, st["href"] == href, f"keyboard/navigation-focus: the focus is on {st['href']!r}, expected the same link {href!r}")
        # the same on the basis link (a second navigation in a row)
        basis = page.locator("[data-justice-drawer] nav[data-justice-basis] a", has_text="Equal share")
        bhref = basis.get_attribute("href")
        basis.focus()
        page.keyboard.press("Enter")
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-drawer] nav[data-justice-basis] a[aria-current=\"true\"][href*=\"basis=equalshare\"]')", timeout=20000)
        ui.wait_fn(page, "() => { const c = document.querySelector('[data-justice-content]'); return c && !c.hidden; }")
        st = page.evaluate(FOCUS_STATE_JS)
        out["afterBasisLink"] = st
        check(problems, st["inDrawer"] and st["tag"] != "BODY" and st["href"] == bhref, f"keyboard/navigation-focus: after Enter on the basis link the focus is {st}, expected the link {bhref!r}")
        ui.shot(page, "justice_en_drawer_keyboard_focus")
    with Section(problems, "drawer/keyboard/closed-unreachable"):
        page.keyboard.press("Escape")
        page.wait_for_timeout(500)
        st = page.evaluate(FOCUS_STATE_JS)
        out["afterEsc"] = st
        check(problems, not page.evaluate("() => document.querySelector('[data-justice-drawer]').classList.contains('justice-drawer--open')"), "keyboard/closed-unreachable: Esc did not close the drawer")
        check(problems, st["isTrigger"], f"keyboard/closed-unreachable: after Esc the focus is {st} (expected the toolbar button)")
        reachable = page.evaluate(REACHABLE_JS)
        out["reachableWhenClosed"] = reachable
        check(problems, reachable == 0, f"keyboard/closed-unreachable: {reachable} element(s) of the closed drawer can still take the keyboard focus")
        page.evaluate("() => { if (document.activeElement) document.activeElement.blur(); }")
        landed = []
        for _ in range(8):
            page.keyboard.press("Shift+Tab")
            landed.append(page.evaluate(FOCUS_STATE_JS)["inDrawer"])
        out["shiftTabLandedInDrawer"] = landed
        check(problems, not any(landed), f"keyboard/closed-unreachable: Shift+Tab from the end of the page landed inside the closed drawer {landed}")
        # and it opens again, shown and focused
        page.locator("[data-justice-trigger]").first.click()
        ui.wait_fn(page, "() => { const c = document.querySelector('[data-justice-content]'); return c && !c.hidden; }", timeout=20000)
        st = page.evaluate(FOCUS_STATE_JS)
        again = page.evaluate(REACHABLE_JS)
        out["afterReopen"] = {"focus": st, "reachable": again}
        check(problems, st["inDrawer"] and st["isClose"] and again > 5, f"keyboard/closed-unreachable: after opening again the focus is {st} and {again} controls are reachable")
        page.keyboard.press("Escape")
        page.wait_for_timeout(400)
    for width, height, label in ((1400, 900, "desktop"), (375, 800, "narrow")):
        with Section(problems, f"drawer/modal-over-drawer/{label}"):
            page.set_viewport_size({"width": width, "height": height})
            go(page, url)
            open_drawer(page)
            # the confirm of the "Make it real" overrides (calendar-inline-edit.js: FeedbackModal.confirm) and every error dialog open through the same component
            page.evaluate("() => { window.__fmDone = false; window.FeedbackModal.confirm('warning', { title: 'Over the drawer', message: 'Stacking check.' }).then(() => { window.__fmDone = true; }); }")
            ui.wait_fn(page, "() => !!document.querySelector('.modal--feedback.is-open')", timeout=10000)
            page.wait_for_timeout(300)
            top = page.evaluate(MODAL_TOP_JS)
            out[f"modal_{label}"] = top
            check(problems, not top.get("missing") and top["inModal"] and not top["inDrawer"], f"modal-over-drawer/{label}: the element at the centre of the dialog title is {top} (the dialog must be above the drawer)")
            if label == "desktop":
                check(problems, top["underDrawer"] in ("backdrop", "modal"), f"modal-over-drawer/{label}: a point inside the drawer reaches {top['underDrawer']!r} (the modal backdrop must cover the drawer)")
            ui.shot(page, f"justice_en_modal_over_drawer_{label}")
            # a real pointer click on Cancel: Playwright refuses the click when something else (the drawer) intercepts it
            page.locator(".modal--feedback.is-open [data-action=\"cancel\"]").click(timeout=8000)
            ui.wait_fn(page, "() => window.__fmDone === true", timeout=8000)
            after = page.evaluate("() => ({ z: getComputedStyle(document.querySelector('[data-justice-drawer]')).zIndex, open: document.querySelector('[data-justice-drawer]').classList.contains('justice-drawer--open') })")
            out[f"modalClosed_{label}"] = after
            check(problems, after["z"] == "1100" and after["open"], f"modal-over-drawer/{label}: after the dialog closed the drawer is {after} (expected z-index 1100, still open)")
            if label == "desktop":
                # Esc on the dialog closes the dialog and nothing else: the drawer behind it stays open (the key event bubbles to the document, where the drawer listens)
                page.evaluate("() => { window.__fmDone = false; window.FeedbackModal.confirm('warning', { title: 'Esc check', message: 'x' }).then(() => { window.__fmDone = true; }); }")
                ui.wait_fn(page, "() => !!document.querySelector('.modal--feedback.is-open')", timeout=10000)
                page.keyboard.press("Escape")
                ui.wait_fn(page, "() => window.__fmDone === true", timeout=8000)
                page.wait_for_timeout(300)
                still = page.evaluate("() => document.querySelector('[data-justice-drawer]').classList.contains('justice-drawer--open')")
                out["drawerOpenAfterModalEsc"] = still
                check(problems, still, "modal-over-drawer/desktop: Esc on the dialog also closed the drawer behind it")
            page.keyboard.press("Escape")
            page.wait_for_timeout(300)
    page.set_viewport_size({"width": 1600, "height": 1000})


def page375(sess, m, flow, problems, ev):
    page = sess.page(VIEWER, flow)
    w = WINDOW_PARAMS.format(from_=m["window"]["from"], to=m["window"]["to"])
    out = ev.setdefault(f"page375_{flow}", {})
    urls = {"shifts-people": f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&{w}",
            "shifts-desks": f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&rows=desks&{w}",
            "chores": f"/Admin/Analytics?tab=chores&area={m['area']}&{w}", "oncall": f"/Admin/Analytics?tab=oncall&area={m['area']}&{w}"}
    page.set_viewport_size({"width": 375, "height": 800})
    for name, url in urls.items():
        with Section(problems, f"page375/{flow}/{name}"):
            go(page, url)
            st = page.evaluate(CHROME_JS)
            out[name] = [st["scrollW"], st["innerW"]]
            check(problems, st["scrollW"] <= st["innerW"], f"{flow}/{name}: the page scrolls horizontally at 375 px ({st['scrollW']} > {st['innerW']})")
            if name == "shifts-people":
                inside = page.evaluate("() => { const s = document.querySelector('.fair-scroll'); return s ? [s.scrollWidth, s.clientWidth] : null; }")
                out["fairScroll"] = inside
                check(problems, inside is not None, f"{flow}/{name}: no .fair-scroll wrapper")
    page.set_viewport_size({"width": 1600, "height": 1000})


CONTRAST_JS = r"""(rootSel) => {
  const root = document.querySelector(rootSel);
  if (!root) return { missing: true, low: [], checked: 0, skipped: 0 };
  const parse = (c) => { const m = c.match(/rgba?\(([^)]+)\)/); if (!m) return null;
    const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number); return { r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1 }; };
  const over = (t, b) => ({ r: t.r * t.a + b.r * (1 - t.a), g: t.g * t.a + b.g * (1 - t.a), b: t.b * t.a + b.b * (1 - t.a), a: 1 });
  const lin = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
  const lum = (c) => 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b);
  // CSS opacity multiplies down the tree: an element's own opacity and every ancestor's fade its text AND the backgrounds painted by it and
  // its descendants, so each background and the text colour are weighted by the product of the opacities from the document to that element.
  const opac = (cs) => { const o = parseFloat(cs.opacity); return Number.isNaN(o) ? 1 : o; };
  const backdrop = (el) => { const chain = []; for (let e = el; e; e = e.parentElement) chain.push(e);
    let bg = { r: 255, g: 255, b: 255, a: 1 }, image = false, op = 1;
    for (let i = chain.length - 1; i >= 0; i--) { const cs = getComputedStyle(chain[i]); op *= opac(cs); const c = parse(cs.backgroundColor);
      if (c && c.a > 0) bg = over({ r: c.r, g: c.g, b: c.b, a: c.a * op }, bg); if (cs.backgroundImage && cs.backgroundImage !== 'none') image = true; }
    return { bg: bg, image: image, opacity: op }; };
  const low = []; let checked = 0, skipped = 0;
  root.querySelectorAll('*').forEach((el) => {
    const own = Array.from(el.childNodes).filter((n) => n.nodeType === 3 && n.textContent.trim()).map((n) => n.textContent.trim()).join(' ');
    if (!own || el.disabled) return;
    const cs = getComputedStyle(el); if (cs.visibility === 'hidden' || cs.display === 'none') return;
    const r = el.getBoundingClientRect(); if (r.width < 3 || r.height < 3) return;
    const fg0 = parse(cs.color); if (!fg0) return;
    const b = backdrop(el); if (b.image) { skipped++; return; }
    const fg = over({ r: fg0.r, g: fg0.g, b: fg0.b, a: fg0.a * b.opacity }, b.bg); const l1 = lum(fg), l2 = lum(b.bg);
    const ratio = (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
    const px = parseFloat(cs.fontSize), bold = parseInt(cs.fontWeight, 10) >= 700;
    const need = (px >= 24 || (px >= 18.66 && bold)) ? 3 : 4.5;
    checked++;
    if (ratio < need) low.push({ tag: el.tagName.toLowerCase() + '.' + String(el.className).split(' ').slice(0, 2).join('.'), text: own.slice(0, 30), ratio: Math.round(ratio * 100) / 100, opacity: b.opacity });
  });
  return { missing: false, low: low.slice(0, 12), checked: checked, skipped: skipped };
}"""


def probe_ok(problems, label, res, min_checked):
    """The three things every contrast probe must show: it saw enough text, it did not skip most of it (a background image), nothing is below the ratio."""
    check(problems, not res["missing"] and res["checked"] >= min_checked, f"{label}: the contrast probe saw {res['checked']} text elements (at least {min_checked}; {res['skipped']} skipped for a background image)")
    check(problems, res["skipped"] <= res["checked"], f"{label}: the contrast probe skipped {res['skipped']} text elements for a background image and checked only {res['checked']}")
    check(problems, not res["low"], f"{label}: text below the WCAG ratio: {res['low']}")


def set_theme(page, theme):
    """Switch the page to a theme and wait for the colour transitions that starts to END, so a probe never reads a half-way colour (a light-to-dark
    transition passes through two nearly equal greys: a contrast ratio of about 1). Returns True when data-theme took."""
    page.evaluate("(t) => document.documentElement.setAttribute('data-theme', t)", theme)
    page.emulate_media(color_scheme=theme)
    ui.wait_fn(page, "() => document.getAnimations().filter((a) => typeof CSSTransition !== 'undefined' && a instanceof CSSTransition && a.playState === 'running').length === 0", timeout=5000)
    return page.evaluate("(t) => document.documentElement.getAttribute('data-theme') === t", theme)


def themes(sess, m, problems, ev):
    page = sess.page(VIEWER, "en")
    w = WINDOW_PARAMS.format(from_=m["window"]["from"], to=m["window"]["to"])
    shots = {}
    pages = {"people": f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&{w}",
             "desks": f"/Admin/Analytics?tab=shifts&mol={m['moleculeA']}&jt={m['jobType']}&rows=desks&{w}",
             "chores": f"/Admin/Analytics?tab=chores&area={m['area']}&cjt={m['jobType']}&cmol={m['moleculeA']}&cdesk={m['desks']['Z']}&{w}",
             "oncall": f"/Admin/Analytics?tab=oncall&area={m['area']}&{w}"}
    for theme in ("light", "dark"):
        with Section(problems, f"themes/{theme}"):
            for name, url in pages.items():
                go(page, url)
                ok = set_theme(page, theme)
                check(problems, ok, f"themes/{theme}: data-theme did not take")
                shots[f"{theme}_{name}"] = ui.shot(page, f"justice_theme_{theme}_{name}", full=True)
                res = page.evaluate(CONTRAST_JS, ".justice-tabs")
                ev.setdefault("contrast", {})[f"{theme}_{name}"] = res
                probe_ok(problems, f"themes/{theme}/{name}", res, 21)
    # the drawer (its toolbar button, the fragment, the candidates view) in BOTH themes
    for theme in ("light", "dark"):
        with Section(problems, f"themes/{theme}/drawer"):
            page = sess.page(VIEWER, "en")
            page.set_viewport_size({"width": 1400, "height": 900})
            go(page, f"/Calendar/Shifts?Start={m['today']}&Mode=shift&MoleculeId={m['moleculeA']}&JobTypeId={m['jobType']}&Tab=0")
            check(problems, set_theme(page, theme), f"themes/{theme}/drawer: data-theme did not take")
            trig = page.evaluate(CONTRAST_JS, "[data-justice-trigger]")
            ev.setdefault("contrast", {})[f"{theme}_trigger"] = trig
            probe_ok(problems, f"themes/{theme}/trigger", trig, 1)
            open_drawer(page)
            res = page.evaluate(CONTRAST_JS, "[data-justice-drawer]")
            ev["contrast"][f"{theme}_drawer"] = res
            shots[f"{theme}_drawer"] = ui.shot(page, f"justice_theme_{theme}_drawer")
            probe_ok(problems, f"themes/{theme}/drawer", res, 21)
            # the candidate helper view of the same drawer (a focus item opens it)
            if check(problems, page.locator(".justice-focus-list__item").count() > 0, f"themes/{theme}/drawer: no focus item to open the candidates with"):
                page.locator(".justice-focus-list__item").first.click()
                ui.wait_fn(page, "() => { const v = document.querySelector('[data-justice-candidates-view]'); return v && !v.hidden && document.querySelectorAll('.justice-candidate').length > 0; }", timeout=30000)
                res = page.evaluate(CONTRAST_JS, "[data-justice-drawer]")
                ev["contrast"][f"{theme}_candidates"] = res
                shots[f"{theme}_candidates"] = ui.shot(page, f"justice_theme_{theme}_candidates")
                probe_ok(problems, f"themes/{theme}/candidates", res, 11)
    page.emulate_media(color_scheme="light")
    page.evaluate("() => document.documentElement.setAttribute('data-theme', 'light')")
    ev["themeShots"] = shots


def viewer_b(sess, m, problems, ev):
    page = sess.page(VIEWER_B, "en")
    w = WINDOW_PARAMS.format(from_=m["window"]["from"], to=m["window"]["to"])
    a, b, jt, area = m["moleculeA"], m["moleculeB"], m["jobType"], m["area"]
    out = ev.setdefault("viewerB", {})
    with Section(problems, "viewer-b/on-call-locked"):
        go(page, f"/Admin/Analytics?tab=oncall&area={area}&{w}")
        ts = tables(page)
        hakam = next((t for t in ts if t["id"] == "oncall-0"), None)
        if check(problems, hakam, "viewer-b: no Hakam table"):
            locked = [r for r in hakam["rows"] if r["locked"]]
            out["onCall"] = {"rows": [(r["row"], r["name"][:40], r["locked"]) for r in hakam["rows"]]}
            check(problems, len(hakam["rows"]) == 1 and len(locked) == 1 and locked[0]["row"] == f"m{a}", f"viewer-b: on-call rows {hakam['rows'] and [(r['row'], r['locked']) for r in hakam['rows']]}")
            check(problems, locked and locked[0]["lockGlyph"], "viewer-b: the locked row has no lock glyph")
            names = {n for n in m["people"] if re.fullmatch(r"L\d+|S\d", n)}
            text = page.evaluate("() => document.querySelector('[data-fair-table=\"oncall-0\"]').innerText")
            leaked = [n for n in names if re.search(r"(?<![A-Za-z0-9])" + re.escape(n) + r"(?![A-Za-z0-9])", text)]
            check(problems, not leaked, f"viewer-b: names leak through the locked on-call row: {leaked}")
            check(problems, page.evaluate("() => !document.querySelector('[data-fair-table=\"oncall-0\"] tr.fair-row--locked a')"), "viewer-b: the locked row has a link")
        ui.shot(page, "justice_en_viewer_b_oncall")
    with Section(problems, "viewer-b/chores-locked"):
        go(page, f"/Admin/Analytics?tab=chores&area={area}&{w}")
        t = next((t for t in tables(page) if t["id"] == "chores-molecules"), None)
        if check(problems, t, "viewer-b: no chores-molecules table"):
            locked = [r for r in t["rows"] if r["locked"]]
            out["chores"] = [(r["row"], r["locked"], r["lockGlyph"]) for r in t["rows"]]
            check(problems, [r["row"] for r in locked] == [f"m{a}"] and locked[0]["lockGlyph"], f"viewer-b: locked chores rows {out['chores']}")
            check(problems, page.evaluate("() => !document.querySelector('[data-fair-table=\"chores-molecules\"] tr.fair-row--locked a')"), "viewer-b: the locked chores row can be opened")
        ui.shot(page, "justice_en_viewer_b_chores")
    with Section(problems, "viewer-b/403"):
        denied = {}
        for name, url in {"chores-cmol": f"/Admin/Analytics?tab=chores&area={area}&cjt={jt}&cmol={a}&{w}",
                          "shifts-mol": f"/Admin/Analytics?tab=shifts&mol={a}&jt={jt}&{w}",
                          "fragment": f"/Admin/Analytics?handler=Fragment&host=shifts&tab=shifts&mol={a}&jt={jt}&period=week&from={m['window']['from']}"}.items():
            r = go(page, url, expect_ok=False)
            denied[name] = r.status if r else None
        out["denied"] = denied
        check(problems, all(v == 403 for v in denied.values()), f"viewer-b: direct URLs answered {denied}, expected 403 each")
        r = go(page, f"/Admin/Analytics?tab=shifts&mol={b}&jt={jt}&rows=desks&{w}", expect_ok=False)
        check(problems, r and r.status == 200, f"viewer-b: Golden B desks answered {r and r.status}")
        drillable = page.evaluate("(id) => !!document.querySelector('[data-fair-table=\"shifts-desks\"] [data-fair-row=\"d' + id + '\"] a')", m["desks"]["S2"])
        check(problems, drillable, "viewer-b: the readable molecule B's desk rows are not drillable")
        ui.shot(page, "justice_en_viewer_b_shifts_b")


def oncall_pool(sess, m, problems, ev, pool_before):
    page = sess.page(VIEWER, "en")
    w = WINDOW_PARAMS.format(from_=m["window"]["from"], to=m["window"]["to"])
    uid = m["people"]["L8"]
    out = ev.setdefault("oncallPool", {})
    url = f"/Admin/Analytics?tab=oncall&area={m['area']}&{w}"
    row_id = f"p{uid}"

    def hakam_rows():
        return {r["row"]: r for t in tables(page) if t["id"] == "oncall-0" for r in t["rows"]}

    with Section(problems, "oncall-pool/untick-tick"):
        go(page, url)
        before = hakam_rows()
        check(problems, row_id in before and not before[row_id]["muted"], f"oncall-pool: L8 is not a counted row to begin with ({before.get(row_id, {}).get('muted')})")
        # the Users page: the person's row offers the pool button (the same control the page's script posts)
        go(page, f"/Admin/Users?UserFilterCompanyId={m['desks']['L']}")
        button = page.locator(f'.js-edit-oncall-pool[data-user-id="{uid}"]')
        if not check(problems, button.count() == 1, f"oncall-pool: the Users page has no pool button for L8 ({button.count()})"):
            raise RuntimeError("no pool button")
        button.evaluate("el => el.click()")      # a floating dock can sit over the button; the page's own handler is what is under test
        dialog = page.locator("#onCallPoolDialog")
        dialog.wait_for(state="visible")
        hakam_box = dialog.locator('.js-oncall-type[value="0"]')
        check(problems, hakam_box.is_checked(), "oncall-pool: the Hakam box of L8 is not ticked")
        hakam_box.uncheck()
        with page.expect_response(lambda r: "handler=UserOnCallPool" in r.url, timeout=15000) as ri:
            page.locator("#onCallPoolSaveBtn").click()
        out["untick"] = ri.value.status
        check(problems, ri.value.status == 200, f"oncall-pool: untick answered {ri.value.status}")
        go(page, url)
        after = hakam_rows()
        out["afterUntick"] = {"muted": after.get(row_id, {}).get("muted"), "total": after.get(row_id, {}).get("cells", {}).get("total")}
        check(problems, row_id in after and after[row_id]["muted"], f"oncall-pool: after the untick L8 is not in the not-counted rows ({after.get(row_id)})")
        check(problems, norm(after[row_id]["cells"].get("expected", "")) == "—", "oncall-pool: a not-counted row shows a fair share")
        go(page, f"/Admin/Users?UserFilterCompanyId={m['desks']['L']}")
        page.locator(f'.js-edit-oncall-pool[data-user-id="{uid}"]').evaluate("el => el.click()")
        page.locator("#onCallPoolDialog").wait_for(state="visible")
        page.locator('#onCallPoolDialog .js-oncall-type[value="0"]').check()
        with page.expect_response(lambda r: "handler=UserOnCallPool" in r.url, timeout=15000) as ri2:
            page.locator("#onCallPoolSaveBtn").click()
        check(problems, ri2.value.status == 200, f"oncall-pool: tick answered {ri2.value.status}")
        go(page, url)
        again = hakam_rows()
        check(problems, row_id in again and not again[row_id]["muted"], f"oncall-pool: after the tick L8 is not counted again ({again.get(row_id)})")
    # the original pool row is put back to the byte (the tick / untick rewrote Mode and SetAt)
    with Section(problems, "oncall-pool/restore"):
        db_restore_pool(uid, pool_before)
        now = db.q("SELECT Id, UserId, TypeValue, Mode, SetAt, SetByUserId FROM UserOnDutyPools WHERE UserId = ? AND TypeValue = 0", (uid,))
        out["restored"] = now
        check(problems, now == pool_before, f"oncall-pool: the pool row of L8 is {now}, was {pool_before}")


def make_it_real_focus(sess, m, problems, ev, asg_max_before):
    """Closeout round of the final fix wave: "Make it real" in a real browser, by KEYBOARD. makeItReal disables the focused button and awaits an async helper
    (a fetch; on the override path a FeedbackModal that takes the focus and never gives it back); Chromium blurs a control that becomes disabled and a dialog that
    closes, so the focus ended on <body>. Two runs: (1) the override-confirm path, with the server's two AssignEmployee answers faked in the browser (no write),
    (2) the plain path for real: it writes one assignment, so this step runs LAST and the run's cleanup deletes what it wrote (ShiftAssignments above the id it
    started with), leaving the golden data as it was."""
    page = sess.page(VIEWER, "en")
    out = ev.setdefault("makeItReal", {})
    today = datetime.date.fromisoformat(m["today"])
    start = monday_of(today).isoformat()
    url = f"/Calendar/Shifts?Mode=shift&MoleculeId={m['moleculeA']}&JobTypeId={m['jobType']}&Start={start}&CapacityMode=true"

    def to_make_button(label):
        """From the toolbar: the drawer, a Where to focus item (Enter), the first candidate that can be assigned (Enter), the Make it real button focused."""
        page.set_viewport_size({"width": 1400, "height": 900})
        go(page, url)
        open_drawer(page)
        item = page.locator(".justice-focus-list__item").first
        if not check(problems, item.count() == 1, f"make-it-real/{label}: no Where to focus item to open the candidates with"):
            raise RuntimeError("no focus item")
        item.focus()
        page.keyboard.press("Enter")
        ui.wait_fn(page, "() => { const v = document.querySelector('[data-justice-candidates-view]'); return v && !v.hidden && document.querySelectorAll('.justice-candidate').length > 0; }", timeout=30000)
        row = page.locator('.justice-candidate[data-justice-candidate-blocked="0"] .justice-candidate__row').first
        if not check(problems, row.count() == 1, f"make-it-real/{label}: no candidate that can be assigned"):
            raise RuntimeError("no candidate")
        row.focus()
        page.keyboard.press("Enter")
        ui.wait_fn(page, "() => !!document.querySelector('[data-justice-make-real]:not([disabled])')", timeout=30000)
        make = page.locator("[data-justice-make-real]:not([disabled])").first
        make.focus()
        st = page.evaluate(FOCUS_STATE_JS)
        check(problems, st["inDrawer"] and st["tag"] == "BUTTON", f"make-it-real/{label}: the Make it real button does not have the focus before Enter ({st})")

    def after_refresh(label, fragment_requests):
        ui.wait_fn(page, "() => { const c = document.querySelector('[data-justice-content]'); const r = document.querySelector('[data-justice-fragment-root]');"
                         " return c && !c.hidden && r && !document.querySelector('.modal--feedback.is-open'); }", timeout=30000)
        page.wait_for_timeout(1000)
        st = page.evaluate(FOCUS_STATE_JS)
        out[f"{label}_focus"] = st
        check(problems, fragment_requests, f"make-it-real/{label}: the drawer did not reload its fragment after the assignment")
        check(problems, st["inDrawer"] and st["tag"] != "BODY", f"make-it-real/{label}: after the assignment the focus is {st} (expected an element of the drawer, not <body>)")

    # (1) the override-confirm path: the first AssignEmployee answer asks for an override, the retry (with the token) is answered as a success. Nothing is written.
    with Section(problems, "make-it-real/confirm"):
        calls = []

        def fake_assign(route):
            calls.append(route.request.post_data or "")
            if len(calls) == 1:
                route.fulfill(status=200, content_type="application/json", body=json.dumps({
                    "success": False, "requiresOverride": True, "overrideToken": "e2e-focus-token",
                    "warnings": [{"key": "OVERLAP", "message": "Overlaps another assignment."}]}))
            else:
                route.fulfill(status=200, content_type="application/json", body=json.dumps({"success": True, "message": "ok"}))

        assign_url = lambda u: "handler=AssignEmployee" in u
        page.route(assign_url, fake_assign)
        fragments = []
        on_request = lambda r: fragments.append(r.url) if "handler=Fragment" in r.url else None
        try:
            to_make_button("confirm")
            page.on("request", on_request)
            page.keyboard.press("Enter")
            ui.wait_fn(page, "() => !!document.querySelector('.modal--feedback.is-open')", timeout=15000)
            ui.shot(page, "justice_en_make_it_real_confirm")
            # the person proceeds from the keyboard: the dialog has the focus (Cancel); Tab to Proceed anyway, Enter
            page.locator('.modal--feedback.is-open [data-action="ok"]').focus()
            page.keyboard.press("Enter")
            after_refresh("confirm", fragments)
            out["confirmCalls"] = len(calls)
            check(problems, len(calls) == 2, f"make-it-real/confirm: AssignEmployee was called {len(calls)} time(s), expected 2 (ask, then the override retry)")
        finally:
            page.remove_listener("request", on_request)
            page.unroute(assign_url, fake_assign)
        page.keyboard.press("Escape")
        page.wait_for_timeout(300)

    # (2) the plain path, for real
    with Section(problems, "make-it-real/plain"):
        fragments = []
        on_request = lambda r: fragments.append(r.url) if "handler=Fragment" in r.url else None
        to_make_button("plain")
        page.on("request", on_request)
        try:
            with page.expect_response(lambda r: "handler=AssignEmployee" in r.url, timeout=30000) as ri:
                page.keyboard.press("Enter")
            body = ri.value.json()
            out["plainAnswer"] = {"status": ri.value.status, "success": body.get("success"), "requiresOverride": body.get("requiresOverride")}
            if body.get("requiresOverride"):
                # the golden data offered a candidate that needs an override: the real confirm path, from the keyboard
                ui.wait_fn(page, "() => !!document.querySelector('.modal--feedback.is-open')", timeout=15000)
                page.locator('.modal--feedback.is-open [data-action="ok"]').focus()
                page.keyboard.press("Enter")
                out["plainWasConfirm"] = True
            after_refresh("plain", fragments)
        finally:
            page.remove_listener("request", on_request)
        created = db.q("SELECT Id, ShiftInstanceId, UserId FROM ShiftAssignments WHERE Id > ?", (asg_max_before,))
        out["created"] = created
        check(problems, len(created) == 1, f"make-it-real/plain: {len(created)} assignment(s) were written, expected 1")
        ui.shot(page, "justice_en_make_it_real_plain")
        page.keyboard.press("Escape")
        page.wait_for_timeout(300)


def db_remove_assignments_above(max_id):
    """Delete the ShiftAssignments a step of this run wrote (every row above the id the run started with)."""
    import sqlite3
    conn = sqlite3.connect(db.db_path(), timeout=30)
    try:
        conn.execute("PRAGMA busy_timeout=30000")
        n = conn.execute("DELETE FROM ShiftAssignments WHERE Id > ?", (max_id,)).rowcount
        conn.commit()
        return n
    finally:
        conn.close()


def db_restore_pool(uid, rows):
    """Put the pool rows of (uid, Hakam) back to what they were (the tick / untick rewrote Mode, SetAt and SetByUserId)."""
    import sqlite3
    conn = sqlite3.connect(db.db_path(), timeout=30)
    try:
        conn.execute("PRAGMA busy_timeout=30000")
        conn.execute("DELETE FROM UserOnDutyPools WHERE UserId = ? AND TypeValue = 0", (uid,))
        for r in rows:
            conn.execute("INSERT INTO UserOnDutyPools (Id, UserId, TypeValue, Mode, SetAt, SetByUserId) VALUES (?, ?, ?, ?, ?, ?)",
                         (r["Id"], r["UserId"], r["TypeValue"], r["Mode"], r["SetAt"], r["SetByUserId"]))
        conn.commit()
    finally:
        conn.close()


# ---------------------------------------------------------------------------------------------------------------- run
def run(ctx):
    import pt_kit
    pt_kit.lane_of_db(db.db_path())        # lane 2-5 only (ConfigError for lane 1 and any other file), BEFORE anything reads or writes the database
    m = load_manifest()
    problems, page_errors, dialogs = [], [], []
    sha = (ctx.cfg.build_sha or "unknown")[:7]
    viewer_id, viewer_b_id = db.user_id(VIEWER), db.user_id(VIEWER_B)
    if None in (viewer_id, viewer_b_id):
        raise common.ConfigError("the golden viewers are missing: run the fixture and pt_kit.py set-logins for both of them")
    uid = m["people"]["L8"]
    pool_before = db.q("SELECT Id, UserId, TypeValue, Mode, SetAt, SetByUserId FROM UserOnDutyPools WHERE UserId = ? AND TypeValue = 0", (uid,))
    asg_max_before = db.scalar("SELECT COALESCE(MAX(Id), 0) FROM ShiftAssignments") or 0
    evidence = {"build": ctx.cfg.build_sha, "today": m["today"], "window": m["window"], "manifest": {k: m[k] for k in ("area", "moleculeA", "moleculeB", "jobType", "jobType2")}}
    sess = Sessions(ctx, page_errors, dialogs)
    try:
        for flow in ("en", "he"):
            numbers(sess, m, flow, problems, evidence)
            chrome(sess, m, flow, problems, evidence)
        interact(sess, m, problems, evidence)
        for flow in ("en", "he"):
            drawers(sess, m, flow, problems, evidence)
            page375(sess, m, flow, problems, evidence)
        drawer_keyboard(sess, m, problems, evidence)
        themes(sess, m, problems, evidence)
        viewer_b(sess, m, problems, evidence)
        oncall_pool(sess, m, problems, evidence, pool_before)
        make_it_real_focus(sess, m, problems, evidence, asg_max_before)      # LAST of the numbered steps: it writes one assignment (removed in the cleanup)
        with Section(problems, "restore-language"):
            sess.close_flow("he")
            restored = {}
            for persona, before in sess.lang_before.items():
                target = before or sess.lang_login.get(persona)
                after = restore_preferred_language(sess.page(persona, "en"), db.user_id(persona), target)
                restored[persona] = {"before": before, "afterLogin": sess.lang_login.get(persona), "target": target, "after": after}
                check(problems, after == target, f"restore-language: {persona} PreferredLanguage is {after!r}, expected {target!r}")
            evidence["preferredLanguage"] = restored
    finally:
        with Section(problems, "cleanup"):
            removed = db_remove_assignments_above(asg_max_before)
            if removed:
                evidence["assignmentsRemovedInCleanup"] = removed
            now = db.q("SELECT Id, UserId, TypeValue, Mode, SetAt, SetByUserId FROM UserOnDutyPools WHERE UserId = ? AND TypeValue = 0", (uid,))
            if now != pool_before:
                db_restore_pool(uid, pool_before)
                evidence["poolRestoredInCleanup"] = True
        if page_errors:
            problems.append(f"{len(page_errors)} uncaught JavaScript error(s): {page_errors[:3]!r}")
        if dialogs:
            problems.append(f"{len(dialogs)} native dialog(s): {dialogs[:3]!r}")
        evidence["pageErrors"], evidence["dialogs"] = page_errors[:10], dialogs[:10]
        evidence["problems"] = problems
        ctx.save("evidence", evidence)
    assert not problems, f"{len(problems)} problem(s) on build {sha}:\n  - " + "\n  - ".join(problems[:80])
    return {"build": sha, "problems": 0, "cellsCompared": {k: v.get("cellsCompared") for k, v in evidence.items() if k.startswith("numbers_")}}
