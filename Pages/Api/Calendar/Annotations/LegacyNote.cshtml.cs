using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
/// <item><b>B</b> — a chore/cell text entry. LEG-03 adds its branch; until then it answers 404.</item>
/// <item><b>C</b> — the overview cell note (<c>OnCallEntry</c> note). LEG-02 adds its branch; until then it answers 404.</item>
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
/// <para>The response is one caller's view of private data: <c>Cache-Control: no-store</c>. Every text field is the stored
/// string, JSON-encoded and nothing more: the client renders it as text, never as markup. Covered by
/// ApiAuthenticationMiddleware's "/Api/Calendar" internal-web-UI prefix, so no separate whitelist entry is needed. Nothing
/// here writes: no row, no audit entry, no event. No new <c>IgnoreQueryFilters()</c> either — the day-note service's own
/// SECURITY-AUDITED reads are the only access to the (company-filtered) table.</para>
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
        /// <summary>The chore/cell text entry: LEG-03.</summary>
        B,
        /// <summary>The overview cell note: LEG-02.</summary>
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

    /// <summary>The ONE place a legacy kind is wired. LEG-03 adds <c>LegacyNoteType.B =&gt; await TextEntryAsync(...)</c>,
    /// LEG-02 adds <c>LegacyNoteType.C =&gt; await OverviewNoteAsync(...)</c>; a kind without a branch is a 404, the same
    /// answer as "no such note".</summary>
    private async Task<IActionResult> DispatchAsync(LegacyNoteType type, int id, CalendarRef given, int userId) =>
        type switch
        {
            LegacyNoteType.A => await DayNoteAsync(id, given, userId),
            _ => NotFound()
        };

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
}
