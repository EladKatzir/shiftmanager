using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Hubs;
using ShiftManager.Services;
using ShiftManager.ViewComponents;
using System.Security.Claims;

namespace ShiftManager.Pages.Calendar;

/// <summary>
/// Excel-style Overview Calendar page - View-only aggregation of all user data.
/// Company-scoped: shows users in current company as rows, days as columns.
/// Each cell shows aggregated status (vacations, shifts, chores, on-duty) plus notes.
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires [Authorize];
// users filtered by CompanyId; note save validates user is in same company
[Authorize]
public class OverviewModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly ICalendarTextEntryService _textEntryService;
    private readonly IGrantService _grantService;
    private readonly ICompanyContext _companyContext;
    private readonly IStringLocalizer<SharedResources> _localizer;
    private readonly ICompanyLocalizationService _companyLocalizationService;
    private readonly ITenantResolver _tenantResolver;
    private readonly IAuditLogService _auditLogService;
    private readonly ICalendarNotificationService _notificationService;
    private readonly IOverviewCalendarBuilder _calendarBuilder;
    private readonly ILogger<OverviewModel> _logger;
    private readonly ShiftManager.Services.Annotations.IAnnotationFeature? _annotationFeature;
    private readonly ShiftManager.Services.Annotations.ICalendarScopeResolver? _scopeResolver;
    private readonly ShiftManager.Services.Annotations.ITeamProjectionRoster? _teamRoster;

    public OverviewModel(
        AppDbContext db,
        ICalendarTextEntryService textEntryService,
        IGrantService grantService,
        ICompanyContext companyContext,
        IStringLocalizer<SharedResources> localizer,
        ICompanyLocalizationService companyLocalizationService,
        ITenantResolver tenantResolver,
        IAuditLogService auditLogService,
        ICalendarNotificationService notificationService,
        IOverviewCalendarBuilder calendarBuilder,
        ILogger<OverviewModel> logger,
        ShiftManager.Services.Annotations.IAnnotationFeature? annotationFeature = null,
        ShiftManager.Services.Annotations.ICalendarScopeResolver? scopeResolver = null,
        ShiftManager.Services.Annotations.ITeamProjectionRoster? teamRoster = null)
    {
        _db = db;
        _textEntryService = textEntryService;
        _grantService = grantService;
        _companyContext = companyContext;
        _localizer = localizer;
        _companyLocalizationService = companyLocalizationService;
        _tenantResolver = tenantResolver;
        _auditLogService = auditLogService;
        _notificationService = notificationService;
        _calendarBuilder = calendarBuilder;
        _logger = logger;
        _annotationFeature = annotationFeature;
        _scopeResolver = scopeResolver;
        _teamRoster = teamRoster;
    }

    // Query parameters
    [BindProperty(SupportsGet = true)]
    public string? Start { get; set; }

    [BindProperty(SupportsGet = true)]
    public string ViewMode { get; set; } = "week"; // week, 2weeks, month

    /// <summary>
    /// "Next 7 days" (<c>ViewMode=next7</c>) is anchored to today: Start is ignored and the previous / next links both lead to
    /// the page that is already shown. The template must not mark those links as period navigation (<c>data-cal-nav</c>), or the
    /// keyboard script follows them: the same page reloads and the focus jumps to the first day (OV02f).
    /// </summary>
    public bool PeriodNavigationInert => ViewMode == "next7";

    [BindProperty(SupportsGet = true)]
    public string? UsersFilter { get; set; } // all, active, inactive, or specific group

    [BindProperty(SupportsGet = true)]
    public bool JustMine { get; set; }

    // Page properties
    public ExcelCalendarTableViewModel CalendarData { get; set; } = new();
    public bool CanEditNotes { get; set; }
    public bool CanEnterTimeOff { get; set; }
    public List<AppUser> Users { get; set; } = new();
    public int CurrentUserId { get; set; }
    public int CompanyId { get; set; }
    public string CompanyName { get; set; } = string.Empty;

    // Navigation
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string PreviousStart { get; set; } = string.Empty;
    public string NextStart { get; set; } = string.Empty;

    public async Task<IActionResult> OnGetAsync()
    {
        // Get current user ID
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            _logger.LogError("Invalid or missing NameIdentifier claim");
            return RedirectToPage("/Error");
        }
        CurrentUserId = currentUserId;

        // Honor the active-company switcher (member_selected_company cookie) for multi-company
        // users — the same source the Shifts calendar uses via _tenantResolver. _companyContext.CompanyId
        // only reads the login-time claim, which pinned Overview to the user's primary company and made
        // the context switcher appear to do nothing here.
        var companyId = _tenantResolver.GetCurrentTenantId();
        if (companyId <= 0)
        {
            _logger.LogWarning("User {UserId} has no company context", currentUserId);
            return RedirectToPage("/Error");
        }
        CompanyId = companyId;

        // Load company details
        var company = await _db.Companies
            .FirstOrDefaultAsync(c => c.Id == companyId);

        if (company == null)
        {
            _logger.LogWarning("Company {CompanyId} not found", companyId);
            return RedirectToPage("/Error");
        }
        CompanyName = company.LocalizedName;

        // Calculate date range
        CalculateDateRange();

        // Check note editing permission
        CanEditNotes = await _grantService.HasGrantAsync(currentUserId, "WriteOverviewNotes");
        CanEnterTimeOff = await _grantService.HasCalendarAssignPermissionForCompanyAsync(currentUserId, CompanyId);

        // Load users in this company
        await LoadUsersAsync();

        // Build calendar data (shared builder — Task #9.2 — also used by /Calendar/Team)
        CalendarData = await _calendarBuilder.BuildAsync(CompanyId, Users, StartDate, EndDate, ViewMode, CanEditNotes, CanEnterTimeOff);

        // P0-04: the note editor reads a cell's stored note from data-legacy-overview-note. Only Overview opts in
        // (Team shares the builder and the partial but has no editor), so the flag is set here, not in the builder,
        // and only when the editor exists: Overview.cshtml renders the modal and its script under CanEditNotes.
        CalendarData.RenderNoteAttribute = CanEditNotes;

        _logger.LogInformation(
            "Overview calendar loaded for User {UserId}, Company {CompanyId}, ViewMode {ViewMode}",
            currentUserId, CompanyId, ViewMode);

        return Page();
    }

    private void CalculateDateRange()
    {
        // Parse start date or default to start of current week
        var today = DateOnly.FromDateTime(DateTime.Today);

        // "Next 7 days" is anchored to TODAY (today..today+6), ignoring Start; nav is inert.
        if (PeriodNavigationInert)
        {
            StartDate = today;
            EndDate = today.AddDays(6);
            PreviousStart = today.ToString("yyyy-MM-dd");
            NextStart = today.ToString("yyyy-MM-dd");
            return;
        }

        if (!string.IsNullOrEmpty(Start) && DateOnly.TryParse(Start, out var parsedDate))
        {
            StartDate = parsedDate;
        }
        else
        {
            // Default to Sunday of current week
            StartDate = GetStartOfWeek(today);
        }

        // Calculate end date based on view mode
        EndDate = ViewMode switch
        {
            "2weeks" => StartDate.AddDays(13),
            "month" => StartDate.AddDays(DateTime.DaysInMonth(StartDate.Year, StartDate.Month) - 1),
            _ => StartDate.AddDays(6) // week
        };

        // Calculate navigation dates
        var daysToMove = ViewMode switch
        {
            "2weeks" => 14,
            "month" => DateTime.DaysInMonth(StartDate.Year, StartDate.Month),
            _ => 7
        };

        PreviousStart = StartDate.AddDays(-daysToMove).ToString("yyyy-MM-dd");
        NextStart = StartDate.AddDays(daysToMove).ToString("yyyy-MM-dd");
    }

    private static DateOnly GetStartOfWeek(DateOnly date)
    {
        int daysFromSunday = (int)date.DayOfWeek;
        return date.AddDays(-daysFromSunday);
    }

    internal async Task LoadUsersAsync()
    {
        // The desk's Standard accounts (Mil + GroupUser excluded) — shared with the annotation anchor validator
        // (CalendarRosterQueries.UsersForOverview).
        var query = CalendarRosterQueries.UsersForOverview(_db.Users.IgnoreQueryFilters(), CompanyId);

        // Apply user filter
        query = UsersFilter switch
        {
            "inactive" => query.Where(u => !u.IsActive),
            "active" or null or "" => query.Where(u => u.IsActive), // Default to active users
            _ => query.Where(u => u.IsActive) // Default for unknown values
        };

        Users = await query
            .OrderBy(u => u.DisplayName)
            .ToListAsync();

        // If "Just Mine" is enabled, filter to just current user
        if (JustMine)
        {
            Users = Users.Where(u => u.Id == CurrentUserId).ToList();
        }
    }

    // API endpoint for saving notes (AJAX)
    public async Task<IActionResult> OnPostSaveNoteAsync([FromBody] SaveNoteRequest request)
    {
        // Validate user has permission
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            return new JsonResult(new { success = false, error = "Unauthorized" }) { StatusCode = 401 };
        }

        var canEdit = await _grantService.HasGrantAsync(currentUserId, "WriteOverviewNotes");
        if (!canEdit)
        {
            return new JsonResult(new { success = false, error = "Forbidden" }) { StatusCode = 403 };
        }

        // Validate company context against the ACTIVE company (switcher-aware), so a note writes
        // to the company the user is currently viewing on Overview — not their login-time claim.
        var resolvedCompanyId = _tenantResolver.GetCurrentTenantId();
        int? companyId = resolvedCompanyId > 0 ? resolvedCompanyId : (int?)null;
        if (!companyId.HasValue)
        {
            return new JsonResult(new { success = false, error = "No company context" }) { StatusCode = 400 };
        }

        // Validate target user is in the same company
        var targetUser = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == request.UserId);
        if (targetUser == null || targetUser.CompanyId != companyId.Value)
        {
            return new JsonResult(new { success = false, error = "User not found in company" }) { StatusCode = 400 };
        }

        try
        {
            if (string.IsNullOrWhiteSpace(request.Note))
            {
                // Delete note if empty
                await _textEntryService.DeleteOverviewNoteAsync(request.UserId, request.Date, companyId.Value);

                await _auditLogService.LogAsync(
                    action: "OverviewNoteDeleted",
                    entityType: "CalendarTextEntry",
                    entityId: 0,
                    description: $"Deleted overview note for {await AuditNameLookup.PersonAsync(_db, request.UserId, _logger)} on {request.Date:yyyy-MM-dd}");

                // Notify connected clients
                await _notificationService.NotifyNoteChangedAsync(
                    CalendarGroups.Overview(companyId.Value),
                    new CalendarNoteChangedEvent(request.UserId, request.Date, null, "deleted"));
            }
            else
            {
                if (request.Note.Length > 500)
                {
                    return new JsonResult(new { success = false, error = "Note must not exceed 500 characters" }) { StatusCode = 400 };
                }

                // OV-01: with the calendar annotations switch on, no NEW legacy note ("C") is created: a new text on this
                // cell is a Free Text of the desk's Overview calendar. A note that already exists is still edited here
                // (and deleted above) until LEG-02 moves that. Asked of the stored row, never of the client. A switch
                // that cannot be read (no service) is "off": today's behaviour.
                // Fix round 1 (Important 2): only when the desk HAS that calendar. A desk whose Overview annotation scope
                // does not resolve for the caller (a desk without a molecule) has no Free Text to write instead, so its
                // legacy create keeps working as with the switch off.
                if (_annotationFeature is not null && await _annotationFeature.IsEnabledAsync()
                    && await HasOverviewAnnotationScopeAsync(companyId.Value, currentUserId))
                {
                    var existing = await _textEntryService.GetOverviewNotesForCompanyAsync(companyId.Value, request.Date, request.Date);
                    if (!existing.ContainsKey((request.UserId, request.Date)))
                    {
                        return new JsonResult(new
                        {
                            success = false,
                            error = "LEGACY_WRITE_DISABLED",
                            message = _localizer["Overview_LegacyNoteWriteDisabled"].Value
                        }) { StatusCode = 400 };
                    }
                }

                // Save note (upsert — creates or updates the single OverviewNote for this user/date/company)
                var noteText = request.Note.Trim();
                var saved = await _textEntryService.SetOverviewNoteAsync(request.UserId, request.Date, companyId.Value, noteText, currentUserId);

                var changeType = saved.UpdatedAt.HasValue ? "updated" : "created";
                // The audit row records ids, date, change type and text LENGTH only: audit readers are not necessarily
                // readers of this cell, so the note text must not be copied into a row they can see (P0-11, AC-09).
                await _auditLogService.LogAsync(
                    action: $"OverviewNote{(changeType == "created" ? "Created" : "Updated")}",
                    entityType: "CalendarTextEntry",
                    entityId: saved.Id,
                    description: $"{changeType} overview note {saved.Id} for {await AuditNameLookup.PersonAsync(_db, request.UserId, _logger)} on {request.Date:yyyy-MM-dd} ({noteText.Length} characters)");

                // Notify connected clients. No note text on the wire: the hub group is wider than the set of people
                // who may read this cell, and peers refresh without reading the payload (nothing reads the text) (P0-11, AC-09).
                await _notificationService.NotifyNoteChangedAsync(
                    CalendarGroups.Overview(companyId.Value),
                    new CalendarNoteChangedEvent(request.UserId, request.Date, null, changeType));
            }

            return new JsonResult(new { success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving note for user {UserId} on {Date}", request.UserId, request.Date);
            return new JsonResult(new { success = false, error = "Failed to save note" }) { StatusCode = 500 };
        }
    }

    /// <summary>
    /// LEG-02 (D13, D17, D40; AC 20): edits or deletes the EXISTING legacy overview note ("C") the details popover names by its id,
    /// with the rights <see cref="OnPostSaveNoteAsync"/> has always had — the note right (<c>WriteOverviewNotes</c>) on the caller's
    /// ACTIVE desk — and nothing more: the id must name a stored overview note, an unknown id or a missing one creates nothing (the
    /// creation path of a C note is closed with the switch on: OV-01), and legacy last-write-wins is kept (no version check, like
    /// the upsert). <c>SaveNote</c> stays as it is for the switch-off Overview.
    ///
    /// <para>The order of the checks is the row-id invariant of the annotation endpoints: the switch (404), the caller (401), the
    /// request's own shape (400: a body, a note of at most 500 characters), then the row is loaded and the DESK IS DERIVED FROM THE
    /// ROW: the resolver says whether the caller can open that desk's Overview (another desk of the Project that is not theirs, another
    /// molecule, another Project, an unknown id and a person the Team page does not list are ONE answer, 404, never 403), only then the
    /// right: a desk the caller merely sees on Team (RD-06: read-only) and a caller without the note right are 403. Last, like
    /// <c>SaveNote</c>'s "user in company" gate, the note's person must still belong to the note's desk (moved or deleted: 404).</para>
    ///
    /// <para>The audit row names the REAL note id and never its text (P0-11, AC-09): ids, date, change and the text's length; the
    /// realtime event names the person and the day and carries no text.</para>
    /// </summary>
    public async Task<IActionResult> OnPostSaveLegacyNoteAsync([FromBody] SaveLegacyNoteRequest? request)
    {
        // The switch: with it off the handler does not exist (a switch that cannot be read is "off").
        if (_annotationFeature is null || !await _annotationFeature.IsEnabledAsync())
            return LegacyNoteError(404, "Not found");

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
            return LegacyNoteError(401, "Unauthorized");

        // The request's own shape, before anything stored is looked at.
        if (request is null)
            return LegacyNoteError(400, "Invalid request");
        if (!string.IsNullOrWhiteSpace(request.Note) && request.Note.Length > 500)
            return LegacyNoteError(400, "Note must not exceed 500 characters");
        if (request.Id <= 0)
            return LegacyNoteError(404, "Not found");

        // The row first: only an existing overview note can be edited here. Its desk is a fact of the ROW.
        var row = await _textEntryService.GetByIdAsync(request.Id);
        if (row is null || row.EntryType != CalendarTextEntryType.OverviewNote || row.CompanyId <= 0 || _scopeResolver is null)
            return LegacyNoteError(404, "Not found");

        var desk = ShiftManager.Services.Annotations.CalendarRef.Overview(row.CompanyId);
        var context = await _scopeResolver.ResolveAsync(desk.ScopeKey, currentUserId);
        if (!context.CanView)
            return LegacyNoteError(404, "Not found");

        // Team lists only some of a desk's people (SEC-1): one it does not list is as unknown as an unknown id, ahead of the 403
        // (no roster = no proof that the person is listed: closed).
        if (context.ReadOnlyReason is ShiftManager.Services.Annotations.CalendarReadOnlyReason.TeamProjection
            && (_teamRoster is null || await _teamRoster.HidesPersonAsync(context, desk, row.UserId)))
            return LegacyNoteError(404, "Not found");

        // A desk the caller sees only as the Team projection is read-only (RD-06); a caller without the note right cannot write.
        if (context.ReadOnlyReason is not null)
            return LegacyNoteError(403, "Forbidden");
        if (!await _grantService.HasGrantAsync(currentUserId, "WriteOverviewNotes"))
            return LegacyNoteError(403, "Forbidden");

        // The same gate legacy SaveNote has ("user not in company"): the note's person must still belong to the note's desk. A note is
        // not cleaned when its person moves to another desk or is deleted; no page of this desk shows or opens it any more, so it is
        // as unknown as an unknown id (404, nothing written, nothing audited) rather than an edit of a colleague's orphan.
        // SECURITY-AUDITED: SAFE — reads one user's CompanyId by the id of a note whose desk the caller was just authorized for.
        var subjectDeskId = await _db.Users.IgnoreQueryFilters()
            .Where(u => u.Id == row.UserId)
            .Select(u => (int?)u.CompanyId)
            .FirstOrDefaultAsync();
        if (subjectDeskId != row.CompanyId)
            return LegacyNoteError(404, "Not found");

        try
        {
            if (string.IsNullOrWhiteSpace(request.Note))
            {
                // Delete, like SaveNote's empty text: by the id (never by a guess of person and day).
                if (!await _textEntryService.DeleteOverviewNoteByIdAsync(row.Id, row.CompanyId))
                    return LegacyNoteError(404, "Not found");

                await _auditLogService.LogAsync(
                    action: "OverviewNoteDeleted",
                    entityType: "CalendarTextEntry",
                    entityId: row.Id,
                    description: $"Deleted overview note {row.Id} for {await AuditNameLookup.PersonAsync(_db, row.UserId, _logger)} on {row.Date:yyyy-MM-dd}");

                await _notificationService.NotifyNoteChangedAsync(
                    CalendarGroups.Overview(row.CompanyId),
                    new CalendarNoteChangedEvent(row.UserId, row.Date, null, "deleted"));
            }
            else
            {
                var noteText = request.Note.Trim();
                var saved = await _textEntryService.UpdateOverviewNoteByIdAsync(row.Id, row.CompanyId, noteText);
                if (saved is null)
                    return LegacyNoteError(404, "Not found");

                // Ids, date, change and the text LENGTH only: audit readers are not necessarily readers of this cell (P0-11, AC-09).
                await _auditLogService.LogAsync(
                    action: "OverviewNoteUpdated",
                    entityType: "CalendarTextEntry",
                    entityId: saved.Id,
                    description: $"updated overview note {saved.Id} for {await AuditNameLookup.PersonAsync(_db, saved.UserId, _logger)} on {saved.Date:yyyy-MM-dd} ({noteText.Length} characters)");

                // No note text on the wire: the hub group is wider than the set of people who may read this cell.
                await _notificationService.NotifyNoteChangedAsync(
                    CalendarGroups.Overview(row.CompanyId),
                    new CalendarNoteChangedEvent(saved.UserId, saved.Date, null, "updated"));
            }

            return new JsonResult(new { success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving legacy overview note {NoteId}", request.Id);
            return LegacyNoteError(500, "Failed to save note");
        }
    }

    private static JsonResult LegacyNoteError(int status, string error) =>
        new(new { success = false, error }) { StatusCode = status };

    /// <summary>LEG-02: the body of <c>?handler=SaveLegacyNote</c>: the id of the EXISTING note and its new text (empty = delete).</summary>
    public class SaveLegacyNoteRequest
    {
        public int Id { get; set; }
        public string Note { get; set; } = string.Empty;
    }

    /// <summary>True when the desk's Overview annotation calendar (<c>overview:{desk}</c>) resolves as viewable for the
    /// caller: the resolver's own rule (the page's grid and mode selector ask the same question). No resolver: false.</summary>
    private async Task<bool> HasOverviewAnnotationScopeAsync(int deskCompanyId, int userId)
    {
        if (_scopeResolver is null)
            return false;
        var scope = ShiftManager.Services.Annotations.CalendarRef.Overview(deskCompanyId).ScopeKey;
        return (await _scopeResolver.ResolveAsync(scope, userId)).CanView;
    }

    public class SaveNoteRequest
    {
        public int UserId { get; set; }
        public DateOnly Date { get; set; }
        public string Note { get; set; } = string.Empty;
    }
}
