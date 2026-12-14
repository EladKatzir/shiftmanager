# 05 — Proposed Architecture

> Recommended target design. **Nothing in this document exists in the code yet.** It reuses mature patterns already in the
> repository (calendar-scope validation of `QuickAddDayNote`, `ShiftCalendarAccess`, the unit-tested view-model rule of
> `ExcelCalendarTableViewModel.CanDeleteDayNote`, the body-portaled `calendar-day-notes-panel.js`, `/Api/Calendar/*` page
> endpoints, SignalR calendar groups, DB-seeded feature flags, `SqliteDbContextFixture` tests).
>
> **Decisions applied:** the user's answers to PDR-01…16 (2026-10-15, `04` §9.2) and the review decisions RD-01…12
> (2026-10-16, `04` §9.3). The deliberate deviations from the product spec are listed in §16; how each finding of the final
> plan review was resolved is in `09_REVIEW_RESOLUTIONS.md`.

## 1. Principles
1. Annotations are a **separate data plane**: they never create, read for validation, or modify shifts, instances, chores, duties or time off; scheduling writes never touch annotations.
2. **One identity, one authorizer, one service** for all calendars; calendars differ only by scope kind and anchor kinds.
3. **Server decides everything** (identity, scope, permissions, rendering); `data-*` attributes are hints for the UI only; the client never builds annotation markup.
4. **Survive refresh by construction**: editors and panels live outside the grid DOM; annotation events patch cells with server-rendered fragments instead of swapping the grid; every open input (Free Text, note, Quick Entry) is protected by one guard.
5. **Legacy stays readable and manageable, never written by new paths** (switch-gated), and no destructive migration.
6. **One release for every desk** (user decision 2026-10-15): no pilot, no per-calendar flags; one global switch — dark during development, on at release — is the emergency rollback for everything except a small, user-approved **always-on** set of security and privacy fixes (RD-02).
7. **Isolation is explicit**: every annotation scope is bounded to the caller's Project before any grant check, so annotation isolation never depends on grant-cascade quirks (DEF-PRJ).

## 2. Alternatives considered

| Topic | Options | Decision | Why |
|---|---|---|---|
| Persistence | (1) extend `CalendarDayNote`/`CalendarTextEntry`; (2) anchor-registry table + FreeText + Note; (3) **two entity tables sharing an anchor column set + revision tables**; (4) event-sourced log; (5) JSON per cell | **(3)** | (1) contradicts spec §7.3 and would leak new rows into every legacy reader; (2) adds a join and orphan-anchor lifecycle with no requirement needing anchor metadata; (4)/(5) complicate concurrency, counts and per-note authorship on SQLite |
| Uniqueness | nullable typed columns vs non-null canonical key | **non-null `(ScopeKey, AnchorKind, Date, TargetId)`** | SQLite treats NULLs as distinct in unique indexes (would need 4+ filtered variants — see `CalendarDayNoteService.cs:21-31`) |
| Editor placement | in-cell input (QE model); **portaled overlay**; modal | **overlay** (desktop), full-screen sheet (narrow/touch) | BV-03: in-cell inputs die on refresh; day-notes panel proves the portal pattern |
| Live updates | keep full swaps; client-rendered grid; **targeted cell patch with server-rendered fragments + guarded swaps** | **targeted patch** (`GET CellFragment`) for annotation events; full swaps (deferred while any input is dirty) for assignment events; reload pages converted to in-place swaps when the switch is on | BV-08: a full swap costs 0.8–1.5 MB per open grid; reloads destroy editors; one Razor partial for full renders and patches prevents drift |
| Mode persistence | localStorage; cookie; **server table** | **server table** + local cache | managers use several computers; per-user isolation is automatic |
| Authorization | page booleans (status quo); **central authorizer + pure per-anchor rules** | **central** | one rule set used by endpoints and view models, provable with an equivalence test (day-note precedent) |
| Event projections | new projection service; **minimal filters on existing overlays** | **minimal** | existing overlays already render most events; gaps are filters (molecule) and tenant filters (Team) |
| Calendar tabs (PDR-01) | shared by all tabs; separate per tab; **two levels** | **two levels** (user decision) | a calendar-level value ("All") seen read-only on every tab + one value per tab seen read-only on All |
| Draft Mode (PDR-05) | read-only; editable live; **staged with the draft** | **staged** (user decision) | annotations publish with the draft; clashes with live edits are resolved explicitly in the commit dialog |
| Switch coverage (RD-02) | everything behind the switch; **small always-on security/privacy set + everything else behind the switch** | **always-on set** (user decision, item by item) | security fixes must survive an emergency switch-off; everything else stays reversible without a redeploy |

## 3. Semantic identity

```csharp
// Services/Annotations/CalendarIdentity.cs  (new)
public enum AnnotationCalendarKind { Shifts = 1, Chores = 2, OnDuty = 3, Overview = 4 }
public enum AnnotationAnchorKind  { DateHeader = 1, PersonDay = 2, ShiftSlot = 3, DutySlot = 4 }   // wire: "header" | "person" | "slot" | "duty"

public sealed record CalendarRef(AnnotationCalendarKind Kind, int? MoleculeId, int? JobTypeId, int? AreaId, int? DeskCompanyId,
                                 int? TabId = null)   // TabId: Shifts only — null = calendar level ("All")
{
    public static CalendarRef Shifts(int moleculeId, int? jobTypeId, int? tabId = null);   // jobTypeId null ⇔ Molecule.Type == Tech (never inferred from a missing job type — DEF-WFJT)
    public static CalendarRef Chores(int moleculeId);
    public static CalendarRef OnDuty(int areaId);
    public static CalendarRef Overview(int deskCompanyId);
    public string ScopeKey { get; }   // "shifts:1:1" | "shifts:1:1:tab2" | "shifts:6:tech" | "chores:1" | "onduty:1" | "overview:1"
    public string CalendarKey { get; } // ScopeKey without the tab part — "shifts:1:1" for both levels; equals ScopeKey elsewhere
    public CalendarRef CalendarLevel { get; } // same calendar, TabId = null
    public static bool TryParse(string scopeKey, out CalendarRef calendar); // strict: ^shifts:[1-9]\d*:(tech|[1-9]\d*)(:tab[1-9]\d*)?$ etc.
}

public sealed record CellAnchor(CalendarRef Calendar, AnnotationAnchorKind Kind, DateOnly Date, int TargetId)
{
    // TargetId: DateHeader → 0, PersonDay → subject user id, ShiftSlot → shift type id, DutySlot → duty TypeValue
    public string AnchorKey { get; }  // "{ScopeKey}|{(int)Kind}|{yyyy-MM-dd}|{TargetId}" (server and storage keys only)
}
```

**Resolution order (every request):** parse → **Project bound** — the calendar's Project must equal the caller's active-desk Project, else 404 (PDR-09; this holds even for Project-scoped grants, DEF-PRJ) → per-kind viewability (table) → anchor validation (writes) → authorizer.

| Calendar kind | Allowed anchors | Viewability (read) and write-time validation (server) |
|---|---|---|
| Shifts `(m, jt)` [+ tab] | DateHeader, PersonDay, ShiftSlot | molecule viewable (`ShiftCalendarAccess`, switcher-aware own molecule); two-sided Tech⇔null job-type rule; job type resolvable for the molecule (copy of `QuickAddDayNote.cshtml.cs:154-212`); tab (if any) active and belonging to `(m, jt)`; **ShiftSlot**: shift type renderable on `(m, jt)` — the predicate of `Shifts.cshtml.cs:512-545` (tab clause `:530-538`) extracted into one shared function, plus for a tab the rows of `ShiftTabService.GetShiftTypeTabMapAsync` (tab selection ∪ HOME/HOME_PM/HOME_AM/OFFLINE ∪ shared null-job-type rows) so grid and validator cannot drift; **PersonDay**: subject satisfies the By-Person roster predicate (`ShiftCalendarService.GetUsersForCalendarAsync`; on a tab the tab roster incl. cross-over rows) |
| Chores `m` | DateHeader, PersonDay | molecule ∈ ViewChores ∪ AssignChores ∪ own (switcher-aware) — mirror `Chores.cshtml.cs:264-282`; subject in the Chores roster predicate (`Chores.cshtml.cs:476-487`) |
| OnDuty `a` | DateHeader, DutySlot | area ∈ the caller's Project **and** offered by the On-Call page rule: ViewAllAreas → every active area of the caller's Project; otherwise own area ∪ areas covered by an on-call grant (`GetAccessibleAreaIdsForGrantAsync` for EditOnCallCalendar, ManageOnDuty, AssignHakamDuties, AssignKatzinDuties) — never the unscoped page list (`OnCall.cshtml.cs:261-268`, DEF-OCAREA); duty TypeValue built-in (0/1) or an active `OnDutyTypeConfig`; **no area → annotations disabled** |
| Overview `c` | DateHeader, PersonDay | **read:** `c` is the caller's active desk (`ITenantResolver.GetCurrentTenantId()`) **or** a desk the caller can open on Team (`IGrantService.GetShiftVisibleCompanyIdsAsync` — read-only, `ReadOnlyReason = TeamProjection`, PDR-04); **write:** active desk only; subject's home company == `c`, AccountType Standard (mirror `Overview.cshtml.cs:198-256`) |

**Tabs — two levels (PDR-01, decided).** A Shifts calendar `(m, jt)` has a **calendar level** (`TabId = null`, what "All" shows) and one **tab level** per active `ShiftTab` of that `(m, jt)`:
* The editor always targets the level being viewed (All → calendar level; tab → that tab). Permissions are identical on both levels.
* Reads return the viewed level **plus the other level read-only**: on a tab, the calendar-level value/notes ("All: …"); on All, every tab level of the calendar including inactive/removed tabs ("Geo: … · Tacti: …", "(removed tab)").
* A tab-level anchor is valid only for an **active** tab of the same `(m, jt)`, and only if the anchor is in that tab's view: ShiftSlot → the tab map's rows for that tab (its selection, an empty selection = every shift type of the job type, plus the rows that render on every tab); PersonDay → the tab's roster (tab companies' users ∪ cross-over rows). Writes to an inactive tab are refused; its rows stay readable on All (PDR-12).
* Company or shift moves between tabs never move annotations; shared shift rows get separate values per calendar **and** per tab (PDR-10), labeled "this calendar" / "this tab".
* Mode preference stays per user × **calendar** (`CalendarKey`), shared by All, tabs and both views (PDR-13).
* Legacy A day notes keep their own tab semantics (unchanged).

Date window: `2000-01-01 ≤ date ≤ today + 2 years` (today from an injected `TimeProvider`; A precedent: past allowed, far future bounded).

## 4. Data model

```csharp
public class CalendarFreeText            // NOT IBelongsToCompany — calendar-scoped, cross-desk by design
{
    public int Id { get; set; }
    // anchor
    [MaxLength(48)] public string ScopeKey { get; set; } = "";      // includes ":tab{id}" on tab level
    [MaxLength(40)] public string CalendarKey { get; set; } = "";   // ScopeKey without the tab part (one indexed range read returns both levels)
    public int? TabId { get; set; }                                    // FK SetNull; the ScopeKey keeps the identity
    [MaxLength(100)] public string? TabNameEn { get; set; }            // snapshot for "(removed tab)" labels
    [MaxLength(100)] public string? TabNameHe { get; set; }
    public AnnotationCalendarKind CalendarKind { get; set; }
    public int? MoleculeId { get; set; }   public int? JobTypeId { get; set; }
    public int? AreaId { get; set; }       public int? DeskCompanyId { get; set; }
    public AnnotationAnchorKind AnchorKind { get; set; }
    public DateOnly Date { get; set; }
    public int TargetId { get; set; }
    public int? SubjectUserId { get; set; } public int? ShiftTypeId { get; set; }  // typed FKs for integrity
    // value
    [MaxLength(1000)] public string Text { get; set; } = "";    // "" = cleared (row and history kept)
    [ConcurrencyCheck] public int Version { get; set; }          // 1 on create, +1 per saved change
    public DateTime CreatedAt { get; set; }  public int? CreatedByUserId { get; set; }
    public DateTime UpdatedAt { get; set; }  public int? UpdatedByUserId { get; set; }
}
public class CalendarFreeTextRevision
{
    public int Id { get; set; } public int FreeTextId { get; set; } public int Version { get; set; }
    [MaxLength(1000)] public string Text { get; set; } = "";
    public AnnotationChangeKind ChangeKind { get; set; }   // Created, Edited, Cleared, Restored
    public int? RestoredFromVersion { get; set; }
    public int? ViaDraftSessionId { get; set; }            // FK SetNull — set when a draft commit applied the revision (PDR-05)
    public int? EditorUserId { get; set; } public DateTime EditedAt { get; set; }
}
public class CalendarCellNote
{
    public int Id { get; set; }
    /* same anchor columns as CalendarFreeText */
    public int? AuthorUserId { get; set; }
    [MaxLength(2000)] public string Text { get; set; } = "";
    [ConcurrencyCheck] public int Version { get; set; }
    public DateTime CreatedAt { get; set; } public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; } public int? DeletedByUserId { get; set; }
    public NoteDeletionKind? DeletionKind { get; set; }    // Author, Moderator
}
public class CalendarCellNoteRevision
{
    public int Id { get; set; } public int CellNoteId { get; set; } public int Version { get; set; }
    [MaxLength(2000)] public string Text { get; set; } = "";
    public AnnotationChangeKind ChangeKind { get; set; }   // Created, Edited, Deleted, ModeratorDeleted, Restored
    public int? EditorUserId { get; set; } public DateTime EditedAt { get; set; }
    public int? ViaDraftSessionId { get; set; }            // FK SetNull
}
public class DraftAnnotationChange          // PDR-05: annotation edits staged inside a DraftSession; deleted when the session commits or is discarded
{
    public int Id { get; set; } public int DraftSessionId { get; set; }          // FK Cascade
    /* same anchor columns as CalendarFreeText (ScopeKey, CalendarKey, TabId, AnchorKind, Date, TargetId, SubjectUserId, ShiftTypeId …) */
    public DraftAnnotationOp Op { get; set; }                                   // FreeTextSet, NoteAdd, NoteEdit, NoteDelete
    public int? CellNoteId { get; set; }                                        // live note targeted by NoteEdit / NoteDelete (FK SetNull — a vanished note is a clash)
    public Guid? StagedNoteKey { get; set; }                                    // identity of a NoteAdd inside the draft
    [MaxLength(2000)] public string? Text { get; set; }                         // normalized + validated at staging time
    public int BaseVersion { get; set; }                                        // live Version when first staged (0 = no live row)
    public DateTime UpdatedAt { get; set; }
}
public class UserCalendarModePreference
{
    public int Id { get; set; } public int UserId { get; set; }
    [MaxLength(48)] public string CalendarKey { get; set; } = "";   // annotation CalendarKey (tab part removed) or the mode-only key "team:{desk}"
    public CalendarInteractionMode Mode { get; set; }       // Regular = 0, QuickEntry = 1, FreeText = 2 (wire: "regular" | "quickEntry" | "freeText")
    public DateTime UpdatedAt { get; set; }
}
```

| Table | Indexes | FK behaviour |
|---|---|---|
| `CalendarFreeTexts` | **UNIQUE (ScopeKey, AnchorKind, Date, TargetId)**; (CalendarKey, Date) — one range read returns the calendar level and every tab level | Identity lives in the non-null `ScopeKey`/`TargetId`, so the typed scope columns are integrity/cleanup aids only: Molecule, JobType, Area, DeskCompany, ShiftType, Tab → **SetNull** (text preserved, invisible once its calendar/shift type is gone; **no new failure** in `JobTypeService.cs:303`, `Owner/Blueprints`, `Admin/Companies`, `Admin/Organization` deletes; no relocation is possible because reads key on `ScopeKey`, unlike `CalendarDayNote.JobTypeId`). SubjectUser **Cascade** (person data, PDR-12). Created/UpdatedBy **SetNull** |
| `CalendarFreeTextRevisions` | UNIQUE (FreeTextId, Version) | FreeText Cascade; Editor SetNull; ViaDraftSession SetNull |
| `CalendarCellNotes` | (CalendarKey, Date); (ScopeKey, AnchorKind, Date, TargetId) | as FreeText; Author/DeletedBy SetNull (authorship is a permission — never reassign; `AppDbContext.cs:760-768` rationale) |
| `CalendarCellNoteRevisions` | (CellNoteId, Version) | Note Cascade; Editor SetNull; ViaDraftSession SetNull |
| `UserCalendarModePreferences` | UNIQUE (UserId, CalendarKey) | User Cascade |
| `DraftAnnotationChanges` | UNIQUE (DraftSessionId, ScopeKey, AnchorKind, Date, TargetId) where Op = FreeTextSet; UNIQUE (DraftSessionId, CellNoteId) where Op ∈ {NoteEdit, NoteDelete}; (DraftSessionId) | DraftSession **Cascade**; CellNote **SetNull** (a staged edit/delete whose note vanished is reported as a clash with only *keep live*); SubjectUser **Cascade** (a hard-deleted user's staged rows go with them — user delete never fails); ShiftType **SetNull**; Tab SetNull |

Normalization (server, single function): trim; CRLF/CR → LF; remove C0 controls except `\n` and `\t`; enforce length after normalization (PDR-08, decided: Free Text ≤ 1,000, Cell Note ≤ 2,000). Text is stored literally — never parsed into events (spec §1).

Migrations of this release (all startup-applied): **(1)** `ApiKeyOwnerHashOnly` (P0-08 — adds `ApprovedByUserId` and `RevealedAt`, turns `CreatedBy` into the owner by backfilling it from the request, nulls `PlainTextKey`; EF rebuilds the SQLite `ApiKeys` table to add FKs; the nulling is irreversible by design), **(2)** `ApiKeyVacuum` (P0-08 — only `VACUUM` + `PRAGMA wal_checkpoint(TRUNCATE)`, outside a transaction; kept separate so an interrupted VACUUM re-runs alone and never repeats the irreversible steps) and **(3)** `AddCalendarAnnotations` (FND-02 — the six tables above; new tables only). Created in that order.

## 5. Services

| Service | Responsibility |
|---|---|
| `ICalendarScopeResolver` (new) | Build the `CalendarRef` a page is rendering and parse/validate a client `ScopeKey` → `CalendarContext { Ref, CanView, ReadOnlyReason?, ProjectId }` — Project bound first, then the per-kind viewability of §3 |
| `ICalendarAnnotationAuthorizer` (new) | `Task<CalendarAnnotationPermissions> GetPermissionsAsync(CalendarContext, int userId)` — all grant lookups for one calendar in one call; then **pure** functions: `CanRead(anchor)`, `CanWriteFreeText(anchor, subjectFacts)`, `CanRestoreFreeText(anchor, subjectFacts)`, `CanCreateNote(anchor)`, `CanEditNote(noteFacts)`, `CanDeleteNote(noteFacts) → (allowed, asModerator)`, `CanRestoreNote(noteFacts)`, `CanSeeDeletedNoteText(noteFacts)`, `CanNotify(anchor)`; plus `FilterRecipientsAsync(anchor, userIds)` (each recipient's own `CanRead`) |
| `ICalendarAnchorValidator` (new) | §3 write-time validation (roster/shift-type/tab map/duty-type/date) |
| `ICalendarAnnotationService` (new) | `GetRangeAsync(CalendarRef, from, to)` (current non-empty Free Text previews + non-deleted note counts for the **viewed level and the other level** via `CalendarKey`, 2 queries); `GetCellAsync(anchor)`; `SaveFreeTextAsync(anchor, text, baseVersion, userId)` → `Saved(version) / NoChange / Conflict(server) / Invalid`; history + restore; note create/edit/delete/restore/history (deleted-note text only on request); `GetNoteFactsAsync(noteId)` for the row-id invariant |
| `ICalendarNotificationService` (existing, `Hubs/CalendarHub.cs:324`) — add `NotifyAnnotationChangedAsync(string groupName, CalendarAnnotationChangedEvent evt)` and `NotifyAnnotationsBulkChangedAsync(...)` | Publish content-free events to the calendar's existing group |
| `IAnnotationFeature` (new) | `IsEnabledAsync()` = the single global switch `FF_CALENDAR_ANNOTATIONS` (user/desk overrides ignored, so every desk sees the same UI) |
| `ICalendarModePreferenceService` (new) | Get/Set mode per (user, `CalendarKey` or `team:{desk}`); `NormalizeKey` |
| `IDraftAnnotationStaging` (new, PDR-05) | Stage Free Text / note add-edit-delete inside an active `DraftSession` owned by the caller (scope = the draft's calendar incl. its tabs, dates inside the draft week; same write rule as live); list staged changes for the drafter's overlay; `PreviewClashesAsync(draftId)`; `ApplyAsync(session, resolutions, actingUserId)` called by `DraftLifecycle.CommitAsync` inside the commit transaction (enlists in `Database.CurrentTransaction`, never opens its own, never swallows `DbUpdateException`), deletes the session's staged rows, returns the scopes to notify; `DropStagedAsync(session)` when the switch is off |
| `IShiftAssignScope` (new, P0-09) | `CanAssignAsync(user, shiftType)` (company check first when `CompanyId` is set; molecule incl. desk-scoped grants inside the molecule, RD-11; **area-wide** branch, RD-03), `CanAssignForCalendarAsync(user, m, jt)`, `ResolveInstanceCompanyIdAsync(shiftType, actor, assignee)` (deterministic stamping) — used by Table, DraftModeService, `/Assignments/Manage` and the authorizer |
| `IOnDutyService` (existing, P0-07) — add `CanManageDutyForUserAsync(actor, target)` and `CanEditOnCallAreaAsync(actor, area)` | The only duty authorization; the unscoped `CanUserManageOnDutyAsync` is removed |
| `IOnCallBroadcaster` (new, OD-02) | Content-free `OnCallChanged` after every duty write, only when the switch is on |
| `IAssignmentDetailsService` (new) | Read-only details for shift assignment (incl. `Note` F), chore (title, type, times, `Notes` D), duty (type, `Notes` E as text); resolves overlay chips by (type, user, date); "displayed in scope" check |
| `IAnnotationNotifyService` (new, Phase 5) | Resolve candidate recipients for an anchor, filter by `CanRead`, preview token, send content-free notifications via `INotificationService.NotifyAsync` (new `NotificationType` appended), rate limit, audit |

Audit: every successful annotation write → `IAuditLogService.LogAsync("CalendarFreeTextSaved"|"CalendarCellNoteCreated"|…, entityType, entityId, description)` with entityId = row id (never 0) and a description of ids, kinds and text **length** — never the text (DEF-AUDTXT; the legacy C audit is fixed always-on by P0-11).

## 6. API contracts (planning level)

All endpoints: Razor Pages under `Pages/Api/Calendar/Annotations/` → URL prefix `/Api/Calendar/Annotations/…` (already whitelisted by `ApiAuthenticationMiddleware`, CSRF via `X-Requested-With`); `[Authorize]`, `[IgnoreAntiforgeryToken]`; JSON camelCase with their **own** `JsonSerializerOptions` (camelCase `JsonStringEnumConverter` — no global converter, existing API contracts stay as they are); **404** for anything outside the caller's readable scope (no existence oracle), **403** for readable-but-not-writable, **409** for conflicts, **400** validation; 404 for everything while the switch is off.

**Wire formats:** anchor kind `"header" | "person" | "slot" | "duty"` (JSON, DOM `data-anchor-kind`, deep links, events); mode `"regular" | "quickEntry" | "freeText"`; resolution choice `"keepLive" | "useDraft"`; dates `yyyy-MM-dd`. Integer enums only in the database and in server-side `AnchorKey`.

**Row-id invariant:** endpoints that receive a row id (note, draft session, staged change, legacy note, assignment) load the row, derive its scope from the row itself, run the resolver (not viewable → 404), and only then the authorizer (→ 403). A child id that does not belong to the given parent is 404 (or 400 inside a commit body — nothing applied).

| Method + path | Request | Response |
|---|---|---|
| `GET Range` | `scope, from, to` (span ≤ 62 days, else 400) | `{ scope, cells:[{ kind, date, target, freeText:{ preview, hasMore, version }?, noteCount, inherited:[{ level:"calendar"|"tab", tabId?, tabName, removed, preview, hasMore, noteCount }] }] }` |
| `GET Cell` | `scope, kind, date, target` [, `draftSessionId` — owner only, returns the drafter's staged values] | `{ anchor, level, freeText:{ text, version, updatedByName, updatedAt }?, notes:[{ id, authorName, mine, text, version, createdAt, updatedAt, deleted, canEdit, canDelete }], inherited:[…read-only…], staged?:{…drafter only…}, permissions:{ canWriteFreeText, canAddNote, canNotify, canOpenSource } }` |
| `GET CellFragment` | `scope, kind, date, target` [, `draftSessionId` — as `GET Cell`] | `{ version, html /* server-rendered _CellAnnotation, both levels */, indicators:[{ rowId, shiftTypeId?, hasAnnotations }] }` |
| `POST FreeText` | `{ scope, kind, date, target, text, baseVersion }` | 200 `{ version, savedAt }` · 200 `{ noChange:true }` · 409 `{ server:{ text, version, updatedByName, updatedAt } }` |
| `GET FreeTextHistory` | anchor | `[{ version, text, changeKind, editorName, editedAt, restoredFromVersion }]` |
| `POST FreeTextRestore` | `{ anchor…, version, baseVersion }` | as `POST FreeText` |
| `POST Note` | `{ anchor…, text }` | 201 `{ note }` |
| `POST NoteEdit` | `{ noteId, text, baseVersion }` | 200 / 409 / 403 / 404 (foreign note) |
| `POST NoteDelete` | `{ noteId }` | 200 `{ deletedAs: "author"|"moderator" }` |
| `POST NoteRestore` | `{ noteId, version, baseVersion }` (`baseVersion` = the note's current version the panel saw; required, 400 `INVALID_REQUEST` without) | 200 (author only; a moderator may undo a moderator deletion) / 409 `{ server }` when `baseVersion` is no longer current (FX-FINAL M-2) / 403 / 404 (foreign note) |
| `GET NoteHistory` | `noteId` | revisions; the text of a deleted note's revisions only for author/moderator |
| `POST Mode` | `{ scope /* any ScopeKey or "team:{desk}" */, mode }` | 204 (stored under the normalized key) |
| `GET NotifyPreview` / `POST Notify` | anchor (+noteId) / `{ previewToken }` | recipients (+ "cannot see this cell" list) + channels + content summary / 200 sent count — notifications carry no annotation text |
| `GET AssignmentDetails` | `type=shift|chore|duty, scope` and `id` — or `user, date` for overlay chips | read-only DTO; 404 unless displayed in that scope |
| `GET LegacyNote` | `type=A|B|C, id, scope` | legacy details + allowed actions (per-type read rule, LEG-01..03) |
| `POST Draft/FreeText`, `POST Draft/Note`, `POST Draft/NoteEdit`, `POST Draft/NoteDelete` | `{ draftSessionId, … same body as the live endpoint }` | 200 staged (no live write, no realtime) · 403 · 404 (unknown or another user's session) · 409 `DRAFT_INACTIVE` (the caller's own session is no longer active) |
| `GET Draft/Changes` | `draftSessionId` | staged changes for the drafter's overlay (owner only; same 404/409 rules) |
| `GET Draft/CommitPreview` | `draftSessionId` | `{ clashes:[{ changeId, anchor, live:{ text, version, updatedByName, updatedAt } | null /* vanished note */, draft:{ text } }] }` |
| existing draft commit handlers (Shifts `CommitDraft`, Chores `CommitChoreDraft`, On-Call duty commit) | + `annotationResolutions:[{ changeId, choice }]` | unchanged result + annotation summary (`annotationsApplied`, `annotationsNotPublished`) · **409 `ANNOTATION_CLASHES`** with the current clash list (nothing applied) · 400 for a foreign `changeId`. Switch off: never 409 — staged annotations dropped and reported |
| legacy create endpoints (`QuickAddDayNote`, `QuickAddTextEntry`, Overview `SaveNote` creating a C) | unchanged | switch on: **400** `{ success:false, error:"LEGACY_WRITE_DISABLED", message }` (the status old A clients display verbatim), nothing written |

Deep link: the calendar page accepts `notes=<kind>:<yyyy-MM-dd>:<target>` (scope from the page's own parameters) and opens the panel; `/Calendar/Notes?scope=…&kind=…&date=…&target=…` renders the full-screen notes view (mobile, notification links). Both re-authorize on the server (404 page without title or count when out of scope).

## 7. Permission matrix (decided — PDR-02, 03, 04, 09, 11, 14, 15; RD-03, RD-06)

*V* = can view the calendar view (§3, Project-bounded). *N* = note permission (`WriteOverviewNotes`, auto-granted to everyone — revoking it makes a person read-only). *A_cal* = assigner, always evaluated against the **target's** scope (never the caller's desk, never an all-null scope): Shifts — `IShiftAssignScope.CanAssignAsync(user, shiftType)` on ShiftSlot (company, molecule, or **area-wide types: AssignShifts holders of any molecule/desk in that area**, job-type compatible — RD-03) and `CanAssignForCalendarAsync(user, m, jt)` on header/person-day; Chores — `AssignChores` for the molecule (Assigners hold it area-wide); On-Duty — **on-call editors of that area** = `CanEditOnCallAreaAsync(user, area)` (EditOnCallCalendar ∨ ManageOnDuty ∨ AssignHakamDuties ∨ AssignKatzinDuties whose scope covers the area or any molecule/desk inside it; self-scoped grants excluded — P0-07); Overview — today's `SaveNote` rule for the **active desk** (WriteOverviewNotes holders of the desk — spec D21). *Self* = subject is the caller. *Mod_cal* = moderator: Shifts AdminAccess ∨ AssignShifts(target scope); Chores AdminAccess ∨ AssignChores(scope); On-Duty AdminAccess ∨ ManageOnDuty(area); Overview `HasCalendarAssignPermissionForCompanyAsync(desk)`.

| Anchor | Read | Write / clear / restore Free Text | Create Cell Note | Edit / restore note | Delete note |
|---|---|---|---|---|---|
| Shifts DateHeader, ShiftSlot · Chores DateHeader · On-Duty DateHeader, DutySlot | V | A_cal | V ∧ N | author | author ∨ Mod_cal |
| Shifts PersonDay · Chores PersonDay | V | Self (with N) ∨ A_cal | V ∧ N | author | author ∨ Mod_cal |
| Overview DateHeader, PersonDay — **active desk** | V | N holder of that desk (subject in desk) — D21 | V ∧ N | author | author ∨ Mod_cal |
| Overview DateHeader, PersonDay — **Team-visible desk** (read-only projection, PDR-04) | anyone who can open **that desk's Team** (Team picker scope) | — | — | — | — |
| Legacy C of a Team-visible desk (RD-06) | same as the row above, read-only | — | — | — | — |

* Tab levels use exactly the calendar's rules (PDR-01). Draft staging uses the same write rule at staging time and **re-checks it at commit** (PDR-05).
* Moderators delete but never edit or restore other people's notes; the deletion records the moderator (`DeletionKind = Moderator`).
* History (PDR-15): every reader of the cell sees Free Text and note revision history; the text of a deleted note — in every one of its revisions — is visible only to the author and moderators.
* **Notify:** `CanNotify` = `CanCreateNote` on the anchor; recipients are candidates (subject / assignees of that slot / people on that duty) filtered by their own `CanRead`; notifications and emails never carry annotation text (deep link only); rate limited.
* Overview writers follow D21 (WriteOverviewNotes holders of the desk) — broader than PDR-02's "assigners" for Shifts/Chores/On-Duty shared cells, because the spec names WriteOverviewNotes for Overview (release note).
* Trainees: Cell Notes allowed (note permission is auto-granted — PDR-02/03); Free Text only on their own person-day; never on duty or shift slots (no assign/on-call grant — PDR-14).
* Boundaries (PDR-09: tenant = Project): outside the readable scope → **404** (no existence or count oracle); readable-but-not-writable → 403; across Projects always 404 — enforced by the resolver's Project bound, also for Project-scoped grants.
* Quick Entry "Add day note": assigners → header Free Text editor with the pending text; everyone else → header **Add note** with the pending text (PDR-02).

The same pure functions produce the view-model flags (show pencil / Add Note / per-note actions / `data-anchor-writable`) — **one equivalence test per calendar** walks every (persona × anchor × action) combination and asserts endpoint and view agree (precedent: `UnitTests/ViewComponents/DayNoteDeleteVisibilityTests.cs`).

## 8. Concurrency, history, deletion

* **Free Text save:** no row ∧ `baseVersion=0` → insert v1 (+revision Created); unique-violation race → 409 with the winner. Row ∧ `Version==baseVersion` → update (+1) via EF concurrency check (`DbUpdateConcurrencyException` → 409). `Version≠baseVersion` → 409 with server state. Identical text → `noChange` (no revision; blur must not spam history). Empty text → `Cleared` revision, row kept.
* **Restore** writes a **new** revision (`Restored`, `RestoredFromVersion`); requires `baseVersion`.
* **Cell Notes:** create never conflicts; edit uses `baseVersion`; delete = soft (`DeletedAt`, `DeletionKind`), excluded from counts; moderator delete never alters text (D11, "no silent rewrite"); restore by author only.
* **Conflict UX:** the editor keeps the local text and shows server text + who/when; actions: *Keep mine* (resend with server version), *Use theirs*, *Edit merged* — never discards silently.
* **Own echo:** the server publishes before it answers, so a tab holds events for an anchor while its own save to that anchor is in flight and evaluates them when the save resolves; it remembers the version each of its saves produced and ignores events with a version ≤ that value (events are never filtered by user id, so the same user's other tab still updates). A save queued behind another on the same anchor takes its `baseVersion` from the previous save's response.
* **Draft staging (PDR-05):** a staged Free Text records `BaseVersion` = live version at first staging. Commit = (1) `CommitPreview` lists clashes (live `Version ≠ BaseVersion`; staged note edit/delete whose note changed, was deleted or vanished; note adds never clash); (2) the commit dialog shows both versions per clash with *Keep live* / *Use draft* (vanished note: *Keep live* only); (3) the commit request carries the resolutions and runs inside the existing commit transaction — if a new clash appeared after the preview, the server answers 409 `ANNOTATION_CLASHES` and applies **nothing**, so the dialog asks again. Scheduling cells keep today's per-cell drift → skip policy. Applied changes become ordinary revisions with `ViaDraftSessionId`; the session's staged rows are deleted inside the commit transaction; discard deletes them too. **Switch off:** staging is refused (404) and a commit drops the session's staged rows in the same transaction, reports `annotationsNotPublished`, and never answers 409. Events are sent only after the transaction commits — one per applied anchor, or one `AnnotationsBulkChanged` when a calendar has more than 20 applied changes.

## 9. Front-end structure

| New module (`wwwroot/js/`) | Responsibility | Integrates with (switch-guarded edits) |
|---|---|---|
| `calendar-annotations.js` | config (`AnnotationConfig` emitted by the page), API client (`credentials:'same-origin'`, `X-Requested-With`), anchor helpers, **`CalendarEditGuard`** (registry of open inputs — Free Text editor, note editor, Quick Entry input; defers refreshes only while one is dirty or composing; `navigate(urlOrFn)`; `saveAll()`), per-anchor save queue (base chaining, in-flight event hold), own-echo filter, **patcher** (`GET CellFragment` → patch every matching element; toggle pre-rendered chip indicators), `window.CalendarAnnotations` (`onAnnotationChanged`, `onBulkChanged`) | `calendar-inline-edit.js` `triggerCalendarRefresh`/`_doCalendarRefresh` consult the guard (incl. after the fetch and for the reload fallbacks); `calendar-realtime.js` dispatches the new events to `window.CalendarAnnotations`, picks `pagehide` (switch on) or `beforeunload` (off) for `dispose` at load, and gains `resume()` for `pageshow.persisted` |
| `calendar-modes.js` | segmented control Regular / Quick Entry / Free Text; server preference + local cache; **effective mode** (stored mode limited by device and surface); **activation router** `routeFor(event, cell)` for click, dblclick, tap, Enter, F2, Shift+F2 by `pointerType`; `registerActivation(mode, handler)` | `calendar-quick-entry.js` gains an idempotent, silent `setActive(bool)` synced with `window.quickEntryActive`, reads `canAssign` / note-mode from page config and the `<html data-calendar-modes="on">` flag (skips its `localStorage` while on); `calendar-bottom-sheet.js` asks the router; `calendar-keyboard-nav.js` Enter/F2 and header targets; selector handlers delegated (overflow-sheet clones) |
| `calendar-freetext-editor.js` | portaled editor (textarea, `dir="auto"`), key table below, autosave on click outside, **action interception** (await the whole save queue → close → replay the click on `+`, A trigger, chip ×, marker; links belong to the navigation guard), conflict panel, draft recovery (`sm.annot.draft.v1:{userId}:{AnchorKey}:{tabId}`), `beforeunload` warning, repositioning (scroll, resize, `visualViewport`, `ResizeObserver` on anchor and thead), mobile full-screen variant | page scripts and Quick Entry look up `window.CalendarFreeTextEditor` at call time; every navigation path goes through `CalendarEditGuard.navigate` |
| `calendar-cell-notes.js` | corner marker (top **inline-start**, clear of the `+` at top inline-end), `addNote(anchor, { pendingText })`, pinned side panel (desktop, non-modal `aside`) / full-screen view (narrow), per-note actions from server flags, history, deep link, read-only Team mode with the "Open in Overview" link only when allowed | `Default.cshtml`, `_CalendarRow.cshtml` render markers + counts |
| `calendar-clash-dialog.js` | `window.CalendarClashDialog.choose(clashes)` — per-clash Keep live / Use draft, keyboard accessible, RTL | FeedbackModal styling |
| `calendar-draft-commit.js` | `window.CalendarDraftCommit.commit({ commitUrl, payload })` — flush → CommitPreview → dialog → commit → re-ask on 409 → summary incl. `annotationsNotPublished` | the three inline commit handlers (`Shifts.cshtml:796-838`, `Chores.cshtml:503-525`, `OnCall.cshtml:480-503`) |
| `calendar-assignment-details.js` (EVT-04) | read-only details popover for shift/chore/duty chips (D/E/F) and Legacy Note details for B and C chips (LEG-02/03); A details stay in the restyled day-notes panel (LEG-01) | chip click (not ×) |
| `css/calendar-annotations.css` | all new styles, logical properties, two-line clamp, compact variant, reserved marker strip, past-dimming moved to non-annotation children, explicit marker colors, QE option for fine pointers, dark mode tokens, contrast rules | linked with `asp-append-version` in each calendar page's `@section Styles` (On-Call gets one) — never via `site.css @import` |

Script order (switch on): `calendar-annotations.js` → `calendar-modes.js` → `calendar-freetext-editor.js` → `calendar-cell-notes.js` → `calendar-clash-dialog.js` → `calendar-draft-commit.js` → existing calendar scripts; cross-module calls resolve globals at call time.

DOM contract (server-rendered): `<html data-calendar-modes="on">` when the switch is on; grid root `data-annotation-scope="{ScopeKey}"`, `data-annotation-calendar="{CalendarKey}"`, `data-annotation-tab="{tabId|}"`, `data-annotations-enabled`; anchors add `data-anchor-kind="header|person|slot|duty"`, `data-anchor-target="{TargetId}"`, `data-anchor-writable="true|false"`, `data-annot-v="{version}"`; annotation band `.cal-annot` (server preview + `button.cal-annot__expand` → portaled popover), inherited line `.cal-annot--inherited`, marker `button.cal-notes-marker` (`aria-label` with count), contextual indicator `button.cal-ctx-ind` pre-rendered (hidden when empty) inside chips, `<meta name="sm-build">` and `<meta name="sm-annotations">` in the layout, header controls as `<button>`s with an `aria-hidden` preview. View model additions: `ExcelCalendarTableViewModel.Annotations` (key `(kind, date, target)` → `CellAnnotationView { Preview, HasMore, Version, NoteCount, CanWrite, CanAddNote, Inherited[], Staged? }`) and `AnnotationConfig { ScopeKey, CalendarKey, TabId, Enabled, UserId, Mode, FreeTextModeAvailable, QuickEntryAvailable, CanAssign, LegacyChoreNoteMode, DraftSessionId? }`.

Two levels (PDR-01): each anchor renders its own value (two-line clamp) plus **one compact inherited line** ("All: …" on a tab; "Geo: … · Tacti: …" on All, `(removed tab)` labels, safe tab dots) and an inherited-notes indicator ("from All" / "from tabs (n)") opening those notes read-only. The editor header names its target ("This tab: Geo" / "Whole calendar").

Draft Mode (PDR-05): in an active draft the editor and the notes panel save to `Draft/*`; staged values render for the drafter only with a "draft" marker; live changes to an anchor with a staged change show a "changed live" badge; the commit goes through `CalendarDraftCommit`.

**Regular click / tap per calendar (switch on):**

| Calendar | Regular click (fine pointer) | Regular tap (coarse pointer) | Double-click |
|---|---|---|---|
| Shifts By Shift / By Person | today's behavior (select; Enter / `+` open the sheet) | bottom sheet (today) | — |
| Chores | writer (own row, or AssignChores) → Free Text editor; otherwise **Add note** | same as click (full-screen editor / Add note); `+` opens the sheet | — |
| On-Call | today's behavior | bottom sheet (today) | — |
| Overview | today's behavior; `+` only when the viewer can act | bottom sheet (today); the always-visible pencil opens the editor | Free Text editor (Regular); Quick Entry mode unchanged |
| Team | read-only; today's behavior | today's behavior | — |

Free Text mode click/tap on a writable anchor always opens the editor; on a read-only anchor it shows a hint and Add note. F2 and the pencil open the editor in any mode without changing it.

**Key table (Free Text editor):** Enter = save + next writable anchor down the column (skips read-only, absent and identical mirrored anchors; at the end the editor closes, focus stays); Tab = save + next writable anchor in reading direction, wrapping rows; Shift reverses; Alt+Enter newline (mobile full-screen: Enter = newline, explicit Save/Cancel); Escape discards unsaved changes; F2 edit, Shift+F2 add note; IME composition respected. **Escape targets the top-most layer** (z-order, high → low): modal dialogs → bottom sheet → expand popover → editor → notes aside; an editor reopened after a failed save asks before discarding. Page shortcuts (Alt+Arrow period navigation — `Shifts.cshtml:853-867`, `Chores.cshtml:540-548` — and Ctrl+P) ignore textarea/input targets.

**Z-order (low → high):** grid, sticky thead, pinned notes aside, editor overlay and expand popover, bottom sheet, modal dialogs (FeedbackModal, clash dialog).

Free Text mode availability = the caller has ≥1 writable anchor in this calendar. Quick Entry availability = today's toggle would render and a fine pointer is present.

## 10. Realtime

```csharp
public record CalendarAnnotationChangedEvent(string ScopeKey, string CalendarKey, int? TabId, string AnchorKind /* "header"|"person"|"slot"|"duty" */,
                                             DateOnly Date, int TargetId, string Kind /* "freeText" | "note" */, int Version, string ChangeType);
public record AnnotationsBulkChangedEvent(string CalendarKey, DateOnly From, DateOnly To);   // after large draft commits
```
* Sent to the calendar's existing group (`shifts-{m}-{jt??0}`, `chores-{m}`, `oncall-{a}`, `overview-{c}`). **No text, no author.** Never filtered by tab on the server.
* **Client level filter:** on a tab — calendar-level events (`TabId == null`) and that tab's events; on All — calendar-level events and every tab's events (for the inherited lines). Do not copy `DayNoteChanged`'s tab filter.
* **Client handling:** events for an anchor whose save from this tab is in flight are held until it resolves; own echo (version ≤ last saved by this tab) ignored; open anchor dirty → "changed by someone else" (the save will 409 and show both); otherwise `GET CellFragment` and patch every element showing that anchor (mirrored rows, By Person chip indicators), dropping responses older than `data-annot-v`; an open notes panel for the anchor refreshes; `AnnotationsBulkChanged` → guarded grid refresh.
* Draft staging emits nothing; a draft commit emits per applied anchor (or one bulk event) after the transaction.
* **Hub joins (switch on):** `ValidateGroupAccessAsync` authorizes a join with the same view rules as the calendar (switcher-aware desk + memberships for `overview-`, `ShiftCalendarAccess` for `shifts-`, the Chores rule for `chores-`, Project-bounded areas for `oncall-`) — switched members, Assigners on area-wide Chores and AreaAdmins on sibling molecules receive events; switch off: legacy join rules unchanged (DEF-HUB fixed, not documented as a limitation).
* **Legacy events carry no text** (always on, P0-11): `NoteChanged` and `TextEntryChanged` send `null`.
* **Duty changes (switch on, RD-01):** every duty writer sends a content-free `OnCallChanged` to `oncall-{area}` after its transaction (OD-02).
* Team pages refresh projected Overview annotations on load and on `visibilitychange` (Team has no realtime).

## 11. Structured-event projections
* **Same-molecule badges (D27, D29):** `ShiftCalendarService.GetOverlaysAsync` gains molecule filters (switch on) — chores `MoleculeId == m` (legacy null → chore company's molecule), other-calendar shifts only for shift types owned by `m` or area types of `m`'s area; on-duty kept (area-level, the person is a row of `m`). Badges stay read-only (`IsCommitment` pattern), show the typed chore's title, and open **assignment details** (resolved by type, user, date).
* **Time off (D5, D28):** overlays already use all approved requests of the row's user; `OverviewCalendarBuilder.LoadVacationsAsync` and `LoadChoresAsync` move to `IgnoreQueryFilters()` over the already-authorized row users (switch on), de-duplicated by `LeaveGroupId` → Team for another desk shows the same structured state (DEF-TEAMX). Status filter stays `Approved` (pending / `PendingSecondApproval` never shown — positive and negative tests).
* No synthetic rows are created to display an event or annotation (spec §2.2 reverse link).
* **Team (PDR-04, RD-06):** a desk's Overview Free Text, Cell Notes **and legacy C** are shown read-only to anyone who can open **that desk's Team** (the Team picker authorization), through an authorized cross-desk loader.
* **Personal-data export (PDR-07):** `UserDataExportService` adds the current Overview person-day Free Text and non-deleted Cell Notes **about** the user (fields mirror the OverviewNote section; no author ids, no revisions); Shifts/Chores person-day annotations, notes the user wrote about others, and deleted notes stay excluded; the section appears only when non-empty and ignores the switch (a rollback never hides stored personal data).

## 12. Legacy compatibility (after release — switch ON)

| Legacy | Display | Actions | Writes |
|---|---|---|---|
| A day notes | header chips kept, distinct "legacy" style; panel = Legacy Note details | delete per existing rule | QE "Add day note" → header Free Text editor with pending text for assigners, header **Add note** for everyone else (PDR-02); `QuickAddDayNote` → 400 `LEGACY_WRITE_DISABLED` |
| B text entries | chips/badges kept where they are today, legacy style | delete per existing rule (Legacy details on every view) | Chores Regular click → Chores Free Text or Add note; `QuickAddTextEntry` → 400; subject notifications for **existing** behavior unchanged (no new B created) |
| C overview notes | always visible (P0-04, always on), legacy style, also in Team for desks the viewer can open on Team (RD-06) | Legacy details: edit/delete by WriteOverviewNotes holders of the active desk (unchanged rights) via a handler that **requires an existing note**; "last updated", never claimed authorship | Overview double-click → Overview Free Text; creating a new C → 400 |
| D/E/F | unchanged surfaces + new read-only assignment details | none new | unchanged (REST/import/templates keep working; E never reaches CSS — P0-01) |
| G/H | unchanged | unchanged | unchanged |

Old browser tabs left open across the deploy: the old A client shows the 400 message ("reload the page"); old B and C clients show their generic error; nothing is written (release note: reload open tabs). From this release on, an in-place refresh that sees a new build prompts a reload.

## 13. Release (one go), switch, rollback
* **One cutover for every desk** (user decision 2026-10-15): no pilot desk and no per-calendar enablement. Development happens on the feature branch; nothing is merged to `dev`/`release` until the full acceptance matrix passes on the whole feature.
* **Switch:** one flag, `FF_CALENDAR_ANNOTATIONS`, read **globally** by `IAnnotationFeature` (user/desk overrides ignored). Seeded with `FDisabled(...)` during development; QA-03 changes the entry to the existing `F(...)` helper, so a production database — where the row does not exist yet — gets the redesign for everyone on the release's first start (seeding only inserts missing rows). A flip on the Owner page takes effect at once in that process and within ≤ 5 minutes in any other worker (production runs one in-process worker — verified in QA-03).
* **Switch coverage (RD-02):** always on — P0-01 (on-duty notes and tab colors never in CSS), P0-02, P0-03, P0-04, P0-07, P0-08, P0-09 (incl. Draft Mode commit authorization and stamping), P0-11 (no note text in legacy events or the C audit), and the existing JS translation gaps fixed in P0-10 (RD-09). Everything else is behind the switch (LEG-05's export section is the documented exception: invisible until annotations exist, then independent of the switch). With the switch off the app matches the golden baseline **minus the always-on delta** (`compare_baseline.py`).
* **Migrations:** three, startup-applied, in this order — `ApiKeyOwnerHashOnly` (rebuilds `ApiKeys`, irreversible plaintext nulling — approved), `ApiKeyVacuum` (VACUUM + WAL checkpoint only, safe to re-run) and `AddCalendarAnnotations` (new tables only).
* **VACUUM at the first start:** the VACUUM-only migration `ApiKeyVacuum` runs `VACUUM` and a WAL checkpoint outside a transaction right after the plaintext is nulled, so every environment (rehearsal, staging, production) is compacted by the release itself — no tool is needed on site (RD-05); the rehearsal times it.
* **Release rehearsal (QA-03)** on **full synthetic data generated here** (RD-07): data generated on a stopped copy → flag row absent → off-server backup (Owner → Backup) → first start in **Production** mode timed against the 120 s IIS limit (incl. the `ApiKeyVacuum` VACUUM) → interrupted-VACUUM drill → full acceptance matrix with every calendar on → performance thresholds → switch-off rollback drill (dirty editor, staged drafts, old tabs) → restore drill → redeploy-rollback drill → switch on. **Only after it passes perfectly**, the manual on-site staging checklist (two browsers, SignalR transport, startup log, switch off/on, warm cache, old tab).
* **Rollback:** the switch owner turns `FF_CALENDAR_ANNOTATIONS` off → legacy UI and writes return for everyone at once (except the always-on fixes), annotations stay stored and hidden, staged draft annotations are dropped with a report at commit; redeploying the previous package is a **last resort** — it starts on the migrated database but reopens the always-on security fixes (rehearsed in QA-03); no down-migration without explicit approval (it would drop user text). This satisfies spec §7.10 (reversible rollout).
* **Backups:** the app's own `Backups/app.db.pre-migration-*` copy (2 kept, no WAL) is not a release backup — QA-03 takes an online backup off the server; plaintext API keys in **older** backups are an accepted residual (RD-05, release note).
* **Static assets:** new files linked with `asp-append-version`; CSS only in directly linked versioned files or page `@section Styles` (never in `@import`ed files); verify served literals after deploy; warm-cache check in QA-03.
* **Release packaging:** `FinalProductPublish` regenerated by the release owner (`scripts/Update-FinalProductPublish.ps1`), never edited by hand.

## 14. Performance budget
Measured by `perf_check` (P0-06) on the `dense` and `rehearsal` synthetic profiles (sizes documented in P0-06), two-week grids, every calendar, against the `e02fd55` build run on a copy of the **same post-migration file** (the old build ignores the new tables); every metric = 30 requests after 5 warm-ups, p95 = nearest rank (29th of 30), medians over the same 30: **(a) feature overhead** — switch on, zero annotation rows: HTML size growth ≤ 10 % and median server time to first byte growth ≤ 15 %; **(b) annotated grids** — `dense` and `rehearsal` after the `post` stage: annotation markup ≤ 250 bytes per annotated anchor, **excluding the annotation text itself** (HTML growth minus the UTF-8 bytes of the rendered previews and inherited lines, divided by the number of annotated anchors), and median server time to first byte growth ≤ 25 %; **`GET Range` (2 weeks) ≤ 200 ms p95**; **`GET CellFragment` ≤ 100 ms p95 and ≤ 5 KB**; annotation queries per grid render = 2. Budget decided by the user (RD-12, 2026-10-16) — the text a user writes is not counted as overhead; changing the budget needs the user's approval. One accepted deviation from (b): §16 #7 (writer cell with Free Text and a note marker, 313 B). Live: an annotation change costs one `GET CellFragment` per viewer instead of a ~1 MB grid swap.

## 15. Accessibility, RTL, i18n
`textarea` with `aria-label` "Free text — {row label}, {date}"; markers `aria-label` "{n} notes"; cell and marker names include date + row + entry type; header annotation controls are focusable buttons (header previews `aria-hidden`); desktop panel = non-modal `aside` with focus management; mobile = modal dialog; live region for save/conflict status; keyboard F2 edit, Shift+F2 add note (Excel conventions), Alt+Enter newline; Tab follows reading direction in RTL (PDR-16); axe per-view baseline at `e02fd55` with no new violations, including past and today columns; all strings in `SharedResources.resx` + `.he-IL.resx` and, for JS, in `Pages/Shared/_LocalizationScript.cshtml` (enforced by the P0-10 allowlist test; Hebrew E2E runs assert no English fallback); native-speaker review in QA-03.

> **PDR-16 (decided 2026-10-15):** Tab = next cell in reading direction (leftwards in RTL), Shift+Tab = previous — spec §3's "move right" is read as "move to the next cell".

## 16. Deliberate deviations from the product spec (user decisions)

| # | Spec | Decision | Decision ref |
|---|---|---|---|
| 1 | §5: Cell Notes need "the same cell-specific permission as Free Text creation" | Cell Notes on shared cells and on other people's person-days are open to every viewer with note permission; Free Text keeps the spec rule | PDR-02, PDR-03 |
| 2 | §1/§2: one annotation scope per Shifts calendar (molecule × job type) | Two levels: calendar level ("All") + one level per tab, each shown read-only on the other | PDR-01 |
| 3 | §7.9: preserve Draft Mode; live refresh must not invalidate drafts | Annotations are **staged** with drafts and published on commit, with an explicit clash dialog (the draft commit gains an annotation pass — approved exception) | PDR-05 |
| 4 | AC 10: Team shows "authorized" Overview annotations | Authorized = can open that desk's Team (Team picker scope) | PDR-04 |
| 5 | §6/§7 "do not silently change contracts" | Personal-data export adds Overview person-day annotations (explicit contract change) | PDR-07 |
| 6 | §4: preserve legacy visibility | Legacy C of another desk becomes visible (read-only) on that desk's Team to anyone who can open it — same rule as new annotations | RD-06 |
| 7 | §14 / RD-12 budget (b): annotation markup ≤ 250 bytes per annotated anchor, text excluded | **Accepted deviation (owner, 2026-12-12, C25 / R114 — "Accept 313 B"; recorded 2026-12-14, QA-03a):** a *writer's* cell that carries both a Free Text and a note marker costs **313 B** of markup. Measured at UI-02 phase B: reader 149 / 229 B, writer text-only 233 B (both within budget), zero-annotation overhead +3.9 % (within budget (a)). The combination is the rarest one, readers are under budget and markup is not user text; the alternative (a fix round trimming attributes, with risk to the UI-03 hooks) was declined. The other RD-12 limits are unchanged and still checked by the rehearsal (`perf_check`) | RD-12, C25, R114 |

Confirmed as the plan's defaults (no deviation): PDR-06 (both "After" kinds rendered as today), PDR-08 (limits), PDR-09 (tenant = Project), PDR-10 (per calendar and per tab), PDR-11 (moderators), PDR-12 (person-day cascade on hard delete, kept on desk move, removed-tab annotations kept and shown read-only on All), PDR-13 (server-side mode per user × calendar), PDR-14 (on-call editors of the area), PDR-15 (history audience), PDR-16 (reading direction). Overview Free Text writers follow spec D21 (WriteOverviewNotes) — not a deviation.
