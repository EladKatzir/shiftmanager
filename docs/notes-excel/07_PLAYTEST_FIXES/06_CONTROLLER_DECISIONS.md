# Controller decisions made while the owner was away (R175, 2026-12-15 →)

Owner (2026-12-15, night): "full autonomous rights, keep working until we are done; if you need a decision make it yourself and note it for me."
Still binding (owner's standing hard constraints, not overridden): never push; never merge into `dev`/`release`; never delete a branch or worktree holding unmerged work; never touch lane 1 / :5000 / the owner's `app.db`. Irreversible clean-ups (golden branch, old worktrees) stay proposals for the owner.

| # | When | Decision | Why | Easy to undo? |
|---|---|---|---|---|
| D1 | 04:29 | Relaxed LegacyNoteLocalizationTests: the six LegacyNote_* keys must be unique and one ordered block, no longer the LAST resx entries | 10 parallel streams append resx keys; the old pin made every stream red | yes (one test) |
| D2 | 04:30 | S1/PT-03: re-capture the 23 grid switch-off byte pins for the approved total width 80→112 (diff must show only that change); fx-final colspan test gets a realistic colgroup instead of a bare value swap; calendar.css rule uses !important (specificity) | the width change is owner-approved (Q13 A) and always on | yes |
| D3 | 04:42 | S5 follow-up: desk delete / molecule move REFUSE while a desk-scoped shift type of that desk has instances with another desk's assignment (rare: 0 in snapshot); HomeTypes/ShiftGroupings GET lists scoped like the POST guards; PT-35 = B (document only: every desk uses the default 8h rest / 56h cap today) | same data-loss class as N1 (owner: fix data loss now); a read-side leak next to a fixed write-side IDOR | yes |
| D4 | 04:58 | Sidebar rules (PD-2 amended): a hub holding a never-hide page stays, with only its protected pages; the editor refuses exactly the never-hide pages and marks such hubs 'partly hideable'. Owner-only system pages (Feature Flags, DB Console, Data Lifecycle, Telemetry, Email Config) CAN be hidden for the Owner's own sidebar (cosmetic; the URL still works) | the literal PD-2 text would make People/Access/Insights/System hubs unhideable for everyone (Opus review M-1/M-2) | yes |
| D5 | 05:00 | LegacyNoteSwitchOffPinTests now switches the notes feature OFF itself before rendering (it relied on test order; alone it failed 4/11 on notes-excel) | test-isolation fix, no product change | yes |
