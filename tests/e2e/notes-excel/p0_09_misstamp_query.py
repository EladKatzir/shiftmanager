"""P0-09 / R82: two READ-ONLY data queries on the ISOLATED DB copy (never the developer's ``app.db``).

1. **Mis-stamped shift instances** (DEF-AES legacy): an instance whose stamped desk (``ShiftInstances.CompanyId``) lies outside its shift
   type's own scope - for a type with a ``CompanyId``: a different desk; for an Area type (``Scope = 2`` with an ``AreaId``): a desk whose
   molecule is not in that area (or has no molecule); for every other type with a ``MoleculeId``: a desk of another molecule (or of none).
   This is the query of the P0-09 phase A report section 6 (R78: area types are bounded by the area's molecules). The result is
   recorded with a breakdown per (shift type's molecule, stamped desk's molecule); also counted: slots (``ShiftAssignments``) whose desk
   differs from their own instance's desk (FillRange used to copy the source desk into existing targets' new slots).
2. **Job-typed AssignShifts grant rows** (evidence for owner decision C14 / R80): ``Grants`` of the ``AssignShifts`` type with
   ``JobTypeId IS NOT NULL``. The table has no revocation column (a revoke deletes the row), so every row present is a live grant.
   Recorded: the count, the scope shape of each row (which of Project / Area / Molecule / Company / Department is set) and the
   per-shape counts.

Nothing is written to the database: ``db.q`` opens the copy ``mode=ro`` + ``PRAGMA query_only``, and ``common.load_config`` refuses a DB
outside ``%TEMP%\\sm-notes-db`` or one that differs from the running instance's connection string. Any repair of what the queries find
is an owner decision (R82); this script never repairs anything.

Usage (from ``tests\\e2e\\notes-excel``, with the isolated instance running on a FRESH copy):

    python p0_09_misstamp_query.py            # prints the JSON and writes p0_09_r82_queries.json into the run's evidence folder
"""
import collections
import sys

import common
import db

MISSTAMPED_INSTANCES_SQL = """
SELECT si.Id, si.ShiftTypeId, si.WorkDate, si.CompanyId AS StampedDesk, c.MoleculeId AS StampedMolecule, m.AreaId AS StampedArea,
       st.Key AS TypeKey, st.Scope, st.CompanyId AS TypeDesk, st.MoleculeId AS TypeMolecule, st.AreaId AS TypeArea, st.JobTypeId AS TypeJobType,
       (SELECT COUNT(*) FROM ShiftAssignments sa WHERE sa.ShiftInstanceId = si.Id AND sa.UserId IS NOT NULL) AS FilledSlots
FROM ShiftInstances si
JOIN ShiftTypes st ON st.Id = si.ShiftTypeId
LEFT JOIN Companies c ON c.Id = si.CompanyId
LEFT JOIN Molecules m ON m.Id = c.MoleculeId
WHERE (st.CompanyId IS NOT NULL AND si.CompanyId <> st.CompanyId)
   OR (st.CompanyId IS NULL AND st.Scope = 2 AND st.AreaId IS NOT NULL AND (m.AreaId IS NULL OR m.AreaId <> st.AreaId))
   OR (st.CompanyId IS NULL AND NOT (st.Scope = 2 AND st.AreaId IS NOT NULL) AND st.MoleculeId IS NOT NULL
       AND (c.MoleculeId IS NULL OR c.MoleculeId <> st.MoleculeId))
ORDER BY si.Id
"""

SLOT_DESK_MISMATCH_SQL = """
SELECT sa.Id, sa.ShiftInstanceId, sa.CompanyId AS SlotDesk, si.CompanyId AS InstanceDesk, sa.UserId IS NOT NULL AS Filled
FROM ShiftAssignments sa
JOIN ShiftInstances si ON si.Id = sa.ShiftInstanceId
WHERE sa.CompanyId <> si.CompanyId
ORDER BY sa.Id
"""

JOB_TYPED_ASSIGNSHIFTS_SQL = """
SELECT g.Id, g.UserId, u.IsActive AS UserActive, g.ProjectId, g.AreaId, g.MoleculeId, g.CompanyId, g.DepartmentId, g.JobTypeId,
       g.CanOwn, g.IsAutoGrant
FROM Grants g
JOIN GrantTypes t ON t.Id = g.GrantTypeId
LEFT JOIN Users u ON u.Id = g.UserId
WHERE t.Key = 'AssignShifts' AND g.JobTypeId IS NOT NULL
ORDER BY g.Id
"""

SCOPE_LEVELS = ("ProjectId", "AreaId", "MoleculeId", "CompanyId", "DepartmentId")


def scope_shape(row):
    """``'Molecule+JobType'``-style name of the scope fields a grant row sets; ``'self (all-null)+JobType'`` when none is set."""
    parts = [k[:-2] for k in SCOPE_LEVELS if row.get(k) is not None]
    return ("+".join(parts) if parts else "self (all-null)") + "+JobType"


def misstamped():
    rows = db.q(MISSTAMPED_INSTANCES_SQL)
    per_molecule = collections.Counter((r["TypeMolecule"], r["StampedMolecule"]) for r in rows)
    per_type_molecule = collections.Counter(r["TypeMolecule"] for r in rows)
    return {
        "count": len(rows),
        "withFilledSlots": sum(1 for r in rows if r["FilledSlots"]),
        "perTypeMolecule": [{"typeMolecule": k, "instances": v} for k, v in sorted(per_type_molecule.items(), key=lambda kv: (kv[0] is None, kv[0] or 0))],
        "perTypeMoleculeAndStampedMolecule": [{"typeMolecule": a, "stampedMolecule": b, "instances": v}
                                              for (a, b), v in sorted(per_molecule.items(), key=lambda kv: tuple((x is None, x or 0) for x in kv[0]))],
        "rows": rows,
    }


def slot_desk_mismatch():
    rows = db.q(SLOT_DESK_MISMATCH_SQL)
    return {"count": len(rows), "filled": sum(1 for r in rows if r["Filled"]), "rows": rows}


def job_typed_assignshifts():
    rows = db.q(JOB_TYPED_ASSIGNSHIFTS_SQL)
    for r in rows:
        r["shape"] = scope_shape(r)
    shapes = collections.Counter(r["shape"] for r in rows)
    return {"count": len(rows), "activeUsers": sum(1 for r in rows if r["UserActive"]),
            "perShape": [{"shape": k, "rows": v} for k, v in sorted(shapes.items())],
            "allAssignShiftsRows": db.scalar("SELECT COUNT(*) FROM Grants g JOIN GrantTypes t ON t.Id = g.GrantTypeId WHERE t.Key = 'AssignShifts'"),
            "rows": rows}


def run_queries():
    cfg = common.load_config(require_running=True)
    return {"build": cfg.build_sha, "db": cfg.db, "readOnly": True,
            "shiftInstancesTotal": db.scalar("SELECT COUNT(*) FROM ShiftInstances"),
            "shiftAssignmentsTotal": db.scalar("SELECT COUNT(*) FROM ShiftAssignments"),
            "misstampedInstances": misstamped(),
            "slotDeskDiffersFromInstanceDesk": slot_desk_mismatch(),
            "jobTypedAssignShiftsGrants": job_typed_assignshifts()}


def main(argv=None):
    del argv
    out = run_queries()
    path = common.write_json("p0_09_r82_queries", out)
    out["evidence"] = path
    common.report(out)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
