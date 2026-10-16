# notes-excel — research and implementation plan

Research and planning for the calendar Free Text / Cell Notes / three-mode redesign (product spec Decisions 1–43).
No application code was changed on this branch by this work.

| Read order | File | What it is |
|---|---|---|
| 1 | [`08_IMPLEMENTATION_HANDOFF.md`](08_IMPLEMENTATION_HANDOFF.md) | Entry point for the implementing session |
| 2 | [`04_GAP_AND_RISK_REGISTER.md`](04_GAP_AND_RISK_REGISTER.md) | Defects (Part 10), gaps, conflicts, risks, decisions — **§9.2 = product decisions (2026-10-15), §9.3 = review decisions (2026-10-16)** |
| 3 | [`05_PROPOSED_ARCHITECTURE.md`](05_PROPOSED_ARCHITECTURE.md) | Recommended design and alternatives |
| 4 | [`06_IMPLEMENTATION_PLAN.md`](06_IMPLEMENTATION_PLAN.md) | 46 ordered tasks (incl. the always-on security/privacy fixes, test infrastructure and the draft staging UI), one release for every desk, each task with its model |
| 5 | [`07_ACCEPTANCE_TEST_MATRIX.md`](07_ACCEPTANCE_TEST_MATRIX.md) | AC 1–24 as executable tests + NT-01…76 negative + RT-01…15 regression + coverage |
| 6 | [`09_REVIEW_RESOLUTIONS.md`](09_REVIEW_RESOLUTIONS.md) | Final multi-agent plan review (2026-10-16): all 108 findings and where each was resolved |
| ref | [`01_CURRENT_VS_TARGET.md`](01_CURRENT_VS_TARGET.md) | Requirement traceability (reported OLD vs actual vs NEW) |
| ref | [`02_ARCHITECTURE_AND_WIRING.md`](02_ARCHITECTURE_AND_WIRING.md) | Current architecture, write paths, notes inventory, permissions |
| ref | [`03_BROWSER_VERIFICATION.md`](03_BROWSER_VERIFICATION.md) | Baseline browser verification with statuses |
| evidence | [`evidence/`](evidence/) | Screenshots, raw JSON outputs, Playwright scripts (password via `SM_TEST_PWD`) |
| evidence | [`evidence/round2/`](evidence/round2/) | Round 2 (2026-10-15): blockers closed — B3/B4, personas, second Project, `AssignEmployee`, writers, email, desk switch, touch-capable desktop, axe, Hebrew QE (results in `03` §5) |
