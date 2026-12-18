using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Security.Claims;
using System.Text.Json;

namespace ShiftManager.Pages.Api.Calendar;

// Day-scoped free-text note from Quick Entry on the Shifts calendar (shift-mode or user-mode).
// Sibling of QuickAddTextEntry, but the note attaches to a DAY (not a user): a shift-type cell has no
// single user.
//
// Keyed to the CALENDAR — (MoleculeId, JobTypeId, TabId), all three named by the client from
// CalendarPageConfig — so every viewer of that calendar sees it whichever desk or molecule they sit
// in. Because the request names all three, each is validated here: the molecule against
// ShiftCalendarAccess (can the caller even view it), the job type against the set that molecule can
// resolve, and the tab against the (molecule, job type) pair that owns it. Holding the broad
// note-writing grant is not sufficient on its own.
//
// This endpoint ALWAYS INSERTS. It used to upsert, and to treat empty text as a delete, which let any
// holder of WriteOverviewNotes silently overwrite or clear a colleague's note. Deletion now lives in
// DeleteDayNote, keyed by note id and gated on authorship or the assignment grant.
//
// Covered by ApiAuthenticationMiddleware's "/Api/Calendar" internal-web-UI prefix
// (IsInternalWebUiEndpoint) — no separate middleware registration needed.
[Authorize]
[IgnoreAntiforgeryToken]
public class QuickAddDayNoteModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly ICalendarDayNoteService _dayNoteService;
    private readonly IAuditLogService _auditLogService;
    private readonly IGrantService _grantService;
    private readonly IJobTypeService _jobTypeService;
    private readonly ICalendarNotificationService _notificationService;
    private readonly ITenantResolver _tenantResolver;
    private readonly ILogger<QuickAddDayNoteModel> _logger;
    private readonly IStringLocalizer<SharedResources> _localizer;
    // SH-03: FF_CALENDAR_ANNOTATIONS. While it is on, this legacy create endpoint writes nothing (05 section 6, MIG-04).
    private readonly ShiftManager.Services.Annotations.IAnnotationFeature? _annotationFeature;

    public QuickAddDayNoteModel(
        AppDbContext db,
        ICalendarDayNoteService dayNoteService,
        IAuditLogService auditLogService,
        IGrantService grantService,
        IJobTypeService jobTypeService,
        ICalendarNotificationService notificationService,
        ITenantResolver tenantResolver,
        ILogger<QuickAddDayNoteModel> logger,
        IStringLocalizer<SharedResources> localizer,
        ShiftManager.Services.Annotations.IAnnotationFeature? annotationFeature = null)
    {
        _annotationFeature = annotationFeature;
        _db = db;
        _dayNoteService = dayNoteService;
        _auditLogService = auditLogService;
        _grantService = grantService;
        _jobTypeService = jobTypeService;
        _notificationService = notificationService;
        _tenantResolver = tenantResolver;
        _logger = logger;
        _localizer = localizer;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        // SH-03 / MIG-04: with the annotation switch on, Quick Entry's "Add day note" opens the header Free Text editor (or Add note),
        // so no new legacy (type A) day note is created. A browser tab that still runs the old script gets 400 with a localized
        // "reload" message (the status the old client shows verbatim), before the body is read: nothing is validated, nothing is
        // written. Same answer and the same resx key as QuickAddTextEntry (CH-01). Existing A notes still render and delete
        // (DeleteDayNote is not gated); switching off restores creation.
        if (_annotationFeature is not null && await _annotationFeature.IsEnabledAsync())
        {
            return new JsonResult(new
            {
                success = false,
                error = "LEGACY_WRITE_DISABLED",
                message = _localizer["LegacyWrite_Disabled"].Value
            })
            { StatusCode = 400 };
        }

        try
        {
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync();
            var data = JsonSerializer.Deserialize<DayNoteRequest>(body, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (data == null)
            {
                return new JsonResult(new { success = false, message = "Invalid request data" })
                    { StatusCode = 400 };
            }

            if (!DateOnly.TryParse(data.Date, out var noteDate))
            {
                return new JsonResult(new { success = false, message = "Invalid date format" })
                    { StatusCode = 400 };
            }

            // Notes are informational — unlike assignments, past dates are allowed (annotate yesterday).
            // Only bound the far future to keep input sane.
            if (noteDate > DateOnly.FromDateTime(DateTime.Today.AddYears(2)))
            {
                return new JsonResult(new { success = false, message = "Cannot create notes more than 2 years in the future" })
                    { StatusCode = 400 };
            }

            if (data.MoleculeId is not > 0)
            {
                return new JsonResult(new { success = false, message = "A molecule is required" })
                    { StatusCode = 400 };
            }
            var moleculeId = data.MoleculeId.Value;

            var text = (data.Text ?? string.Empty).Trim();
            if (text.Length > 500)
            {
                return new JsonResult(new { success = false, message = "Text must not exceed 500 characters" })
                    { StatusCode = 400 };
            }

            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !int.TryParse(userIdClaim, out var currentUserId))
            {
                return new JsonResult(new { success = false, message = "User not authenticated" })
                    { StatusCode = 401 };
            }

            // SECURITY: same note-write gate as user-scoped text entries.
            if (!await _grantService.HasCalendarNotePermissionAsync(currentUserId))
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to write a day note without note permission", currentUserId);
                return new JsonResult(new { success = false, message = "You do not have permission to create notes" })
                    { StatusCode = 403 };
            }

            var companyId = _tenantResolver.GetCurrentTenantId();
            if (companyId <= 0)
            {
                return new JsonResult(new { success = false, message = "No active company context" })
                    { StatusCode = 400 };
            }

            // SECURITY: the request names the molecule, so prove the caller can view that molecule's
            // calendar — the exact rule the Shifts page uses to decide what it shows.
            // SECURITY-AUDITED: SAFE — reads only the caller's own active desk's MoleculeId.
            var ownMoleculeId = await _db.Companies
                .IgnoreQueryFilters()
                .Where(c => c.Id == companyId)
                .Select(c => c.MoleculeId)
                .FirstOrDefaultAsync();
            var viewable = await ShiftCalendarAccess.GetViewableMoleculeIdsAsync(_db, _grantService, currentUserId, ownMoleculeId);
            if (!viewable.Contains(moleculeId))
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to write a day note on molecule {MoleculeId} they cannot view",
                    currentUserId, moleculeId);
                return new JsonResult(new { success = false, message = "You do not have access to this calendar" })
                    { StatusCode = 403 };
            }

            // SECURITY-AUDITED: SAFE — Molecule has no tenant filter, and moleculeId was just proven
            // viewable above. Only Type is read, to decide whether a null job type is legitimate.
            var moleculeType = await _db.Molecules
                .Where(m => m.Id == moleculeId)
                .Select(m => (ShiftManager.Models.Support.MoleculeType?)m.Type)
                .FirstOrDefaultAsync();
            if (moleculeType == null)
            {
                return new JsonResult(new { success = false, message = "A molecule is required" })
                    { StatusCode = 400 };
            }

            var isTechMolecule = moleculeType == ShiftManager.Models.Support.MoleculeType.Tech;

            // The job-type rule is TWO-SIDED, and BOTH directions have to be enforced.
            //
            // Direction 1 — a Tech calendar must NOT name a job type. Shifts.cshtml.cs forces
            // JobTypeId = null for every Tech molecule, so a Tech calendar only ever READS
            // (molecule, NULL, tab). But GetJobTypesForMoleculeAsync still returns a non-empty list
            // for a Tech molecule — it only drops IsWorkforceOnly types — so the membership check
            // below would happily accept (techMolecule, someResolvableJobType). Against the real
            // database molecule 6 (Shikma, Tech) resolves BR, Hakam, ProjectManager and Techno, so
            // such a row is read by NO calendar: invisible, no × and therefore no delete path, and —
            // because the JobType FK is Restrict — it blocks deleting that job type permanently,
            // with an error naming a note nobody can see.
            //
            // This is reachable without a crafted request: flip a molecule to Tech while someone has
            // the calendar open and their CalendarPageConfig.jobTypeId is a stale non-null value.
            if (isTechMolecule && data.JobTypeId.HasValue)
            {
                _logger.LogWarning("SECURITY: User {UserId} attempted to write a day note on Tech molecule {MoleculeId} with job type {JobTypeId}; a Tech calendar resolves no job type",
                    currentUserId, moleculeId, data.JobTypeId.Value);
                return new JsonResult(new { success = false, message = "This calendar does not use job types" })
                    { StatusCode = 400 };
            }

            // Direction 2 — a non-Tech calendar MUST name one. A null job type there means the
            // degenerate "no resolvable job types" state, and the row would be encoded identically
            // to a Tech note, (molecule, NULL, NULL), whose meaning then depends on the molecule's
            // Type rather than on the row itself.
            if (!isTechMolecule && !data.JobTypeId.HasValue)
            {
                return new JsonResult(new { success = false, message = "A job type is required for this calendar" })
                    { StatusCode = 400 };
            }

            // SECURITY: the request names a job type, so prove it is one THIS molecule's calendar can
            // actually show. GetJobTypesForMoleculeAsync pins jt.AreaId == molecule.AreaId and
            // (jt.MoleculeId == null || == moleculeId), so a job type from another area is unreachable
            // — which is what stops a note being keyed to a calendar that does not exist.
            if (data.JobTypeId.HasValue)
            {
                var available = await _jobTypeService.GetJobTypesForMoleculeAsync(moleculeId);
                if (available.All(jt => jt.Id != data.JobTypeId.Value))
                {
                    _logger.LogWarning("SECURITY: User {UserId} attempted to write a day note on molecule {MoleculeId} with job type {JobTypeId}, which that molecule cannot resolve",
                        currentUserId, moleculeId, data.JobTypeId.Value);
                    return new JsonResult(new { success = false, message = "You do not have access to this calendar" })
                        { StatusCode = 403 };
                }
            }

            // SECURITY: a tab belongs to exactly one (molecule, job type) pair, so a tab id from
            // another calendar must not be accepted. Closes the cross-molecule tab vector.
            // L9: a HIDDEN tab (IsActive false) is no tab for the page either (the strip omits it and the page falls back to All),
            // so a note is not written onto it; it answers like a tab of another calendar.
            if (data.TabId.HasValue)
            {
                var tabBelongsHere = await _db.ShiftTabs.AnyAsync(t =>
                    t.Id == data.TabId.Value
                    && t.MoleculeId == moleculeId
                    && t.JobTypeId == data.JobTypeId
                    && t.IsActive);
                if (!tabBelongsHere)
                {
                    _logger.LogWarning("SECURITY: User {UserId} attempted to write a day note on tab {TabId}, which does not belong to molecule {MoleculeId} / job type {JobTypeId}",
                        currentUserId, data.TabId.Value, moleculeId, data.JobTypeId);
                    return new JsonResult(new { success = false, message = "You do not have access to this calendar" })
                        { StatusCode = 403 };
                }
            }

            // Empty text is REJECTED, not treated as a delete. Treating it as a delete let anyone
            // silently clear a colleague's note with no ownership check and no visible trace (the
            // audit row it wrote carried entityId: 0, so deletions were unattributable). Deleting is
            // now an explicit action against a specific note id — see DeleteDayNote.
            if (text.Length == 0)
            {
                return new JsonResult(new { success = false, message = "Note text is required" })
                    { StatusCode = 400 };
            }

            var (note, created) = await _dayNoteService.AddDayNoteAsync(
                noteDate,
                new CalendarScope(moleculeId, data.JobTypeId, data.TabId),
                companyId, text, currentUserId);

            // A double-submit returns the EXISTING note and wrote nothing, so neither the audit row
            // nor the "created" broadcast below may fire — both would claim a note was created that
            // was not, putting a phantom event in the audit trail and making every other viewer
            // re-render for nothing. The response still reports success, because from the user's
            // point of view their note is on the calendar.
            if (!created)
            {
                return new JsonResult(new
                {
                    success = true,
                    dayNoteId = note.Id,
                    message = "Day note already saved"
                });
            }

            await _auditLogService.LogAsync(
                action: "DayNoteSaved",
                entityType: "CalendarDayNote",
                entityId: note.Id,
                description: $"Saved day note '{text}' on {noteDate:yyyy-MM-dd} "
                           + $"(molecule {moleculeId}, job type {data.JobTypeId?.ToString() ?? "none"}, "
                           + $"tab {data.TabId?.ToString() ?? "all"}) via Quick Entry");


            // Tell other viewers of this calendar. The group is keyed to (molecule, jobType), which
            // is exactly the note's scope; TabId travels in the payload so a client on a different
            // tab can ignore it. Best-effort: a realtime failure must not fail the write the user
            // just made — same posture as QuickAddTextEntry.
            try
            {
                await _notificationService.NotifyDayNoteChangedAsync(
                    CalendarGroups.Shifts(moleculeId, data.JobTypeId),
                    new CalendarDayNoteChangedEvent(note.Id, moleculeId, data.JobTypeId, data.TabId, noteDate, "created"));
            }
            catch (Exception notifyEx)
            {
                _logger.LogWarning(notifyEx, "Day note {NoteId} saved but the realtime notification failed", note.Id);
            }
            return new JsonResult(new
            {
                success = true,
                dayNoteId = note.Id,
                message = "Day note saved successfully"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving day note via Quick Entry");
            return new JsonResult(
                ShiftManager.Models.ApiErrorResponse.Create(
                    "ERROR_CALENDAR_SAVE_DAY_NOTE_FAILED",
                    _localizer["Error_CalendarApi_CreateTextEntryFailed"].Value)
                .WithCorrelationId(HttpContext.TraceIdentifier))
                { StatusCode = 500 };
        }
    }

    private class DayNoteRequest
    {
        public string Date { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public int? MoleculeId { get; set; }

        /// <summary>The calendar's job type. Null is legitimate ONLY for a Tech molecule.</summary>
        public int? JobTypeId { get; set; }

        /// <summary>The active tab, or null for the synthetic "All" view.</summary>
        public int? TabId { get; set; }
    }
}
