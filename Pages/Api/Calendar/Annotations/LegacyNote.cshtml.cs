using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.ViewComponents;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// LEG-01: <c>GET /Api/Calendar/Annotations/LegacyNote?type=A|B|C&amp;id=&amp;scope=</c> — the details of ONE note of the
/// legacy systems and what the caller may do with it. One endpoint for all three legacy kinds, so the UI of LEG-01/02/03
/// asks the same question the same way:
/// <list type="bullet">
/// <item><b>A</b> — a day note (<c>CalendarDayNote</c>, the date-header chips). Built here (LEG-01).</item>
/// <item><b>B</b> — a person note (a <c>CalendarTextEntry</c> of the QuickEntry kind: the grey text chips and the 📝 badges
/// of every calendar). Built here (LEG-03).</item>
/// <item><b>C</b> — the overview note (a <c>CalendarTextEntry</c> of the OverviewNote kind: the text of an Overview cell, the 📋 chip
/// and badge of the other calendars). Built here (LEG-02).</item>
/// </list>
///
/// <para><b>The order of the checks</b> (05 §6), which is also what keeps the endpoint free of an existence oracle (the
/// row-id invariant): switch off → 404 for everything, a malformed request included (<see cref="AnnotationEndpointModel.BeginAsync"/>);
/// no user in the principal → 401 (the user is NEVER read from the query); the request's own shape — the scope's
/// spelling (<c>INVALID_SCOPE</c>), <c>type</c> exactly one of A|B|C and <c>id</c> a positive ASCII integer
/// (<c>INVALID_REQUEST</c>) → 400, none of which looks at stored data; then the per-type branch, which loads the row,
/// derives from the ROW whether the given scope displays it, and asks the Project-bounded
/// <see cref="ICalendarScopeResolver"/> whether the caller may view that scope. An unknown id, a note of another
/// calendar, molecule or Project, a scope that cannot show it and "not yours" are ONE answer — 404, never 403.</para>
///
/// <para><b>Adding a type</b> = one <see cref="LegacyNoteType"/> case in <see cref="DispatchAsync"/> + one private method
/// that follows the same steps (load the row; the given scope must display it; the resolver must say CanView; build
/// the JSON from the row and the caller's rights) + its tests. Everything before the dispatch is shared and must not be
/// copied.</para>
///
/// <para><b>Day notes (A)</b>, owner decision C6: they are MOLECULE-scoped (no desk-level filter) and
/// <c>JobTypeId IS NULL</c> is the Tech calendar, not "unkeyed" — see <see cref="LegacyDayNoteScope"/>. The only action
/// offered is delete, by exactly the rule <c>DeleteDayNote</c> enforces
/// (<see cref="ExcelCalendarTableViewModel.CanDeleteDayNote(bool, bool, int, int?)"/>: the note permission and (the author or an
/// assigner of that calendar)); legacy day notes are never edited (<c>canEdit</c> is always false).</para>
///
/// <para><b>Person notes (B)</b>, LEG-03: the read rule is that the note's SUBJECT (the row's user) is a row of the given
/// scope on the note's date (<see cref="LegacyTextEntryScope"/>: the By Person roster or a live assignment of the day for
/// Shifts, the roster for Chores and Overview, a duty of the day for On-Call) and the resolver says the caller can view
/// that scope. The delete offered is exactly <c>DeleteTextEntry</c>'s rule (<see cref="LegacyTextEntryRemovability"/>, the
/// one copy every calendar's × uses; the viewer's own desk is irrelevant to it, the ROW USER's desk decides), and the
/// response adds who the note is about (<c>subject</c>). The author is named even when deactivated; one who no longer
/// exists gets the localized placeholder and <c>authorDeleted</c>. <c>createdAt</c> is the stored UTC value as it is, with
/// no offset (like A). Legacy person notes (B) are never edited here (<c>canEdit</c> is always false); the overview note (C) is, see below.</para>
///
/// <para><b>Overview notes (C)</b>, LEG-02: the read rule is that the note's DESK (the one it is stamped with) is the caller's active
/// desk or a desk Team projects read-only, that Team lists the subject (SEC-1) and that the calendar the click came from shows the
/// subject's day (<see cref="LegacyTextEntryScope.IsSubjectDisplayedInAsync"/>). The details are the text, the person, when it was
/// last updated and who first created it, labelled as the creator: any holder of the note right may overwrite a colleague's note
/// and nothing records the last editor, so no writer is ever named (<c>editorRecorded</c> says so). <c>canEdit</c>/<c>canDelete</c>
/// are offered on the Overview of the note's own desk to a holder of <c>WriteOverviewNotes</c> and are enforced by the Overview's
/// <c>SaveLegacyNote</c> handler, never here.</para>
///
/// <para>The response is one caller's view of private data: <c>Cache-Control: no-store</c>. Every text field is the stored
/// string, JSON-encoded and nothing more: the client renders it as text, never as markup. Covered by
/// ApiAuthenticationMiddleware's "/Api/Calendar" internal-web-UI prefix, so no separate whitelist entry is needed. Nothing
/// here writes: no row, no audit entry, no event. Type A reads its (company-filtered) table only through the day-note
/// service's own SECURITY-AUDITED reads. Type B (LEG-03) has the audited reads of its own, each with its SECURITY-AUDITED
/// comment where it is made: the note's two display names here, the subject's desk and live shift assignments in
/// <see cref="LegacyTextEntryScope"/>, and the row users' desks in <see cref="LegacyTextEntryRemovability"/>.</para>
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
public class LegacyNoteModel : AnnotationEndpointModel
{
    private readonly ICalendarDayNoteService _dayNotes;
    private readonly IGrantService _grants;
    private readonly ICalendarTextEntryService _textEntries;

    public LegacyNoteModel(AnnotationEndpointServices services, ICalendarDayNoteService dayNotes, IGrantService grants,
        ICalendarTextEntryService textEntries)
        : base(services)
    {
        _dayNotes = dayNotes ?? throw new ArgumentNullException(nameof(dayNotes));
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
        _textEntries = textEntries ?? throw new ArgumentNullException(nameof(textEntries));
    }

    /// <summary>The legacy note kinds the endpoint knows by name; a kind with no branch yet answers 404.</summary>
    private enum LegacyNoteType
    {
        /// <summary>The day note (date-header chip): LEG-01.</summary>
        A,
        /// <summary>The person note (a text entry): LEG-03.</summary>
        B,
        /// <summary>The overview note: LEG-02.</summary>
        C
    }

    /// <summary><c>type</c> = A | B | C, <c>id</c> = the legacy row's id (positive, ASCII digits), <c>scope</c> = the
    /// calendar level the chip is drawn on, e.g. <c>shifts:1:2</c>, <c>shifts:1:2:tab3</c>, <c>shifts:6:tech</c>.</summary>
    public async Task<IActionResult> OnGetAsync()
    {
        // Steps 1 and 2: the switch (404) and the caller (401).
        var (error, userId) = await BeginAsync();
        if (error is not null)
            return error;

        // Step 3: the request's own shape — nothing here looks at stored data.
        if (!CalendarRef.TryParse(Query("scope"), out var given))
            return BadRequestError("INVALID_SCOPE", "scope must be the scope key of a calendar.");
        if (!TryParseType(Query("type"), out var type))
            return BadRequestError("INVALID_REQUEST", "type must be \"A\", \"B\" or \"C\".");
        if (QueryInt("id") is not int id || id <= 0)
            return BadRequestError("INVALID_REQUEST", "id must be a positive integer.");

        // Step 4 and on: the per-type branch.
        return await DispatchAsync(type, id, given, userId);
    }

    // Exactly "A" | "B" | "C": no other case, no whitespace, no number.
    private static bool TryParseType(string? value, out LegacyNoteType type)
    {
        switch (value)
        {
            case "A": type = LegacyNoteType.A; return true;
            case "B": type = LegacyNoteType.B; return true;
            case "C": type = LegacyNoteType.C; return true;
            default: type = default; return false;
        }
    }

    /// <summary>The ONE place a legacy kind is wired; a kind without a branch is a 404, the same answer as "no such note".</summary>
    private async Task<IActionResult> DispatchAsync(LegacyNoteType type, int id, CalendarRef given, int userId) =>
        type switch
        {
            LegacyNoteType.A => await DayNoteAsync(id, given, userId),
            LegacyNoteType.B => await TextEntryAsync(id, given, userId),
            LegacyNoteType.C => await OverviewNoteAsync(id, given, userId),
            _ => NotFound()
        };

    // ---- C: overview notes (LEG-02) ------------------------------------------------------------------------------------------

    private async Task<IActionResult> OverviewNoteAsync(int id, CalendarRef given, int userId)
    {
        // The row first. A note of any other kind (a person note, B) is not a C: the same 404 as no such row.
        var row = await _textEntries.GetByIdAsync(id);
        if (row is null || row.EntryType != CalendarTextEntryType.OverviewNote || row.CompanyId <= 0)
            return NotFound();

        // Whose note it is, is a fact of the ROW: the desk it is stamped with. The caller must be able to open that desk's
        // Overview — their ACTIVE desk, or a desk Team projects read-only (RD-06) — and Team lists only some of a desk's people
        // (SEC-1): a person it hides is as unknown as an unknown id, before any name or text is read. The resolver is the
        // Project-bounded one, so another molecule's or Project's desk is a 404, never a 403, and so is every refusal below: the
        // order of the checks is not observable in the answer.
        var desk = CalendarRef.Overview(row.CompanyId);
        var deskContext = await Services.Resolver.ResolveAsync(desk.ScopeKey, userId);
        if (!deskContext.CanView)
            return NotFound();
        if (await Services.TeamRoster.HidesPersonAsync(deskContext, desk, row.UserId))
            return NotFound();

        // The calendar the click came from must be viewable too and must DISPLAY the subject's day (a By Person row, a By Shift or
        // On-Call badge of the people in a cell, an Overview row). On an Overview grid the grid's own desk must be the note's.
        var context = given.ScopeKey == desk.ScopeKey ? deskContext : await Services.Resolver.ResolveAsync(given.ScopeKey, userId);
        if (!context.CanView)
            return NotFound();
        if (given.Kind == AnnotationCalendarKind.Overview && given.DeskCompanyId != row.CompanyId)
            return NotFound();
        if (!await LegacyTextEntryScope.IsSubjectDisplayedInAsync(Services.Db, Services.Validator, row, given))
            return NotFound();

        // Who the note is about and who first wrote it. The Overview lists deactivated people and a note's creator may be of any
        // desk of the Project, so the request desk's filter must not hide a name; only the two names the note itself names are read.
        // SECURITY-AUDITED: SAFE — (Id, DisplayName) of the two users this already-authorized note names, nothing else.
        var names = await Services.Db.Users
            .IgnoreQueryFilters()
            .Where(u => u.Id == row.UserId || u.Id == row.CreatedByUserId)
            .Select(u => new { u.Id, u.DisplayName })
            .ToListAsync();
        var subjectName = names.FirstOrDefault(u => u.Id == row.UserId)?.DisplayName ?? string.Empty;
        var creator = names.FirstOrDefault(u => u.Id == row.CreatedByUserId);
        var creatorDeleted = creator is null;

        // The edit and the delete the Overview's own modal offers — SaveLegacyNote enforces the same rule: the note right
        // (WriteOverviewNotes) on the note's own desk when it is the caller's active desk (the Overview itself, never a Team
        // projection of it). Only an Overview grid offers them (the modal is the Overview page's); a calendar that merely
        // shows the note, and the Team page's grid (surface=team: exactly one value), are read-only.
        var canEdit = false;
        if (Query("surface") != "team"
            && given.Kind == AnnotationCalendarKind.Overview
            && given.DeskCompanyId == row.CompanyId
            && context.ReadOnlyReason is null)
        {
            canEdit = await _grants.HasGrantAsync(userId, "WriteOverviewNotes");
        }

        // DEF-COVR: nobody records who LAST edited an overview note (an edit keeps the creator and stamps UpdatedAt). So the
        // response never names a writer: it says when the note was last updated, who first created it (labelled as the
        // creator) and, once it has been edited, that the editor is not recorded.
        var edited = row.UpdatedAt is not null;
        Response.Headers.CacheControl = "no-store";
        return Json(new
        {
            type = "C",
            id = row.Id,
            scope = given.ScopeKey,
            date = row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            text = row.Text,
            subject = new { id = row.UserId, name = subjectName },
            lastUpdatedAt = row.UpdatedAt ?? row.CreatedAt,
            edited,
            editorRecorded = !edited,
            creator = new
            {
                name = creatorDeleted ? Services.Localizer[CalendarDayNoteService.UnknownAuthorKey].Value : creator!.DisplayName,
                deleted = creatorDeleted
            },
            actions = new { canEdit, canDelete = canEdit }
        });
    }

    // ---- A: day notes (LEG-01) -------------------------------------------------------------------------------------------

    private async Task<IActionResult> DayNoteAsync(int id, CalendarRef given, int userId)
    {
        // The row first: what calendar it belongs to is a fact of the ROW (row-id invariant), never of the query.
        var row = await _dayNotes.GetByIdAsync(id);
        if (row is null || !LegacyDayNoteScope.IsDisplayedIn(row, given))
            return NotFound();

        // Not viewable (nonexistent level, another molecule's calendar, another Project): one 404, before any detail.
        var context = await Services.Resolver.ResolveAsync(given.ScopeKey, userId);
        if (!context.CanView)
            return NotFound();

        // What the calendar itself shows: the author's name and the tab, from the service that draws the chips. A row the
        // service does not list for this level is not displayed there — fail closed.
        var shown = (await _dayNotes.GetDayNotesForCalendarAsync(LegacyDayNoteScope.ServiceScope(given), row.Date, row.Date))
            .GetValueOrDefault(row.Date)?.FirstOrDefault(n => n.Id == row.Id);
        if (shown is null)
        {
            Services.Logger.LogWarning(
                "LegacyNote A {NoteId}: displayed by the scope rule but not listed by the day-note service for {Scope}",
                row.Id, given.ScopeKey);
            return NotFound();
        }

        // The delete the day-notes panel would offer — and DeleteDayNote would allow: the note permission, and (the author
        // or an assigner of exactly this calendar). The calendar is already known to be viewable (the resolver above).
        var canWriteNote = await _grants.HasCalendarNotePermissionAsync(userId);
        var isReadOnly = !await _grants.HasGrantWithScopeAsync(userId, "AssignShifts",
            moleculeId: row.MoleculeId, jobTypeId: row.JobTypeId);
        var canDelete = ExcelCalendarTableViewModel.CanDeleteDayNote(canWriteNote, isReadOnly, userId, row.CreatedByUserId);

        var authorDeleted = shown.AuthorName == CalendarDayNoteService.UnknownAuthorKey;
        Response.Headers.CacheControl = "no-store";
        return Json(new
        {
            type = "A",
            id = row.Id,
            scope = given.ScopeKey,
            date = row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            text = row.Text,
            authorName = authorDeleted ? Services.Localizer[CalendarDayNoteService.UnknownAuthorKey].Value : shown.AuthorName,
            authorDeleted,
            createdAt = row.CreatedAt,
            tab = shown.TabId is int tabId
                ? new { id = tabId, name = TabName(shown.TabNameEn, shown.TabNameHe), active = shown.TabIsActive }
                : null,
            actions = new { canDelete, canEdit = false }
        });
    }

    // ---- B: person notes (LEG-03) ----------------------------------------------------------------------------------------

    private async Task<IActionResult> TextEntryAsync(int id, CalendarRef given, int userId)
    {
        // The row first: its subject and day decide whether the given calendar displays it (row-id invariant). An overview
        // note (type C) is never a person note.
        var row = await _textEntries.GetByIdAsync(id);
        if (row is null)
            return NotFound();

        // Not viewable (nonexistent level, another molecule's calendar, another Project): one 404, before any detail.
        var context = await Services.Resolver.ResolveAsync(given.ScopeKey, userId);
        if (!context.CanView)
            return NotFound();

        // SEC-1: a Team projection shows what the Team page lists. The Overview roster also holds inactive people and people
        // without a job type, and this endpoint would name them and return their note: one 404, before the display rule (whose
        // validator work differs for such a member), a name or a text is read. Every refusal here is the same 404, so the order
        // of the three checks is not observable in the answer.
        if (await Services.TeamRoster.HidesPersonAsync(context, given, row.UserId))
            return NotFound();

        if (!await LegacyTextEntryScope.IsDisplayedInAsync(Services.Db, Services.Validator, row, given))
            return NotFound();

        // Who the note is about and who wrote it. The calendar spans desks and shows deactivated people (Overview's
        // "inactive" filter), and an author may be of any desk of the Project, so the request desk's filter must not hide a
        // name; only display names of the two people the note itself names are read.
        // SECURITY-AUDITED: SAFE — (Id, DisplayName) of the two users this already-authorized note names, nothing else.
        var names = await Services.Db.Users
            .IgnoreQueryFilters()
            .Where(u => u.Id == row.UserId || u.Id == row.CreatedByUserId)
            .Select(u => new { u.Id, u.DisplayName })
            .ToListAsync();
        var subjectName = names.FirstOrDefault(u => u.Id == row.UserId)?.DisplayName ?? string.Empty;
        var author = names.FirstOrDefault(u => u.Id == row.CreatedByUserId);
        var authorDeleted = author is null;

        // The delete the × would offer — and DeleteTextEntry would allow (the one shared copy of its rule). The author
        // comes with the row; the row user's own desk decides the assign tier, whichever desk the viewer is on.
        var companies = await LegacyTextEntryRemovability.LoadRowCompaniesAsync(Services.Db, new[] { row.UserId });
        var canDelete = (await LegacyTextEntryRemovability.ComputeAsync(_grants, _textEntries, userId,
            new[] { new LegacyTextEntryFact(row.Id, row.UserId, row.CreatedByUserId) }, companies))[0];

        Response.Headers.CacheControl = "no-store";
        return Json(new
        {
            type = "B",
            id = row.Id,
            scope = given.ScopeKey,
            date = row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            text = row.Text,
            authorName = authorDeleted ? Services.Localizer[CalendarDayNoteService.UnknownAuthorKey].Value : author!.DisplayName,
            authorDeleted,
            createdAt = row.CreatedAt,
            subject = new { id = row.UserId, name = subjectName },
            actions = new { canDelete, canEdit = false }
        });
    }
}
