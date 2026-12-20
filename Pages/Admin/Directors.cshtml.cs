using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using System.Security.Claims;

namespace ShiftManager.Pages.Admin;

// SECURITY-AUDITED: All IgnoreQueryFilters() in this class are SAFE — requires Grant:AssignRoles policy;
// companies list needed for cross-company director assignment management
[Authorize(Policy = "Grant:AssignRoles")]
public class DirectorsModel : LocalizedPageModel
{
    private readonly AppDbContext _db;
    private readonly ILogger<DirectorsModel> _logger;
    private readonly IAuditLogService? _auditLogService;
    private readonly IGrantService _grantService;

    public DirectorsModel(IStringLocalizer<SharedResources> localizer, AppDbContext db, ILogger<DirectorsModel> logger,
        IGrantService grantService, IAuditLogService? auditLogService = null)
        : base(localizer)
    {
        _grantService = grantService;
        _auditLogService = auditLogService;
        _db = db;
        _logger = logger;
    }

    public record DirectorAssignmentVM(int Id, string DirectorName, string DirectorEmail, int CompanyId, string CompanyName, string? CompanySlug, string GrantedByName, DateTime GrantedAt);

    /// <summary>
    /// The page policy (Grant:AssignRoles) only proves the caller holds the grant somewhere. Giving, moving or taking away a director's
    /// desk also needs AssignRoles over THAT desk, and a rank at or above the director's (never act on someone more senior). AdminAccess is
    /// exempt, like every other page. Returns the localized refusal, or null when allowed.
    /// </summary>
    private async Task<string?> RefuseAsync(int actorId, int directorUserId, params int[] companyIds)
    {
        if (!await _grantService.HasGrantAsync(actorId, "AdminAccess"))
        {
            foreach (var companyId in companyIds)
            {
                if (!await _grantService.HasGrantForCompanyAsync(actorId, "AssignRoles", companyId))
                    return _localizer["Error_NoPermissionForCompany"].Value;
            }
        }

        if (!await RoleRankGuard.CanActOnUserAsync(_db, _grantService, actorId, directorUserId))
            return _localizer["Error_CannotActOnHigherRankedUser"].Value;

        return null;
    }

    public List<DirectorAssignmentVM> Assignments { get; set; } = new();
    public List<AppUser> AvailableDirectors { get; set; } = new();
    public List<Company> AvailableCompanies { get; set; } = new();

    [BindProperty] public int DirectorUserId { get; set; }
    [BindProperty] public int CompanyId { get; set; }

    public async Task OnGetAsync()
    {
        // Load all director assignments - use AsNoTracking for better performance
        var directorCompanies = await _db.DirectorCompanies
            .AsNoTracking()
            .Where(dc => !dc.IsDeleted)
            .ToListAsync();

        // Load related entities
        var userIds = directorCompanies.SelectMany(dc => new[] { dc.UserId, dc.GrantedBy }).Distinct().ToList();
        // IgnoreQueryFilters: directors and granters may be in different companies
        var users = await _db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id);

        var companyIds = directorCompanies.Select(dc => dc.CompanyId).Distinct().ToList();
        var companies = await _db.Companies
            .AsNoTracking()
            .Where(c => companyIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id);

        // Project to VM - use safe access to avoid KeyNotFoundException when user/company deleted
        Assignments = directorCompanies
            .Where(dc => users.ContainsKey(dc.UserId) &&
                         companies.ContainsKey(dc.CompanyId) &&
                         users.ContainsKey(dc.GrantedBy))
            .Select(dc => new DirectorAssignmentVM(
                dc.Id,
                users[dc.UserId].DisplayName,
                users[dc.UserId].Email,
                dc.CompanyId,
                companies[dc.CompanyId].Name,
                companies[dc.CompanyId].Slug,
                users[dc.GrantedBy].DisplayName,
                dc.GrantedAt
            ))
            .OrderBy(a => a.CompanyName)
            .ThenBy(a => a.DirectorName)
            .ToList();

        // Load all users whose RoleTemplate derives to Director (or legacy Director role)
        // IgnoreQueryFilters: directors may be in any company
        AvailableDirectors = await _db.Users
            .IgnoreQueryFilters()
            .Include(u => u.RoleTemplate)
            .Where(u => u.IsActive &&
                (u.Role == UserRole.Director
                || (u.RoleTemplate != null && u.RoleTemplate.DerivedUserRole == UserRole.Director)))
            .OrderBy(u => u.DisplayName)
            .ToListAsync();

        // Load all companies (including soft-deleted for reassignment scenarios)
        AvailableCompanies = (await _db.Companies
            .IgnoreQueryFilters()
            .ToListAsync())
            .OrderBy(c => c.LocalizedName, StringComparer.Create(System.Globalization.CultureInfo.CurrentUICulture, ignoreCase: true))
            .ToList();
    }

    public async Task<IActionResult> OnPostAssignAsync()
    {
        // SECURITY FIX: Use TryParse to prevent crashes from invalid claims
        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdClaim, out var currentUserId))
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidUserClaim"].Value;
            return RedirectToPage();
        }

        // Validate inputs
        if (DirectorUserId == 0 || CompanyId == 0)
        {
            TempData["ErrorMessage"] = _localizer["Error_SelectDirectorAndCompany"].Value;
            return RedirectToPage();
        }

        // Check if director user exists and has Director-tier role
        var director = await _db.Users.IgnoreQueryFilters()
            .Include(u => u.RoleTemplate)
            .FirstOrDefaultAsync(u => u.Id == DirectorUserId);
        if (director == null ||
            (director.Role != UserRole.Director &&
            !(director.RoleTemplate != null && director.RoleTemplate.DerivedUserRole == UserRole.Director)))
        {
            TempData["ErrorMessage"] = _localizer["Error_SelectedUserNotDirector"].Value;
            return RedirectToPage();
        }

        // Check if company exists
        var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == CompanyId);
        if (company == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_CompanyNotFound"].Value;
            return RedirectToPage();
        }

        var assignRefusal = await RefuseAsync(currentUserId, DirectorUserId, CompanyId);
        if (assignRefusal != null)
        {
            TempData["ErrorMessage"] = assignRefusal;
            return RedirectToPage();
        }

        // Check if assignment already exists
        var existingAssignment = await _db.DirectorCompanies
            .FirstOrDefaultAsync(dc => dc.UserId == DirectorUserId && dc.CompanyId == CompanyId && !dc.IsDeleted);

        if (existingAssignment != null)
        {
            TempData["ErrorMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Error_DirectorAlreadyAssigned"].Value, director.DisplayName, company.LocalizedName);
            return RedirectToPage();
        }

        // Create new assignment
        var newAssignment = new DirectorCompany
        {
            UserId = DirectorUserId,
            CompanyId = CompanyId,
            GrantedBy = currentUserId,
            GrantedAt = DateTime.UtcNow
        };

        _db.DirectorCompanies.Add(newAssignment);
        await _db.SaveChangesAsync();

        _logger.LogInformation("Assigned Director {DirectorEmail} to Company {CompanyName} by {GrantedBy}",
            director.Email, company.Name, currentUserId);

        // PT-25a: who gave which director which desk; the director is the subject.
        await _auditLogService.TryLogUserActionAsync(currentUserId, new AuditEntry(
            "DirectorCompanyAssigned", "DirectorCompany", newAssignment.Id,
            $"Assigned director {AuditText.Person(director.Id, director.DisplayName)} to {AuditText.Desk(company.Id, string.IsNullOrWhiteSpace(company.DisplayName) ? company.Name : company.DisplayName)}",
            SubjectUserId: director.Id));

        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_DirectorAssignedToCompany"].Value, director.DisplayName, company.LocalizedName);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRevokeAsync(int id)
    {
        var assignment = await _db.DirectorCompanies
            .Include(dc => dc.User)
            .Include(dc => dc.Company)
            .FirstOrDefaultAsync(dc => dc.Id == id && !dc.IsDeleted);

        if (assignment == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_AssignmentNotFound"].Value;
            return RedirectToPage();
        }

        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var actingUserId))
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidUserClaim"].Value;
            return RedirectToPage();
        }
        var revokeRefusal = await RefuseAsync(actingUserId, assignment.UserId, assignment.CompanyId);
        if (revokeRefusal != null)
        {
            TempData["ErrorMessage"] = revokeRefusal;
            return RedirectToPage();
        }

        // Soft delete
        assignment.IsDeleted = true;
        assignment.DeletedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        _logger.LogInformation("Revoked Director access for {DirectorEmail} from Company {CompanyName}",
            assignment.User!.Email, assignment.Company!.Name);

        // PT-25a: who took which desk away from which director.
        var revokeEntry = new AuditEntry(
            "DirectorCompanyRevoked", "DirectorCompany", assignment.Id,
            $"Revoked director access of {AuditText.Person(assignment.UserId, assignment.User.DisplayName)} to {AuditText.Desk(assignment.CompanyId, string.IsNullOrWhiteSpace(assignment.Company.DisplayName) ? assignment.Company.Name : assignment.Company.DisplayName)}",
            SubjectUserId: assignment.UserId);
        if (int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var revokerId))
            await _auditLogService.TryLogUserActionAsync(revokerId, revokeEntry);
        else
            await _auditLogService.TryLogAsync(revokeEntry);

        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_DirectorAccessRevoked"].Value, assignment.User.DisplayName, assignment.Company.Name);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostReassignAsync(int id, int newCompanyId)
    {
        var assignment = await _db.DirectorCompanies
            .FirstOrDefaultAsync(dc => dc.Id == id && !dc.IsDeleted);

        if (assignment == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_AssignmentNotFound"].Value;
            return RedirectToPage();
        }

        // Check if new company exists
        var company = await _db.Companies
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == newCompanyId);
        if (company == null)
        {
            TempData["ErrorMessage"] = _localizer["Error_CompanyNotFound"].Value;
            return RedirectToPage();
        }

        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var actingUserId))
        {
            TempData["ErrorMessage"] = _localizer["Error_InvalidUserClaim"].Value;
            return RedirectToPage();
        }
        var reassignRefusal = await RefuseAsync(actingUserId, assignment.UserId, assignment.CompanyId, newCompanyId);
        if (reassignRefusal != null)
        {
            TempData["ErrorMessage"] = reassignRefusal;
            return RedirectToPage();
        }

        // Check for duplicate
        var existingAssignment = await _db.DirectorCompanies
            .FirstOrDefaultAsync(dc => dc.UserId == assignment.UserId &&
                                       dc.CompanyId == newCompanyId &&
                                       !dc.IsDeleted);
        if (existingAssignment != null)
        {
            TempData["ErrorMessage"] = _localizer["Error_DirectorAlreadyAssignedToCompany"].Value;
            return RedirectToPage();
        }

        // Soft delete old, create new
        var oldCompanyId = assignment.CompanyId;
        assignment.IsDeleted = true;
        assignment.DeletedAt = DateTime.UtcNow;

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        int.TryParse(userIdClaim, out var currentUserId);

        var newAssignment = new DirectorCompany
        {
            UserId = assignment.UserId,
            CompanyId = newCompanyId,
            GrantedBy = currentUserId,
            GrantedAt = DateTime.UtcNow
        };

        _db.DirectorCompanies.Add(newAssignment);
        await _db.SaveChangesAsync();

        _logger.LogInformation("Reassigned Director {UserId} from Company {OldCompanyId} to {NewCompanyId}",
            assignment.UserId, assignment.CompanyId, newCompanyId);

        // PT-25a: who moved which director from which desk to which; one row.
        var directorText = await AuditNameLookup.PersonAsync(_db, assignment.UserId, _logger);
        var deskTexts = await AuditNameLookup.DesksAsync(_db, new[] { oldCompanyId, newCompanyId }, _logger);
        var reassignEntry = new AuditEntry(
            "DirectorCompanyReassigned", "DirectorCompany", newAssignment.Id,
            $"Moved director {directorText} from {deskTexts[oldCompanyId]} to {deskTexts[newCompanyId]}",
            SubjectUserId: assignment.UserId);
        if (currentUserId > 0)
            await _auditLogService.TryLogUserActionAsync(currentUserId, reassignEntry);
        else
            await _auditLogService.TryLogAsync(reassignEntry);

        TempData["SuccessMessage"] = string.Format(CultureInfo.CurrentCulture, _localizer["Success_DirectorReassigned"].Value, company.LocalizedName);
        return RedirectToPage();
    }
}
