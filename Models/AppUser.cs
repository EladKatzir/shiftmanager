using ShiftManager.Models.Support;

namespace ShiftManager.Models;

// SECURITY FIX: Implement IBelongsToCompany so CompanyIdInterceptor auto-sets CompanyId
// A-11/E-05: WARNING — Changing a user's CompanyId will orphan related records
// (ShiftAssignments, TimeOffRequests, OnDuty, Chores) behind EF query filters.
// If company transfer is implemented, those records must be archived/migrated first.
public class AppUser : IBelongsToCompany
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.Employee;
    public bool IsActive { get; set; } = true;

    // Local password auth (no external integrations)
    public byte[] PasswordHash { get; set; } = Array.Empty<byte>();
    public byte[] PasswordSalt { get; set; } = Array.Empty<byte>();

    // Profile Enhancements - Personal Information
    public string? PreferredName { get; set; }      // What they prefer to be called
    public string? Phone { get; set; }              // Mobile phone
    public string? City { get; set; }               // City of residence
    public DateOnly? DateOfBirth { get; set; }      // For age verification, birthday greetings

    // Profile Enhancements - Professional Information
    public string? LegacyDepartment { get; set; }   // DEPRECATED: Use DepartmentId/Department navigation. e.g., "Kitchen", "Front of House", "Management"
    public string? JobTitle { get; set; }           // e.g., "Line Cook", "Server", "Shift Manager"
    public DateOnly? HireDate { get; set; }         // When they started
    public string? Skills { get; set; }             // JSON array, e.g., ["Grill", "Prep", "Cleaning"]
    public string? Certifications { get; set; }     // JSON array, e.g., ["Food Safety", "First Aid"]

    // Military Rank (for eligibility checks)
    /// <summary>
    /// User's military rank. Used for duty eligibility (e.g., Katzin requires officer rank).
    /// Defaults to Turai (lowest enlisted rank) for backward compatibility.
    /// </summary>
    public MilitaryRank Rank { get; set; } = MilitaryRank.Turai;

    // Profile Enhancements - Emergency Contact
    public string? EmergencyContactName { get; set; }
    public string? EmergencyContactPhone { get; set; }
    public string? EmergencyContactRelation { get; set; } // e.g., "Spouse", "Parent", "Friend"

    // Profile Enhancements - Avatar & Metadata
    public string? AvatarFileName { get; set; }     // Filename in wwwroot/avatars/{companyId}/
    public DateTime? ProfileLastUpdated { get; set; }
    public int? ProfileLastUpdatedBy { get; set; }  // User ID who made the change

    // Security - Account Lockout Protection
    public int FailedLoginAttempts { get; set; } = 0;
    public DateTime? LockoutEnd { get; set; }
    public DateTime? LastLoginAttempt { get; set; }

    // A-07: Force password change after temp password reset
    public bool MustChangePassword { get; set; } = false;

    // B-05: Onboarding wizard — shows first-login walkthrough for new users
    public bool HasCompletedOnboarding { get; set; } = false;

    // Per-user appearance preferences (hidden Shift+Click theme picker).
    // ThemeColor is the user's chosen --primary in #RRGGBB form; every other token is
    // HSL-derived at render time. ThemeMode is "light" | "dark" | "auto" (or null = default).
    // Both NULL means "use system defaults" — no override is applied.
    public string? ThemeColor { get; set; }
    public string? ThemeMode { get; set; }

    /// <summary>
    /// Per-user opt-out for success toasts (Task #6). When true, both success-toast renderers
    /// (toast-notifications.js, calendar-inline-edit.js) suppress type==='success' toasts —
    /// errors/warnings/info are unaffected. Global preference, not company-scoped (mirrors
    /// ThemeMode/ThemeColor). Surfaced to the client as window.UserPrefs.suppressSuccessToasts,
    /// server-rendered in _Layout.cshtml.
    /// </summary>
    public bool SuppressSuccessToasts { get; set; }

    /// <summary>
    /// User's preferred UI/email language as a culture name ("he-IL" | "en-US").
    /// Passively learned: updated from the web request's resolved UI culture whenever it
    /// changes (see PreferredLanguageLearningMiddleware). Consumed by background email
    /// composition (daily digest, reminders, unread catch-up) which has no request culture
    /// to inherit. NULL = never observed → fall back to the company/default culture.
    /// </summary>
    public string? PreferredLanguage { get; set; }

    // Organizational - workforce users have JobType, tech users have Department
    public int? JobTypeId { get; set; }    // Workforce molecules only
    public int? DepartmentId { get; set; }  // Tech molecules only

    // Dynamic Role Template — source of truth for user's role
    /// <summary>
    /// User's primary role template. When set, AppUser.Role is auto-derived from RoleTemplate.DerivedUserRole.
    /// </summary>
    public int? RoleTemplateId { get; set; }

    /// <summary>
    /// Whether this user participates in shift scheduling. TRUE → the user is grouped under their
    /// shift category accordion(s) in the by-user calendar; FALSE → under their company header.
    /// Replaces the retired PrimaryShiftTypeId overload (see DoesShifts + ShiftCategories).
    ///
    /// Defaults to TRUE so a new account participates without an admin toggling it by hand. The
    /// default MUST live here rather than as a database defaultValue: EF sends the CLR value
    /// explicitly for a non-nullable bool, so a column default never applies to an EF insert.
    /// A participant with no category is not lost — they render under their company header
    /// (ShiftsCategoryFallbackTests).
    /// </summary>
    public bool DoesShifts { get; set; } = true;

    /// <summary>
    /// Account archetype (Standard/Mil/GroupUser). Orthogonal to JobType + Role.
    /// Drives capability/visibility via UserCapabilities. Defaults to Standard.
    /// </summary>
    public AccountType AccountType { get; set; } = AccountType.Standard;

    /// <summary>
    /// User's assigned home rotation type. Single source of truth for home type assignment.
    /// NULL = no rotation assigned.
    /// </summary>
    public int? HomeTypeId { get; set; }

    /// <summary>
    /// The last day for which the home rotation has generated HOME rows for this user (the 4-month horizon the daily top-up
    /// extends). NULL = nothing generated / no rotation. Reset whenever the rotation changes or the user moves desk.
    /// </summary>
    public DateOnly? HomeGeneratedThrough { get; set; }

    // Navigation
    public JobType? JobType { get; set; }
    public Department? Department { get; set; }
    public RoleTemplate? RoleTemplate { get; set; }
    public HomeType? HomeType { get; set; }

    /// <summary>
    /// Categories this user participates in (many-to-many). Only meaningful when DoesShifts is true.
    /// A user in several categories renders as a mirrored row under each.
    /// </summary>
    public List<UserShiftCategory> ShiftCategories { get; set; } = new();

    /// <summary>Sensitive: gender-segregated chore eligibility only. Default Unspecified. Editable by any user-editor (no dedicated grant).</summary>
    public Gender Gender { get; set; } = Gender.Unspecified;

    /// <summary>Whether this user participates in chore scheduling. Mirrors <see cref="DoesShifts"/>,
    /// including the default-true rationale.</summary>
    public bool DoesChores { get; set; } = true;

    /// <summary>Chore categories this user participates in (N:N). Meaningful only when DoesChores is true.</summary>
    public List<UserChoreCategory> ChoreCategories { get; set; } = new();

    /// <summary>Per-type chore exemptions (waivers) for this user.</summary>
    public List<UserChoreExemption> ChoreExemptions { get; set; } = new();
}
