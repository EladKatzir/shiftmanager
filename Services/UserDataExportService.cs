using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Services;

/// <summary>
/// Exports all data related to a specific user in JSON format.
/// GDPR-style data portability (QA Item 65 / E-06).
/// Accessible only to Owner via OwnerHub.
/// </summary>
// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — Owner-only service called via Grant:AdminAccess-protected endpoint;
// each query is scoped by specific userId parameter; returns read-only data (AsNoTracking)
public class UserDataExportService
{
    private readonly AppDbContext _db;
    private readonly ILogger<UserDataExportService> _logger;
    private readonly IRoleService _roleService;

    public UserDataExportService(AppDbContext db, ILogger<UserDataExportService> logger, IRoleService roleService)
    {
        _db = db;
        _logger = logger;
        _roleService = roleService;
    }

    public async Task<object?> ExportUserDataAsync(int userId)
    {
        var user = await _db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId);

        if (user == null) return null;

        _logger.LogInformation("Exporting data for user {UserId} ({DisplayName})", userId, user.DisplayName);

        // Profile (exclude password hash/salt)
        var profile = new
        {
            user.Id,
            user.CompanyId,
            user.Email,
            user.DisplayName,
            user.PreferredName,
            user.Role,
            user.IsActive,
            user.Phone,
            user.City,
            user.DateOfBirth,
            user.JobTitle,
            user.HireDate,
            user.Skills,
            user.Certifications,
            user.Rank,
            user.EmergencyContactName,
            user.EmergencyContactPhone,
            user.EmergencyContactRelation,
            user.AvatarFileName,
            user.ProfileLastUpdated,
            user.JobTypeId,
            user.DepartmentId,
            user.FailedLoginAttempts,
            user.LockoutEnd,
            user.LastLoginAttempt
        };

        // Shift assignments
        var shiftAssignments = await _db.ShiftAssignments
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(sa => sa.UserId == userId)
            .Include(sa => sa.ShiftInstance)
                .ThenInclude(si => si!.ShiftType)
            .Select(sa => new
            {
                sa.Id,
                sa.ShiftInstanceId,
                ShiftDate = sa.ShiftInstance.WorkDate,
                ShiftType = sa.ShiftInstance.ShiftType != null ? sa.ShiftInstance.ShiftType.Name : "Unknown",
                sa.CreatedAt
            })
            .OrderByDescending(sa => sa.ShiftDate)
            .ToListAsync();

        // Chores
        var chores = await _db.Chores
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .Include(c => c.ChoreType)
            .Select(c => new
            {
                c.Id,
                c.Date,
                ChoreType = c.ChoreType != null ? c.ChoreType.Name : "Unknown",
                c.CanceledAt,
                c.CanceledBy,
                c.CreatedAt
            })
            .OrderByDescending(c => c.Date)
            .ToListAsync();

        // On-Duty entries
        var onDuties = await _db.OnDuties
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(od => od.UserId == userId)
            .Select(od => new
            {
                od.Id,
                od.Date,
                od.Type,
                od.Notes,
                od.CreatedAt
            })
            .OrderByDescending(od => od.Date)
            .ToListAsync();

        // Time-off requests
        var timeOffRequests = await _db.TimeOffRequests
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t => t.UserId == userId)
            .Select(t => new
            {
                t.Id,
                t.StartDate,
                t.EndDate,
                t.Type,
                t.Reason,
                t.Status,
                t.CreatedAt,
                t.ApproverId
            })
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync();

        // Swap requests (from or to this user)
        var swapRequests = await _db.SwapRequests
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(sr => sr.FromUserId == userId || sr.ToUserId == userId)
            .Select(sr => new
            {
                sr.Id,
                sr.FromUserId,
                sr.ToUserId,
                sr.FromAssignmentId,
                sr.ToAssignmentId,
                sr.Status,
                sr.Reason,
                sr.DeclineReason,
                sr.CreatedAt,
                sr.ReviewedAt,
                sr.ReviewedBy
            })
            .OrderByDescending(sr => sr.CreatedAt)
            .ToListAsync();

        // Notifications
        var notifications = await _db.UserNotifications
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(n => n.UserId == userId)
            .Select(n => new
            {
                n.Id,
                n.Type,
                n.Message,
                n.CreatedAt,
                n.ReadAt
            })
            .OrderByDescending(n => n.CreatedAt)
            .Take(500)
            .ToListAsync();

        // Game scores
        var gameScores = await _db.GameScores
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(gs => gs.UserId == userId)
            .Select(gs => new
            {
                gs.Id,
                gs.Score,
                gs.PlayedAt
            })
            .OrderByDescending(gs => gs.PlayedAt)
            .ToListAsync();

        // Audit log (actions BY this user)
        var auditLogs = await _db.AuditLogs
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(al => al.UserId == userId)
            .Select(al => new
            {
                al.Id,
                al.Action,
                al.EntityType,
                al.EntityId,
                al.Description,
                al.Timestamp
            })
            .OrderByDescending(al => al.Timestamp)
            .Take(1000)
            .ToListAsync();

        // Grants
        var grants = await _db.Grants
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(g => g.UserId == userId)
            .Include(g => g.GrantType)
            .Select(g => new
            {
                g.Id,
                GrantTypeKey = g.GrantType != null ? g.GrantType.Key : "Unknown",
                g.ProjectId,
                g.AreaId,
                g.MoleculeId,
                g.CompanyId,
                g.JobTypeId,
                g.CanOwn,
                g.CanGive,
                g.GrantedAt,
                g.GrantedByUserId,
                g.IsAutoGrant
            })
            .ToListAsync();

        // Role assignments
        var userRoles = await _roleService.GetUserRolesAsync(userId);
        var roleAssignments = userRoles.Select(ra => new
            {
                ra.Id,
                RoleTemplateKey = ra.RoleTemplate != null ? ra.RoleTemplate.Key : "Unknown",
                ra.CompanyId,
                ra.MoleculeId,
                ra.AreaId,
                ra.JobTypeId,
                ra.DepartmentId,
                ra.AssignedAt,
                ra.AssignedByUserId,
                ra.IsActive
            })
            .ToList();

        // Day notes (migrated from UserDayNotes; stored as OverviewNote entries).
        // SCOPE: exports only OverviewNote entries per handoff spec (03-notes-system-cleanup).
        // QuickEntry items (CalendarTextEntryType.QuickEntry) are intentionally excluded here
        // because they are manager-authored annotations about the user, not personal records
        // created by the user — review this scope if GDPR requirements change.
        var dayNotes = await _db.CalendarTextEntries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.UserId == userId && e.EntryType == CalendarTextEntryType.OverviewNote)
            .Select(e => new
            {
                e.Id,
                e.Date,
                e.Text,
                e.CreatedAt
            })
            .OrderByDescending(e => e.Date)
            .ToListAsync();

        // Friendships
        var friendships = await _db.UserFriendships
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(f => f.UserId == userId || f.FriendId == userId)
            .Select(f => new
            {
                f.Id,
                f.UserId,
                f.FriendId,
                f.Status,
                f.RequestedAt
            })
            .ToListAsync();

        // Calendar annotations about the user (PDR-07, LEG-05). Null when there are none: then the export is exactly the one
        // this service has always returned (same fields, same order) and the section does not exist at all.
        var calendarAnnotationsAboutUser = await LoadOverviewAnnotationsAboutUserAsync(userId);
        if (calendarAnnotationsAboutUser == null)
        {
            return new
            {
                ExportedAt = DateTime.UtcNow,
                ExportVersion = "1.0",
                Profile = profile,
                ShiftAssignments = shiftAssignments,
                Chores = chores,
                OnDutyEntries = onDuties,
                TimeOffRequests = timeOffRequests,
                SwapRequests = swapRequests,
                Notifications = notifications,
                GameScores = gameScores,
                AuditLogEntries = auditLogs,
                Grants = grants,
                RoleAssignments = roleAssignments,
                DayNotes = dayNotes,
                Friendships = friendships
            };
        }

        // The same fields in the same order, plus the new section appended at the end. Keep the two lists identical:
        // UserDataExportAnnotationTests compares an export with and without annotations field by field.
        return new
        {
            ExportedAt = DateTime.UtcNow,
            ExportVersion = "1.0",
            Profile = profile,
            ShiftAssignments = shiftAssignments,
            Chores = chores,
            OnDutyEntries = onDuties,
            TimeOffRequests = timeOffRequests,
            SwapRequests = swapRequests,
            Notifications = notifications,
            GameScores = gameScores,
            AuditLogEntries = auditLogs,
            Grants = grants,
            RoleAssignments = roleAssignments,
            DayNotes = dayNotes,
            Friendships = friendships,
            CalendarAnnotationsAboutUser = calendarAnnotationsAboutUser
        };
    }

    /// <summary>
    /// PDR-07: the Overview person-day annotations ABOUT <paramref name="userId"/> — the current Free Text (a cleared one
    /// is empty and says nothing, so it is left out) and the live Cell Notes whose subject is the user, whoever wrote
    /// them, from any desk's Overview. The fields mirror the legacy day-note section above (<c>DayNotes</c>): dates, text
    /// and timestamps; no ids, no authors or editors, no revisions, no deletion data. Returns null when there is
    /// nothing to list, so the caller emits no section.
    ///
    /// <para>Left out on purpose: Shifts and Chores person-day annotations, date-header, shift-slot and duty-slot
    /// annotations (no subject), annotations on other people's days, notes the user wrote about others, deleted notes.</para>
    ///
    /// <para>Deliberately NOT behind <c>IAnnotationFeature</c>: a rollback of the annotations switch must never hide
    /// stored personal data, so this reads whatever is stored, switch on or off.</para>
    ///
    /// <para>No <c>IgnoreQueryFilters()</c> here, because there is no filter to ignore: annotation rows are not
    /// <c>IBelongsToCompany</c> (an annotation belongs to a calendar, not to the viewer's desk), and these two queries
    /// read nothing else. They are scoped by the subject's user id, like every other query of this Owner-only service.</para>
    /// </summary>
    private async Task<object?> LoadOverviewAnnotationsAboutUserAsync(int userId)
    {
        var freeTexts = await _db.CalendarFreeTexts
            .AsNoTracking()
            .Where(f => f.CalendarKind == AnnotationCalendarKind.Overview
                        && f.AnchorKind == AnnotationAnchorKind.PersonDay
                        && f.SubjectUserId == userId
                        && f.Text != string.Empty)
            .OrderByDescending(f => f.Date)
            .ThenBy(f => f.Id)
            .Select(f => new
            {
                f.Date,
                f.Text,
                f.UpdatedAt
            })
            .ToListAsync();

        var cellNotes = await _db.CalendarCellNotes
            .AsNoTracking()
            .Where(n => n.CalendarKind == AnnotationCalendarKind.Overview
                        && n.AnchorKind == AnnotationAnchorKind.PersonDay
                        && n.SubjectUserId == userId
                        && n.DeletedAt == null)
            .OrderByDescending(n => n.Date)
            .ThenBy(n => n.CreatedAt)
            .ThenBy(n => n.Id)
            .Select(n => new
            {
                n.Date,
                n.Text,
                n.CreatedAt,
                n.UpdatedAt
            })
            .ToListAsync();

        if (freeTexts.Count == 0 && cellNotes.Count == 0)
            return null;

        return new
        {
            FreeTexts = freeTexts,
            CellNotes = cellNotes
        };
    }
}
