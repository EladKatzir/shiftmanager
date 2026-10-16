"""Summarize bv11_*.json persona results into a compact matrix (markdown)."""
import glob
import json
import os
import sys

sys.stdout.reconfigure(encoding="utf-8")
R = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def st(x):
    if not isinstance(x, dict):
        return "?"
    if "error" in x and "status" not in x and "create" not in x and "save" not in x and "delete" not in x:
        return "ERR"
    for k in ("create", "save", "delete"):
        if k in x and isinstance(x[k], dict):
            return str(x[k].get("status"))
    if "status" in x:
        s = str(x["status"])
        if x.get("requiresOverride"):
            s += "(override)"
        elif x.get("success"):
            s += "(ok)"
        return s
    return "?"


def view(v):
    if not isinstance(v, dict) or "error" in v:
        return "ERR"
    if not v.get("hasGrid"):
        return "no grid" + (" (" + (v.get("emptyState") or "").strip()[:20] + ")" if v.get("emptyState") else "")
    ro = (v.get("ds") or {}).get("readonly")
    return ("RO" if ro == "true" else "RW") + f" +{v.get('addBtns')}" + (" D" if v.get("draftBtn") else "")


rows = []
for f in sorted(glob.glob(os.path.join(R, "bv11_*.json"))):
    if "fixtures" in f:
        continue
    d = json.load(open(f, encoding="utf-8"))
    if "views" not in d:
        continue
    V, P = d["views"], d["probes"]
    bs = V.get("shifts_byshift", {})
    bp = V.get("shifts_byperson", {})
    ch = V.get("chores", {})
    ov = V.get("overview", {})
    hn = bs.get("headerNotes16") or []
    rows.append({
        "persona": d["persona"].split("@")[0],
        "role": d["user"].get("Role"),
        "landing": d.get("landing"),
        "byShift": view(bs), "byPerson": view(bp), "chores": view(ch), "oncall": view(V.get("oncall", {})),
        "overview": view(ov), "team": view(V.get("team", {})),
        "A_x": "x" if any(h.get("del") for h in hn) else "-",
        "B_x": "x" if any(c.get("x") for c in ((bp.get("u74_16") or {}).get("textChips") or []) if isinstance(c, dict)) else "-",
        "noteBox": "yes" if isinstance(ch.get("bodyClickQEoff_noteBox"), dict) else ("no" if ch.get("bodyClickQEoff_noteBox") is None else "err"),
        "C_modal": ov.get("dblclickModal"),
        "ov_rows": ov.get("rows"), "ov_own": ov.get("ownRow"),
        "P_A_add": st(P.get("A_create_header_note")), "P_A_delOther": st(P.get("A_delete_others")),
        "P_B_colleague": st(P.get("B_on_colleague_74")), "P_B_own": st(P.get("B_on_own_row")),
        "P_C": st(P.get("C_on_colleague_74")), "P_duty": st(P.get("onduty_assign")),
        "P_chore": st(P.get("chore_assign")), "P_shift": st(P.get("shift_assign")),
    })

cols = list(rows[0].keys())
print("| " + " | ".join(cols) + " |")
print("|" + "---|" * len(cols))
for r in rows:
    print("| " + " | ".join(str(r[c]) for c in cols) + " |")
